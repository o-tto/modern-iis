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
        if (OperatingSystem.IsWindows()) Protect(to.Data, new(manager));
        else Directory.CreateDirectory(to.Data, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);

        // It would hold the ports that the service needs. It is not started again, because the manager now uses the service.
        if (Directory.Exists(userData)) await StopAsync(Locations.At(userData));
        var adopted = Adopt(userData, to.Data);
        var sites = new ConfigStore(to.ConfigFile).Current.Sites;
        if (adopted)
        {
            Console.WriteLine($"Copied the sites and settings from {userData}.");
            if (!OperatingSystem.IsWindows()) GiveToAccounts(to, sites, accounts!);
        }
        if (OperatingSystem.IsWindows())
            foreach (var site in sites.Where(s => s.Deployment is not null && Directory.Exists(to.Site(s.Deployment.Folder))))
            {
                InstalledService.Show(Path.GetDirectoryName(to.Site(site.Deployment!.Folder))!);
                InstalledService.GiveAccess(to.Site(site.Deployment.Folder), new SecurityIdentifier(SiteAccount.WindowsSid(site.ApplicationPool)), write: true);
            }

        foreach (var site in sites.Where(s => s.Type != SiteType.Proxy && s.Deployment is null))
        {
            var folder = site.PhysicalPath;
            // Windows needs no account for this, only its number.
            var account = OperatingSystem.IsWindows() ? SiteAccount.WindowsSid(site.ApplicationPool) : accounts!.For(site.ApplicationPool)!.Identity;
            try
            {
                if (!Directory.Exists(folder) || Path.GetPathRoot(folder) == folder) continue;
                if (InstalledService.HasAccess(folder, account)) { InstalledService.KeepOtherSitesOut(folder, account); continue; }
                InstalledService.GiveAccess(folder, account);
                Console.WriteLine($"Gave site '{site.Name}' access to {folder}.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"Site '{site.Name}' has no access to {folder}: {e.Message}"); } // the manager shows this site as failed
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
    private static void Protect(string data, SecurityIdentifier manager)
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
        foreach (var (identity, rights) in new[] { (system, FileSystemRights.FullControl), (administrators, FileSystemRights.FullControl), (manager, FileSystemRights.ReadAndExecute) })
            security.AddAccessRule(new(identity, rights, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(InstalledService.MayBeSeen);
        if (directory.Exists) directory.SetAccessControl(security);
        else directory.Create(security);
    }

    /// <summary>The same owners as when the service had made these files itself; see Deployer.</summary>
    [UnsupportedOSPlatform("windows")]
    private static void GiveToAccounts(Locations to, IReadOnlyList<SiteConfig> sites, Accounts accounts)
    {
        var data = to.Data;
        const UnixFileMode owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        foreach (var name in new[] { "certificates", "history", "logs" }) if (Path.Combine(data, name) is var folder && Directory.Exists(folder)) File.SetUnixFileMode(folder, owner);
        // Of a site that was removed; nobody but root needs them.
        foreach (var name in new[] { "sites", "deployments", "pools" }.Select(n => Path.Combine(data, n)).Where(Directory.Exists).SelectMany(Directory.GetDirectories)) File.SetUnixFileMode(name, owner);
        foreach (var site in sites.Where(s => s.Type != SiteType.Proxy))
        {
            var account = accounts.For(site.ApplicationPool)!;
            var profile = to.PoolProfile(site.ApplicationPool);
            if (Directory.Exists(profile)) Execute("chown", "-hR", $"{account.Uid}:{account.Gid}", profile);
            if (site.Deployment is not { } deployment) continue;
            if (Directory.Exists(to.Site(deployment.Folder))) Execute("chown", "-hR", $"{account.Uid}:{account.Gid}", to.Site(deployment.Folder));
            var home = to.Deployments(deployment.Folder);
            if (!Directory.Exists(Path.Combine(home, "work"))) continue;
            File.SetUnixFileMode(home, owner | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            Execute("chown", "-hR", $"{accounts.Build!.Uid}:{account.Gid}", Path.Combine(home, "work"));
            Execute("chmod", "-R", "o-rwx", Path.Combine(home, "work"));
            Execute("chmod", "o+x", Path.Combine(home, "work"));
        }
    }

    /// <summary>For the folder of a site that came out of a backup.</summary>
    [UnsupportedOSPlatform("windows")]
    public static void GiveFolder(string folder, Account account) { Execute("chown", "-hR", $"{account.Uid}:{account.Gid}", folder); Execute("chmod", "-R", "u=rwX,go=", folder); }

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
