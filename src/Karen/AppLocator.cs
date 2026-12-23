using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

internal sealed class AppNotFoundException(string message) : Exception(message);

/// <param name="Title">What the program sees as its own name on Linux, when that matters to it.</param>
internal sealed record AppCommand(string Program, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment, string DotnetRoot, string? Warning = null, string? Title = null);

/// <summary>Works out how to run a site from the files in its folder.</summary>
internal static class AppLocator
{
    private const string RuntimeConfig = ".runtimeconfig.json";

    /// <summary>A folder with a page but without an app is a static site.</summary>
    public static SiteType Guess(string folder)
    {
        try
        {
            bool Has(string name) => File.Exists(Path.Combine(folder, name));
            if (HoldsApp(folder)) return SiteType.App;
            if (Has("server.js") || Has("package.json") && StartOf(folder) is not null) return SiteType.Node;
            if (Has("requirements.txt") || Has("app.py") || Has("main.py")) return SiteType.Python;
            return Has("index.html") ? SiteType.Static : SiteType.App;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return SiteType.App; }
    }

    private static bool HoldsApp(string folder) => Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*" + RuntimeConfig).Any();

    public static AppCommand Find(SiteConfig site, PoolConfig? pool) => site.Type switch
    {
        SiteType.Static => FindStatic(site),
        SiteType.Node => FindNode(site.PhysicalPath, pool?.StartCommand ?? ""),
        SiteType.Python => FindPython(site.PhysicalPath, pool?.StartCommand ?? ""),
        _ => FindApp(site.PhysicalPath),
    };

    private static AppCommand FindNode(string folder, string start)
    {
        if (!Directory.Exists(folder)) throw new AppNotFoundException($"The folder {folder} does not exist or cannot be opened.");
        var program = Search("node", [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs")]) ?? throw new AppNotFoundException("The app needs Node.js, which is not installed on this machine. Install it with Components.");
        if (start == "") start = StartOf(folder) ?? new[] { "server.js", "index.js", "app.js" }.FirstOrDefault(f => File.Exists(Path.Combine(folder, f))) ?? throw new AppNotFoundException($"There is no server.js in {folder}, and package.json has no start script with node. Enter the start command in Advanced Settings.");
        return new(program, WithoutProgram(start, "node"), new Dictionary<string, string> { ["NODE_ENV"] = "production", ["HOST"] = "127.0.0.1" }, "",
            File.Exists(Path.Combine(folder, "package.json")) && !Directory.Exists(Path.Combine(folder, "node_modules")) ? $"There is no node_modules in {folder}. Run \"npm install\" there if the app needs packages." : null);
    }

    private static AppCommand FindPython(string folder, string start)
    {
        if (!Directory.Exists(folder)) throw new AppNotFoundException($"The folder {folder} does not exist or cannot be opened.");
        // An environment inside the folder has the packages of the app.
        var own = new[] { ".venv", "venv" }.Select(v => Path.Combine(folder, v, OperatingSystem.IsWindows() ? @"Scripts\python.exe" : "bin/python")).FirstOrDefault(File.Exists);
        var program = own ?? (OperatingSystem.IsWindows() ? Search("python", []) : Search("python3", [])) ?? throw new AppNotFoundException("The app needs Python, which is not installed for all users of this machine.");
        if (start == "") start = new[] { "app.py", "main.py", "server.py" }.FirstOrDefault(f => File.Exists(Path.Combine(folder, f))) ?? throw new AppNotFoundException($"There is no app.py or main.py in {folder}. Enter the start command in Advanced Settings.");
        var environment = new Dictionary<string, string> { ["PYTHONUNBUFFERED"] = "1", ["HOST"] = "127.0.0.1" };
        if (Directory.Exists(Path.Combine(folder, Packages))) environment["PYTHONPATH"] = Path.Combine(folder, Packages);
        // Python finds the packages of its environment through this name.
        return new(program, WithoutProgram(start, "python"), environment, "", Title: program);
    }

    /// <summary>Where a build from a repository puts the packages of a Python app.</summary>
    private const string Packages = "python_packages";

    /// <summary>The start script of package.json, when that is simply node with a file.</summary>
    private static string? StartOf(string folder)
    {
        try
        {
            using var package = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "package.json")));
            return package.RootElement.TryGetProperty("scripts", out var scripts) && scripts.TryGetProperty("start", out var start) && start.GetString() is { } text && text.StartsWith("node ", StringComparison.Ordinal) && !text.Any(c => c is '&' or '|' or ';') ? text : null;
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>From the folder of the site, from a full path or from the places where programs are installed.</summary>
    public static string? FindProgram(string name, string folder)
    {
        string[] endings = OperatingSystem.IsWindows() && !Path.HasExtension(name) ? [".exe"] : [""];
        if (Path.IsPathFullyQualified(name) || name.Contains('/') || name.Contains('\\')) return endings.Select(e => Path.GetFullPath(Path.Combine(folder, name + e))).FirstOrDefault(File.Exists);
        return endings.Select(e => Path.Combine(folder, name + e)).FirstOrDefault(File.Exists) ?? (name is "dotnet" or "dotnet.exe" && Dotnet.FindRoot() is { } root ? Dotnet.Executable(root) : null)
            ?? Search(Path.GetFileNameWithoutExtension(name), [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs")]);
    }

    public static string? Search(string name, string[] more)
    {
        var file = name + (OperatingSystem.IsWindows() ? ".exe" : "");
        // The shop of Windows puts a python.exe there that only opens the shop.
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Concat(more).Where(d => Path.IsPathFullyQualified(d) && !d.Contains(@"\WindowsApps", StringComparison.OrdinalIgnoreCase)).Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);
    }

    private static List<string> WithoutProgram(string command, string program)
    {
        var parts = Split(command);
        if (parts.Count > 1 && Path.GetFileNameWithoutExtension(parts[0]) is var first && (first.Equals(program, StringComparison.OrdinalIgnoreCase) || first.Equals(program + "3", StringComparison.OrdinalIgnoreCase))) parts.RemoveAt(0);
        return parts;
    }

    /// <summary>Takes a command apart at its spaces, except between double quotes.</summary>
    public static List<string> Split(string command)
    {
        List<string> parts = [];
        var current = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (var c in command)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (c == ' ' && !quoted) { if (any) parts.Add(current.ToString()); current.Clear(); any = false; }
            else { current.Append(c); any = true; }
        }
        if (any) parts.Add(current.ToString());
        return parts;
    }

    private static AppCommand FindStatic(SiteConfig site)
    {
        var folder = site.PhysicalPath;
        if (!Directory.Exists(folder)) throw new AppNotFoundException($"The folder {folder} does not exist or cannot be opened.");
        // Otherwise visitors could download the app itself.
        if (HoldsApp(folder)) throw new AppNotFoundException($"{folder} holds a .NET app. Change the type of the site to .NET app, or choose the wwwroot folder inside it.");
        var environment = new Dictionary<string, string>();
        if (site.SinglePageApp) environment["ATTICUS_SINGLE_PAGE"] = "1";
        if (site.Files.Browse) environment["ATTICUS_BROWSE"] = "1";
        environment["ATTICUS_START_PAGE"] = site.Files.StartPage;
        if (site.Files.Types.Count > 0) environment["ATTICUS_TYPES"] = JsonSerializer.Serialize(site.Files.Types);
        return new(ChildProcess.Sibling("Atticus"), [], environment, ChildProcess.OwnRuntime,
            site.Files.Browse || File.Exists(Path.Combine(folder, site.Files.StartPage)) ? null : $"There is no {site.Files.StartPage} in {folder}, so the start page of the site is empty.");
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
