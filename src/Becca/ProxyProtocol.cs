namespace ModernIIS.Becca;

// Karen writes one RoutingTable per line to Runkle's standard input. Runkle answers with one
// ProxyMessage per line on standard output. When the pipe closes, Runkle stops.

/// <param name="State">Started forwards, Starting holds requests for a moment, anything else answers 503.</param>
/// <param name="ForwardTo">Another server. Null for an app on this machine, which is reached by its port.</param>
public sealed record SiteRoute(int SiteId, IReadOnlyList<BindingConfig> Bindings, RunState State, int Port, bool RedirectToHttps = false, string? ForwardTo = null, string? ForwardAuthority = null, SiteTraffic? Traffic = null);

/// <summary>What the proxy does with the requests of a site. The same settings as in SiteConfig.</summary>
public sealed record SiteTraffic(ForwardingConfig Forwarding, IReadOnlyList<PathRule> PathRules, IReadOnlyDictionary<string, string> ResponseHeaders, IReadOnlyDictionary<string, string> RequestHeaders, IReadOnlyList<string> AllowedAddresses)
{
    public static readonly SiteTraffic Plain = new(new(), [], new Dictionary<string, string>(), new Dictionary<string, string>(), []);
    public static SiteTraffic Of(SiteConfig site) => new(site.Forwarding, site.PathRules, site.ResponseHeaders, site.RequestHeaders, site.AllowedAddresses);
}

/// <param name="Certificates">Name and PFX, base64. The proxy account cannot read the key files, so it gets them here.</param>
/// <param name="Challenges">Token and answer for Let's Encrypt while it checks a domain.</param>
public sealed record RoutingTable(long Version, IReadOnlyList<SiteRoute> Sites, IReadOnlyDictionary<string, string>? Certificates = null,
    IReadOnlyDictionary<string, string>? Challenges = null, int ChallengePort = 0, IReadOnlyList<string>? TrustedProxies = null);

/// <param name="Down">Every server that sites forward to and that does not answer now, with the reason.</param>
public sealed record ProxyMessage(RoutingReport? Routing = null, IReadOnlyDictionary<int, Traffic>? Traffic = null, IReadOnlyDictionary<string, string>? Down = null);

/// <param name="FailedPorts">Ports that could not be opened, with the reason.</param>
public sealed record RoutingReport(long Version, IReadOnlyDictionary<int, string> FailedPorts, bool ListenersReady);

/// <param name="Timed">Requests that count for the average. WebSockets and event streams stay open for as long as a page does.</param>
public readonly record struct Traffic(long Requests, long Timed, double Milliseconds)
{
    public static Traffic operator +(Traffic a, Traffic b) => new(a.Requests + b.Requests, a.Timed + b.Timed, a.Milliseconds + b.Milliseconds);
}
