using System.Runtime.InteropServices;
using System.Text.Json;

namespace ModernIIS.Karen;

/// <summary>Finds the .NET installation that runs the apps, and checks whether it has the runtime an app needs.</summary>
internal static class Dotnet
{
    private static string FileName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    public static string? FindRoot() => Roots().FirstOrDefault();

    /// <summary>Every .NET on this machine, the usual one first and the one that came with Modern IIS last.</summary>
    public static IReadOnlyList<string> Roots()
    {
        IEnumerable<string?> candidates =
        [
            Environment.GetEnvironmentVariable("DOTNET_ROOT"),
            .. (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Select(ResolveFromPath),
            .. OperatingSystem.IsWindows()
                ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet") }
                : ["/usr/lib/dotnet", "/usr/lib64/dotnet", "/usr/share/dotnet", "/usr/local/share/dotnet", "/opt/dotnet"],
            Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")),
        ];
        return [.. candidates.OfType<string>().Where(c => c != "" && File.Exists(Path.Combine(c, FileName)) && Directory.Exists(Path.Combine(c, "shared"))).Distinct()];
    }

    private static string? ResolveFromPath(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) return null;
        var file = new FileInfo(Path.Combine(directory, FileName));
        if (!file.Exists) return null;
        // /usr/bin/dotnet is normally a link into the real installation.
        return (file.LinkTarget is null ? file : (FileInfo?)file.ResolveLinkTarget(returnFinalTarget: true) ?? file).DirectoryName;
    }

    public static string Executable(string root) => Path.Combine(root, FileName);

    /// <summary>Describes the missing runtime, or returns null when everything needed is installed.</summary>
    public static string? FindMissingRuntime(string root, JsonElement runtimeOptions)
    {
        // Another roll-forward policy changes the rules, so then .NET itself is left to judge.
        if (runtimeOptions.TryGetProperty("rollForward", out var policy) && policy.GetString() is not ("Minor" or "minor")) return null;
        IEnumerable<JsonElement> frameworks = runtimeOptions.TryGetProperty("frameworks", out var many) ? many.EnumerateArray()
            : runtimeOptions.TryGetProperty("framework", out var one) ? [one] : [];
        foreach (var framework in frameworks)
        {
            var name = framework.GetProperty("name").GetString()!;
            var version = framework.GetProperty("version").GetString()!;
            if (!Version.TryParse(version.Split('-')[0], out var needed)) continue;
            var directory = Path.Combine(root, "shared", name);
            var installed = Directory.Exists(directory) ? Directory.GetDirectories(directory).Select(d => Path.GetFileName(d)).ToList() : [];
            if (installed.Any(i => Version.TryParse(i.Split('-')[0], out var v) && v.Major == needed.Major && v >= needed)) continue;
            var product = name switch { "Microsoft.AspNetCore.App" => "ASP.NET Core Runtime", "Microsoft.NETCore.App" => ".NET Runtime", _ => name };
            return $"The app needs the {product} {needed.Major}.{needed.Minor} ({version} or newer), which is not installed in {root}. "
                + $"Installed: {(installed.Count == 0 ? "none" : string.Join(", ", installed.Order()))}.";
        }
        return null;
    }
}
