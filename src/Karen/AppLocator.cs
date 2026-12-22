using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

internal sealed class AppNotFoundException(string message) : Exception(message);

internal sealed record AppCommand(string Program, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment, string DotnetRoot, string? Warning = null);

/// <summary>Works out how to run a site from the files in its folder.</summary>
internal static class AppLocator
{
    private const string RuntimeConfig = ".runtimeconfig.json";

    /// <summary>A folder with a page but without an app is a static site.</summary>
    public static SiteType Guess(string folder)
    {
        try { return !HoldsApp(folder) && File.Exists(Path.Combine(folder, "index.html")) ? SiteType.Static : SiteType.App; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SiteType.App; }
    }

    private static bool HoldsApp(string folder) => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*" + RuntimeConfig).Any();

    public static AppCommand Find(SiteConfig site) => site.Type == SiteType.Static ? FindStatic(site) : FindApp(site.PhysicalPath);

    private static AppCommand FindStatic(SiteConfig site)
    {
        var folder = site.PhysicalPath;
        if (!Directory.Exists(folder)) throw new AppNotFoundException($"The folder {folder} does not exist or cannot be opened.");
        // Otherwise visitors could download the app itself.
        if (HoldsApp(folder)) throw new AppNotFoundException($"{folder} holds a .NET app. Change the type of the site to .NET app, or choose the wwwroot folder inside it.");
        var environment = new Dictionary<string, string>();
        if (site.SinglePageApp) environment["ATTICUS_SINGLE_PAGE"] = "1";
        return new(ChildProcess.Sibling("Atticus"), [], environment, ChildProcess.OwnRuntime,
            File.Exists(Path.Combine(folder, "index.html")) ? null : $"There is no index.html in {folder}, so the start page of the site is empty.");
    }

    private static AppCommand FindApp(string folder)
    {
        if (!Directory.Exists(folder)) throw new AppNotFoundException($"The folder {folder} does not exist or cannot be opened.");
        try
        {
            var (webConfigName, environment) = ReadWebConfig(folder);
            var name = webConfigName ?? FindSingleApp(folder);
            var roots = Dotnet.Roots();

            using var runtime = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, name + RuntimeConfig)));
            if (!runtime.RootElement.TryGetProperty("runtimeOptions", out var options)) options = runtime.RootElement;
            if (options.TryGetProperty("includedFrameworks", out _))
            {
                var program = Path.Combine(folder, OperatingSystem.IsWindows() ? name + ".exe" : name);
                if (!File.Exists(program)) throw new AppNotFoundException($"{name} is a self-contained app, but it was not published for this operating system.");
                if (!OperatingSystem.IsWindows() && (File.GetUnixFileMode(program) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) == 0)
                    throw new AppNotFoundException($"{program} is not executable. Run: chmod +x \"{program}\"");
                return new(program, [], environment, roots.FirstOrDefault() ?? "");
            }

            if (roots.Count == 0) throw new AppNotFoundException("The app needs the ASP.NET Core Runtime, but .NET is not installed on this machine.");
            if (roots.FirstOrDefault(r => Dotnet.FindMissingRuntime(r, options) is null) is not { } root) throw new AppNotFoundException(Dotnet.FindMissingRuntime(roots[0], options)!);
            return new(Dotnet.Executable(root), [Path.Combine(folder, name + ".dll")], environment, root);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or XmlException or InvalidOperationException or KeyNotFoundException)
        {
            throw new AppNotFoundException($"The app in {folder} cannot be read: {e.Message}");
        }
    }

    private static string FindSingleApp(string folder)
    {
        var apps = Directory.GetFiles(folder, "*" + RuntimeConfig).Select(f => Path.GetFileName(f)[..^RuntimeConfig.Length])
            .Where(n => File.Exists(Path.Combine(folder, n + ".dll"))).ToList();
        return apps.Count switch
        {
            1 => apps[0],
            0 when Directory.GetFiles(folder, "*.csproj").Length > 0 => throw new AppNotFoundException($"{folder} holds source code. Run \"dotnet publish\" and use the publish folder."),
            0 => throw new AppNotFoundException($"There is no published .NET app in {folder}."),
            _ => throw new AppNotFoundException($"There is more than one app in {folder} ({string.Join(", ", apps.Order())}). Keep the web.config that dotnet publish makes, or give each app its own folder."),
        };
    }

    /// <summary>The web.config made by "dotnet publish" names the app and may set variables, exactly as on IIS.</summary>
    private static (string? Name, Dictionary<string, string> Environment) ReadWebConfig(string folder)
    {
        var environment = new Dictionary<string, string>();
        var file = Path.Combine(folder, "web.config");
        if (!File.Exists(file)) return (null, environment);

        using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        if (XDocument.Load(reader).Descendants("aspNetCore").FirstOrDefault() is not { } module) return (null, environment);
        foreach (var variable in module.Descendants("environmentVariable"))
            if ((string?)variable.Attribute("name") is { Length: > 0 } key) environment[key] = (string?)variable.Attribute("value") ?? "";

        var command = $"{(string?)module.Attribute("processPath")} {(string?)module.Attribute("arguments")}";
        var name = Directory.GetFiles(folder, "*" + RuntimeConfig).Select(f => Path.GetFileName(f)[..^RuntimeConfig.Length])
            .Where(n => command.Contains(n + ".dll", StringComparison.OrdinalIgnoreCase) || command.Contains(n + ".exe", StringComparison.OrdinalIgnoreCase))
            .MaxBy(n => n.Length);
        return (name, environment);
    }

    /// <summary>A fixed Kestrel endpoint in the app's settings overrides the port that Modern IIS assigns.</summary>
    public static bool HasFixedEndpoint(string folder)
    {
        try
        {
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "appsettings.json")), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return settings.RootElement.TryGetProperty("Kestrel", out var kestrel) && kestrel.TryGetProperty("Endpoints", out _);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }
}
