using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>
/// Keeps one app running. A single loop owns all changes, so start, stop, recycle and crash
/// can never get in each other's way.
/// </summary>
internal sealed class Pool
{
    private enum Command { Start, Stop, Recycle, Sleep }
    /// <param name="Result">The problem of the new version, or null when it runs or does not have to run.</param>
    private sealed record Swap(Func<Task> Change, TaskCompletionSource<string?> Result);
    private enum Outcome { Ready, Failed, Stop, Sleep }

    /// <summary>For requests that the proxy had already assigned to a process, but not handed over yet, when it learned about the change.</summary>
    private static readonly TimeSpan LastRequests = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(16);
    private readonly Supervisor _supervisor;
    private readonly Channel<Command> _commands = Channel.CreateUnbounded<Command>();
    private readonly Queue<DateTimeOffset> _failures = new();
    private readonly List<Task> _retiring = [];
    private Task<Command>? _next;
    private volatile Swap? _swap;
    private ChildProcess? _current;

    public Pool(Supervisor supervisor, PoolConfig config, SiteConfig site)
    {
        _supervisor = supervisor;
        Config = config;
        Site = site;
        Completed = Task.Run(RunAsync);
    }

    public PoolConfig Config { get; private set; }
    public SiteConfig Site { get; private set; }
    public OutputBuffer Output { get; } = new();
    public ErrorGroups Errors { get; } = new();
    public RunState State { get; private set; } = RunState.Stopped;
    public int Port { get; private set; }
    public Task Completed { get; }
    private string? Problem { get; set; }
    private string Source => $"Hank ({Config.Name})";

    /// <summary>Takes effect when the next process starts.</summary>
    public void Update(PoolConfig config, SiteConfig site) => (Config, Site) = (config, site);
    public static int? HttpsPort(SiteConfig site) => site.Bindings.FirstOrDefault(b => b.Protocol == "https")?.Port;

    public void Start() => _commands.Writer.TryWrite(Command.Start);
    public void Stop() => _commands.Writer.TryWrite(Command.Stop);
    public void Recycle() => _commands.Writer.TryWrite(Command.Recycle);
    public void Sleep() => _commands.Writer.TryWrite(Command.Sleep);

    /// <summary>
    /// Changes the files of the app while it does not run. Visitors wait during that time.
    /// Returns why the new version does not start, or null when all is well.
    /// </summary>
    public Task<string?> SwapAsync(Func<Task> change)
    {
        var swap = new Swap(change, new(TaskCreationOptions.RunContinuationsAsynchronously));
        _swap = swap;
        if (!_commands.Writer.TryWrite(Command.Recycle)) swap.Result.TrySetResult("The site was removed.");
        return swap.Result.Task;
    }

    /// <summary>Runs a command in the folder of the site, with its user and its variables. Returns the problem, or null.</summary>
    public async Task<string?> RunCommandAsync(string text, CancellationToken stop)
    {
        var parts = AppLocator.Split(text);
        if (parts.Count == 0) return "The command is empty.";
        var program = AppLocator.FindProgram(parts[0], Site.PhysicalPath);
        if (program is null) return $"The program '{parts[0]}' was not found in the folder of the site or on this machine.";
        var environment = BuildEnvironment(new("", [], new Dictionary<string, string>(), Dotnet.FindRoot() ?? ""), 0);
        foreach (var name in new[] { "URLS", "ASPNETCORE_URLS", "PORT" }) environment.Remove(name);
        var process = ChildProcess.StartApp(Site.PhysicalPath, new(program, parts[1..], new Dictionary<string, string>(), ""), environment, _supervisor.Accounts.Of(Config));
        string? last = null;
        var reading = process.Capture((isError, line) => { Output.Add(isError, line); if (line.Trim() != "") last = line.Trim(); });
        using (stop.Register(process.Kill))
        {
            var code = await process.Exited;
            await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5), CancellationToken.None));
            stop.ThrowIfCancellationRequested();
            return code == 0 ? null : $"The command stopped with exit code {code}. {last}";
        }
    }

    public Task CloseAsync() { _commands.Writer.TryComplete(); return Completed; }

    public PoolState Describe()
    {
        var process = _current;
        int failures;
        lock (_failures) failures = _failures.Count;
        var (name, memory) = process?.Look() ?? ("", 0);
        return new(Config, Site.Name, _supervisor.Accounts.TitleFor(Config), State, process?.Pid, memory, process?.StartedAt, failures, Problem) { ProcessName = name, Others = process?.Others ?? [] };
    }

    /// <inheritdoc cref="ChildProcess.Measure"/>
    public double Measure(IReadOnlyList<Member> all) => _current?.Measure(all) ?? 0;

    private async Task RunAsync()
    {
        while (true)
        {
            var command = await NextAsync();
            _next = null;
            if (command == Command.Stop) { Set(RunState.Stopped, null); if (_commands.Reader.Completion.IsCompleted) break; }
            else if (command == Command.Start || State == RunState.Failed || (_swap is not null && Config.AutoStart)) await KeepRunningAsync();
            // Not running, and nothing to start: only the files change.
            if (await ChangeFilesAsync() is { } swap) swap.Result.TrySetResult(null);
        }
        if (Interlocked.Exchange(ref _swap, null) is { } late) late.Result.TrySetResult("The site was removed.");
        await Task.WhenAll(_retiring);
    }

    /// <summary>The next command. A closed pool keeps answering Stop.</summary>
    private Task<Command> NextAsync()
    {
        return _next ??= Read();
        async Task<Command> Read() => await _commands.Reader.WaitToReadAsync() && _commands.Reader.TryRead(out var command) ? command : Command.Stop;
    }

    /// <summary>Returns when the pool is stopped, by a user or by rapid-fail protection.</summary>
    private async Task KeepRunningAsync()
    {
        lock (_failures) _failures.Clear();
        Problem = null;
        var asleep = false;
        try
        {
            while (true)
            {
                Set(RunState.Starting, Problem);
                var outcome = await LaunchAsync();
                if (outcome == Outcome.Ready)
                {
                    Set(RunState.Started, null);
                    _supervisor.Events.Info(Source, $"Started '{Site.Name}' as process {_current!.Pid}.");
                    outcome = await WatchAsync();
                }
                if (outcome is Outcome.Stop or Outcome.Sleep) { asleep = outcome == Outcome.Sleep; return; }
                if (RegisterFailure() is not { } delay)
                {
                    _supervisor.Events.Error(Source, $"Stopped by rapid-fail protection after {Config.RapidFailMaxFailures} failures within {Config.RapidFailMinutes} minutes. Last problem: {Problem}");
                    Set(RunState.Failed, Problem);
                    return;
                }
                Set(RunState.Starting, Problem);
                if (!await DelayAsync(delay)) return;
            }
        }
        finally
        {
            if (State != RunState.Failed)
            {
                if (_current is { } process)
                {
                    Set(asleep ? RunState.Sleeping : RunState.Stopping, null);
                    if (asleep) { await _supervisor.PublishAsync(); await Task.Delay(LastRequests); } // from here on the proxy keeps visitors until the app is back
                    await process.StopAsync(TimeSpan.FromSeconds(Config.ShutdownTimeLimitSeconds));
                    _current = null;
                }
                Set(asleep ? RunState.Sleeping : RunState.Stopped, null);
                _supervisor.Events.Info(Source, asleep ? $"Nobody visited '{Site.Name}' for {Config.IdleMinutes} minutes, so it sleeps until the next visitor." : "Stopped.");
            }
        }
    }

    /// <summary>Runs until the app fails or a stop is asked for. Recycles along the way.</summary>
    private async Task<Outcome> WatchAsync()
    {
        while (true)
        {
            var process = _current!;
            if (await Task.WhenAny(process.Exited, NextAsync()) == process.Exited)
            {
                _current = null;
                Fail(process, $"The app stopped unexpectedly with exit code {await process.Exited}.");
                return Outcome.Failed;
            }
            var command = await NextAsync();
            _next = null;
            if (command == Command.Stop) return Outcome.Stop;
            if (command == Command.Sleep) return Outcome.Sleep;
            if (command != Command.Recycle) continue;

            if (_swap is null) _supervisor.Events.Info(Source, "Recycling: starting a new process next to the old one.");
            var outcome = await LaunchAsync();
            if (outcome == Outcome.Stop) return Outcome.Stop;
            if (outcome == Outcome.Failed)
            {
                if (process.Exited.IsCompleted) { _current = null; return Outcome.Failed; }
                _supervisor.Events.Error(Source, "Recycling failed, so the old process keeps running. " + Problem);
                continue;
            }
            if (State == RunState.Started) Problem = null; else Set(RunState.Started, null);
            _supervisor.Events.Info(Source, $"Recycled: process {_current!.Pid} replaces {process.Pid}.");
            _retiring.RemoveAll(t => t.IsCompleted);
            _retiring.Add(RetireAsync(process, _supervisor.PublishAsync()));
        }
    }

    private async Task RetireAsync(ChildProcess old, Task switched)
    {
        await switched;
        await Task.Delay(LastRequests); // then no new requests arrive any more, and the app finishes the ones it has
        await old.StopAsync(TimeSpan.FromSeconds(Config.ShutdownTimeLimitSeconds));
    }

    /// <summary>Carries out a waiting change of files. The caller reports how the app starts afterwards.</summary>
    private async Task<Swap?> ChangeFilesAsync()
    {
        if (Interlocked.Exchange(ref _swap, null) is not { } swap) return null;
        if (_current is { } old)
        {
            State = RunState.Starting; // the proxy holds new requests until the new version answers
            await _supervisor.PublishAsync();
            await Task.Delay(LastRequests);
            await old.StopAsync(TimeSpan.FromSeconds(Config.ShutdownTimeLimitSeconds));
        }
        await Task.WhenAll(_retiring); // an even older process may still use the files
        try { await swap.Change(); return swap; }
        catch (Exception e) { swap.Result.TrySetException(e); return null; }
    }

    /// <summary>Starts a process and makes it the current one as soon as it answers.</summary>
    private async Task<Outcome> LaunchAsync()
    {
        var swap = await ChangeFilesAsync();
        var outcome = await LaunchProcessAsync();
        swap?.Result.TrySetResult(outcome == Outcome.Failed ? Problem ?? "The app does not start." : null);
        return outcome;
    }

    private async Task<Outcome> LaunchProcessAsync()
    {
        ChildProcess process;
        int port;
        try
        {
            var command = AppLocator.Find(Site, Config);
            port = FreePort();
            command = command with { Arguments = [.. command.Arguments.Select(a => a.Replace("{port}", port.ToString()))] };
            process = ChildProcess.StartSite(Config.Name, Site.PhysicalPath, command, BuildEnvironment(command, port), _supervisor.Accounts.Of(Config));
        }
        catch (Exception e)
        {
            Problem = e.Message;
            _supervisor.Events.Error(Source, Problem);
            return Outcome.Failed;
        }
        _ = process.Capture((isError, line) => { Output.Add(isError, line); Errors.Add(line); });

        var deadline = DateTimeOffset.Now.AddSeconds(Config.StartupTimeLimitSeconds);
        while (true)
        {
            if (process.Exited.IsCompleted)
            {
                Fail(process, $"The app stopped with exit code {process.Exited.Result} before it was ready.");
                return Outcome.Failed;
            }
            if (await AcceptsConnectionsAsync(port) && !process.Exited.IsCompleted)
            {
                _current = process;
                Port = port;
                return Outcome.Ready;
            }
            if (DateTimeOffset.Now > deadline)
            {
                process.Kill();
                await process.Exited;
                Fail(process, $"The app did not answer on its assigned port within {Config.StartupTimeLimitSeconds} seconds."
                    + (AppLocator.HasFixedEndpoint(Site.PhysicalPath) ? " Remove Kestrel:Endpoints from its appsettings.json, because that overrides the port Modern IIS assigns." : ""));
                return Outcome.Failed;
            }
            var next = NextAsync();
            if (await Task.WhenAny(next, process.Exited, Task.Delay(50)) == next)
            {
                var command = await next;
                _next = null;
                if (command == Command.Stop)
                {
                    process.Kill();
                    await process.Exited;
                    return Outcome.Stop;
                }
                if (command == Command.Recycle)
                {
                    // The folder or settings changed while starting: begin again with the new ones.
                    process.Kill();
                    await process.Exited;
                    return await LaunchAsync();
                }
            }
        }
    }

    private void Fail(ChildProcess process, string message)
    {
        var detail = Output.LastError(process.StartedAt);
        Problem = detail is null ? message : $"{message} {detail}";
        _supervisor.Events.Error(Source, Problem);
    }

    /// <summary>How long to wait before the next try, or null when there were too many failures.</summary>
    private TimeSpan? RegisterFailure()
    {
        lock (_failures)
        {
            var now = DateTimeOffset.Now;
            _failures.Enqueue(now);
            while (_failures.Peek() < now.AddMinutes(-Config.RapidFailMinutes)) _failures.Dequeue();
            if (_failures.Count >= Config.RapidFailMaxFailures) return null;
            // The first restart is immediate, then 1, 2, 4... seconds.
            return _failures.Count == 1 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(MaxDelay.TotalSeconds, Math.Pow(2, _failures.Count - 2)));
        }
    }

    /// <summary>Returns false when a stop is asked for. A start or recycle ends the wait early.</summary>
    private async Task<bool> DelayAsync(TimeSpan delay)
    {
        var next = NextAsync();
        if (await Task.WhenAny(Task.Delay(delay), next) != next) return true;
        _next = null;
        return await next != Command.Stop;
    }

    private void Set(RunState state, string? problem)
    {
        State = state;
        Problem = problem;
        _ = _supervisor.PublishAsync();
    }

    private Dictionary<string, string> BuildEnvironment(AppCommand command, int port)
    {
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        // With an own account, Hank starts from the variables of that account.
        if (OperatingSystem.IsWindows() && _supervisor.Accounts.Of(Config) is null)
        {
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables()) environment[(string)entry.Key] = (string?)entry.Value ?? "";
            foreach (var name in environment.Keys.Where(k => k.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase) || k.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase)).ToList()) environment.Remove(name);
        }
        else if (!OperatingSystem.IsWindows())
        {
            // A private home folder keeps things like login cookie keys across restarts.
            var home = _supervisor.PrepareProfile(Config.Name);
            environment["HOME"] = home;
            environment["PATH"] = "/usr/local/sbin:/usr/local/bin:/usr/sbin:/usr/bin:/sbin:/bin";
            environment["LANG"] = Environment.GetEnvironmentVariable("LANG") ?? "C.UTF-8";
        }
        foreach (var (key, value) in command.Environment) environment[key] = value;
        foreach (var (key, value) in Config.Environment) environment[key] = value;
        environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        // A line "Urls" in appsettings.json goes before ASPNETCORE_URLS, and this goes before that line.
        environment["URLS"] = $"http://127.0.0.1:{port}";
        if (command.DotnetRoot != "") if (port != 0) environment["DOTNET_ROOT"] = command.DotnetRoot; else environment.TryAdd("DOTNET_ROOT", command.DotnetRoot); // the version that was chosen for this app
        environment["PORT"] = port.ToString(); // what Node.js and Python apps look at
        // For apps that call UseHttpsRedirection themselves.
        if (HttpsPort(Site) is { } https) environment.TryAdd("ASPNETCORE_HTTPS_PORT", https.ToString());
        environment.TryAdd("ASPNETCORE_FORWARDEDHEADERS_ENABLED", "true");
        return environment;
    }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<bool> AcceptsConnectionsAsync(int port)
    {
        using var client = new TcpClient();
        using var limit = new CancellationTokenSource(500);
        try { await client.ConnectAsync(IPAddress.Loopback, port, limit.Token); return true; }
        catch (Exception e) when (e is SocketException or OperationCanceledException) { return false; }
    }
}
