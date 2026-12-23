using System.Text.RegularExpressions;

namespace ModernIIS.Ashby;

/// <summary>Looks at a repository before a site is made of it: can this machine read it, and does it have what the build needs?</summary>
internal static partial class Look
{
    // Everything that Builder looks at to choose, and nothing else, so that a large repository takes no longer than a small one.
    private static readonly string[] Files = ["*.csproj", "*.fsproj", "*.vbproj", "Directory.Build.props", "global.json", "package.json", "package-lock.json", "server.js", "index.html", "requirements.txt", "app.py", "main.py", ".gitmodules"];

    public static async Task AtAsync(string repository, string branch, string project, string folder)
    {
        await Git.NewestAsync(repository, branch); // says it when there is no access or no such branch
        var source = Path.Combine(folder, "source");
        await Tool.RunAsync(folder, "git", ["clone", "--quiet", "--depth", "1", "--no-tags", "--filter=blob:none", "--no-checkout", .. branch == "" ? Array.Empty<string>() : ["--branch", branch], "--", repository, source]);
        await Tool.RunAsync(source, "git", "config", "core.sparseCheckout", "true");
        Directory.CreateDirectory(Path.Combine(source, ".git", "info"));
        await File.WriteAllLinesAsync(Path.Combine(source, ".git", "info", "sparse-checkout"), Files);
        await Tool.RunAsync(source, "git", "checkout", "--quiet");

        // A folder without any of those files was left out, but it does exist.
        if (project != "" && !Path.Exists(Path.Combine(source, project)) && await Tool.ReadAsync(source, "git", "ls-tree", "-d", "--name-only", "HEAD", "--", project) != "") Directory.CreateDirectory(Path.Combine(source, project));

        Builder.Kind kind;
        string path;
        try { (kind, path) = Builder.Choose(source, project); }
        // What is in another repository only shows after it was fetched.
        catch (StepException) when (File.Exists(Path.Combine(source, ".gitmodules"))) { return; }
        try { await NeedsAsync(kind, path); }
        catch (StepException e) { Console.WriteLine("ASHBY-MISSING " + e.Message.ReplaceLineEndings(" ")); }
    }

    private static async Task NeedsAsync(Builder.Kind kind, string path)
    {
        switch (kind)
        {
            case Builder.Kind.Dotnet: await SdkAsync(path); return;
            case Builder.Kind.FrontEnd or Builder.Kind.Node:
                await TryAsync(path, "Node.js", "node", "--version");
                await TryAsync(path, "npm", Builder.Npm, "--version");
                await NodeVersion.CheckAsync(path, Path.Combine(path, "package.json"));
                await NodeVersion.CheckListAsync(path);
                return;
            case Builder.Kind.Python:
                await TryAsync(path, "Python", Builder.Python, "--version");
                if (File.Exists(Path.Combine(path, "requirements.txt"))) await TryAsync(path, "pip, the installer of Python packages,", Builder.Python, "-m", "pip", "--version");
                return;
        }
    }

    private static async Task<string> TryAsync(string folder, string name, string program, params string[] arguments)
    {
        try { return await Tool.ReadAsync(folder, program, arguments); }
        catch (StepException) { throw new StepException($"This website needs {name} on this machine, and it is not installed. Install it with Components."); }
    }

    [GeneratedRegex(@"<TargetFrameworks?>[^<]*?\bnet(\d+)\.\d")]
    private static partial Regex Target();

    [GeneratedRegex(@"""version""\s*:\s*""([\w.-]+)""")]
    private static partial Regex WantedSdk();

    /// <summary>Files with this name in the folder of the project and in those around it, up to the whole repository.</summary>
    private static IEnumerable<string> Above(string project, string name)
    {
        for (var folder = Path.GetDirectoryName(project); folder is not null; folder = Path.GetDirectoryName(folder))
        {
            if (File.Exists(Path.Combine(folder, name))) yield return Path.Combine(folder, name);
            if (Directory.Exists(Path.Combine(folder, ".git"))) yield break;
        }
    }

    private static async Task SdkAsync(string project)
    {
        var folder = Path.GetDirectoryName(project)!;
        var dotnet = Builder.FindSdk();
        string version;
        // Asked in the folder of the project, because a global.json there can want one certain version.
        try { version = await Tool.ReadAsync(folder, dotnet, "--version"); }
        catch (StepException)
        {
            var wanted = "";
            foreach (var file in Above(project, "global.json")) if (WantedSdk().Match(await File.ReadAllTextAsync(file)) is { Success: true } match) { wanted = match.Groups[1].Value; break; }
            throw new StepException(wanted == "" ? "This website needs the .NET SDK, and it does not work on this machine. Install it with Components."
                : $"The global.json of this website asks for .NET SDK {wanted}, and this machine does not have a version that fits. Install that one, or change global.json.");
        }
        var needed = await TargetOfAsync(project);
        if (needed > 0 && int.TryParse(version.Split('\n')[^1].Split('.')[0], out var own) && own < needed)
            throw new StepException($"This website is made for .NET {needed}, and this machine can build up to .NET {own}. Install the .NET {needed} SDK.");
    }

    private static async Task<int> TargetOfAsync(string project)
    {
        foreach (var file in Above(project, "Directory.Build.props").Prepend(project))
            if (Target().Match(await File.ReadAllTextAsync(file)) is { Success: true } match) return int.Parse(match.Groups[1].Value);
        return 0;
    }
}
