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

    /// <summary>The certificate for a new https connection, by the name the visitor asked for.</summary>
    public string? CertificateFor(IPAddress? address, int port, string host) => Match(_current.Table, address, port, host)?.Binding.Certificate;

    /// <summary>Waits while the app is starting. Returns null when no site matches.</summary>
    public async Task<SiteRoute?> FindAsync(IPAddress? address, int port, string host, TimeSpan patience, CancellationToken token)
    {
        using var deadline = new CancellationTokenSource(patience);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
        while (true)
        {
            var snapshot = _current;
            var route = Match(snapshot.Table, address, port, host)?.Site;
            if (route is not { State: RunState.Starting }) return route;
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
