using System.Net;
using System.Text;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>What a server does besides hosting: tasks, messages, updates, checks, sharing and backups.</summary>
internal sealed partial class Supervisor
{
    private readonly HttpClient _outside = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Notifier _notifier;
    private readonly DynamicDns _dns;
    private readonly AddressWatch _watch;
    private readonly DiskWatch _disks;
    private readonly VersionWatch _versions;
    private readonly DailyBackup _backup;
    private readonly TaskRunner _tasks;
    private readonly Sharing _sharing;
    private readonly SiteChecker _checker;
    private Task _chores = Task.CompletedTask;
    private DateTimeOffset _addressAsked;
    private string? _address;

    private async Task RunChoresAsync(CancellationToken stop)
    {
        var before = TimeOnly.FromDateTime(DateTime.Now);
        DateTimeOffset nextLook = DateTimeOffset.Now.AddSeconds(Math.Min(20, LookEvery.TotalSeconds)), nextPage = default, nextVisit = default, nextDisk = default;
        Task messages = Task.CompletedTask, names = Task.CompletedTask, updates = Task.CompletedTask, visits = Task.CompletedTask, versions = Task.CompletedTask, backup = Task.CompletedTask;
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(5), stop); } catch (OperationCanceledException) { break; }
            try
            {
                var now = TimeOnly.FromDateTime(DateTime.Now);
                _tasks.StartDue(before, now, stop);
                before = now;
                // Side by side, so that a slow mail server does not make a task late.
                if (messages.IsCompleted) messages = Safely(_notifier.SendWaitingAsync);
                if (names.IsCompleted) names = Safely(_dns.CheckAsync);
                if (updates.IsCompleted && DateTimeOffset.Now > nextLook) { nextLook = DateTimeOffset.Now + LookEvery; updates = Safely(() => LookForUpdatesAsync(stop)); }
                if (visits.IsCompleted && (DateTimeOffset.Now > nextVisit || _watch.HasNew)) { nextVisit = DateTimeOffset.Now + VisitEvery; visits = Safely(() => _watch.CheckAsync(stop)); }
                if (versions.IsCompleted && Environment.IsPrivilegedProcess && _store.Current.Notifications is { IsOn: true, NewVersions: true }) versions = Safely(() => _versions.CheckAsync(DateTimeOffset.Now, Release.Own, stop));
                if (backup.IsCompleted) backup = Safely(() => Task.Run(() => _backup.CheckAsync(DateTime.Now, stop), stop));
                if (DateTimeOffset.Now > nextDisk) { nextDisk = DateTimeOffset.Now.AddMinutes(5); _disks.Check(DateTimeOffset.Now); }
                if (_store.Current.StatusPage.On && DateTimeOffset.Now > nextPage) { nextPage = DateTimeOffset.Now.AddSeconds(30); _ = PublishAsync(); }
            }
            catch (Exception e) { Events.Warn("Karen", e.Message); }
        }
        await Task.WhenAll(messages, names, updates, visits, versions, backup);

        async Task Safely(Func<Task> work)
        {
            try { await work(); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Events.Warn("Karen", e.Message); }
        }
    }

    // ---- Updates by themselves ----

    /// <summary>The tests cannot wait for minutes.</summary>
    private static readonly TimeSpan LookEvery = int.TryParse(Environment.GetEnvironmentVariable("MODERNIIS_LOOK_SECONDS"), out var seconds) && seconds > 0 ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(5);
    private static readonly TimeSpan VisitEvery = LookEvery < TimeSpan.FromMinutes(1) ? LookEvery : TimeSpan.FromMinutes(1);
    private readonly Dictionary<int, string> _lookProblems = [];

    private async Task LookForUpdatesAsync(CancellationToken stop)
    {
        foreach (var site in _store.Current.Sites.Where(s => s.Deployment is { AutoUpdate: true }))
        {
            if (stop.IsCancellationRequested) return;
            try
            {
                if (await _deployer.HasNewerAsync(site, stop)) { Events.Info($"Ashby ({site.Name})", "There is a new version in the repository."); _deployer.Update(site); }
                _lookProblems.Remove(site.Id);
            }
            catch (ConfigException) { } // it is being updated already
            catch (DeploymentException e)
            {
                if (_lookProblems.GetValueOrDefault(site.Id) != e.Message) Events.Warn($"Ashby ({site.Name})", "Could not look for a new version: " + e.Message);
                _lookProblems[site.Id] = e.Message;
            }
        }
    }

    // ---- Copies and test versions ----

    public async Task<SaveResult> CopySiteAsync(int id, SiteCopy copy)
    {
        var site = await ChangeAsync(async config =>
        {
            var source = FindSite(id);
            if (copy.IsTest && source.Deployment is null) throw new ConfigException("Only a site that is built from a repository can have a test version. Use Copy Website for this one.");
            var next = config.Sites.Max(s => s.Id) + 1;
            var made = source with { Id = next, Name = copy.Name, Bindings = [copy.Binding], AutoStart = true, TestOf = copy.IsTest ? id : null, PhysicalPath = source.Deployment is null ? copy.Folder : source.PhysicalPath };
            var pools = config.ApplicationPools;
            if (source.Type != SiteType.Proxy)
            {
                var name = PoolConfig.NameFor(copy.Name, pools.Select(p => p.Name));
                made = made with { ApplicationPool = name };
                pools = [.. pools, PoolOf(source) with { Name = name, AutoStart = true }];
            }
            if (source.Deployment is { } deployment)
            {
                var folder = FreeFolder(copy.Name, config);
                made = made with { PhysicalPath = Path.Combine(_locations.Site(folder), "www"), Deployment = deployment with { Folder = folder, Branch = copy.Branch.Trim() } };
            }
            _traffic.Forget(next); _requests.Forget(next);
            await ApplyAsync(config with { Sites = [.. config.Sites, made], ApplicationPools = pools }, $"{(copy.IsTest ? "Added a test version" : "Copied")} of site '{source.Name}' as '{made.Name}'");
            return made;
        });
        if (site.Deployment is not null) { _deployer.Update(site); return new(site.Id, null); }
        return new(site.Id, await WarningForAsync(site));
    }

    /// <summary>The site gets the branch of its test version, and the other way around. Each keeps its own address and data.</summary>
    public async Task SwapTestAsync(int id)
    {
        var (site, test) = await ChangeAsync(async config =>
        {
            var test = FindSite(id);
            if (test.TestOf is not { } original || test.Deployment is null || FindSite(original) is not { Deployment: not null } site) throw new ConfigException("This is not a test version.");
            if (_deployer.IsBusy(site) || _deployer.IsBusy(test)) throw new ConfigException("One of the two sites is being updated. Try again when that is done.");
            var (first, second) = (site with { Deployment = site.Deployment with { Branch = test.Deployment.Branch } }, test with { Deployment = test.Deployment with { Branch = site.Deployment.Branch } });
            await ApplyAsync(With(With(config, first), second), $"Put test version '{test.Name}' in use for '{site.Name}'");
            return (first, second);
        });
        _deployer.Update(site);
        _deployer.Update(test);
    }

    private string FreeFolder(string name, ServerConfig config)
    {
        // Never a folder that exists: it can hold the data of a site that was removed.
        var folder = name;
        for (var i = 2; Directory.Exists(_locations.Site(folder)) || Directory.Exists(_locations.Deployments(folder)) || config.Sites.Any(s => folder.Equals(s.Deployment?.Folder, StringComparison.OrdinalIgnoreCase)); i++) folder = $"{name} {i}";
        return folder;
    }

    // ---- Checks ----

    /// <summary>The address of this network on the internet, asked at most every ten minutes.</summary>
    private async Task<string?> PublicAddressAsync()
    {
        if (DateTimeOffset.Now - _addressAsked < TimeSpan.FromMinutes(10)) return _address;
        _address = await _dns.AddressAsync();
        _addressAsked = DateTimeOffset.Now;
        return _address;
    }

    public Task<CheckItem[]> CheckSiteAsync(int id)
    {
        var site = FindSite(id);
        var pool = PoolFor(id);
        return _checker.CheckAsync(site, pool?.Describe(), pool?.Port ?? 0, _proxy.FailedPorts, [.. _store.Current.Certificates.Select(_certificates.Describe)], ProblemOf(site), pool?.Errors.List().FirstOrDefault()?.Text);
    }

    public Task<SiteAnswer> AnswerOfAsync(int id)
    {
        var site = FindSite(id);
        return SiteChecker.AskAsync(site.Type == SiteType.Proxy ? site.ForwardTo.TrimEnd('/') : $"http://127.0.0.1:{PoolFor(id)?.Port ?? 0}", site);
    }

    public Task<CheckItem[]> CheckSecurityAsync(int id)
    {
        var site = FindSite(id);
        var pool = PoolFor(id);
        return SiteChecker.SecurityAsync(site, pool?.Describe(), pool?.Port ?? 0, [.. _store.Current.Certificates.Select(_certificates.Describe)], pool is not null && Accounts.Of(pool.Config) is not null);
    }

    public async Task<CheckItem[]> CheckNewAsync(NewSite site)
    {
        var items = await _checker.BeforeAsync(site, _store.Current, _proxy.FailedPorts);
        if (site.Deployment is null || items.Any(i => i.Title == "Git")) return items;
        var source = Clean(site.Deployment);
        // Git gets this text, and could take something else than an address for one of its options.
        List<string> errors = [];
        ConfigValidator.CheckDeployment(source, errors);
        if (errors.Count > 0) throw new ConfigException(string.Join(" ", errors));
        return [.. items, .. await _deployer.LookAsync(source)];
    }

    public async Task OpenFirewallAsync(int id)
    {
        await Firewall.OpenAsync(FindSite(id));
        Events.Info("Karen", FindSite(id).HomeOnly ? "The firewall lets the home network in." : "The firewall lets visitors of Modern IIS in.");
    }

    // ---- Sharing ----

    public void Share(int id)
    {
        var site = FindSite(id);
        if (!site.AutoStart) throw new ConfigException("Start the site first.");
        if (site.HomeOnly) throw new ConfigException("This website is only for the home network. Change that in IP Address Restrictions first.");
        _sharing.Start(site);
    }
    public void StopSharing(int id) => _sharing.Stop(id);

    // ---- Settings of the server ----

    public Task UpdateSettingsAsync(ServerSettings settings) => ChangeAsync(async config =>
    {
        var next = config with { Notifications = settings.Notifications, DynamicDns = settings.DynamicDns, StatusPage = settings.StatusPage, SignInProviders = settings.SignInProviders, Backups = settings.Backups, WatchedAddresses = settings.WatchedAddresses };
        if (next.Backups.On && _secrets[Secrets.Backup] == "") throw new ConfigException("Choose a password for the daily backup.");
        if (next.DynamicDns != config.DynamicDns) _dns.Hurry();
        await ApplyAsync(next, "Changed the settings of the server");
    });

    public Task UpdateTasksAsync(IReadOnlyList<TaskConfig> tasks) => ChangeAsync(config => ApplyAsync(config with { Tasks = tasks }, "Changed the scheduled tasks"));

    public void RunTask(string name)
    {
        var task = _store.Current.Tasks.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ConfigException("This task no longer exists.");
        if (!_tasks.Start(task, _stopping.Token)) throw new ConfigException("This task is still busy.");
    }

    public Task TestNotificationAsync() => _notifier.SendAsync($"Modern IIS on {Environment.MachineName}", "This is a test. Messages from Modern IIS arrive here.");

    private StatusPage? StatusPageNow(ServerConfig config)
    {
        if (!config.StatusPage.On) return null;
        var html = new StringBuilder($$"""
            <!DOCTYPE html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><meta http-equiv="refresh" content="30"><meta name="robots" content="noindex"><title>Modern IIS</title>
            <style>body{font:16px sans-serif;margin:16px;max-width:640px}td{padding:8px 4px;border-top:1px solid #ccc;vertical-align:top}small{color:#666}.good{color:#080}.bad{color:#b00}</style></head>
            <body><h2>{{WebUtility.HtmlEncode(Environment.MachineName)}}</h2><table width="100%">
            """);
        foreach (var site in config.Sites.OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase))
        {
            var problem = ProblemOf(site);
            var sleeping = PoolFor(site.Id)?.State == RunState.Sleeping;
            var (kind, word) = !site.AutoStart ? ("", "Stopped") : problem is not null ? ("bad", "Problem") : sleeping ? ("good", "Sleeping") : ("good", "Works");
            html.Append($"<tr><td>{WebUtility.HtmlEncode(site.Name)}{(problem is null ? "" : $"<br><small>{WebUtility.HtmlEncode(problem)}</small>")}</td><td class=\"{kind}\" align=\"right\">{word}</td></tr>");
        }
        html.Append($"</table><p><small>{DateTime.Now:yyyy-MM-dd HH:mm:ss}</small></p></body></html>");
        return new(config.StatusPage.Port, "/" + _secrets.StatusKey, html.ToString());
    }

    // ---- Backup ----

    public async Task BackupAsync(string password, Stream to, CancellationToken stop)
    {
        if (password.Length < 8) throw new ConfigException("Choose a password of at least 8 characters.");
        var skipped = await Backup.MakeAsync(_locations, _store.Current, password, to, stop);
        foreach (var text in skipped.Take(10)) Events.Warn("Backup", "Left out " + text);
        if (skipped.Count > 10) Events.Warn("Backup", $"Left out {skipped.Count - 10} more files.");
        Events.Info("Backup", "Made a backup.");
    }

    public Task RestoreBackupAsync(string password, Stream from, CancellationToken stop) => ChangeAsync(async _ =>
    {
        var config = await Backup.RestoreAsync(_locations, password, from, (folder, site) =>
        {
            if (Accounts.For(site.ApplicationPool) is not { } account) return;
            if (OperatingSystem.IsWindows())
            {
                InstalledService.Show(Path.GetDirectoryName(folder)!);
                if (site.Deployment is null) InstalledService.Show(Path.GetDirectoryName(Path.GetDirectoryName(folder)!)!);
                InstalledService.GiveAccess(folder, new(account.Identity), write: true);
            }
            else Installation.GiveFolder(site.Deployment is null ? Path.GetDirectoryName(folder)! : folder, account);
        }, stop);
        _secrets.Reload();
        await ApplyAsync(config, "Restored a backup");
    });
}
