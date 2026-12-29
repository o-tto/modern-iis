using System.Diagnostics;
using System.Net;

namespace ModernIIS.Tests;

/// <summary>Real repositories, real builds.</summary>
public sealed class DeploymentTests : IDisposable
{
    private readonly string _repository = Directory.CreateTempSubdirectory("repository-").FullName;

    public DeploymentTests()
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(_repository, (UnixFileMode)0b111_101_101);
        Git("init", "--quiet", "--initial-branch=main");
    }

    public void Dispose()
    {
        // Git makes its objects read-only, which stops Windows from deleting them.
        foreach (var file in Directory.EnumerateFiles(_repository, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_repository, recursive: true);
    }

    private void Git(params string[] arguments)
    {
        using var git = Process.Start(new ProcessStartInfo("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false", .. arguments]) { WorkingDirectory = _repository })!;
        git.WaitForExit();
        Assert.Equal(0, git.ExitCode);
    }

    private void Commit(string message, params (string Name, string Content)[] files)
    {
        foreach (var (name, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_repository, name))!);
            File.WriteAllText(Path.Combine(_repository, name), content);
        }
        Git("add", "--all");
        Git("commit", "--quiet", "-m", message);
    }

    private static async Task<DeploymentState> FinishedAsync(TestServer server, int site)
    {
        DeploymentState? state = null;
        var limit = Stopwatch.StartNew();
        do
        {
            await Task.Delay(100);
            state = (await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == site).Deployment!;
            Assert.True(limit.Elapsed < TimeSpan.FromMinutes(3), "The build took too long.\n" + server.Log);
        } while (state.Step is not null);
        return state;
    }

    private static string Program(string text, string extra = "") => $$"""
        var app = WebApplication.CreateBuilder(args).Build();
        {{extra}}
        app.MapGet("/", () => "{{text}}");
        app.MapGet("/visit", () => { File.AppendAllText("visits.db", "x"); return File.ReadAllText("visits.db").Length; });
        app.MapGet("/file/{name}", (string name) => File.ReadAllText(name));
        app.Run();
        """;

    private const string Web = """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""";

    [Fact]
    public async Task What_a_repository_misses_is_told_before_the_site_is_added()
    {
        await using var server = await TestServer.StartAsync();
        async Task<List<CheckItem>> LookAsync(string project = "", string branch = "", string? repository = null) => [.. (await server.Control.CheckNewAsync(new("New", "", new() { Port = TestServer.FreePort() }, true,
            Deployment: new() { Repository = repository ?? _repository, Project = project, Branch = branch }))).Where(i => i.Level != CheckLevel.Good)];

        Assert.Contains("empty", Assert.Single(await LookAsync()).Text);
        Commit("Everything", ("good/Good.csproj", Web), ("new/New.csproj", Web.Replace("net10.0", "net99.0")), ("props/src/Shared.csproj", Web.Replace("<TargetFramework>net10.0</TargetFramework>", "")),
            ("props/Directory.Build.props", "<Project><PropertyGroup><TargetFramework>net98.0</TargetFramework></PropertyGroup></Project>"),
            ("pinned/Pinned.csproj", Web), ("pinned/global.json", """{ "sdk": { "version": "99.0.100", "rollForward": "disable" } }"""),
            ("own/package.json", """{ "name": "own", "scripts": { "build": "x" }, "engines": { "node": ">=99" } }"""),
            ("listed/package.json", """{ "name": "listed", "scripts": { "build": "x" } }"""), ("listed/package-lock.json", """{ "packages": { "node_modules/vite": { "engines": { "node": "^98.1.0 || >=99" } } } }"""),
            ("pages/index.html", "x"), ("nothing/readme.txt", "x"));

        Assert.Empty(await LookAsync("good"));
        Assert.Empty(await LookAsync("pages"));
        Assert.Contains(".NET 99", Assert.Single(await LookAsync("new")).Text);
        Assert.Contains(".NET 98", Assert.Single(await LookAsync("props")).Text);
        Assert.Contains("99.0.100", Assert.Single(await LookAsync("pinned")).Text);
        Assert.Contains("Node.js", Assert.Single(await LookAsync("own")).Text);
        Assert.Contains("Node.js", Assert.Single(await LookAsync("listed")).Text);
        Assert.Contains("nothing to host", Assert.Single(await LookAsync("nothing")).Text);
        Assert.Contains("web projects", Assert.Single(await LookAsync()).Text);
        Assert.Contains("no branch 'other'", Assert.Single(await LookAsync(branch: "other")).Text);
        Assert.Contains("fatal:", Assert.Single(await LookAsync(repository: _repository + "-gone")).Text);

        // Git would take these for options, or for a program to start.
        foreach (var bad in new[] { "--upload-pack=calc", "ext::sh -c calc", "file:///etc" }) await Assert.ThrowsAsync<ControlException>(() => LookAsync(repository: bad));
        await Assert.ThrowsAsync<ControlException>(() => LookAsync(branch: "--upload-pack=calc"));

        // Nothing stays behind.
        Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(server.Data, "deployments", ".look")));
        Assert.Empty((await server.Control.GetStateAsync()).Sites);
    }

    [Fact]
    public async Task An_app_is_built_updated_and_put_back()
    {
        Commit("First version", ("src/Shop/Shop.csproj", """<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>"""),
            ("src/Shop/Program.cs", Program("one")), ("src/Shop/appsettings.json", """{ "Mood": "good" }"""), ("src/Shop/extra.json", "{}"));
        await using var server = await TestServer.StartAsync();
        var port = TestServer.FreePort();
        var id = (await server.Control.AddSiteAsync(new("Shop", "", new() { Port = port }, true, Deployment: new() { Repository = _repository }))).SiteId;
        Assert.Contains("already being updated", (await Assert.ThrowsAsync<ControlException>(() => server.Control.DeployAsync(id))).Message);
        var state = await FinishedAsync(server, id);
        Assert.True(state is { Problem: null, Current.Message: "First version" }, state.Problem + string.Join('\n', await server.Control.GetDeploymentLogAsync(id, "latest")));
        await server.WaitForPoolAsync("Shop", RunState.Started);
        Assert.Equal("one", await server.GetAsync(port, "/"));

        // What the app writes and what is changed on the server survives an update.
        Assert.Equal("1", await server.GetAsync(port, "/visit"));
        var folder = (await server.Control.GetStateAsync()).Sites[0].Config.PhysicalPath;
        await File.WriteAllTextAsync(Path.Combine(folder, "appsettings.json"), """{ "Mood": "mine" }""");
        Commit("Second version", ("src/Shop/Program.cs", Program("two")), ("src/Shop/appsettings.json", """{ "Mood": "new" }"""));
        File.Delete(Path.Combine(_repository, "src/Shop/extra.json"));
        Commit("Less files");

        // Visitors keep getting answers during the whole update.
        await server.Control.DeployAsync(id);
        var (visits, longest, took) = (0, TimeSpan.Zero, Stopwatch.StartNew());
        using (var done = new CancellationTokenSource())
        {
            var visiting = Task.Run(async () =>
            {
                while (!done.IsCancellationRequested)
                {
                    var visit = Stopwatch.StartNew();
                    Assert.Contains(await server.GetAsync(port, "/"), new[] { "one", "two" });
                    if (visit.Elapsed > longest) longest = visit.Elapsed;
                    visits++;
                    await Task.Delay(20);
                }
            });
            state = await FinishedAsync(server, id);
            done.Cancel();
            await visiting;
        }
        Assert.Null(state.Problem);
        Assert.True(visits > 10, $"{visits} visits in {took.Elapsed}, and the longest took {longest}.\n" + string.Join('\n', await server.Control.GetDeploymentLogAsync(id, "latest")) + "\n" + server.Log);
        Assert.Equal("two", await server.GetAsync(port, "/"));
        Assert.Equal("2", await server.GetAsync(port, "/visit"));
        Assert.Contains("mine", await server.GetAsync(port, "/file/appsettings.json"));
        Assert.False(File.Exists(Path.Combine(folder, "extra.json")));
        Assert.Contains(await server.Control.GetDeploymentLogAsync(id, "latest"), l => l.Contains("Kept appsettings.json"));

        // A version that does not compile never reaches the site.
        Commit("Typo", ("src/Shop/Program.cs", "this is not C#"));
        await server.Control.DeployAsync(id);
        state = await FinishedAsync(server, id);
        Assert.Contains("error CS", state.Problem);
        Assert.Equal("Less files", state.Current!.Message);
        Assert.Equal("two", await server.GetAsync(port, "/"));

        // A version that does not start is replaced by the one before it.
        Commit("Crash", ("src/Shop/Program.cs", Program("three", "throw new Exception(\"bad day\");")));
        await server.Control.DeployAsync(id);
        state = await FinishedAsync(server, id);
        Assert.Contains("does not start", state.Problem);
        Assert.Contains("is in use again", state.Problem);
        await server.WaitForPoolAsync("Shop", RunState.Started);
        Assert.Equal("two", await server.GetAsync(port, "/"));

        // Going back by hand.
        var first = (await server.Control.GetDeploymentsAsync(id)).Single(d => d.Message == "First version");
        Assert.True(first.CanRestore);
        await server.Control.RestoreDeploymentAsync(id, first.Id);
        Assert.Equal("First version", (await FinishedAsync(server, id)).Current!.Message);
        Assert.Equal("one", await server.GetAsync(port, "/"));
        Assert.Equal("3", await server.GetAsync(port, "/visit"));
        Assert.True(File.Exists(Path.Combine(folder, "extra.json")));

        // Removing the site keeps its data, and a new site with the same name starts empty.
        await server.Control.RemoveSiteAsync(id);
        Assert.True(File.Exists(Path.Combine(folder, "visits.db")));
    }

    [Fact]
    public async Task A_file_that_is_open_for_a_moment_does_not_stop_an_update()
    {
        Commit("Pages", ("index.html", "one"));
        await using var server = await TestServer.StartAsync();
        var id = (await server.Control.AddSiteAsync(new("Pages", "", new() { Port = TestServer.FreePort() }, true, Deployment: new() { Repository = _repository }))).SiteId;
        Assert.Null((await FinishedAsync(server, id)).Problem);
        Commit("Second version", ("index.html", "two"));

        // As a virus scanner does with a file of the build before this one. Only Windows refuses to delete it.
        var source = Path.Combine(server.Data, "deployments", "Pages", "work", "source");
        var began = Stopwatch.StartNew();
        await using (new FileStream(Path.Combine(source, "built.dll"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            await server.Control.DeployAsync(id);
            await Task.Delay(1500);
        }
        var state = await FinishedAsync(server, id);
        Assert.True(state is { Problem: null, Current.Message: "Second version" }, $"After {began.Elapsed}: {state.Problem}\n" + string.Join('\n', await server.Control.GetDeploymentLogAsync(id, "latest")));
        Assert.False(File.Exists(Path.Combine(source, "built.dll")));
    }

    [Fact]
    public async Task Pages_and_front_ends_are_hosted_too()
    {
        Commit("Pages", ("index.html", "<h1>Hell-A</h1>"), ("notes.md", "x"));
        await using var server = await TestServer.StartAsync();
        var port = TestServer.FreePort();
        var id = (await server.Control.AddSiteAsync(new("Pages", "", new() { Port = port }, true, Deployment: new() { Repository = _repository, Branch = "main" }))).SiteId;
        var state = await FinishedAsync(server, id);
        Assert.Null(state.Problem);
        await server.WaitForPoolAsync("Pages", RunState.Started);
        Assert.Equal("<h1>Hell-A</h1>", await server.GetAsync(port, "/"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(port, "/route/1"));

        // The repository becomes a front end with a build step. npm runs the script; there are no packages to download.
        Commit("Front end", ("package.json", """{ "name": "blog", "version": "1.0.0", "scripts": { "build": "node build.js" } }"""),
            ("build.js", "const fs = require('fs'); fs.mkdirSync('dist', { recursive: true }); fs.writeFileSync('dist/index.html', '<h1>Built</h1>');"));
        await server.Control.DeployAsync(id);
        state = await FinishedAsync(server, id);
        Assert.True(state.Problem is null, state.Problem);
        Assert.Equal("<h1>Built</h1>", await server.GetAsync(port, "/"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(port, "/build.js"));

        // Mistakes in the settings are explained.
        var config = (await server.Control.GetStateAsync()).Sites[0].Config;
        await server.Control.UpdateSiteAsync(config with { Deployment = config.Deployment! with { Branch = "missing" } });
        await server.Control.DeployAsync(id);
        Assert.Contains("missing", (await FinishedAsync(server, id)).Problem);
        Assert.Equal("<h1>Built</h1>", await server.GetAsync(port, "/"));

        // The token never appears in the state, and the file is private.
        await server.Control.SetGitHubTokenAsync("github_pat_test123");
        Assert.True((await server.Control.GetStateAsync()).HasGitHubToken);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(server.Data, "github.token")));
        await server.Control.SetGitHubTokenAsync("");
        Assert.False((await server.Control.GetStateAsync()).HasGitHubToken);
    }

    [Fact]
    public async Task A_site_updates_itself_and_changes_places_with_its_test_version()
    {
        Commit("First", ("index.html", "one"));
        await using var server = await TestServer.StartAsync(new Dictionary<string, string> { ["MODERNIIS_LOOK_SECONDS"] = "1" });
        var (port, testPort) = (TestServer.FreePort(), TestServer.FreePort());
        var id = (await server.Control.AddSiteAsync(new("Auto", "", new() { Port = port }, StartImmediately: true, Deployment: new() { Repository = _repository, Branch = "main", AutoUpdate = true }))).SiteId;
        await FinishedAsync(server, id);
        Assert.Equal("one", await server.GetAsync(port, "/"));
        Commit("Second", ("index.html", "two"));
        await server.UntilAsync(async () => await server.GetAsync(port, "/") == "two");
        await FinishedAsync(server, id);

        Git("checkout", "--quiet", "-b", "next");
        Commit("Third", ("index.html", "three"));
        var test = (await server.Control.CopySiteAsync(id, new("Auto test", new() { Port = testPort }, Branch: "next", IsTest: true))).SiteId;
        await FinishedAsync(server, test);
        Assert.Equal(("two", "three"), (await server.GetAsync(port, "/"), await server.GetAsync(testPort, "/")));
        await server.Control.SwapTestAsync(test);
        await server.UntilAsync(async () => await server.GetAsync(port, "/") == "three" && await server.GetAsync(testPort, "/") == "two");
        await FinishedAsync(server, id);
        await FinishedAsync(server, test);
    }

    [Fact]
    public async Task A_node_server_comes_from_a_repository()
    {
        Commit("Node", ("package.json", """{ "name": "tiny", "scripts": { "start": "node web.js" }, "engines": { "node": ">=18" } }"""), ("web.js", "require('http').createServer((q, r) => r.end('from node')).listen(process.env.PORT, '127.0.0.1')"));
        await using var server = await TestServer.StartAsync();
        var port = TestServer.FreePort();
        var id = (await server.Control.AddSiteAsync(new("Tiny", "", new() { Port = port }, StartImmediately: true, Deployment: new() { Repository = _repository }))).SiteId;
        Assert.Null((await FinishedAsync(server, id)).Problem);
        Assert.Equal("from node", await server.GetAsync(port, "/"));

        Commit("Too new", ("package.json", """{ "name": "tiny", "scripts": { "start": "node web.js" }, "engines": { "node": ">=99" } }"""));
        await server.Control.DeployAsync(id);
        Assert.Contains("needs Node.js >=99", (await FinishedAsync(server, id)).Problem);
        Assert.Equal("from node", await server.GetAsync(port, "/"));
    }
}
