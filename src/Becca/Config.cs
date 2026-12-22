namespace ModernIIS.Becca;

/// <summary>The whole server configuration: what applicationHost.config was for IIS.</summary>
public sealed record ServerConfig
{
    public IReadOnlyList<SiteConfig> Sites { get; init; } = [];
    public IReadOnlyList<PoolConfig> ApplicationPools { get; init; } = [];
}

public sealed record SiteConfig
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string PhysicalPath { get; init; }
    public required string ApplicationPool { get; init; }
    public IReadOnlyList<BindingConfig> Bindings { get; init; } = [];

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
