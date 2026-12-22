using System.Security.Cryptography;
using System.Text;

namespace ModernIIS.Becca;

/// <summary>Where the server keeps its files, and where the GUI finds the server.</summary>
public sealed record Locations(string Data, string ControlEndpoint)
{
    public const string DataVariable = "MODERNIIS_DATA";
    /// <summary>Says why the server could not start, for the manager.</summary>
    public const string StartProblem = "start-problem.txt";
    private const string SystemSocket = "/run/modern-iis/karen.sock";

    public string ConfigFile => Path.Combine(Data, "modern-iis.json");
    public string Certificates => Path.Combine(Data, "certificates");
    /// <summary>The files of the sites that are built from a repository, including what the apps write there.</summary>
    public string Site(string folder) => Path.Combine(Data, "sites", folder);
    /// <summary>Source code, earlier versions and logs of those sites. Can always be made again.</summary>
    public string Deployments(string folder) => Path.Combine(Data, "deployments", folder);
    public string BuildProfile => Path.Combine(Data, "build");
    public string GitHubToken => Path.Combine(Data, "github.token");
    public string Secrets => Path.Combine(Data, "secrets.json");
    public string Logs => Path.Combine(Data, "logs");
    public string Statistics => Path.Combine(Data, "statistics.json");
    public string PoolProfile(string pool) => Path.Combine(Data, "pools", pool);

    public static Locations ForServer()
    {
        if (Environment.GetEnvironmentVariable(DataVariable) is { Length: > 0 } custom) return At(Path.GetFullPath(custom));
        return !OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess
            ? new("/var/lib/modern-iis", SystemSocket)
            : At(UserData);
    }

    /// <summary>The background service, which belongs to the machine and not to a user.</summary>
    public static Locations ForService() => !OperatingSystem.IsWindows() ? new("/var/lib/modern-iis", SystemSocket) : At(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ModernIIS"));

    /// <summary>Whether <see cref="ForClient"/> leads to the installed background service.</summary>
    public static bool UsesService => Environment.GetEnvironmentVariable(DataVariable) is not { Length: > 0 } && InstalledService.IsInstalled;

    /// <summary>Prefers the system-wide service over one started by this user.</summary>
    public static Locations ForClient()
    {
        if (UsesService) return ForService();
        var hasCustom = Environment.GetEnvironmentVariable(DataVariable) is { Length: > 0 };
        return !hasCustom && File.Exists(SystemSocket) ? new("/var/lib/modern-iis", SystemSocket) : ForServer();
    }

    private static string UserData => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        OperatingSystem.IsWindows() ? "ModernIIS" : "modern-iis");

    public static Locations At(string data) => new(data, OperatingSystem.IsWindows()
        ? "ModernIIS.Karen." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16]
        : Path.Combine(data, "run", "karen.sock"));
}
