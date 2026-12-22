namespace ModernIIS.Becca;

/// <summary>The whole server configuration: what applicationHost.config was for IIS.</summary>
public sealed record ServerConfig
{
    public IReadOnlyList<SiteConfig> Sites { get; init; } = [];
    public IReadOnlyList<PoolConfig> ApplicationPools { get; init; } = [];
    public IReadOnlyList<CertificateConfig> Certificates { get; init; } = [];
    public LetsEncryptConfig LetsEncrypt { get; init; } = new();
}

/// <summary>App is a published ASP.NET Core app. Static is a folder with files, such as a built front end.</summary>
public enum SiteType { App, Static }

public sealed record SiteConfig
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string PhysicalPath { get; init; }
    public required string ApplicationPool { get; init; }
    public IReadOnlyList<BindingConfig> Bindings { get; init; } = [];
    public SiteType Type { get; init; } = SiteType.App;

    /// <summary>Static sites only: unknown addresses show index.html, so that the front end can route them itself.</summary>
    public bool SinglePageApp { get; init; }

    /// <summary>Sends visitors of the http bindings to the first https binding.</summary>
    public bool RedirectToHttps { get; init; }

    /// <summary>Follows the Start and Stop actions, so a stopped site stays stopped after a reboot.</summary>
    public bool AutoStart { get; init; } = true;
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
}

/// <summary>Local certificates are made on this machine and only trusted where you install its authority.</summary>
public enum CertificateSource { Local, LetsEncrypt }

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
