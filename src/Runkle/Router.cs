using System.Net;
using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Finds the site for a request, and holds requests while an app is starting.</summary>
public sealed class Router
{
    private volatile Snapshot _current = new(new RoutingTable(0, []));

    private sealed record Snapshot(RoutingTable Table)
    {
        public TaskCompletionSource Replaced { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public void Replace(RoutingTable table)
    {
        var old = _current;
        _current = new Snapshot(table);
        old.Replaced.TrySetResult();
    }

    /// <summary>The answer for Let's Encrypt, when it is checking a domain right now.</summary>
    public string? ChallengeAnswer(string token) => _current.Table.Challenges?.GetValueOrDefault(token);

    public RoutingTable Table => _current.Table;

    /// <summary>The certificate for a new https connection, by the name the visitor asked for.</summary>
    public string? CertificateFor(IPAddress? address, int port, string host) => Match(_current.Table, address, port, host)?.Binding.Certificate;

    /// <summary>Asks Karen to start a site that sleeps.</summary>
    public Action<int> Wake { get; set; } = _ => { };

    /// <summary>Waits while the app is starting. Returns null when no site matches.</summary>
    public Task<SiteRoute?> FindAsync(IPAddress? address, int port, string host, TimeSpan patience, CancellationToken token) =>
        FindAsync(table => Match(table, address, port, host)?.Site, patience, token);

    /// <summary>The site behind a path of another one.</summary>
    public Task<SiteRoute?> FindAsync(int site, TimeSpan patience, CancellationToken token) =>
        FindAsync(table => table.Sites.FirstOrDefault(s => s.SiteId == site), patience, token);

    private Task<SiteRoute?> FindAsync(Func<RoutingTable, SiteRoute?> match, TimeSpan patience, CancellationToken token)
    {
        // Nearly every request: the app runs, so there is nothing to wait for and no clock is needed.
        var route = match(_current.Table);
        return route is { State: RunState.Starting or RunState.Sleeping } ? WaitAsync(match, patience, token) : Task.FromResult(route);
    }

    private async Task<SiteRoute?> WaitAsync(Func<RoutingTable, SiteRoute?> match, TimeSpan patience, CancellationToken token)
    {
        using var deadline = new CancellationTokenSource(patience);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        while (true)
        {
            var snapshot = _current;
            var route = match(snapshot.Table);
            if (route is not { State: RunState.Starting or RunState.Sleeping }) return route;
            if (route.State == RunState.Sleeping) Wake(route.SiteId);
            try { await snapshot.Replaced.Task.WaitAsync(either.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return route; }
        }
    }

    public static (SiteRoute Site, BindingConfig Binding)? Match(RoutingTable table, IPAddress? address, int port, string host)
    {
        if (address is { IsIPv4MappedToIPv6: true }) address = address.MapToIPv4();
        (SiteRoute, BindingConfig)? best = null;
        var bestScore = -1;
        foreach (var site in table.Sites)
        foreach (var binding in site.Bindings)
        {
            if (binding.Port != port) continue;
            var anyAddress = binding.Address == "*";
            if (!anyAddress && !IPAddress.Parse(binding.Address).Equals(address)) continue;
            // An exact host name beats a wildcard, a longer wildcard beats a shorter one, and both beat no host name.
            int score;
            if (binding.Host == "") score = 0;
            else if (binding.Host.StartsWith("*.", StringComparison.Ordinal))
            {
                if (host.Length < binding.Host.Length || !host.EndsWith(binding.Host[1..], StringComparison.OrdinalIgnoreCase)) continue;
                score = 2 * binding.Host.Length;
            }
            else if (binding.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) score = 1000;
            else continue;
            if (!anyAddress) score++;
            if (score > bestScore) (best, bestScore) = ((site, binding), score);
        }
        return best;
    }
}
