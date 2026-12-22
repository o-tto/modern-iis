using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Another server that sites forward to, and whether it answers.</summary>
public sealed class Server(string address)
{
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(10);
    private int _busy;
    private long _downUntil;

    public string Address { get; } = address;
    /// <summary>In the cookie of a visitor, so that it does not give away the address.</summary>
    public string Id { get; } = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address)))[..12].ToLowerInvariant();
    public int Busy => Volatile.Read(ref _busy);
    public string? Problem { get; private set; }
    /// <summary>A health check decides, instead of the next visitor after a short rest.</summary>
    public bool IsChecked { get; set; }
    public bool IsUp => Problem is null || !IsChecked && Environment.TickCount64 > Interlocked.Read(ref _downUntil);

    public void Enter() => Interlocked.Increment(ref _busy);
    public void Leave() => Interlocked.Decrement(ref _busy);
    /// <summary>A visitor got an answer. That says nothing about a health check that fails.</summary>
    public void Works() { if (!IsChecked) Problem = null; }
    public void Passed() => Problem = null;
    public void Fails(string problem)
    {
        Interlocked.Exchange(ref _downUntil, Environment.TickCount64 + (long)Rest.TotalMilliseconds);
        Problem = problem;
    }
}

/// <summary>Chooses between servers with the same content, and keeps an eye on them.</summary>
public sealed class Servers
{
    private const string Cookie = "ModernIIS-Server";
    private readonly ConcurrentDictionary<string, Server> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<int, int> _turns = new();
    private volatile IReadOnlyDictionary<string, IReadOnlyList<IPNetwork>> _allowed = new Dictionary<string, IReadOnlyList<IPNetwork>>();
    private volatile IReadOnlyList<(Server Server, string Path, string Authority, bool UseServerName, string Host)> _checks = [];
    private string _reported = "";

    public Func<string, HttpMessageInvoker> ClientFor { get; set; } = null!;

    public void Replace(RoutingTable table)
    {
        _allowed = table.Sites.Where(s => s.Traffic is not null).SelectMany(s => new[] { s.Traffic!.AllowedAddresses, s.Traffic.BlockedAddresses }).Where(a => a.Count > 0).Select(a => string.Join(' ', a)).Distinct()
            .ToDictionary(a => a, a => Visitor.ParseTrusted(a.Split(' ')));
        var wanted = table.Sites.SelectMany(s => Of(s).Concat((s.Traffic?.PathRules ?? []).Where(r => r.SiteId is null).Select(r => Clean(r.ForwardTo)))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _servers.Keys.Where(k => !wanted.Contains(k))) _servers.TryRemove(gone, out _);
        foreach (var address in wanted) Get(address);
        _checks = [.. table.Sites.Where(s => s.ForwardTo is not null && s.Traffic?.Forwarding.HealthPath is { Length: > 0 })
            .SelectMany(s => Of(s).Select(a => (Get(a), s.Traffic!.Forwarding.HealthPath, s.ForwardAuthority ?? "", s.Traffic.Forwarding.UseServerName, s.Bindings.Select(b => b.Host).FirstOrDefault(h => h != "" && h[0] != '*') ?? "")))];
        var checkedServers = _checks.Select(c => c.Server).ToHashSet();
        foreach (var server in _servers.Values) server.IsChecked = checkedServers.Contains(server);
    }

    private static string Clean(string address) => address.TrimEnd('/');
    private static IEnumerable<string> Of(SiteRoute site) => site.ForwardTo is null ? [] : (site.Traffic?.Forwarding.MoreServers ?? []).Prepend(site.ForwardTo).Select(Clean);
    public Server Get(string address) => _servers.GetOrAdd(Clean(address), a => new(a));

    public bool MayVisit(SiteTraffic traffic, string address) =>
        (traffic.AllowedAddresses.Count == 0 || IsIn(traffic.AllowedAddresses, address)) && (traffic.BlockedAddresses.Count == 0 || !IsIn(traffic.BlockedAddresses, address));

    private bool IsIn(IReadOnlyList<string> addresses, string address) =>
        IPAddress.TryParse(address, out var visitor) && _allowed.TryGetValue(string.Join(' ', addresses), out var ranges) && ranges.Any(r => r.Contains(visitor));

    public bool HasOther(SiteRoute site, ForwardingConfig options, HashSet<Server> tried) => options.MoreServers.Count > 0 && Of(site).Select(Get).Any(s => !tried.Contains(s));

    public Server Choose(HttpContext context, SiteRoute site, ForwardingConfig options, HashSet<Server> tried)
    {
        var all = Of(site).Select(Get).Where(s => !tried.Contains(s)).ToList();
        if (all.Count == 0) return Get(site.ForwardTo!);
        // When everything seems down, trying is better than giving up.
        var candidates = all.Where(s => s.IsUp).ToList() is { Count: > 0 } up ? up : all;
        if (options.MoreServers.Count == 0) return candidates[0];

        Server? chosen = null;
        if (options.Sticky && context.Request.Cookies[Cookie] is { } id) chosen = candidates.FirstOrDefault(s => s.Id == id);
        if (chosen is not null) return chosen;
        var turn = _turns.AddOrUpdate(site.SiteId, 0, (_, t) => unchecked(t + 1) & int.MaxValue);
        chosen = options.Balancing switch
        {
            Balancing.Failover => candidates[0],
            // Taking turns between servers that are equally busy.
            Balancing.LeastBusy => candidates.Select((s, i) => (Server: s, Order: (i + turn) % candidates.Count)).OrderBy(c => c.Server.Busy).ThenBy(c => c.Order).First().Server,
            _ => candidates[turn % candidates.Count],
        };
        if (options.Sticky)
        {
            var secure = context.Request.IsHttps;
            var server = chosen;
            context.Response.OnStarting(() =>
            {
                // After a failed try, the cookie of the server that did answer is the right one.
                if (!context.Response.Headers.SetCookie.Any(c => c?.StartsWith(Cookie, StringComparison.Ordinal) == true))
                    context.Response.Cookies.Append(Cookie, server.Id, new() { HttpOnly = true, Secure = secure, SameSite = SameSiteMode.Lax, Path = "/" });
                return Task.CompletedTask;
            });
        }
        return chosen;
    }

    /// <summary>What is down now, or null when nothing changed since the last time.</summary>
    public IReadOnlyDictionary<string, string>? Changes()
    {
        var down = _servers.Values.Where(s => s.Problem is not null).OrderBy(s => s.Address).ToDictionary(s => s.Address, s => s.Problem!);
        var text = string.Join('|', down.Keys);
        if (text == _reported) return null;
        _reported = text;
        return down;
    }

    public async Task CheckAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await Task.WhenAll(_checks.GroupBy(c => c.Server).Select(g => CheckAsync(g.First(), stop)));
            var checks = _checks;
            // New settings are checked at once.
            for (var i = 0; i < 20 && ReferenceEquals(checks, _checks); i++) try { await Task.Delay(500, stop); } catch (OperationCanceledException) { return; }
        }
    }

    private async Task CheckAsync((Server Server, string Path, string Authority, bool UseServerName, string Host) check, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, check.Server.Address + check.Path);
            if (!check.UseServerName && check.Host != "") request.Headers.Host = check.Host;
            using var response = await ClientFor(check.Authority).SendAsync(request, limit.Token);
            if ((int)response.StatusCode < 400) check.Server.Passed();
            else check.Server.Fails($"The health check {check.Path} answered with status {(int)response.StatusCode}.");
        }
        catch (Exception) when (stop.IsCancellationRequested) { }
        catch (Exception e)
        {
            while (e.InnerException is { } inner) e = inner;
            check.Server.Fails(e is OperationCanceledException ? "The health check took longer than 5 seconds." : e.Message);
        }
    }
}
