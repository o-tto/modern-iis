using System.Collections.Concurrent;
using Microsoft.Extensions.Hosting;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Holds the configuration, the pools and the proxy together.</summary>
internal sealed class Supervisor(Locations locations, ConfigStore store, Accounts accounts, EventLog events) : IHostedService
{
    private readonly SemaphoreSlim _changes = new(1);
    private readonly ConcurrentDictionary<string, Pool> _pools = new(StringComparer.OrdinalIgnoreCase);
    private readonly ProxyManager _proxy = new(events, accounts);

    public EventLog Events => events;
    public Accounts Accounts => accounts;

    public Task StartAsync(CancellationToken token)
    {
        events.Info("Karen", $"Starting with {store.Current.Sites.Count} site(s) from {locations.ConfigFile}.");
        foreach (var site in store.Current.Sites) AddPool(site);
        _ = PublishAsync();
        _proxy.Start();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken token)
    {
        events.Info("Karen", "Stopping.");
        await _proxy.StopAsync(); // first, so that no visitor reaches an app that is going away
        await Task.WhenAll(_pools.Values.Select(p => p.CloseAsync()));
    }

    private void AddPool(SiteConfig site)
    {
        var config = store.Current.ApplicationPools.First(p => p.Name.Equals(site.ApplicationPool, StringComparison.OrdinalIgnoreCase));
        var pool = new Pool(this, config, site);
        _pools[config.Name] = pool;
        if (config.AutoStart) pool.Start();
    }

    /// <summary>Sends the current situation to the proxy. Completes when the proxy uses it.</summary>
    public Task PublishAsync() => _proxy.PublishAsync([.. store.Current.Sites.Where(s => s.AutoStart).Select(site =>
        _pools.TryGetValue(site.ApplicationPool, out var pool)
            ? new SiteRoute(site.Id, site.Bindings, pool.State, pool.Port)
            : new SiteRoute(site.Id, site.Bindings, RunState.Stopped, 0))]);

    public ServerState Describe() => new(
        Environment.MachineName, typeof(Supervisor).Assembly.GetName().Version!.ToString(3), accounts.AppName, _proxy.State, _proxy.Pid,
        [.. store.Current.Sites.Select(s => new SiteState(s, s.AutoStart ? RunState.Started : RunState.Stopped, ProblemOf(s)))],
        [.. store.Current.Sites.Select(s => _pools.GetValueOrDefault(s.ApplicationPool)?.Describe()).OfType<PoolState>()],
        events.Recent());

    private string? ProblemOf(SiteConfig site)
    {
        if (!site.AutoStart) return null;
        if (site.Bindings.Select(b => _proxy.FailedPorts.GetValueOrDefault(b.Port)).FirstOrDefault(p => p is not null) is { } port) return port;
        return _pools.GetValueOrDefault(site.ApplicationPool)?.State switch
        {
            RunState.Failed => "The application pool stopped after repeated failures.",
            RunState.Stopped or null => "The application pool is stopped.",
            _ => null,
        };
    }

    public OutputLine[] Output(string pool) => FindPool(pool).Output.Recent();

    public Task<SaveResult> AddSiteAsync(NewSite request) => ChangeAsync(async () =>
    {
        var config = store.Current;
        // A renamed site keeps its old pool, so the obvious pool name can be taken.
        var poolName = request.Name;
        for (var i = 2; config.ApplicationPools.Any(p => p.Name.Equals(poolName, StringComparison.OrdinalIgnoreCase)); i++) poolName = $"{request.Name} {i}";
        var site = new SiteConfig
        {
            Id = config.Sites.Select(s => s.Id).DefaultIfEmpty().Max() + 1,
            Name = request.Name, PhysicalPath = request.PhysicalPath, ApplicationPool = poolName,
            Bindings = [request.Binding], AutoStart = request.StartImmediately,
        };
        var pool = new PoolConfig { Name = poolName, AutoStart = request.StartImmediately };
        store.Save(config with { Sites = [.. config.Sites, site], ApplicationPools = [.. config.ApplicationPools, pool] });
        AddPool(site);
        await PublishAsync();
        events.Info("Becca", $"Added site '{site.Name}'.");
        return new SaveResult(site.Id, WarningFor(site));
    });

    public Task<SaveResult> UpdateSiteAsync(int id, SiteConfig site) => ChangeAsync(async () =>
    {
        var old = FindSite(id);
        // The pool belongs to the site, and starting and stopping have their own actions.
        site = site with { Id = id, ApplicationPool = old.ApplicationPool, AutoStart = old.AutoStart };
        SaveSite(site);
        var pool = FindPool(site.ApplicationPool);
        pool.Site = site;
        if (site.PhysicalPath != old.PhysicalPath) pool.Recycle();
        await PublishAsync();
        events.Info("Becca", $"Changed site '{site.Name}'.");
        return new SaveResult(id, WarningFor(site));
    });

    public Task RemoveSiteAsync(int id) => ChangeAsync(async () =>
    {
        var site = FindSite(id);
        var config = store.Current;
        store.Save(config with
        {
            Sites = [.. config.Sites.Where(s => s.Id != id)],
            ApplicationPools = [.. config.ApplicationPools.Where(p => !p.Name.Equals(site.ApplicationPool, StringComparison.OrdinalIgnoreCase))],
        });
        await PublishAsync();
        if (_pools.TryRemove(site.ApplicationPool, out var pool)) await pool.CloseAsync();
        events.Info("Becca", $"Removed site '{site.Name}'. Its files were left alone.");
        return true;
    });

    public Task SiteActionAsync(int id, string action) => ChangeAsync(async () =>
    {
        var site = FindSite(id);
        switch (action)
        {
            case "start":
                SaveSite(site with { AutoStart = true });
                if (FindPool(site.ApplicationPool) is { State: RunState.Stopped or RunState.Failed } idle) PoolAction(idle, "start");
                break;
            case "stop": SaveSite(site with { AutoStart = false }); break;
            case "restart":
                SaveSite(site with { AutoStart = true });
                PoolAction(FindPool(site.ApplicationPool), "recycle");
                break;
            default: throw new ConfigException($"Unknown action '{action}'.");
        }
        await PublishAsync();
        events.Info("Karen", $"Site '{site.Name}': {action}.");
        return true;
    });

    public Task PoolActionAsync(string name, string action) => ChangeAsync(() =>
    {
        PoolAction(FindPool(name), action);
        return Task.FromResult(true);
    });

    private void PoolAction(Pool pool, string action)
    {
        switch (action)
        {
            case "start": SavePool(pool.Config with { AutoStart = true }); pool.Start(); break;
            case "stop": SavePool(pool.Config with { AutoStart = false }); pool.Stop(); break;
            case "recycle": pool.Recycle(); break;
            default: throw new ConfigException($"Unknown action '{action}'.");
        }
    }

    public Task UpdatePoolAsync(string name, PoolConfig config) => ChangeAsync(() =>
    {
        var pool = FindPool(name);
        SavePool(config with { Name = pool.Config.Name, AutoStart = pool.Config.AutoStart });
        pool.Recycle();
        events.Info("Becca", $"Changed application pool '{pool.Config.Name}'.");
        return Task.FromResult(true);
    });

    private async Task<T> ChangeAsync<T>(Func<Task<T>> change)
    {
        await _changes.WaitAsync();
        try { return await change(); }
        finally { _changes.Release(); }
    }

    private void SaveSite(SiteConfig site)
    {
        store.Save(store.Current with { Sites = [.. store.Current.Sites.Select(s => s.Id == site.Id ? site : s)] });
    }

    private void SavePool(PoolConfig config)
    {
        store.Save(store.Current with { ApplicationPools = [.. store.Current.ApplicationPools.Select(p => p.Name == config.Name ? config : p)] });
        FindPool(config.Name).Config = config;
    }

    private SiteConfig FindSite(int id) => store.Current.Sites.FirstOrDefault(s => s.Id == id) ?? throw new ConfigException("This site no longer exists.");
    private Pool FindPool(string name) => _pools.GetValueOrDefault(name) ?? throw new ConfigException($"Application pool '{name}' does not exist.");

    private static string? WarningFor(SiteConfig site)
    {
        try { AppLocator.Find(site.PhysicalPath); return null; }
        catch (AppNotFoundException e) { return e.Message; }
    }

    public string PrepareProfile(string pool)
    {
        var path = locations.PoolProfile(pool);
        if (OperatingSystem.IsWindows() || Directory.Exists(path)) return path;
        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (accounts.App is { } account) Accounts.GiveTo(path, account.Uid, account.Gid);
        return path;
    }
}
