using System.Security.Cryptography;
using System.Text;

namespace ModernIIS.Becca;

/// <summary>Where the server keeps its files, and where the GUI finds the server.</summary>
public sealed record Locations(string Data, string ControlEndpoint)
{
    public const string DataVariable = "MODERNIIS_DATA";
    private const string SystemSocket = "/run/modern-iis/karen.sock";

    public string ConfigFile => Path.Combine(Data, "modern-iis.json");
    public string Certificates => Path.Combine(Data, "certificates");
    public string PoolProfile(string pool) => Path.Combine(Data, "pools", pool);

    public static Locations ForServer()
    {
        if (Environment.GetEnvironmentVariable(DataVariable) is { Length: > 0 } custom) return At(Path.GetFullPath(custom));
        return !OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess
            ? new("/var/lib/modern-iis", SystemSocket)
            : At(UserData);
    }

    /// <summary>Prefers the system-wide service over one started by this user.</summary>
    public static Locations ForClient()
    {
        var hasCustom = Environment.GetEnvironmentVariable(DataVariable) is { Length: > 0 };
        return !hasCustom && File.Exists(SystemSocket) ? new("/var/lib/modern-iis", SystemSocket) : hasCustom ? ForServer() : At(UserData);
    }

    private static string UserData => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        OperatingSystem.IsWindows() ? "ModernIIS" : "modern-iis");

    private static Locations At(string data) => new(data, OperatingSystem.IsWindows()
        ? "ModernIIS.Karen." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToUpperInvariant())))[..16]
        : Path.Combine(data, "run", "karen.sock"));
}
