using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>
/// Builds sites from their repository and puts them in use. The old version keeps running during the build, and comes
/// back when the new one does not start. The work itself is done by Ashby, under restricted accounts.
/// </summary>
internal sealed class Deployer(Supervisor supervisor, Locations locations)
{
    private const int KeptVersions = 5, KeptRecords = 50;
    private static readonly TimeSpan TimeLimit = TimeSpan.FromMinutes(30);

    /// <param name="Kind">What Ashby found: app, static or spa. Spa is static, with front-end routes.</param>
    /// <param name="Subfolder">The part of the build result that is served.</param>
    private sealed record Record(string Id, DateTimeOffset Time, string Commit, string Message, string? Problem, string Kind = "", string Subfolder = "");
    private sealed record History(string? Current, IReadOnlyList<Record> Records);
    private sealed class Job
    {
        public required CancellationTokenSource Cancel { get; init; }
        public string Step { get; set; } = "Waiting for another update";
        public Task Done { get; set; } = Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<string, Job> _jobs = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, History> _histories = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _one = new(1); // builds are heavy, and they share an account

    // ---- What the GUI sees ----

    public DeploymentState Describe(string folder)
    {
        var history = HistoryOf(folder);
        var step = _jobs.GetValueOrDefault(folder)?.Step;
        return new(step, history.Records.Where(r => r.Id == history.Current).Select(r => Item(folder, history, r)).FirstOrDefault(), step is null ? history.Records.FirstOrDefault()?.Problem : null);
    }

    public DeploymentItem[] List(string folder) { var history = HistoryOf(folder); return [.. history.Records.Select(r => Item(folder, history, r))]; }

    private DeploymentItem Item(string folder, History history, Record r) => new(r.Id, r.Time, r.Commit, r.Message, r.Problem, r.Id != history.Current && r.Kind != "" && Directory.Exists(Release(folder, r.Id)));

    public string[] Log(string folder, string id)
    {
        // The id becomes part of a file name.
        if (id == "latest") id = Directory.Exists(Home(folder)) ? Path.GetFileNameWithoutExtension(Directory.GetFiles(Home(folder), "*.log").Max()) ?? "" : "";
        var file = Path.Combine(Home(folder), id + ".log");
        if (id == "" || id.Any(c => !char.IsAsciiDigit(c) && c != '-') || !File.Exists(file)) return [];
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(5000)];
    }

    private string Home(string folder) => locations.Deployments(folder);
    private string Work(string folder) => Path.Combine(Home(folder), "work");
    private string Release(string folder, string id) => Path.Combine(Work(folder), "releases", id);

    // ---- Starting and stopping ----

    public void Update(SiteConfig site) => Begin(site, (log, token) => UpdateAsync(site, log, token));

    public void Restore(SiteConfig site, string id)
    {
        var folder = site.Deployment!.Folder;
        if (HistoryOf(folder).Records.FirstOrDefault(r => r.Id == id) is not { Kind: not "" } record || !Directory.Exists(Release(folder, id))) throw new ConfigException("This version is no longer available.");
        Begin(site, async (log, token) =>
        {
            log($"Going back to {record.Commit} {record.Message}");
            await InstallAsync(site, record with { Problem = null }, log, token);
        });
    }

    public bool IsBusy(SiteConfig site) => _jobs.ContainsKey(site.Deployment!.Folder);

    /// <summary>Whether the repository has a version that was not tried yet. A version that failed is not tried again, and one that was put back stays.</summary>
    public async Task<bool> HasNewerAsync(SiteConfig site, CancellationToken stop)
    {
        var (folder, source) = (site.Deployment!.Folder, site.Deployment);
        if (IsBusy(site)) return false;
        if (HistoryOf(folder).Records.FirstOrDefault() is not { Commit: not "" } last || !Directory.Exists(Work(folder))) return true;
        var newest = "";
        await AshbyAsync(["newest", source.Repository, source.Branch], Work(folder), supervisor.Accounts.Build, GitEnvironment(source.Repository), _ => { }, (kind, value) => { if (kind == "NEWEST") newest = value; }, stop);
        return newest != "" && !newest.StartsWith(last.Commit, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What would go wrong with a site from this repository: no access, no such branch, or a tool that is not installed.</summary>
    public async Task<CheckItem[]> LookAsync(DeploymentConfig source)
    {
        // Not a name that a site can get, and not one that says anything: it is gone again in a moment.
        var folder = Path.Combine(Home(".look"), NewId());
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        List<CheckItem> items = [];
        try
        {
            PrepareBuildFolder(folder);
            await AshbyAsync(["look", source.Repository, source.Branch, source.Project, folder], folder, supervisor.Accounts.Build, GitEnvironment(source.Repository), _ => { },
                (kind, value) => { if (kind == "MISSING") lock (items) items.Add(new(CheckLevel.Problem, "Tools", value, "github#needs")); }, limit.Token);
        }
        catch (DeploymentException e) { items.Add(new(CheckLevel.Problem, "Repository", e.Message, "github#token")); }
        catch (OperationCanceledException) { items.Add(new(CheckLevel.Warning, "Repository", "It took too long to look into the repository, so it was not checked.", "github")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { items.Add(new(CheckLevel.Warning, "Repository", "It was not checked: " + e.Message, "github")); }
        finally { Remove(folder); }
        return [.. items];
    }

    private static void Remove(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            // Git makes its files read-only, and Windows does not delete those. Links are left alone: a build account made them.
            if (OperatingSystem.IsWindows()) foreach (var file in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Begin(SiteConfig site, Func<Action<string>, CancellationToken, Task> work)
    {
        var folder = site.Deployment!.Folder;
        var job = new Job { Cancel = new CancellationTokenSource() };
        if (!_jobs.TryAdd(folder, job)) throw new ConfigException($"Site '{site.Name}' is already being updated.");
        job.Done = Task.Run(async () =>
        {
            try
            {
                await _one.WaitAsync(job.Cancel.Token);
                try
                {
                    job.Cancel.CancelAfter(TimeLimit);
                    PrepareFolders(site);
                    foreach (var old in Directory.GetFiles(Home(folder), "*.log").OrderDescending().Skip(KeptRecords)) File.Delete(old);
                    await using var file = new StreamWriter(new FileStream(Path.Combine(Home(folder), NewId() + ".log"), FileMode.Create, FileAccess.Write, FileShare.Read | FileShare.Delete)) { AutoFlush = true, NewLine = "\n" };
                    void Log(string line) { lock (file) file.WriteLine($"{DateTime.Now:HH:mm:ss} {line}"); }
                    try { await work(Log, job.Cancel.Token); }
                    catch (Exception e) when (e is DeploymentException or IOException or UnauthorizedAccessException) { Log(e.Message); throw; }
                }
                finally { _one.Release(); }
            }
            catch (OperationCanceledException) { supervisor.Events.Warn(Source(site), $"The update was cancelled, or it took longer than {TimeLimit.TotalMinutes} minutes."); }
            catch (Exception e) { supervisor.Events.Error(Source(site), e.Message); }
            finally { _jobs.TryRemove(folder, out _); }
        });
    }

    public void Cancel(string folder) => _jobs.GetValueOrDefault(folder)?.Cancel.Cancel();

    public async Task StopAsync()
    {
        var jobs = _jobs.Values.ToList();
        foreach (var job in jobs) job.Cancel.Cancel();
        await Task.WhenAll(jobs.Select(j => j.Done));
    }

    private static string Source(SiteConfig site) => $"Ashby ({site.Name})";
    private static string NewId() => DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff");
    private void Step(string folder, string step) { if (_jobs.TryGetValue(folder, out var job)) job.Step = step; }

    // ---- The work ----

    private async Task UpdateAsync(SiteConfig site, Action<string> log, CancellationToken token)
    {
        var (folder, source, account) = (site.Deployment!.Folder, site.Deployment, supervisor.Accounts.Build);
        var record = new Record(NewId(), DateTimeOffset.Now, "", "", null);
        var checkout = Path.Combine(Work(folder), "source");
        try
        {
            Step(folder, "Getting the newest version");
            await AshbyAsync(["fetch", source.Repository, source.Branch, checkout], Work(folder), account, GitEnvironment(source.Repository), log, (kind, value) =>
            {
                if (kind == "COMMIT") record = record with { Commit = value.Split(' ')[0], Message = value.Contains(' ') ? value[(value.IndexOf(' ') + 1)..] : "" };
            }, token);
            supervisor.Events.Info(Source(site), $"Building {record.Commit}: {record.Message}");
            Step(folder, "Building " + record.Commit);
            // Without the token: the build runs code from the repository and its packages.
            await AshbyAsync(["build", checkout, source.Project, Release(folder, record.Id)], Work(folder), account, BuildEnvironment(), log, (kind, value) =>
            {
                if (kind == "TYPE") record = record with { Kind = value.Split(' ')[0], Subfolder = value.Split(' ') is [_, var sub] ? sub : "" };
            }, token);
            if (record.Kind is not ("app" or "static" or "spa" or "node" or "python") || record.Subfolder is not ("" or "wwwroot")) throw new DeploymentException("The build gave no usable result.");
        }
        catch (DeploymentException e)
        {
            Remember(folder, record with { Problem = e.Message, Kind = "" }, inUse: false);
            throw;
        }
        await InstallAsync(site, record, log, token);
    }

    private async Task InstallAsync(SiteConfig site, Record record, Action<string> log, CancellationToken token)
    {
        var folder = site.Deployment!.Folder;
        var history = HistoryOf(folder);
        var previous = history.Records.FirstOrDefault(r => r.Id == history.Current && r.Id != record.Id && Directory.Exists(Release(folder, r.Id)));
        token.ThrowIfCancellationRequested(); // from here on it is finished, one way or the other
        Step(folder, "Installing " + record.Commit);
        var problem = await PutInUseAsync(record);
        if (problem is null)
        {
            Remember(folder, record, inUse: true);
            log("Done.");
            supervisor.Events.Info(Source(site), $"Version {record.Commit} is in use.");
            return;
        }

        if (previous is null)
        {
            Remember(folder, record with { Problem = problem }, inUse: true);
            throw new DeploymentException(problem);
        }
        log(problem);
        log($"Putting back {previous.Commit}.");
        Step(folder, "Putting back " + previous.Commit);
        var second = await PutInUseAsync(previous);
        problem = $"Version {record.Commit} does not start. " + (second is null ? $"Version {previous.Commit} is in use again. " : $"The previous version does not start either: {second} ") + problem;
        Remember(folder, record with { Problem = problem }, inUse: false);
        throw new DeploymentException(problem);

        async Task<string?> PutInUseAsync(Record version)
        {
            var parent = locations.Site(folder);
            try
            {
                return await supervisor.SwapAsync(site.Id, version.Kind, () => AshbyAsync(["install", Path.Combine(Release(folder, version.Id), version.Subfolder), Path.Combine(parent, "www"), Path.Combine(parent, "installed.json")],
                    parent, supervisor.Accounts.For(site.ApplicationPool), BuildEnvironment(), log, (_, _) => { }, CancellationToken.None));
            }
            catch (Exception e) when (e is DeploymentException or IOException or UnauthorizedAccessException) { return e.Message; }
        }
    }

    private async Task AshbyAsync(string[] arguments, string directory, Account? account, Dictionary<string, string> environment, Action<string> log, Action<string, string> onResult, CancellationToken token)
    {
        string? error = null, last = null;
        var process = ChildProcess.StartTask("Ashby", directory, arguments, environment, account);
        var reading = process.Capture((_, line) =>
        {
            if (!line.StartsWith("ASHBY-", StringComparison.Ordinal) || line.IndexOf(' ') is var space && space < 0) { log(line); last = line; return; }
            var (kind, value) = (line[6..space], line[(space + 1)..]);
            if (kind == "ERROR") error = value; else onResult(kind, value);
        });
        using (token.Register(process.Kill))
        {
            var code = await process.Exited;
            await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
            token.ThrowIfCancellationRequested();
            if (code != 0) throw new DeploymentException(Explain(error ?? last ?? $"The step '{arguments[0]}' stopped with exit code {code}."));
        }
    }

    private string Explain(string error)
    {
        string[] signs = ["could not read Username", "Authentication failed", "Repository not found", "terminal prompts disabled", "returned error: 403", "returned error: 401", "/' not found"];
        return signs.Any(s => error.Contains(s, StringComparison.OrdinalIgnoreCase))
            ? "The repository does not exist, or it is private. " + (HasToken ? "The token under GitHub Access on the server page does not let this server read it, or it has expired. " : "For a private repository, set a token with GitHub Access on the server page. ") + error : error;
    }

    // ---- Accounts and environment ----

    private void PrepareFolders(SiteConfig site)
    {
        var folder = site.Deployment!.Folder;
        var (build, app) = (supervisor.Accounts.Build, supervisor.Accounts.For(site.ApplicationPool));
        Create(Path.GetDirectoryName(Home(folder))!, Owner | Enter);
        Create(Home(folder), Owner | Enter);
        // Karen's own files stay out of the folder that a build can write to.
        Create(Path.Combine(Home(folder), "work"), Owner | Enter, build?.Uid, build?.Gid);
        Create(Path.Combine(Work(folder), "source"), Owner, build?.Uid, build?.Gid);
        Create(Path.Combine(Work(folder), "releases"), Owner | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, build?.Uid, app?.Gid);
        Create(Path.GetDirectoryName(locations.Site(folder))!, Owner | Enter);
        Create(locations.Site(folder), Owner, app?.Uid, app?.Gid);
        if (OperatingSystem.IsWindows() && build is not null && app is not null)
        {
            // The folders above only let administrators and the server in.
            foreach (var above in new[] { Path.GetDirectoryName(Home(folder))!, Home(folder), Path.GetDirectoryName(locations.Site(folder))! }) InstalledService.Show(above);
            InstalledService.GiveAccess(Work(folder), new(build.Identity), write: true);
            InstalledService.GiveAccess(Path.Combine(Work(folder), "releases"), new(app.Identity), write: false);
            InstalledService.GiveAccess(locations.Site(folder), new(app.Identity), write: true);
        }
        PrepareBuildProfile();
    }

    private const UnixFileMode Owner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, Enter = UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>A folder for one job of the build account.</summary>
    private void PrepareBuildFolder(string folder)
    {
        var build = supervisor.Accounts.Build;
        var above = Path.GetDirectoryName(folder)!;
        Create(Path.GetDirectoryName(above)!, Owner | Enter);
        Create(above, Owner | Enter);
        foreach (var old in Directory.GetDirectories(above).Where(d => Directory.GetCreationTimeUtc(d) < DateTime.UtcNow.AddHours(-1))) Remove(old); // left behind when the server stopped
        Create(folder, Owner, build?.Uid, build?.Gid);
        if (OperatingSystem.IsWindows() && build is not null)
        {
            foreach (var shown in new[] { Path.GetDirectoryName(above)!, above }) InstalledService.Show(shown);
            InstalledService.GiveAccess(folder, new(build.Identity), write: true);
        }
        PrepareBuildProfile();
    }

    private void PrepareBuildProfile()
    {
        var build = supervisor.Accounts.Build;
        if (build is null || Directory.Exists(locations.BuildProfile)) return;
        Create(locations.BuildProfile, Owner);
        // This account owns nothing but its checkouts, and an administrator chose where they come from.
        var settings = Path.Combine(locations.BuildProfile, ".gitconfig");
        File.WriteAllText(settings, "[safe]\n\tdirectory = *\n");
        if (OperatingSystem.IsWindows()) { InstalledService.GiveAccess(locations.BuildProfile, new(build.Identity), write: false); return; }
        Accounts.GiveTo(settings, build.Uid, build.Gid);
        Accounts.GiveTo(locations.BuildProfile, build.Uid, build.Gid);
    }

    private static void Create(string path, UnixFileMode mode, uint? uid = null, uint? gid = null)
    {
        if (Directory.Exists(path)) return;
        Directory.CreateDirectory(path);
        if (OperatingSystem.IsWindows()) return;
        if (uid is not null) Accounts.GiveTo(path, uid, gid);
        File.SetUnixFileMode(path, mode);
    }

    private Dictionary<string, string> BuildEnvironment()
    {
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var mine = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string?)e.Value ?? "");
        if (supervisor.Accounts.Build is null)
        {
            // The build runs as the user who started Karen, with the tools and logins of that user.
            foreach (var (key, value) in mine) if (!new[] { "ASPNETCORE_", "DOTNET_", "MSBUILD", "MODERNIIS_" }.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase))) environment[key] = value;
        }
        if (OperatingSystem.IsWindows())
        {
            // Windows gives a service the search path from when the machine started, without tools that were installed later.
            environment["PATH"] = string.Join(';', new[] { Environment.GetEnvironmentVariable("PATH") ?? "" }.Concat(new[] { @"Git\cmd", "nodejs" }.Select(t => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), t)).Where(Directory.Exists)));
        }
        else if (supervisor.Accounts.Build is not null)
        {
            environment["HOME"] = locations.BuildProfile;
            environment["PATH"] = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";
            environment["LANG"] = "C.UTF-8";
            foreach (var name in new[] { "HTTPS_PROXY", "HTTP_PROXY", "NO_PROXY", "https_proxy", "http_proxy", "no_proxy", "SSL_CERT_FILE" }) if (mine.TryGetValue(name, out var value)) environment[name] = value;
        }
        environment["DOTNET_ROOT"] = ChildProcess.OwnRuntime;
        environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = environment["DOTNET_NOLOGO"] = environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        environment["CI"] = "true"; // tools then never ask questions
        if ((Dotnet.Roots().FirstOrDefault(r => Directory.Exists(Path.Combine(r, "sdk"))) ?? Dotnet.FindRoot()) is { } root) environment["ASHBY_DOTNET"] = Dotnet.Executable(root);
        return environment;
    }

    private Dictionary<string, string> GitEnvironment(string repository)
    {
        var environment = BuildEnvironment();
        environment["GIT_TERMINAL_PROMPT"] = "0";
        environment["GCM_INTERACTIVE"] = "never";
        List<(string Key, string Value)> settings = [("core.longpaths", "true")];
        if (OperatingSystem.IsWindows() && supervisor.Accounts.Build is not null) environment["GIT_CONFIG_GLOBAL"] = Path.Combine(locations.BuildProfile, ".gitconfig");
        // In the environment and not on the command line, which every user of the machine can read.
        if (repository.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase) && Token is { } token)
            settings.AddRange([("credential.helper", ""), ("http.https://github.com/.extraheader", "Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("x-access-token:" + token)))]);
        environment["GIT_CONFIG_COUNT"] = settings.Count.ToString();
        for (var i = 0; i < settings.Count; i++) (environment[$"GIT_CONFIG_KEY_{i}"], environment[$"GIT_CONFIG_VALUE_{i}"]) = settings[i];
        return environment;
    }

    private string? Token => File.Exists(locations.GitHubToken) ? File.ReadAllText(locations.GitHubToken) : null;
    public bool HasToken => File.Exists(locations.GitHubToken);

    public void SetToken(string token)
    {
        token = token.Trim();
        if (token == "") { File.Delete(locations.GitHubToken); supervisor.Events.Info("Ashby", "Removed the GitHub token."); return; }
        if (token.Length > 500 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.'))) throw new ConfigException("This is not a GitHub token.");
        ConfigStore.WriteSafely(locations.GitHubToken, token);
        supervisor.Events.Info("Ashby", "Saved the GitHub token.");
    }

    // ---- History ----

    private History HistoryOf(string folder) => _histories.GetOrAdd(folder, f =>
    {
        try { return JsonSerializer.Deserialize<History>(File.ReadAllText(Path.Combine(Home(f), "history.json")), ConfigStore.Json) ?? new(null, []); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(null, []); }
    });

    private void Remember(string folder, Record record, bool inUse)
    {
        var old = HistoryOf(folder);
        var current = inUse ? record.Id : old.Current;
        // Going back to an earlier version changes nothing about when it was made.
        List<Record> records = old.Records.Any(r => r.Id == record.Id) ? [.. old.Records.Select(r => r.Id == record.Id ? record : r)] : [record, .. old.Records];
        var next = new History(current, [.. records.Take(KeptRecords)]);
        ConfigStore.WriteSafely(Path.Combine(Home(folder), "history.json"), JsonSerializer.Serialize(next, ConfigStore.Json));
        _histories[folder] = next;

        var releases = Path.Combine(Work(folder), "releases");
        var keep = next.Records.Where(r => r.Kind != "" && (r.Id == current || r.Problem is null)).OrderByDescending(r => r.Id == current).ThenByDescending(r => r.Id).Take(KeptVersions).Select(r => r.Id).ToHashSet();
        foreach (var release in Directory.GetDirectories(releases).Where(d => !keep.Contains(Path.GetFileName(d))))
            try { Directory.Delete(release, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

internal sealed class DeploymentException(string message) : Exception(message);
