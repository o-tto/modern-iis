namespace ModernIIS.Becca;

/// <summary>The whole server configuration: what applicationHost.config was for IIS.</summary>
public sealed record ServerConfig
{
    public IReadOnlyList<SiteConfig> Sites { get; init; } = [];
    public IReadOnlyList<PoolConfig> ApplicationPools { get; init; } = [];
    public IReadOnlyList<CertificateConfig> Certificates { get; init; } = [];
    public LetsEncryptConfig LetsEncrypt { get; init; } = new();

    /// <summary>Addresses or ranges (10.8.0.0/24) of reverse proxies in front of this server. Only they are believed about who the visitor is.</summary>
    public IReadOnlyList<string> TrustedProxies { get; init; } = [];

    public IReadOnlyList<TaskConfig> Tasks { get; init; } = [];
    public NotificationConfig Notifications { get; init; } = new();
    /// <summary>Visited every minute, to tell when one does not answer.</summary>
    public IReadOnlyList<string> WatchedAddresses { get; init; } = [];
    public BackupConfig Backups { get; init; } = new();
    public DynamicDnsConfig DynamicDns { get; init; } = new();
    public StatusPageConfig StatusPage { get; init; } = new();
    public ProviderConfig SignInProviders { get; init; } = new();
}

/// <summary>App is a published ASP.NET Core app. Static is a folder with files, such as a built front end. Proxy passes everything to another server. Node and Python run the start command of the pool.</summary>
public enum SiteType { App, Static, Proxy, Node, Python }

public sealed record SiteConfig
{
    public int Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Empty for a proxy site, just like the application pool.</summary>
    public required string PhysicalPath { get; init; }
    public required string ApplicationPool { get; init; }
    public IReadOnlyList<BindingConfig> Bindings { get; init; } = [];
    public SiteType Type { get; init; } = SiteType.App;

    /// <summary>Static sites only: unknown addresses show index.html, so that the front end can route them itself.</summary>
    public bool SinglePageApp { get; init; }

    /// <summary>Proxy sites only: the other server, such as http://10.8.0.2:8080.</summary>
    public string ForwardTo { get; init; } = "";

    /// <summary>Proxy sites only: a certificate authority (PEM) to trust for that server, besides the public ones.</summary>
    public string ForwardAuthority { get; init; } = "";

    /// <summary>Proxy sites only: more servers with the same content, and how to work with them.</summary>
    public ForwardingConfig Forwarding { get; init; } = new();

    /// <summary>Parts of the site that another server answers, such as /api. The longest path that fits wins.</summary>
    public IReadOnlyList<PathRule> PathRules { get; init; } = [];

    /// <summary>Added to every answer. An empty value removes the header.</summary>
    public IReadOnlyDictionary<string, string> ResponseHeaders { get; init; } = new Dictionary<string, string>();

    /// <summary>Adds the headers of <see cref="ModernIIS.Becca.SafeSettings"/> to answers that do not have them.</summary>
    public bool SafeHeaders { get; init; }

    /// <summary>Added to every request before the app or the other server gets it. An empty value removes the header.</summary>
    public IReadOnlyDictionary<string, string> RequestHeaders { get; init; } = new Dictionary<string, string>();

    /// <summary>Only for visitors in the home network who reach this server directly. Whoever comes through another server is refused, also when that one is trusted.</summary>
    public bool HomeOnly { get; init; }

    /// <summary>Addresses or ranges that may visit the site. Empty lets everybody in.</summary>
    public IReadOnlyList<string> AllowedAddresses { get; init; } = [];

    /// <summary>Addresses or ranges that are always refused.</summary>
    public IReadOnlyList<string> BlockedAddresses { get; init; } = [];

    public IReadOnlyList<RedirectRule> Redirects { get; init; } = [];
    public SignInConfig SignIn { get; init; } = new();
    public SiteLimits Limits { get; init; } = new();
    public FilesConfig Files { get; init; } = new();
    public MaintenanceConfig Maintenance { get; init; } = new();

    /// <summary>Own pages for errors: the status, such as 404, and the full path of an HTML file.</summary>
    public IReadOnlyDictionary<int, string> ErrorPages { get; init; } = new Dictionary<int, string>();

    /// <summary>Set on a test version: the site that it can change places with.</summary>
    public int? TestOf { get; init; }

    /// <summary>Set when the site is built from a Git repository. Its folder then belongs to Modern IIS.</summary>
    public DeploymentConfig? Deployment { get; init; }

    /// <summary>Sends visitors of the http bindings to the first https binding.</summary>
    public bool RedirectToHttps { get; init; }

    /// <summary>Follows the Start and Stop actions, so a stopped site stays stopped after a reboot.</summary>
    public bool AutoStart { get; init; } = true;
}

/// <summary>RoundRobin takes turns. LeastBusy picks the server with the fewest open requests. Failover only uses the next server when the ones before it are down.</summary>
public enum Balancing { RoundRobin, LeastBusy, Failover }

public sealed record ForwardingConfig
{
    /// <summary>Besides the first one, which is in ForwardTo.</summary>
    public IReadOnlyList<string> MoreServers { get; init; } = [];
    public Balancing Balancing { get; init; } = Balancing.RoundRobin;
    /// <summary>Keeps a visitor on the same server with a cookie, for apps that remember visitors in memory.</summary>
    public bool Sticky { get; init; }
    /// <summary>An address such as /health that is asked every 10 seconds. Empty only notices a server that does not answer visitors.</summary>
    public string HealthPath { get; init; } = "";
    /// <summary>How long the other server may be silent.</summary>
    public int TimeoutSeconds { get; init; } = 120;
    /// <summary>The other server sees its own name instead of the one that the visitor typed.</summary>
    public bool UseServerName { get; init; }
}

public sealed record PathRule
{
    /// <summary>Such as /api. Also covers everything below it.</summary>
    public required string Path { get; init; }
    /// <summary>Empty when another site of this server answers.</summary>
    public string ForwardTo { get; init; } = "";
    /// <summary>Another site of this server. That is how several apps share one address, each with its own folder and process.</summary>
    public int? SiteId { get; init; }
    /// <summary>/api/users arrives as /users.</summary>
    public bool RemovePath { get; init; }
}

public sealed record DeploymentConfig
{
    /// <summary>https://github.com/owner/name, another https address, or the full path of a repository on this machine.</summary>
    public required string Repository { get; init; }
    /// <summary>Empty uses the default branch.</summary>
    public string Branch { get; init; } = "";
    /// <summary>The project file or folder inside the repository. Empty looks for it.</summary>
    public string Project { get; init; } = "";
    /// <summary>Looks for a new version every few minutes, and installs it.</summary>
    public bool AutoUpdate { get; init; }
    /// <summary>The name of the working folder. Chosen by the server.</summary>
    public string Folder { get; init; } = "";

    /// <summary>Accepts the short form owner/name as well.</summary>
    public static string FullAddress(string repository)
    {
        var text = repository.Trim();
        if (Path.IsPathFullyQualified(text)) return text;
        text = text.TrimEnd('/');
        if (text.StartsWith("github.com/", StringComparison.OrdinalIgnoreCase)) text = "https://" + text;
        return !text.Contains(':') && text.Split('/') is [{ Length: > 0 }, { Length: > 0 }] ? "https://github.com/" + text : text;
    }
}

public sealed record BindingConfig
{
    public string Protocol { get; init; } = "http";
    /// <summary>An IP address, or * for all unassigned.</summary>
    public string Address { get; init; } = "*";
    public int Port { get; init; } = 80;
    /// <summary>Empty matches every host name; "*.example.com" matches its subdomains.</summary>
    public string Host { get; init; } = "";
    /// <summary>The name of the certificate. Required for https, empty for http.</summary>
    public string Certificate { get; init; } = "";

    public override string ToString() => $"{Address}:{Port}:{Host}";
}

/// <summary>Process settings for one app. Every site has its own pool with a single process.</summary>
public sealed record PoolConfig
{
    public required string Name { get; init; }
    public bool AutoStart { get; init; } = true;
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public int RapidFailMaxFailures { get; init; } = 5;
    public int RapidFailMinutes { get; init; } = 5;
    public int StartupTimeLimitSeconds { get; init; } = 120;
    public int ShutdownTimeLimitSeconds { get; init; } = 30;

    /// <summary>Names of environment variables whose value the manager does not show.</summary>
    public IReadOnlyList<string> SecretVariables { get; init; } = [];
    /// <summary>Asked every 30 seconds. After three wrong answers the app is recycled. Empty checks nothing.</summary>
    public string HealthPath { get; init; } = "";
    /// <summary>Recycles an app that uses more. Zero is no limit.</summary>
    public int MaxMemoryMegabytes { get; init; }
    /// <summary>Recycles every day at this time, such as 03:00.</summary>
    public string RecycleAt { get; init; } = "";
    /// <summary>Stops an app without visitors. The next visitor starts it again. Zero keeps it running.</summary>
    public int IdleMinutes { get; init; }
    /// <summary>For Node.js and Python: what starts the app, such as "server.js" or "-m uvicorn main:app --port {port}".</summary>
    public string StartCommand { get; init; } = "";
    /// <summary>An existing user of this machine. Empty gives the site its own.</summary>
    public string RunAs { get; init; } = "";

    /// <summary>A renamed site keeps its old pool, so the obvious pool name can be taken.</summary>
    public static string NameFor(string site, IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = site;
        for (var i = 2; names.Contains(name); i++) name = $"{site} {i}";
        return name;
    }
}

/// <summary>Local certificates are made on this machine and only trusted where you install its authority. Imported ones come from a file and are not renewed.</summary>
public enum CertificateSource { Local, LetsEncrypt, Imported }

/// <summary>What a certificate is for. The keys are kept apart from the configuration.</summary>
public sealed record CertificateConfig
{
    public required string Name { get; init; }
    public CertificateSource Source { get; init; }
    public IReadOnlyList<string> Hosts { get; init; } = [];

    public bool Covers(string host) => host == "" || Hosts.Any(h => h.Equals(host, StringComparison.OrdinalIgnoreCase)
        || (h.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(h[1..], StringComparison.OrdinalIgnoreCase) && !host[..^(h.Length - 1)].Contains('.')));
}

public sealed record LetsEncryptConfig
{
    public const string Production = "https://acme-v02.api.letsencrypt.org/directory";

    /// <summary>Optional.</summary>
    public string Email { get; init; } = "";
    public bool AcceptedTerms { get; init; }
    public string Directory { get; init; } = Production;
    /// <summary>Let's Encrypt always visits port 80. Change this only when a router forwards port 80 to another port here.</summary>
    public int HttpPort { get; init; } = 80;
}
