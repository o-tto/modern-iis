using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using ModernIIS.Abby;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Holds the configuration, the pools, the certificates and the proxy together.</summary>
internal sealed class Supervisor : IHostedService
{
    private readonly Locations _locations;
    private readonly ConfigStore _store;
    private readonly SemaphoreSlim _changes = new(1);
    private readonly ConcurrentDictionary<string, Pool> _pools = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentBag<Task> _closing = [];
    private readonly ProxyManager _proxy;
    private readonly CertificateManager _certificates;

    public Supervisor(Locations locations, ConfigStore store, Accounts accounts, EventLog events)
    {
        (_locations, _store, Accounts, Events) = (locations, store, accounts, events);
        _proxy = new(events, accounts);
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
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken token)
    {
        Events.Info("Karen", "Stopping.");
        await _certificates.StopAsync();
        await _proxy.StopAsync(); // before the apps, so that no visitor reaches an app that is going away
        await Task.WhenAll(_pools.Values.Select(p => p.CloseAsync()).Concat(_closing));
    }

    /// <summary>Sends the current situation to the proxy. Completes when the proxy uses it.</summary>
    public Task PublishAsync(bool untilPortsAreOpen = false)
    {
        var config = _store.Current;
        var sites = config.Sites.Where(s => s.AutoStart).Select(site => _pools.TryGetValue(site.ApplicationPool, out var pool)
            ? new SiteRoute(site.Id, site.Bindings, pool.State, pool.Port, site.RedirectToHttps)
            : new SiteRoute(site.Id, site.Bindings, RunState.Stopped, 0)).ToList();
        return _proxy.PublishAsync(new(0, sites, _certificates.Loaded, _certificates.Challenges, config.LetsEncrypt.HttpPort), untilPortsAreOpen);
    }

    // ---- What the GUI sees ----

    public ServerState Describe()
    {
        var config = _store.Current;
        return new(
            Environment.MachineName, typeof(Supervisor).Assembly.GetName().Version!.ToString(3), Accounts.AppName, _proxy.State, _proxy.Pid,
            [.. config.Sites.Select(s => new SiteState(s, s.AutoStart ? RunState.Started : RunState.Stopped, ProblemOf(s)))],
            [.. config.Sites.Select(s => _pools.GetValueOrDefault(s.ApplicationPool)?.Describe()).OfType<PoolState>()],
            [.. config.Certificates.Select(_certificates.Describe)], config.LetsEncrypt, Events.Recent());
    }

    private string? ProblemOf(SiteConfig site)
    {
        if (!site.AutoStart) return null;
        if (site.Bindings.Select(b => _proxy.FailedPorts.GetValueOrDefault(b.Port)).FirstOrDefault(p => p is not null) is { } port) return port;
        switch (_pools.GetValueOrDefault(site.ApplicationPool)?.State)
        {
            case RunState.Failed: return "The application pool stopped after repeated failures.";
            case RunState.Stopped or null: return "The application pool is stopped.";
        }
        var used = site.Bindings.Where(b => b.Certificate != "").Select(b => _store.Current.Certificates.First(c => c.Name.Equals(b.Certificate, StringComparison.OrdinalIgnoreCase)));
        return used.Select(_certificates.Describe).Where(c => c.Problem is not null).Select(c => $"Certificate '{c.Config.Name}': {c.Problem}").FirstOrDefault();
    }

    public OutputLine[] Output(string pool) => FindPool(pool).Output.Recent();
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
        foreach (var site in config.Sites)
        {
            if (!_pools.TryGetValue(site.ApplicationPool, out var pool)) { AddPool(site); continue; }
            var (oldSite, oldPool) = (pool.Site, pool.Config);
            var newPool = PoolOf(site);
            pool.Update(newPool, site);
            if (oldPool.AutoStart && !newPool.AutoStart) pool.Stop();
            else if (!oldPool.AutoStart && newPool.AutoStart) pool.Start();
            else if (NeedsNewProcess(oldSite, oldPool, site, newPool)) pool.Recycle();
        }
        await PublishAsync();
    }

    private static bool NeedsNewProcess(SiteConfig oldSite, PoolConfig oldPool, SiteConfig site, PoolConfig pool) =>
        (oldSite.PhysicalPath, oldSite.Type, oldSite.SinglePageApp, Pool.HttpsPort(oldSite)) != (site.PhysicalPath, site.Type, site.SinglePageApp, Pool.HttpsPort(site))
        || oldPool.Environment.Count != pool.Environment.Count || oldPool.Environment.Any(e => pool.Environment.GetValueOrDefault(e.Key) != e.Value);

    private PoolConfig PoolOf(SiteConfig site) => _store.Current.ApplicationPools.First(p => p.Name.Equals(site.ApplicationPool, StringComparison.OrdinalIgnoreCase));

    private void AddPool(SiteConfig site)
    {
        var config = PoolOf(site);
        var pool = new Pool(this, config, site);
        _pools[config.Name] = pool;
        if (config.AutoStart) pool.Start();
    }

    private async Task<T> ChangeAsync<T>(Func<ServerConfig, Task<T>> change)
    {
        await _changes.WaitAsync();
        try { return await change(_store.Current); }
        finally { _changes.Release(); }
    }

    private Task ChangeAsync(Func<ServerConfig, Task> change) => ChangeAsync(async config => { await change(config); return true; });

    private static ServerConfig With(ServerConfig config, SiteConfig site) => config with { Sites = [.. config.Sites.Select(s => s.Id == site.Id ? site : s)] };
    private static ServerConfig With(ServerConfig config, PoolConfig pool) => config with { ApplicationPools = [.. config.ApplicationPools.Select(p => p.Name == pool.Name ? pool : p)] };

    public Task<SaveResult> AddSiteAsync(NewSite request) => ChangeAsync(async config =>
    {
        // A renamed site keeps its old pool, so the obvious pool name can be taken.
        var poolName = request.Name;
        for (var i = 2; config.ApplicationPools.Any(p => p.Name.Equals(poolName, StringComparison.OrdinalIgnoreCase)); i++) poolName = $"{request.Name} {i}";
        var site = new SiteConfig
        {
            Id = config.Sites.Select(s => s.Id).DefaultIfEmpty().Max() + 1,
            Name = request.Name, PhysicalPath = request.PhysicalPath, ApplicationPool = poolName, Type = request.Type ?? AppLocator.Guess(request.PhysicalPath),
            Bindings = [request.Binding], AutoStart = request.StartImmediately,
        };
        var pool = new PoolConfig { Name = poolName, AutoStart = request.StartImmediately };
        await ApplyAsync(config with { Sites = [.. config.Sites, site], ApplicationPools = [.. config.ApplicationPools, pool] }, $"Added site '{site.Name}'");
        return new SaveResult(site.Id, WarningFor(site));
    });

    public Task<SaveResult> UpdateSiteAsync(int id, SiteConfig site) => ChangeAsync(async config =>
    {
        var old = FindSite(id);
        // The pool belongs to the site, and starting and stopping have their own actions.
        site = site with { Id = id, ApplicationPool = old.ApplicationPool, AutoStart = old.AutoStart };
        var what = site.Bindings.SequenceEqual(old.Bindings) ? "" : "the bindings of ";
        await ApplyAsync(With(config, site), $"Changed {what}site '{site.Name}'");
        return new SaveResult(id, WarningFor(site));
    });

    public Task RemoveSiteAsync(int id) => ChangeAsync(config =>
    {
        var site = FindSite(id);
        return ApplyAsync(config with
        {
            Sites = [.. config.Sites.Where(s => s.Id != id)],
            ApplicationPools = [.. config.ApplicationPools.Where(p => !p.Name.Equals(site.ApplicationPool, StringComparison.OrdinalIgnoreCase))],
        }, $"Removed site '{site.Name}'");
    });

    public Task SiteActionAsync(int id, string action) => ChangeAsync(async config =>
    {
        var site = FindSite(id);
        var pool = FindPool(site.ApplicationPool);
        if (action is not ("start" or "stop" or "restart")) throw new ConfigException($"Unknown action '{action}'.");
        var next = With(config, site with { AutoStart = action != "stop" });
        var idle = pool.State is RunState.Stopped or RunState.Failed;
        if (action != "stop" && idle) next = With(next, pool.Config with { AutoStart = true });
        await ApplyAsync(next, null);
        if (action != "stop" && idle) pool.Start();
        else if (action == "restart") pool.Recycle();
        Events.Info("Karen", $"Site '{site.Name}': {action}.");
    });

    public Task PoolActionAsync(string name, string action) => ChangeAsync(async config =>
    {
        var pool = FindPool(name);
        switch (action)
        {
            case "start": await ApplyAsync(With(config, pool.Config with { AutoStart = true }), null); pool.Start(); break;
            case "stop": await ApplyAsync(With(config, pool.Config with { AutoStart = false }), null); pool.Stop(); break;
            case "recycle": pool.Recycle(); break;
            default: throw new ConfigException($"Unknown action '{action}'.");
        }
    });

    public Task UpdatePoolAsync(string name, PoolConfig pool) => ChangeAsync(config =>
    {
        var old = FindPool(name).Config;
        return ApplyAsync(With(config, pool with { Name = old.Name, AutoStart = old.AutoStart }), $"Changed application pool '{old.Name}'");
    });

    // ---- Certificates ----

    public Task<string> AddCertificateAsync(NewCertificate request) => ChangeAsync(async config =>
    {
        IReadOnlyList<string> hosts = [.. request.Hosts.Select(h => h.Trim().ToLowerInvariant()).Where(h => h != "").Distinct()];
        if (config.Certificates.FirstOrDefault(c => c.Source == request.Source && c.Hosts.Order().SequenceEqual(hosts.Order())) is { } same) return same.Name;
        var label = request.Source == CertificateSource.Local ? "local" : "Let's Encrypt";
        var title = $"{hosts.FirstOrDefault()} ({label})";
        for (var i = 2; config.Certificates.Any(c => c.Name.Equals(title, StringComparison.OrdinalIgnoreCase)); i++) title = $"{hosts[0]} ({label} {i})";
        await ApplyAsync(config with { Certificates = [.. config.Certificates, new() { Name = title, Source = request.Source, Hosts = hosts }] }, $"Added certificate '{title}'");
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

    private static string? WarningFor(SiteConfig site)
    {
        try { return AppLocator.Find(site).Warning; }
        catch (AppNotFoundException e) { return e.Message; }
    }

    public string PrepareProfile(string pool)
    {
        var path = _locations.PoolProfile(pool);
        if (OperatingSystem.IsWindows() || Directory.Exists(path)) return path;
        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (Accounts.App is { } account) Accounts.GiveTo(path, account.Uid, account.Gid);
        return path;
    }
}
