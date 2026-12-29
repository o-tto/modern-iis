using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using ModernIIS.Abby;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Holds the configuration, the pools, the certificates and the proxy together.</summary>
internal sealed partial class Supervisor : IHostedService
{
    private readonly Locations _locations;
    private readonly ConfigStore _store;
    private readonly SemaphoreSlim _changes = new(1);
    private readonly Lock _publishing = new();
    private readonly ConcurrentDictionary<string, Pool> _pools = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<Task> _closing = [];
    private readonly ProxyManager _proxy;
    private readonly CertificateManager _certificates;
    private readonly TrafficHistory _traffic;
    private readonly Machine _machine;
    private readonly Deployer _deployer;
    private readonly CancellationTokenSource _stopping = new();
    private Task _saving = Task.CompletedTask;
    private Task _caring = Task.CompletedTask;
    private readonly RequestLog _requests;
    private readonly Caretaker _caretaker;
    private readonly Secrets _secrets;

    public Supervisor(Locations locations, ConfigStore store, Accounts accounts, EventLog events)
    {
        (_locations, _store, Accounts, Events) = (locations, store, accounts, events);
        _traffic = new(locations.Statistics);
        _machine = new(locations.Data);
        _deployer = new(this, locations);
        _proxy = new(events, accounts, traffic => _traffic.Add(traffic, DateTimeOffset.Now), Hear);
        _requests = new(locations.Logs, id => store.Current.Sites.FirstOrDefault(s => s.Id == id)?.Name);
        _caretaker = new(this);
        _secrets = new(locations.Secrets);
        _notifier = new(events, () => store.Current.Notifications, _secrets, _outside);
        events.Added += _notifier.Hear;
        _watch = new(events, () => store.Current.WatchedAddresses, AddressWatch.Client());
        _disks = new(events, () => store.Current.Sites.Where(s => s.Type != SiteType.Proxy).Select(s => s.PhysicalPath).Append(store.Current.Backups is { On: true, Folder: not "" } b ? b.Folder : locations.Data).Prepend(locations.Data), DiskWatch.Look);
        _versions = new(events, _outside, Path.Combine(locations.Data, "told-version.txt"), _notifier.SendAsync);
        _backup = new(events, locations, () => store.Current, _secrets, DiskWatch.Look);
        _dns = new(events, () => store.Current.DynamicDns, _secrets, _outside);
        _tasks = new(this, () => store.Current, name => _pools.GetValueOrDefault(name), _caretaker.Visited);
        _sharing = new(events, accounts, () => _ = PublishAsync());
        _checker = new(this, PublicAddressAsync);
        _certificates = new(new CertificateFiles(locations.Certificates), events, () => PublishAsync(untilPortsAreOpen: true),
            () => _proxy.FailedPorts.GetValueOrDefault(store.Current.LetsEncrypt.HttpPort));
    }

    public EventLog Events { get; }
    public Accounts Accounts { get; }

    public Task StartAsync(CancellationToken token)
    {
        Events.Info("Karen", $"Starting with {_store.Current.Sites.Count} site(s) from {_locations.ConfigFile}.");
        _certificates.Apply(_store.Current);
        foreach (var site in _store.Current.Sites) AddPool(site);
        _ = PublishAsync();
        _proxy.Start();
        _certificates.Start();
        _saving = SaveTrafficAsync();
        _chores = RunChoresAsync(_stopping.Token);
        _caring = _caretaker.RunAsync(() => _pools.Values, _stopping.Token);
        return Task.CompletedTask;
    }

    private async Task SaveTrafficAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), _stopping.Token); } catch (OperationCanceledException) { }
            _traffic.Save();
        }
    }

    public async Task StopAsync(CancellationToken token)
    {
        Events.Info("Karen", "Stopping.");
        _sharing.StopAll();
        await _deployer.StopAsync();
        await _certificates.StopAsync();
        await _proxy.StopAsync(); // before the apps, so that no visitor reaches an app that is going away
        _stopping.Cancel();
        await Task.WhenAll(_pools.Values.Select(p => p.CloseAsync()).Concat(_closing).Append(_saving).Append(_caring).Append(_chores));
        _requests.Dispose();
        Events.Info("Karen", "Stopped.");
    }

    private void Hear(ProxyMessage message)
    {
        if (message.Requests is { } entries) _requests.Add(entries, message.Skipped);
        foreach (var id in message.Busy ?? []) if (PoolFor(id) is { } visited) _caretaker.Visited(visited.Config.Name);
        if (message.Wake is { } site && PoolFor(site) is { State: RunState.Sleeping } sleeping) sleeping.Start();
    }

    private Pool? PoolFor(int site) => _store.Current.Sites.FirstOrDefault(s => s.Id == site) is { } found ? _pools.GetValueOrDefault(found.ApplicationPool) : null;

    /// <summary>Sends the current situation to the proxy. Completes when the proxy uses it.</summary>
    public Task PublishAsync(bool untilPortsAreOpen = false)
    {
        // Looking and sending belong together: otherwise, when two sites change at the same moment, the older picture can arrive last.
        lock (_publishing) return _proxy.PublishAsync(Routes(), untilPortsAreOpen);
    }

    private RoutingTable Routes()
    {
        var config = _store.Current;
        var sites = config.Sites.Where(s => s.AutoStart).Select(site => site.Type == SiteType.Proxy ? new SiteRoute(site.Id, site.Bindings, RunState.Started, 0, site.RedirectToHttps, site.ForwardTo.TrimEnd('/'), site.ForwardAuthority, Traffic: TrafficOf(site))
            : _pools.TryGetValue(site.ApplicationPool, out var pool)
            ? new SiteRoute(site.Id, site.Bindings, pool.State, pool.Port, site.RedirectToHttps, Traffic: TrafficOf(site), IsStatic: site.Type == SiteType.Static)
            : new SiteRoute(site.Id, site.Bindings, RunState.Stopped, 0)).ToList();
        return new(0, sites, _certificates.Loaded, _certificates.Challenges, config.LetsEncrypt.HttpPort, config.TrustedProxies) { Providers = config.SignInProviders, ProviderSecrets = _secrets.Providers, CookieKey = _secrets.CookieKey, Status = StatusPageNow(config), Shared = _sharing.Ports };
    }

    private SiteTraffic TrafficOf(SiteConfig site)
    {
        var pages = new Dictionary<int, string>();
        foreach (var (status, file) in site.ErrorPages)
            try
            {
                // Only a real page: a site that was broken into could otherwise put a link to a private file here, and everybody would see that file.
                if (new FileInfo(file) is { Exists: true, Length: < 256 * 1024, LinkTarget: null } && File.ReadAllText(file) is var text && text.TrimStart('\uFEFF', ' ', '\r', '\n', '\t').StartsWith('<')) pages[status] = text;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // visitors then get the ordinary page
        return SiteTraffic.Of(site) with { ErrorPages = pages };
    }

    // ---- What the GUI sees ----

    private (long Time, string[] Found) _addresses = (long.MinValue, []);

    /// <summary>The manager asks for the state every second, and network cards change less often.</summary>
    private string[] NetworkAddresses()
    {
        var now = Environment.TickCount64;
        if (_addresses.Time != long.MinValue && now - _addresses.Time < 30_000) return _addresses.Found;
        string[] found = [];
        try
        {
            found = [.. System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(i => i.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)).Select(a => a.ToString()).Distinct()];
        }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
        _addresses = (now, found);
        return found;
    }

    public ServerState Describe()
    {
        var config = _store.Current;
        return new(
            Environment.MachineName, typeof(Supervisor).Assembly.GetName().Version!.ToString(3), _proxy.State, _proxy.Pid,
            [.. config.Sites.Select(s => new SiteState(s, s.AutoStart ? RunState.Started : RunState.Stopped, ProblemOf(s), s.Deployment is { } d ? _deployer.Describe(d.Folder) : null))],
            [.. config.Sites.Select(s => _pools.GetValueOrDefault(s.ApplicationPool)?.Describe()).OfType<PoolState>()],
            [.. config.Certificates.Select(_certificates.Describe)], config.LetsEncrypt, config.TrustedProxies, _deployer.HasToken, Events.Recent()) 
        {
            Secrets = _secrets.Known, Tasks = [.. config.Tasks.Select(_tasks.Describe)], Settings = new(config.Notifications, config.DynamicDns, config.StatusPage, config.SignInProviders) { Backups = config.Backups, WatchedAddresses = config.WatchedAddresses },
            Backup = _backup.State, Watched = _watch.Describe(),
            Dns = _dns.State, Shares = _sharing.Describe(), StatusPath = config.StatusPage.On ? "/" + _secrets.StatusKey : "", IsInstalled = Environment.IsPrivilegedProcess, Addresses = NetworkAddresses(),
        };
    }

    private string? ProblemOf(SiteConfig site)
    {
        if (!site.AutoStart) return null;
        if (site.Bindings.Select(b => _proxy.FailedPorts.GetValueOrDefault(b.Port)).FirstOrDefault(p => p is not null) is { } port) return port;
        if (site.Deployment is { } deployment && !IsInstalled(site))
            return _deployer.Describe(deployment.Folder) is { Step: null } idle ? "Nothing is installed yet. " + (idle.Problem ?? "Choose Update from Repository.") : null;
        var down = site.PathRules.Where(r => r.SiteId is null).Select(r => r.ForwardTo).Concat(site.Type == SiteType.Proxy ? site.Forwarding.MoreServers.Prepend(site.ForwardTo) : []).Select(s => s.TrimEnd('/')).Where(_proxy.Down.ContainsKey).ToList();
        if (down.Count > 0) return $"{string.Join(" and ", down)} does not answer: {_proxy.Down.GetValueOrDefault(down[0])}";
        if (site.Type != SiteType.Proxy) switch (_pools.GetValueOrDefault(site.ApplicationPool)?.State)
        {
            case RunState.Failed: return "The application pool stopped after repeated failures.";
            case RunState.Stopped or null: return "The application pool is stopped.";
        }
        var used = site.Bindings.Where(b => b.Certificate != "").Select(b => _store.Current.Certificates.First(c => c.Name.Equals(b.Certificate, StringComparison.OrdinalIgnoreCase)));
        return used.Select(_certificates.Describe).Where(c => c.Problem is not null).Select(c => $"Certificate '{c.Config.Name}': {c.Problem}").FirstOrDefault();
    }

    private static bool IsInstalled(SiteConfig site) => site.Deployment is null || Directory.Exists(site.PhysicalPath);
    public Statistics Statistics(int site, StatisticsPeriod period) => _traffic.Describe(site, period, DateTimeOffset.Now);

    public Overview Overview(StatisticsPeriod period)
    {
        long proxy = 0;
        if (_proxy.Pid is { } pid) try { using var process = System.Diagnostics.Process.GetProcessById(pid); proxy = process.WorkingSet64; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
        return new([.. _store.Current.Sites.Select(s =>
        {
            var numbers = Statistics(s.Id, period);
            return new SiteNumbers(s.Id, numbers.Requests, numbers.Milliseconds, numbers.Errors, _pools.GetValueOrDefault(s.ApplicationPool)?.Describe().Pid is null ? null : _caretaker.Load(s.ApplicationPool).LastOrDefault()?.Cpu, numbers.Typical);
        })], _machine.Describe(proxy));
    }

    public OutputLine[] Output(string pool) => FindPool(pool).Output.Recent();
    public LoadPoint[] Load(string pool) => _caretaker.Load(FindPool(pool).Config.Name);
    public ErrorGroup[] Errors(string pool) => FindPool(pool).Errors.List();
    public RequestEntry[] Requests(int site) => _requests.Latest(FindSite(site).Id);
    public PageStatistics[] Pages(int site) => _requests.Pages(FindSite(site).Id);
    public Task SetSecretAsync(string name, string value) { _secrets.Set(name, value); return PublishAsync(); }
    public string AuthorityPem => _certificates.AuthorityPem;
    public IReadOnlyList<HistoryItem> History() => [.. _store.History().Select(h => new HistoryItem(h.Id, h.Time, h.Description))];

    // ---- Changes ----

    /// <summary>The one way to change the configuration: save it, then bring everything in line with it.</summary>
    private async Task ApplyAsync(ServerConfig next, string? description)
    {
        var old = _store.Current;
        _store.Save(next, description);
        await FollowAsync(old);
        if (description is not null) Events.Info("Becca", description + ".");
    }

    private async Task FollowAsync(ServerConfig old)
    {
        var config = _store.Current;
        _certificates.Apply(config);
        foreach (var gone in _pools.Where(p => config.Sites.All(s => !s.ApplicationPool.Equals(p.Key, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            _pools.TryRemove(gone);
            _closing.Add(PublishAsync().ContinueWith(_ => gone.Value.CloseAsync()).Unwrap());
        }
        foreach (var site in config.Sites.Where(s => s.Type != SiteType.Proxy))
        {
            if (!_pools.TryGetValue(site.ApplicationPool, out var pool)) { AddPool(site); continue; }
            var (oldSite, oldPool) = (pool.Site, pool.Config);
            var newPool = PoolOf(site);
            pool.Update(newPool, site);
            if (oldPool.AutoStart && !newPool.AutoStart) pool.Stop();
            else if (!oldPool.AutoStart && newPool.AutoStart) StartPool(pool);
            else if (NeedsNewProcess(oldSite, oldPool, site, newPool)) pool.Recycle();
        }
        await PublishAsync(untilPortsAreOpen: true);
    }

    private static bool NeedsNewProcess(SiteConfig oldSite, PoolConfig oldPool, SiteConfig site, PoolConfig pool) =>
        (oldSite.PhysicalPath, oldSite.Type, oldSite.SinglePageApp, Pool.HttpsPort(oldSite), oldSite.Files.StartPage, oldSite.Files.Browse, oldPool.StartCommand, oldPool.RunAs)
            != (site.PhysicalPath, site.Type, site.SinglePageApp, Pool.HttpsPort(site), site.Files.StartPage, site.Files.Browse, pool.StartCommand, pool.RunAs)
        || !oldSite.Files.Types.OrderBy(t => t.Key).SequenceEqual(site.Files.Types.OrderBy(t => t.Key))
        || oldPool.Environment.Count != pool.Environment.Count || oldPool.Environment.Any(e => pool.Environment.GetValueOrDefault(e.Key) != e.Value);

    private PoolConfig PoolOf(SiteConfig site) => _store.Current.ApplicationPools.First(p => p.Name.Equals(site.ApplicationPool, StringComparison.OrdinalIgnoreCase));

    private void AddPool(SiteConfig site)
    {
        if (site.Type == SiteType.Proxy) return;
        var config = PoolOf(site);
        var pool = new Pool(this, config, site);
        _pools[config.Name] = pool;
        if (config.AutoStart) StartPool(pool);
    }

    /// <summary>A site that was never built has nothing to start; it starts by itself after its first deployment.</summary>
    private static void StartPool(Pool pool) { if (IsInstalled(pool.Site)) pool.Start(); }

    private async Task<T> ChangeAsync<T>(Func<ServerConfig, Task<T>> change)
    {
        await _changes.WaitAsync();
        try { return await change(_store.Current); }
        finally { _changes.Release(); }
    }

    private Task ChangeAsync(Func<ServerConfig, Task> change) => ChangeAsync(async config => { await change(config); return true; });

    private static ServerConfig With(ServerConfig config, SiteConfig site) => config with { Sites = [.. config.Sites.Select(s => s.Id == site.Id ? site : s)] };
    private static ServerConfig With(ServerConfig config, PoolConfig pool) => config with { ApplicationPools = [.. config.ApplicationPools.Select(p => p.Name == pool.Name ? pool : p)] };

    public async Task<SaveResult> AddSiteAsync(NewSite request)
    {
        var site = await ChangeAsync(config => AddSiteAsync(config, request));
        if (site.Deployment is not null) { _deployer.Update(site); return new(site.Id, null); }
        return new(site.Id, await WarningForAsync(site));
    }

    private async Task<SiteConfig> AddSiteAsync(ServerConfig config, NewSite request)
    {
        var id = config.Sites.Select(s => s.Id).DefaultIfEmpty().Max() + 1;
        SiteConfig site;
        if (request.Type == SiteType.Proxy)
        {
            site = new() { Id = id, Name = request.Name, PhysicalPath = "", ApplicationPool = "", Type = SiteType.Proxy, ForwardTo = request.ForwardTo.Trim(), ForwardAuthority = request.ForwardAuthority, Bindings = [request.Binding], AutoStart = request.StartImmediately, HomeOnly = request.HomeOnly };
            if (request.SafeSettings) site = Safe(site);
            _traffic.Forget(id); _requests.Forget(id);
            await ApplyAsync(config with { Sites = [.. config.Sites, site] }, $"Added site '{site.Name}'");
            return site;
        }
        var poolName = PoolConfig.NameFor(request.Name, config.ApplicationPools.Select(p => p.Name));
        site = new SiteConfig
        {
            Id = id,
            Name = request.Name, PhysicalPath = request.PhysicalPath, ApplicationPool = poolName, Type = request.Type ?? AppLocator.Guess(request.PhysicalPath),
            Bindings = [request.Binding], AutoStart = request.StartImmediately, HomeOnly = request.HomeOnly,
        };
        if (request.Deployment is { } deployment)
        {
            var folder = FreeFolder(request.Name, config);
            site = site with { Type = SiteType.App, PhysicalPath = Path.Combine(_locations.Site(folder), "www"), Deployment = Clean(deployment) with { Folder = folder } };
        }
        if (request.SafeSettings) site = Safe(site);
        var pool = new PoolConfig { Name = poolName, AutoStart = request.StartImmediately };
        _traffic.Forget(id); _requests.Forget(id);
        await ApplyAsync(config with { Sites = [.. config.Sites, site], ApplicationPools = [.. config.ApplicationPools, pool] }, $"Added site '{site.Name}'");
        return site;
    }

    private static SiteConfig Safe(SiteConfig site) => site with { SafeHeaders = true, Limits = SafeSettings.LimitsFor(site.Type) };

    private static DeploymentConfig Clean(DeploymentConfig d) => d with { Repository = DeploymentConfig.FullAddress(d.Repository), Branch = d.Branch.Trim(), Project = d.Project.Trim().Replace('\\', '/').Trim('/') };

    public async Task<SaveResult> UpdateSiteAsync(int id, SiteConfig site)
    {
        site = await ChangeAsync(config => UpdateSiteAsync(config, id, site));
        return new(id, IsInstalled(site) ? await WarningForAsync(site) : null);
    }

    private async Task<SiteConfig> UpdateSiteAsync(ServerConfig config, int id, SiteConfig site)
    {
        var old = FindSite(id);
        // The pool belongs to the site, and starting and stopping have their own actions.
        site = site with { Id = id, ApplicationPool = old.ApplicationPool, AutoStart = old.AutoStart, TestOf = old.TestOf };
        if ((site.Type == SiteType.Proxy) != (old.Type == SiteType.Proxy) || (site.Deployment is null) != (old.Deployment is null)) throw new ConfigException("Where the content of a site comes from cannot be changed. Add a new site instead.");
        // What a repository holds is found out by building it.
        if (old.Deployment is not null) site = site with { PhysicalPath = old.PhysicalPath, Type = old.Type, Deployment = Clean(site.Deployment!) with { Folder = old.Deployment.Folder } };
        if (site.Type == SiteType.Proxy) site = site with { ForwardTo = site.ForwardTo.Trim() };
        site = site with { PathRules = [.. site.PathRules.OrderBy(r => r.Path, StringComparer.OrdinalIgnoreCase)] };
        var what = site.Bindings.SequenceEqual(old.Bindings) ? "" : "the bindings of ";
        await ApplyAsync(With(config, site), $"Changed {what}site '{site.Name}'");
        return site;
    }

    public Task RemoveSiteAsync(int id) => ChangeAsync(config =>
    {
        var site = FindSite(id);
        if (config.Sites.FirstOrDefault(s => s.Id != id && s.PathRules.Any(r => r.SiteId == id)) is { } user) throw new ConfigException($"Site '{user.Name}' shows this site under one of its paths. Remove that path rule first.");
        if (site.Deployment is { } deployment) _deployer.Cancel(deployment.Folder);
        _sharing.Stop(id);
        return ApplyAsync(config with
        {
            Sites = [.. config.Sites.Where(s => s.Id != id).Select(s => s.TestOf == id ? s with { TestOf = null } : s)],
            Tasks = [.. config.Tasks.Where(t => t.SiteId != id)],
            ApplicationPools = [.. config.ApplicationPools.Where(p => !p.Name.Equals(site.ApplicationPool, StringComparison.OrdinalIgnoreCase))],
        }, $"Removed site '{site.Name}'");
    });

    public Task SiteActionAsync(int id, string action) => ChangeAsync(async config =>
    {
        var site = FindSite(id);
        if (action is not ("start" or "stop" or "restart")) throw new ConfigException($"Unknown action '{action}'.");
        var next = With(config, site with { AutoStart = action != "stop" });
        if (site.Type == SiteType.Proxy)
        {
            await ApplyAsync(next, null);
            Events.Info("Karen", $"Site '{site.Name}': {action}.");
            return;
        }
        var pool = FindPool(site.ApplicationPool);
        var idle = pool.State is RunState.Stopped or RunState.Failed or RunState.Sleeping;
        if (action != "stop" && idle) next = With(next, pool.Config with { AutoStart = true });
        await ApplyAsync(next, null);
        if (action != "stop" && idle) StartPool(pool);
        else if (action == "restart") pool.Recycle();
        Events.Info("Karen", $"Site '{site.Name}': {action}.");
    });

    public Task PoolActionAsync(string name, string action) => ChangeAsync(async config =>
    {
        var pool = FindPool(name);
        switch (action)
        {
            case "start": await ApplyAsync(With(config, pool.Config with { AutoStart = true }), null); StartPool(pool); break;
            case "stop": await ApplyAsync(With(config, pool.Config with { AutoStart = false }), null); pool.Stop(); break;
            case "recycle": pool.Recycle(); break;
            case "sleep": pool.Sleep(); break;
            default: throw new ConfigException($"Unknown action '{action}'.");
        }
    });

    public Task UpdatePoolAsync(string name, PoolConfig pool) => ChangeAsync(config =>
    {
        var old = FindPool(name).Config;
        return ApplyAsync(With(config, pool with { Name = old.Name, AutoStart = old.AutoStart }), $"Changed application pool '{old.Name}'");
    });

    public string AccountFor(string pool)
    {
        ConfigValidator.ThrowIfInvalid(new() { ApplicationPools = [new() { Name = pool }] });
        if (_pools.TryGetValue(pool, out var known) && known.Config.RunAs != "") return Accounts.Of(known.Config)?.Identity ?? "";
        return Accounts.For(pool)?.Identity ?? "";
    }

    public Task UpdateTrustedProxiesAsync(IReadOnlyList<string> addresses) => ChangeAsync(config =>
        ApplyAsync(config with { TrustedProxies = [.. addresses.Select(a => a.Trim()).Where(a => a != "").Distinct()] }, "Changed the trusted proxies"));

    // ---- Deployment ----

    public void Deploy(int id) => _deployer.Update(Deployable(id));
    public void RestoreDeployment(int id, string version) => _deployer.Restore(Deployable(id), version);
    public DeploymentItem[] Deployments(int id) => _deployer.List(Deployable(id).Deployment!.Folder);
    public string[] DeploymentLog(int id, string version) => _deployer.Log(Deployable(id).Deployment!.Folder, version);
    public void SetGitHubToken(string token) => _deployer.SetToken(token);
    private SiteConfig Deployable(int id) => FindSite(id) is { Deployment: not null } site ? site : throw new ConfigException("This site is not built from a repository.");

    /// <summary>Changes the files of a site while its app is stopped. Returns why the new version does not start.</summary>
    /// <param name="kind">app, static or spa, as Ashby found it.</param>
    public async Task<string?> SwapAsync(int id, string kind, Func<Task> change)
    {
        // Only taking a place in the queue of the pool happens under the lock, not the change itself.
        var swapping = await ChangeAsync(config =>
        {
            if (config.Sites.FirstOrDefault(s => s.Id == id) is not { } site) throw new DeploymentException("The site was removed.");
            var type = kind switch { "app" => SiteType.App, "node" => SiteType.Node, "python" => SiteType.Python, _ => SiteType.Static };
            var pool = FindPool(site.ApplicationPool);
            // Front-end routes are switched on when the type is discovered. After that it is the choice of the user.
            if (type != site.Type)
            {
                site = site with { Type = type, SinglePageApp = kind == "spa" };
                _store.Save(With(config, site));
                pool.Update(pool.Config, site);
            }
            return Task.FromResult(pool.SwapAsync(change));
        });
        return await swapping;
    }

    // ---- Certificates ----

    public Task<string> AddCertificateAsync(NewCertificate request) => ChangeAsync(async config =>
    {
        if (request.Source == CertificateSource.Imported) throw new ConfigException("Import the file of this certificate.");
        IReadOnlyList<string> hosts = [.. request.Hosts.Select(h => h.Trim().ToLowerInvariant()).Where(h => h != "").Distinct()];
        if (config.Certificates.FirstOrDefault(c => c.Source == request.Source && c.Hosts.Order().SequenceEqual(hosts.Order())) is { } same) return same.Name;
        var label = request.Source == CertificateSource.Local ? "local" : "Let's Encrypt";
        var title = $"{hosts.FirstOrDefault()} ({label})";
        for (var i = 2; config.Certificates.Any(c => c.Name.Equals(title, StringComparison.OrdinalIgnoreCase)); i++) title = $"{hosts[0]} ({label} {i})";
        await ApplyAsync(config with { Certificates = [.. config.Certificates, new() { Name = title, Source = request.Source, Hosts = hosts }] }, $"Added certificate '{title}'");
        return title;
    });

    public Task<string> ImportCertificateAsync(ImportedFile file) => ChangeAsync(async config =>
    {
        IssuedCertificate certificate;
        try { certificate = IssuedCertificate.FromFile(file.File, file.Password); } catch (CertificateException e) { throw new ConfigException(e.Message); }
        var hosts = certificate.Hosts();
        if (hosts.Count == 0) throw new ConfigException("The certificate does not say for which host names it is.");
        using (var read = certificate.Read()) if (read.NotAfter < DateTime.Now) throw new ConfigException($"This certificate expired on {read.NotAfter:yyyy-MM-dd}.");
        if (config.Certificates.FirstOrDefault(c => c.Source == CertificateSource.Imported && c.Hosts.Order().SequenceEqual(hosts.Order())) is { } same)
        {
            _certificates.Import(same, certificate);
            await PublishAsync();
            Events.Info("Abby", $"Replaced certificate '{same.Name}' with the one from a file.");
            return same.Name;
        }
        var title = $"{hosts[0]} (imported)";
        for (var i = 2; config.Certificates.Any(c => c.Name.Equals(title, StringComparison.OrdinalIgnoreCase)); i++) title = $"{hosts[0]} (imported {i})";
        var added = new CertificateConfig { Name = title, Source = CertificateSource.Imported, Hosts = hosts };
        _certificates.Import(added, certificate);
        await ApplyAsync(config with { Certificates = [.. config.Certificates, added] }, $"Imported certificate '{title}'");
        return title;
    });

    public Task RemoveCertificateAsync(string name) => ChangeAsync(config =>
    {
        var certificate = FindCertificate(name);
        if (config.Sites.FirstOrDefault(s => s.Bindings.Any(b => b.Certificate.Equals(name, StringComparison.OrdinalIgnoreCase))) is { } user)
            throw new ConfigException($"Site '{user.Name}' still uses this certificate. Change its bindings first.");
        return ApplyAsync(config with { Certificates = [.. config.Certificates.Where(c => c != certificate)] }, $"Removed certificate '{certificate.Name}'");
    });

    public void RenewCertificate(string name) => _certificates.Renew(FindCertificate(name).Name);

    public Task UpdateLetsEncryptAsync(LetsEncryptConfig settings) => ChangeAsync(config => ApplyAsync(config with { LetsEncrypt = settings }, "Changed the Let's Encrypt settings"));

    // ---- Undo ----

    /// <summary>Brings back the settings from just before a change. What is running or stopped now stays that way.</summary>
    public Task RestoreAsync(string id) => ChangeAsync(config =>
    {
        var entry = _store.FindHistory(id);
        var before = entry.Before;
        return ApplyAsync(before with
        {
            Sites = [.. before.Sites.Select(s => s with { AutoStart = config.Sites.FirstOrDefault(c => c.Id == s.Id)?.AutoStart ?? s.AutoStart })],
            ApplicationPools = [.. before.ApplicationPools.Select(p => p with { AutoStart = config.ApplicationPools.FirstOrDefault(c => c.Name == p.Name)?.AutoStart ?? p.AutoStart })],
        }, $"Went back to before: {entry.Description}");
    });

    public Task ReloadAsync() => ChangeAsync(async old =>
    {
        var config = _store.Reload(out var content);
        _store.AcceptReload(config, content);
        await FollowAsync(old);
        Events.Info("Becca", "Loaded the configuration file again.");
    });

    // ---- Helpers ----

    private SiteConfig FindSite(int id) => _store.Current.Sites.FirstOrDefault(s => s.Id == id) ?? throw new ConfigException("This site no longer exists.");
    private Pool FindPool(string name) => _pools.GetValueOrDefault(name) ?? throw new ConfigException($"Application pool '{name}' does not exist.");
    private CertificateConfig FindCertificate(string name) => _store.Current.Certificates.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ConfigException($"Certificate '{name}' does not exist.");

    private static async Task<string?> WarningForAsync(SiteConfig site)
    {
        if (site.Type == SiteType.Proxy)
        {
            var target = new Uri(site.ForwardTo);
            using var client = new System.Net.Sockets.TcpClient();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await client.ConnectAsync(target.Host, target.Port, limit.Token); return null; }
            catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException)
            { return $"{target.Host} does not answer on port {target.Port}: {(e is OperationCanceledException ? "no reaction within 3 seconds" : e.Message)}. Visitors get an error until it does."; }
        }
        try { return AppLocator.Find(site, null).Warning; }
        catch (AppNotFoundException e) { return e.Message; }
    }

    public string PrepareProfile(string pool)
    {
        var path = _locations.PoolProfile(pool);
        if (OperatingSystem.IsWindows() || Directory.Exists(path)) return path;
        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (Accounts.For(pool) is { } account) Accounts.GiveTo(path, account.Uid, account.Gid);
        return path;
    }
}
