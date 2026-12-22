namespace ModernIIS.Becca;

// Karen writes one RoutingTable per line to Runkle's standard input. Runkle answers with one
// RoutingReport per line on standard output. When the pipe closes, Runkle stops.

/// <param name="State">Started forwards, Starting holds requests for a moment, anything else answers 503.</param>
public sealed record SiteRoute(int SiteId, IReadOnlyList<BindingConfig> Bindings, RunState State, int Port, bool RedirectToHttps = false);

/// <param name="Certificates">Name and PFX, base64. The proxy account cannot read the key files, so it gets them here.</param>
/// <param name="Challenges">Token and answer for Let's Encrypt while it checks a domain.</param>
public sealed record RoutingTable(long Version, IReadOnlyList<SiteRoute> Sites, IReadOnlyDictionary<string, string>? Certificates = null,
    IReadOnlyDictionary<string, string>? Challenges = null, int ChallengePort = 0);

/// <param name="FailedPorts">Ports that could not be opened, with the reason.</param>
public sealed record RoutingReport(long Version, IReadOnlyDictionary<int, string> FailedPorts, bool ListenersReady);
