namespace ModernIIS.Becca;

// Karen writes one RoutingTable per line to Runkle's standard input. Runkle answers with one
// ProxyMessage per line on standard output. When the pipe closes, Runkle stops.

/// <param name="State">Started forwards, Starting holds requests for a moment, anything else answers 503.</param>
/// <param name="ForwardTo">Another server. Null for an app on this machine, which is reached by its port.</param>
public sealed record SiteRoute(int SiteId, IReadOnlyList<BindingConfig> Bindings, RunState State, int Port, bool RedirectToHttps = false, string? ForwardTo = null, string? ForwardAuthority = null, SiteTraffic? Traffic = null, bool IsStatic = false);

/// <summary>What the proxy does with the requests of a site. The same settings as in SiteConfig.</summary>
public sealed record SiteTraffic(ForwardingConfig Forwarding, IReadOnlyList<PathRule> PathRules, IReadOnlyDictionary<string, string> ResponseHeaders, IReadOnlyDictionary<string, string> RequestHeaders, IReadOnlyList<string> AllowedAddresses)
{
    public IReadOnlyList<string> BlockedAddresses { get; init; } = [];
    public bool HomeOnly { get; init; }
    public IReadOnlyList<RedirectRule> Redirects { get; init; } = [];
    public SignInConfig SignIn { get; init; } = new();
    public SiteLimits Limits { get; init; } = new();
    public MaintenanceConfig Maintenance { get; init; } = new();
    /// <summary>Only for answers that do not have them.</summary>
    public IReadOnlyDictionary<string, string> MissingHeaders { get; init; } = new Dictionary<string, string>();
    /// <summary>The HTML itself, because the proxy cannot read the files of a site.</summary>
    public IReadOnlyDictionary<int, string> ErrorPages { get; init; } = new Dictionary<int, string>();

    public static readonly SiteTraffic Plain = new(new(), [], new Dictionary<string, string>(), new Dictionary<string, string>(), []);
    public static SiteTraffic Of(SiteConfig site) => new(site.Forwarding, site.PathRules, site.ResponseHeaders, site.RequestHeaders, site.AllowedAddresses)
    {
        HomeOnly = site.HomeOnly, BlockedAddresses = site.BlockedAddresses, Redirects = site.Redirects, SignIn = site.SignIn, Limits = site.Limits, Maintenance = site.Maintenance,
        MissingHeaders = site.SafeHeaders ? SafeSettings.HeadersFor(site.Type) : new Dictionary<string, string>(),
    };
}

/// <param name="Certificates">Name and PFX, base64. The proxy account cannot read the key files, so it gets them here.</param>
/// <param name="Challenges">Token and answer for Let's Encrypt while it checks a domain.</param>
public sealed record RoutingTable(long Version, IReadOnlyList<SiteRoute> Sites, IReadOnlyDictionary<string, string>? Certificates = null,
    IReadOnlyDictionary<string, string>? Challenges = null, int ChallengePort = 0, IReadOnlyList<string>? TrustedProxies = null)
{
    public ProviderConfig Providers { get; init; } = new();
    /// <summary>The secret of every provider, by its name.</summary>
    public IReadOnlyDictionary<string, string> ProviderSecrets { get; init; } = new Dictionary<string, string>();
    /// <summary>Signs the cookies of visitors who are signed in, so that a restart does not sign them out.</summary>
    public string CookieKey { get; init; } = "";
    public StatusPage? Status { get; init; }
    /// <summary>Port on this machine and site. Visitors come in there from the internet, through a service that shares the site.</summary>
    public IReadOnlyDictionary<int, int> Shared { get; init; } = new Dictionary<int, int>();
}

/// <param name="Path">Hard to guess, because everybody who knows it can see the page.</param>
public sealed record StatusPage(int Port, string Path, string Html);

/// <summary>One line of the request log. Without the part after the question mark, because that can hold secrets.</summary>
public sealed record RequestEntry(int Site, DateTimeOffset Time, string Address, string User, string Method, string Host, string Path, int Status, double Milliseconds, long Bytes, string Agent, string Referer)
{
    /// <summary>The connection stayed open for as long as the page did, so its duration says nothing about how fast the website is.</summary>
    public bool StaysOpen { get; init; }
}

/// <param name="Down">Every server that sites forward to and that does not answer now, with the reason.</param>
public sealed record ProxyMessage(RoutingReport? Routing = null, IReadOnlyDictionary<int, Traffic>? Traffic = null, IReadOnlyDictionary<string, string>? Down = null)
{
    public IReadOnlyList<RequestEntry>? Requests { get; init; }
    /// <summary>Requests that were left out, because there were too many in one second.</summary>
    public long Skipped { get; init; }
    /// <summary>A visitor wants a site that sleeps.</summary>
    public int? Wake { get; init; }
    /// <summary>Sites with visitors in the last second, including those that keep a connection open.</summary>
    public IReadOnlyList<int>? Busy { get; init; }
    /// <summary>An address that was shut out, and why.</summary>
    public string? Blocked { get; init; }
}

/// <param name="FailedPorts">Ports that could not be opened, with the reason.</param>
public sealed record RoutingReport(long Version, IReadOnlyDictionary<int, string> FailedPorts, bool ListenersReady);

/// <param name="Errors">Answers with status 500 and higher.</param>
/// <param name="Timed">Requests that count for the average. WebSockets, event streams and live images stay open for as long as a page does.</param>
public readonly record struct Traffic(long Requests, long Timed, double Milliseconds, long Errors = 0)
{
    /// <summary>See <see cref="ResponseTimes"/>. Null in numbers from before version 0.6.1.</summary>
    public int[]? Times { get; init; }

    public static Traffic operator +(Traffic a, Traffic b) => new(a.Requests + b.Requests, a.Timed + b.Timed, a.Milliseconds + b.Milliseconds, a.Errors + b.Errors) { Times = ResponseTimes.Add(a.Times, b.Times) };
}
