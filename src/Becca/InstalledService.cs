using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ModernIIS.Becca;

/// <summary>Modern IIS as it is installed: a background service, where every site has an account that cannot open the files of users by itself.</summary>
public static class InstalledService
{
    public const string WindowsName = "ModernIIS", LinuxName = "modern-iis";
    public const string UnitFile = $"/etc/systemd/system/{LinuxName}.service";

    /// <summary>Looks in places that only an administrator can change, so nobody else can lead the manager to another server.</summary>
    public static bool IsInstalled
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return File.Exists(UnitFile);
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + WindowsName);
            return key is not null;
        }
    }

    /// <param name="account">The SID on Windows, the name on Linux.</param>
    public static bool HasAccess(string folder, string account) => OperatingSystem.IsWindows() ? HasAccess(folder, new SecurityIdentifier(account)) : LinuxHasAccess(folder, account);

    public static void GiveAccess(string folder, string account)
    {
        if (OperatingSystem.IsWindows()) GiveAccess(folder, new SecurityIdentifier(account), HoldsApp(folder));
        else LinuxGiveAccess(folder, account);
    }

    /// <summary>
    /// Linux makes new folders readable for everybody, so a neighbour that may pass through the folder above could read this one.
    /// Windows has no such habit in the folders of users.
    /// </summary>
    public static void KeepOtherSitesOut(string folder, string account)
    {
        if (!OperatingSystem.IsWindows()) Run("setfacl", "-m", $"u:{account}:{(HoldsApp(folder) ? "rwX" : "rX")},g:{SiteAccount.LinuxGroup}:---", "--", folder);
    }

    /// <summary>Apps may write in their own folder, for example a database. Static files only have to be read.</summary>
    private static bool HoldsApp(string folder) => Directory.EnumerateFiles(folder, "*.runtimeconfig.json").Any()
        || new[] { "package.json", "server.js", "requirements.txt", "app.py", "main.py" }.Any(f => File.Exists(Path.Combine(folder, f)));

    [SupportedOSPlatform("windows")]
    private static FileSystemRights Rights(bool write) => write ? FileSystemRights.Modify : FileSystemRights.ReadAndExecute;

    /// <summary>Whether the account can use the folder of a site, by itself or as one of the users of this machine.</summary>
    [SupportedOSPlatform("windows")]
    public static bool HasAccess(string folder, SecurityIdentifier account)
    {
        SecurityIdentifier[] identities = [account, new(WellKnownSidType.BuiltinUsersSid, null), new(WellKnownSidType.AuthenticatedUserSid, null), new(WellKnownSidType.WorldSid, null)];
        var needed = Rights(HoldsApp(folder));
        return new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Allow && identities.Contains(r.IdentityReference) && (r.FileSystemRights & needed) == needed
                && r.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
    }

    [SupportedOSPlatform("windows")]
    public static void GiveAccess(string folder, SecurityIdentifier account, bool write)
    {
        var directory = new DirectoryInfo(folder);
        var security = directory.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new(account, Rights(write), InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    /// <summary>
    /// Lets the accounts of sites see that this folder is there, but not what is in it.
    /// Tools such as git and Node look at every folder above the one they work in.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public static FileSystemAccessRule MayBeSeen { get; } = new(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
        FileSystemRights.ReadAttributes | FileSystemRights.Traverse | FileSystemRights.Synchronize, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow);

    [SupportedOSPlatform("windows")]
    public static void Show(string folder)
    {
        var directory = new DirectoryInfo(folder);
        var security = directory.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(MayBeSeen);
        directory.SetAccessControl(security);
    }

    private static IEnumerable<string> FoldersAbove(string folder)
    {
        for (var above = Path.GetDirectoryName(folder); above is not null; above = Path.GetDirectoryName(above)) yield return above;
    }

    [UnsupportedOSPlatform("windows")]
    private static bool LinuxHasAccess(string folder, string account)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        const UnixFileMode read = UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        var acl = Acl(folder);
        var open = (File.GetUnixFileMode(folder) & read) == read && !HoldsApp(folder) && !acl.Contains($"group:{SiteAccount.LinuxGroup}:");
        return (open || acl.Contains($"user:{account}:r")) && FoldersAbove(folder).All(f => CanPass(f, account));
    }

    [UnsupportedOSPlatform("windows")]
    private static bool CanPass(string folder, string account)
    {
        var acl = Acl(folder);
        return acl.Split('\n').Any(l => l.StartsWith($"user:{account}:", StringComparison.Ordinal) && l.Contains('x'))
            // The folder of another site, such as an app with this site in its wwwroot, is closed to all sites that are not named.
            || (File.GetUnixFileMode(folder) & UnixFileMode.OtherExecute) != 0 && !acl.Contains($"group:{SiteAccount.LinuxGroup}:");
    }

    private static string Acl(string path)
    {
        try { return Run("getfacl", "--omit-header", "--absolute-names", "--", path); }
        catch (IOException) { return ""; }
    }

    /// <summary>With access lists, so that the folder stays closed to everybody else.</summary>
    [UnsupportedOSPlatform("windows")]
    private static void LinuxGiveAccess(string folder, string account)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var above in FoldersAbove(folder).Where(f => !CanPass(f, account))) Run("setfacl", "-m", $"u:{account}:x", "--", above);
        var rule = $"u:{account}:{(HoldsApp(folder) ? "rwX" : "rX")}";
        Run("setfacl", "-R", "-m", $"{rule},d:{rule}", "--", folder); // "d" also covers the files of a next version
        KeepOtherSitesOut(folder, account);
    }

    private static string Run(string program, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : throw new IOException(error.Result.Trim());
        }
        catch (System.ComponentModel.Win32Exception) { throw new IOException($"The program {program} is missing. Install it with: {LinuxPackages.Command("acl")}"); }
    }
}
