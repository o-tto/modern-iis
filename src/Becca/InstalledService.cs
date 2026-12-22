using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace ModernIIS.Becca;

/// <summary>Modern IIS as it is installed: a background service with an account that cannot open the files of users by itself.</summary>
public static class InstalledService
{
    public const string WindowsName = "ModernIIS", LinuxName = "modern-iis", LinuxAccount = "modern-iis-app";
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

    /// <summary>Only known to Windows while the service is installed.</summary>
    [SupportedOSPlatform("windows")]
    public static SecurityIdentifier WindowsAccount => (SecurityIdentifier)new NTAccount("NT SERVICE", WindowsName).Translate(typeof(SecurityIdentifier));

    public static bool HasAccess(string folder) => OperatingSystem.IsWindows() ? HasAccess(folder, WindowsAccount) : LinuxHasAccess(folder);

    public static void GiveAccess(string folder)
    {
        if (OperatingSystem.IsWindows()) GiveAccess(folder, WindowsAccount);
        else LinuxGiveAccess(folder);
    }

    /// <summary>Apps may write in their own folder, for example a database. Static files only have to be read.</summary>
    private static bool HoldsApp(string folder) => Directory.EnumerateFiles(folder, "*.runtimeconfig.json").Any();

    [SupportedOSPlatform("windows")]
    private static FileSystemRights RightsFor(string folder) => HoldsApp(folder) ? FileSystemRights.Modify : FileSystemRights.ReadAndExecute;

    /// <summary>Whether the account can use the folder of a site, by itself or as one of the users of this machine.</summary>
    [SupportedOSPlatform("windows")]
    public static bool HasAccess(string folder, SecurityIdentifier account)
    {
        SecurityIdentifier[] identities = [account, new(WellKnownSidType.BuiltinUsersSid, null), new(WellKnownSidType.AuthenticatedUserSid, null), new(WellKnownSidType.WorldSid, null)];
        var needed = RightsFor(folder);
        return new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Any(r => r.AccessControlType == AccessControlType.Allow && identities.Contains(r.IdentityReference) && (r.FileSystemRights & needed) == needed
                && r.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));
    }

    [SupportedOSPlatform("windows")]
    public static void GiveAccess(string folder, SecurityIdentifier account)
    {
        var directory = new DirectoryInfo(folder);
        var security = directory.GetAccessControl(AccessControlSections.Access);
        security.AddAccessRule(new(account, RightsFor(folder), InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);
    }

    private static IEnumerable<string> FoldersAbove(string folder)
    {
        for (var above = Path.GetDirectoryName(folder); above is not null; above = Path.GetDirectoryName(above)) yield return above;
    }

    [UnsupportedOSPlatform("windows")]
    private static bool LinuxHasAccess(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        const UnixFileMode read = UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
        var open = (File.GetUnixFileMode(folder) & read) == read && !HoldsApp(folder);
        return (open || Acl(folder).Contains($"user:{LinuxAccount}:r")) && FoldersAbove(folder).All(CanPass);
    }

    [UnsupportedOSPlatform("windows")]
    private static bool CanPass(string folder) => (File.GetUnixFileMode(folder) & UnixFileMode.OtherExecute) != 0 || Acl(folder).Split('\n').Any(l => l.StartsWith($"user:{LinuxAccount}:", StringComparison.Ordinal) && l.Contains('x'));

    private static string Acl(string path)
    {
        try { return Run("getfacl", "--omit-header", "--absolute-names", "--", path); }
        catch (IOException) { return ""; }
    }

    /// <summary>With access lists, so that the folder stays closed to everybody else.</summary>
    [UnsupportedOSPlatform("windows")]
    private static void LinuxGiveAccess(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var above in FoldersAbove(folder).Where(f => !CanPass(f))) Run("setfacl", "-m", $"u:{LinuxAccount}:x", "--", above);
        var rule = $"u:{LinuxAccount}:{(HoldsApp(folder) ? "rwX" : "rX")}";
        Run("setfacl", "-R", "-m", $"{rule},d:{rule}", "--", folder); // "d" also covers the files of a next version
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
        catch (System.ComponentModel.Win32Exception) { throw new IOException($"The program {program} is missing. Install it with: sudo apt install acl"); }
    }
}
