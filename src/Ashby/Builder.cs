using System.Text.Json;

namespace ModernIIS.Ashby;

/// <summary>Works out what is in the repository and makes a folder that can be served.</summary>
internal static class Builder
{
    private static readonly EnumerationOptions Everywhere = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchType = MatchType.Simple };

    public static async Task BuildAsync(string source, string project, string release)
    {
        var chosen = project == "" ? source : Path.GetFullPath(Path.Combine(source, project));
        if (chosen != source && !chosen.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new StepException("The project must be inside the repository.");
        Directory.CreateDirectory(release);

        if (File.Exists(chosen) && Path.GetExtension(chosen) is ".csproj" or ".fsproj" or ".vbproj") { await PublishAsync(chosen, release); return; }
        if (!Directory.Exists(chosen)) throw new StepException($"The repository does not contain '{project}'.");

        var projects = Directory.EnumerateFiles(chosen, "*.*proj", Everywhere).Where(f => !IsDependency(chosen, f)).Where(IsWebProject).Order().ToList();
        if (projects.Count > 1) throw new StepException($"The repository holds {projects.Count} web projects: {string.Join(", ", projects.Select(p => Path.GetRelativePath(source, p)))}. Choose one in Deployment Settings.");
        if (projects.Count == 1) { await PublishAsync(projects[0], release); return; }
        if (HasBuildScript(chosen)) { await BuildFrontEndAsync(chosen, release); return; }
        if (NodeStart(chosen)) { await PrepareNodeAsync(chosen, release); return; }
        if (new[] { "requirements.txt", "app.py", "main.py" }.Any(f => File.Exists(Path.Combine(chosen, f)))) { await PreparePythonAsync(chosen, release); return; }
        if (File.Exists(Path.Combine(chosen, "index.html")))
        {
            Console.WriteLine("No build is needed: the repository holds plain web pages.");
            Copy(chosen, release);
            Console.WriteLine("ASHBY-TYPE static");
            return;
        }
        throw new StepException("There is nothing to host here: no ASP.NET Core project, no package.json with a build script and no index.html. If it is in a subfolder, set that in Deployment Settings.");
    }

    private static bool IsDependency(string root, string file) => Path.GetRelativePath(root, file).Split('/', '\\').Any(p => p is "node_modules" or "bin" or "obj" or ".git");

    private static bool IsWebProject(string file)
    {
        if (Path.GetExtension(file) is not (".csproj" or ".fsproj" or ".vbproj")) return false;
        var text = File.ReadAllText(file);
        return text.Contains("Microsoft.NET.Sdk.Web\"", StringComparison.OrdinalIgnoreCase) || text.Contains("Microsoft.NET.Sdk.BlazorWebAssembly", StringComparison.OrdinalIgnoreCase) && !IsHosted(file);
    }

    /// <summary>The client half of a hosted Blazor app is published together with its server.</summary>
    private static bool IsHosted(string file)
    {
        var name = Path.GetFileName(file);
        var folder = Path.GetDirectoryName(Path.GetDirectoryName(file));
        return folder is not null && Directory.EnumerateFiles(folder, "*.csproj", Everywhere).Any(f => f != file && File.ReadAllText(f) is var text && text.Contains("Microsoft.NET.Sdk.Web\"", StringComparison.OrdinalIgnoreCase) && text.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task PublishAsync(string project, string release)
    {
        var dotnet = Environment.GetEnvironmentVariable("ASHBY_DOTNET") ?? "dotnet";
        if (Path.GetDirectoryName(dotnet) is { Length: > 0 } root && !Directory.Exists(Path.Combine(root, "sdk"))) throw new StepException("Building needs the .NET SDK, but this machine only has the runtime. Install the SDK.");
        await Tool.RunAsync(Path.GetDirectoryName(project)!, dotnet, "publish", project, "--configuration", "Release", "--output", release, "--nologo", "-nodeReuse:false", "-p:UseSharedCompilation=false");
        if (Directory.EnumerateFiles(release, "*.runtimeconfig.json").Any()) { Console.WriteLine("ASHBY-TYPE app"); return; }
        if (File.Exists(Path.Combine(release, "wwwroot", "index.html"))) { Console.WriteLine("ASHBY-TYPE spa wwwroot"); return; }
        throw new StepException("The build worked, but its result is not a web app.");
    }

    /// <summary>A server that is started with "npm start", and not a front end.</summary>
    private static bool NodeStart(string folder)
    {
        var file = Path.Combine(folder, "package.json");
        if (!File.Exists(file)) return false;
        using var package = JsonDocument.Parse(File.ReadAllText(file));
        return File.Exists(Path.Combine(folder, "server.js")) || package.RootElement.TryGetProperty("scripts", out var scripts) && scripts.TryGetProperty("start", out var start) && start.GetString()?.StartsWith("node ", StringComparison.Ordinal) == true;
    }

    private static string Npm => OperatingSystem.IsWindows() ? Tool.Find("npm.cmd") : "npm";

    private static async Task InstallPackagesAsync(string folder, params string[] more)
    {
        await NodeVersion.CheckAsync(folder, Path.Combine(folder, "package.json"));
        await Tool.RunAsync(folder, Npm, [File.Exists(Path.Combine(folder, "package-lock.json")) ? "ci" : "install", "--no-audit", "--no-fund", .. more]);
        foreach (var tool in new[] { "vite", "next", "@angular/cli", "astro" }) await NodeVersion.CheckAsync(folder, Path.Combine(folder, "node_modules", tool, "package.json"));
    }

    private static async Task PrepareNodeAsync(string folder, string release)
    {
        await InstallPackagesAsync(folder, "--omit=dev");
        Copy(folder, release);
        Console.WriteLine("ASHBY-TYPE node");
    }

    private static async Task PreparePythonAsync(string folder, string release)
    {
        if (File.Exists(Path.Combine(folder, "requirements.txt")))
            await Tool.RunAsync(folder, OperatingSystem.IsWindows() ? Tool.Find("python.exe") : "python3", "-m", "pip", "install", "--disable-pip-version-check", "--no-input", "--target", Path.Combine(folder, "python_packages"), "-r", "requirements.txt");
        Copy(folder, release);
        Console.WriteLine("ASHBY-TYPE python");
    }

    private static bool HasBuildScript(string folder)
    {
        var file = Path.Combine(folder, "package.json");
        if (!File.Exists(file)) return false;
        try { using var package = JsonDocument.Parse(File.ReadAllText(file)); return package.RootElement.TryGetProperty("scripts", out var scripts) && scripts.TryGetProperty("build", out _); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { throw new StepException("package.json cannot be read: " + e.Message); }
    }

    private static async Task BuildFrontEndAsync(string folder, string release)
    {
        await InstallPackagesAsync(folder);
        await Tool.RunAsync(folder, Npm, "run", "build");
        string[] usual = ["dist", "build", "out", "public"];
        var result = usual.Select(u => Path.Combine(folder, u)).Where(Directory.Exists)
            .Select(d => Directory.EnumerateFiles(d, "index.html", Everywhere).MinBy(f => f.Length)).FirstOrDefault(f => f is not null) // Angular uses dist/name/browser
            ;
        if (result is null)
        {
            if (!NodeStart(folder)) throw new StepException("The build worked, but there is no index.html in dist, build or out, and package.json has no start script with node.");
            Copy(folder, release);
            Console.WriteLine("ASHBY-TYPE node");
            return;
        }
        Copy(Path.GetDirectoryName(result)!, release);
        Console.WriteLine("ASHBY-TYPE spa");
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var name = Path.GetRelativePath(from, file);
            if (name.StartsWith(".git" + Path.DirectorySeparatorChar, StringComparison.Ordinal) || name.StartsWith(".git", StringComparison.Ordinal) && !name.Contains(Path.DirectorySeparatorChar)) continue;
            var target = Path.Combine(to, name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
