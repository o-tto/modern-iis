using System.Runtime.InteropServices;
using System.Text.Json;

namespace ModernIIS.Becca;

/// <summary>A published version on GitHub, and where to get it for this system.</summary>
public sealed record Release(Version Version, Uri Download, string Sha256, long Size)
{
    /// <summary>Where the versions are published. The manager reads it without signing in, so it has to be public.</summary>
    public const string Repository = "o-tto/modern-iis";
    public const string Latest = $"https://api.github.com/repos/{Repository}/releases/latest";
    public static string At(Version version) => $"https://api.github.com/repos/{Repository}/releases/tags/v{version}";
    private const long MaxSize = 500_000_000;

    /// <summary>Such as 1.2.0. This is the version of all parts, because they are built together.</summary>
    public static Version Own { get; } = Short(typeof(Release).Assembly.GetName().Version!);
    public static string FileName => FileNameFor(OperatingSystem.IsWindows(), RuntimeInformation.ProcessArchitecture);
    public static string FileNameFor(bool windows, Architecture processor) => windows ? "ModernIIS.exe" : processor == Architecture.Arm64 ? "ModernIIS-arm64" : "ModernIIS";

    /// <summary>Null for anything that is not three numbers, with or without the "v" of a tag.</summary>
    public static Version? ParseVersion(string? text) => Version.TryParse(text?.Trim().TrimStart('v'), out var version) && version is { Build: >= 0, Revision: -1 } ? version : null;

    private static Version Short(Version version) => new(version.Major, version.Minor, version.Build);

    /// <summary>Reads the answer of GitHub. Throws when there is no file for this system that can be checked.</summary>
    public static Release Parse(string json, string fileName)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var release = document.RootElement;
            var version = ParseVersion(release.GetProperty("tag_name").GetString()) ?? throw new FormatException("the version number is not known");
            var file = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == fileName);
            if (file.ValueKind == JsonValueKind.Undefined) throw new FormatException($"it has no {fileName}");
            var address = new Uri(file.GetProperty("browser_download_url").GetString()!);
            if (address.Scheme != Uri.UriSchemeHttps || address.Host != "github.com") throw new FormatException("the download is in an unknown place");
            var size = file.GetProperty("size").GetInt64();
            if (size is <= 0 or > MaxSize) throw new FormatException("the size is not right");
            const string prefix = "sha256:";
            var digest = file.TryGetProperty("digest", out var value) ? value.GetString() : null;
            if (digest?.StartsWith(prefix, StringComparison.Ordinal) != true || digest.Length != prefix.Length + 64) throw new FormatException("it cannot be checked");
            return new(version, address, digest[prefix.Length..], size);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
        {
            throw new FormatException($"The newest version cannot be used: {e.Message}.");
        }
    }
}
