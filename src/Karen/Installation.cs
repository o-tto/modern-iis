using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Prepares the data of the background service. The setup runs this as administrator or root, before the service starts.</summary>
internal static class Installation
{
    /// <param name="manager">The user who installs Modern IIS and may manage it: a SID on Windows, a user ID on Linux.</param>
    /// <param name="userData">Where a server that this user started from the manager keeps its files.</param>
    public static async Task PrepareAsync(string manager, string userData)
    {
        var to = Locations.ForService();
        var accounts = OperatingSystem.IsWindows() ? null : Accounts.Prepare();
        if (OperatingSystem.IsWindows()) Protect(to.Data, InstalledService.WindowsAccount, new(manager));
        else Directory.CreateDirectory(to.Data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);

        // It would hold the ports that the service needs. It is not started again, because the manager now uses the service.
        if (Directory.Exists(userData)) await StopAsync(Locations.At(userData));
        if (Adopt(userData, to.Data))
        {
            Console.WriteLine($"Copied the sites and settings from {userData}.");
            if (!OperatingSystem.IsWindows()) GiveToAccounts(to.Data, accounts!);
        }

        foreach (var folder in new ConfigStore(to.ConfigFile).Current.Sites.Where(s => s.Type != SiteType.Proxy && s.Deployment is null).Select(s => s.PhysicalPath).Distinct())
        {
            try
            {
                if (!Directory.Exists(folder) || Path.GetPathRoot(folder) == folder || InstalledService.HasAccess(folder)) continue;
                InstalledService.GiveAccess(folder);
                Console.WriteLine($"Gave the service access to {folder}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"The service has no access to {folder}: {e.Message}"); } // the manager shows this site as failed
        }
    }

    /// <summary>Completes when no server uses this folder anymore.</summary>
    private static async Task StopAsync(Locations locations)
    {
        using var client = new ControlClient(locations.ControlEndpoint);
        try { await client.ShutdownAsync(); }
        catch (ControlException e) when (e.InnerException is not null and not TimeoutException) { } // it was not running
    }

    [SupportedOSPlatform("windows")]
    private static void Protect(string data, SecurityIdentifier account, SecurityIdentifier manager)
    {
        SecurityIdentifier system = new(WellKnownSidType.LocalSystemSid, null), administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
        var directory = new DirectoryInfo(data);
        if (directory.Exists)
        {
            // Every user can make folders here, so one that is already there can be a trap.
            var owner = directory.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            if (directory.LinkTarget is not null || !system.Equals(owner) && !administrators.Equals(owner)) throw new InvalidOperationException($"{data} was not made by Modern IIS. Move it away and try again.");
        }
        var security = new DirectorySecurity();
        security.SetOwner(administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var (identity, rights) in new[] { (system, FileSystemRights.FullControl), (administrators, FileSystemRights.FullControl), (account, FileSystemRights.Modify), (manager, FileSystemRights.Modify) })
            security.AddAccessRule(new(identity, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        if (directory.Exists) directory.SetAccessControl(security);
        else directory.Create(security);
    }

    /// <summary>The same owners as when the service had made these files itself; see Deployer.</summary>
    [UnsupportedOSPlatform("windows")]
    private static void GiveToAccounts(string data, Accounts accounts)
    {
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        foreach (var name in new[] { "certificates", "history", "logs" }) if (Path.Combine(data, name) is var folder && Directory.Exists(folder)) File.SetUnixFileMode(folder, owner);
        foreach (var site in Folders("sites")) { Execute("chown", "-hR", $"{accounts.App!.Uid}:{accounts.App.Gid}", site); File.SetUnixFileMode(site, owner); }
        foreach (var work in Folders("deployments").Select(d => Path.Combine(d, "work")).Where(Directory.Exists))
        {
            Execute("chown", "-hR", $"{accounts.Build!.Uid}:{accounts.App!.Gid}", work);
            Execute("chmod", "-R", "o-rwx", work);
        }
        IEnumerable<string> Folders(string name) => Directory.Exists(Path.Combine(data, name)) ? Directory.GetDirectories(Path.Combine(data, name)) : [];
    }

    private static void Execute(string program, params string[] arguments)
    {
        using var process = Process.Start(program, arguments);
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"{program} failed.");
    }

    /// <summary>Copies everything from the server of a user, unless this one was used before. The original stays as it is.</summary>
    internal static bool Adopt(string from, string to)
    {
        const string configuration = "modern-iis.json";
        if (File.Exists(Path.Combine(to, configuration)) || !File.Exists(Path.Combine(from, configuration))) return false;
        // Sites from GitHub live inside the folder that is copied.
        string Escape(string path) => JsonSerializer.Serialize(Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar, ConfigStore.Json).Trim('"');
        var (oldPath, newPath) = (Escape(from), Escape(to));

        var everything = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        foreach (var folder in Directory.EnumerateDirectories(from, "*", everything)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        // The configuration comes last: without it, a copy that failed halfway starts over the next time.
        foreach (var file in Directory.EnumerateFiles(from, "*", everything).OrderBy(f => Path.GetRelativePath(from, f) == configuration))
        {
            var name = Path.GetRelativePath(from, file);
            if (name is "karen.lock" or Locations.StartProblem || name.StartsWith("run" + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            var target = Path.Combine(to, name);
            if (name == configuration || Path.GetDirectoryName(name) == "history") ConfigStore.WriteSafely(target, File.ReadAllText(file).Replace(oldPath, newPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
            else File.Copy(file, target, overwrite: true);
        }
        return true;
    }
}
