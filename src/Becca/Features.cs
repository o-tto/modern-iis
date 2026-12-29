namespace ModernIIS.Becca;

// The settings that a site, a pool or the server can do without. Everything here is off by default, so that a
// configuration of an earlier version keeps its meaning.

/// <summary>Sends visitors to another address.</summary>
public sealed record RedirectRule
{
    /// <summary>Only for this host name. Empty is for every name.</summary>
    public string Host { get; init; } = "";
    /// <summary>Such as /old, with everything below it. Empty is the whole site.</summary>
    public string Path { get; init; } = "";
    /// <summary>https://www.example.com, or a path on this site such as /new.</summary>
    public required string To { get; init; }
    /// <summary>/old/page goes to /new/page, instead of to /new.</summary>
    public bool KeepRest { get; init; } = true;
    /// <summary>Browsers and search engines remember a permanent one.</summary>
    public bool Permanent { get; init; }
}

/// <summary>Who may see the site. Nobody has to sign in when there are no users and no providers.</summary>
public sealed record SignInConfig
{
    public IReadOnlyList<SiteUser> Users { get; init; } = [];
    /// <summary>google, microsoft or github. Their keys are settings of the server.</summary>
    public IReadOnlyList<string> Providers { get; init; } = [];
    /// <summary>E-mail addresses, or for GitHub user names, that may come in through a provider. *@example.com is everybody there.</summary>
    public IReadOnlyList<string> People { get; init; } = [];
    /// <summary>Paths that stay open for everybody, such as /health.</summary>
    public IReadOnlyList<string> OpenPaths { get; init; } = [];

    public bool IsOn => Users.Count > 0 || Providers.Count > 0;
}

/// <param name="PasswordHash">Made by <see cref="Passwords"/>. The password itself is not kept.</param>
public sealed record SiteUser(string Name, string PasswordHash);

/// <summary>Zero is no limit.</summary>
public sealed record SiteLimits
{
    public int UploadMegabytes { get; init; }
    public int Connections { get; init; }
    public int KilobytesPerSecond { get; init; }
    /// <summary>For one visitor.</summary>
    public int RequestsPerMinute { get; init; }
    /// <summary>Requests at the same moment for one visitor, so that nobody can take all places.</summary>
    public int ConnectionsPerVisitor { get; init; }
    /// <summary>Shuts an address out for a while after many wrong passwords or requests that only attackers make.</summary>
    public bool BlockAttackers { get; init; }
}

/// <summary>What a new site starts with. Sites that were there before keep what they have.</summary>
public static class SafeSettings
{
    /// <summary>Headers for answers that do not have them yet. The app knows better, so what it sends itself always stays.</summary>
    public static IReadOnlyDictionary<string, string> HeadersFor(SiteType type)
    {
        var headers = new Dictionary<string, string> { ["X-Content-Type-Options"] = "nosniff", ["Referrer-Policy"] = "strict-origin-when-cross-origin" };
        // What another server shows can be meant for a page elsewhere, such as a chart.
        if (type != SiteType.Proxy) headers["X-Frame-Options"] = "SAMEORIGIN";
        return headers;
    }

    /// <summary>Wide enough for a busy page and for a few people behind one address.</summary>
    public static SiteLimits LimitsFor(SiteType type) => new()
    {
        RequestsPerMinute = 1000, ConnectionsPerVisitor = 100, BlockAttackers = true,
        UploadMegabytes = type == SiteType.Static ? 1 : 0, // files take no uploads; an app has a limit of its own
    };
}

/// <summary>For static sites.</summary>
public sealed record FilesConfig
{
    public string StartPage { get; init; } = "index.html";
    /// <summary>Shows what is in a folder that has no start page.</summary>
    public bool Browse { get; init; }
    /// <summary>Extra file types: .glb and model/gltf-binary.</summary>
    public IReadOnlyDictionary<string, string> Types { get; init; } = new Dictionary<string, string>();
}

public sealed record MaintenanceConfig
{
    public bool On { get; init; }
    public string Message { get; init; } = "We are working on this website. Please come back soon.";
}

/// <summary>Runs a request or a command at fixed times.</summary>
public sealed record TaskConfig
{
    public required string Name { get; init; }
    public bool Enabled { get; init; } = true;
    public int SiteId { get; init; }
    /// <summary>An address of the site, such as /jobs/clean. Empty when Command is used.</summary>
    public string Path { get; init; } = "";
    /// <summary>A program with its arguments, which runs in the folder and as the user of the site.</summary>
    public string Command { get; init; } = "";
    /// <summary>Such as 03:00. Empty when EveryMinutes is used.</summary>
    public string At { get; init; } = "";
    public int EveryMinutes { get; init; }
}

public sealed record NotificationConfig
{
    /// <summary>Empty sends no mail.</summary>
    public string MailTo { get; init; } = "";
    public string MailFrom { get; init; } = "";
    public string MailServer { get; init; } = "";
    public int MailPort { get; init; } = 587;
    public string MailUser { get; init; } = "";
    /// <summary>An https address that gets the message as text, such as a topic of ntfy.sh for a telephone.</summary>
    public string PushAddress { get; init; } = "";
    /// <summary>Also tell when there is a new version of Modern IIS. The server then asks GitHub once a day.</summary>
    public bool NewVersions { get; init; } = true;

    public bool IsOn => MailTo != "" || PushAddress != "";
}

/// <summary>Keeps a domain name pointed at this server when the provider changes the internet address.</summary>
public sealed record DynamicDnsConfig
{
    /// <summary>With {host} and {ip} where the provider wants them. The token goes where {token} is.</summary>
    public string UpdateAddress { get; init; } = "";
    public IReadOnlyList<string> Hosts { get; init; } = [];
    public bool IsOn => UpdateAddress != "" && Hosts.Count > 0;
}

/// <summary>A backup every day. Its password is kept apart.</summary>
public sealed record BackupConfig
{
    public bool On { get; init; }
    /// <summary>In the time of this computer.</summary>
    public string At { get; init; } = "02:00";
    /// <summary>Empty is the folder of the server itself. Another disk is safer.</summary>
    public string Folder { get; init; } = "";
    public int Keep { get; init; } = 7;
    /// <summary>With the files of the websites, and not only the settings, certificates and passwords.</summary>
    public bool WithSites { get; init; } = true;
}

/// <summary>A page that shows how everything is doing, and cannot change anything.</summary>
public sealed record StatusPageConfig
{
    public bool On { get; init; }
    public int Port { get; init; } = 8099;
}

/// <summary>What Google, Microsoft and GitHub call this server. The secrets are kept apart.</summary>
public sealed record ProviderConfig
{
    public string GoogleClientId { get; init; } = "";
    public string MicrosoftClientId { get; init; } = "";
    /// <summary>The ID of one organisation, or consumers for personal accounts. Never all organisations: any of them can give its users any e-mail address.</summary>
    public string MicrosoftTenant { get; init; } = "consumers";
    public string GitHubClientId { get; init; } = "";

    public string ClientIdOf(string provider) => provider switch { "google" => GoogleClientId, "microsoft" => MicrosoftClientId, "github" => GitHubClientId, _ => "" };
}

/// <summary>Slow on purpose, so that a stolen configuration does not give away the passwords.</summary>
public static class Passwords
{
    private const int Rounds = 210_000, Size = 32;

    public static string Hash(string password)
    {
        var salt = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        return $"pbkdf2-sha512.{Rounds}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(Derive(password, salt, Rounds))}";
    }

    public static bool IsHash(string text) => TryRead(text, out _, out _, out _);

    public static bool Matches(string password, string hash) => TryRead(hash, out var rounds, out var salt, out var key)
        && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Derive(password, salt, rounds), key);

    private static byte[] Derive(string password, byte[] salt, int rounds) =>
        System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2(password, salt, rounds, System.Security.Cryptography.HashAlgorithmName.SHA512, Size);

    private static bool TryRead(string text, out int rounds, out byte[] salt, out byte[] key)
    {
        (rounds, salt, key) = (0, [], []);
        if (text.Split('.') is not ["pbkdf2-sha512", var count, var first, var second] || !int.TryParse(count, out rounds) || rounds is < 1 or > 10_000_000) return false;
        try { (salt, key) = (Convert.FromBase64String(first), Convert.FromBase64String(second)); return salt.Length >= 8 && key.Length == Size; }
        catch (FormatException) { return false; }
    }
}
