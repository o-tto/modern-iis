using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>
/// Starts processes from one thread that lives as long as Karen. Linux ties "die with the parent"
/// to the starting thread, so starting from a thread pool thread would kill apps at random.
/// </summary>
internal static class Launcher
{
    private static readonly BlockingCollection<Action> Work = [];

    static Launcher() => new Thread(() => { foreach (var action in Work.GetConsumingEnumerable()) action(); }) { IsBackground = true, Name = "Launcher" }.Start();

    public static Process Start(ProcessStartInfo info)
    {
        var result = new TaskCompletionSource<Process>(TaskCreationOptions.RunContinuationsAsynchronously);
        Work.Add(() => { try { result.SetResult(Process.Start(info)!); } catch (Exception e) { result.SetException(e); } });
        return result.Task.GetAwaiter().GetResult();
    }
}

/// <summary>A process started through Hank, or on Windows for the proxy directly.</summary>
internal sealed class ChildProcess
{
    private const int MaxLineLength = 8192;
    private readonly Process _process;
    private readonly bool _viaHank;
    private readonly Usage _usage;
    private long? _job;

    private ChildProcess(Process process, bool viaHank)
    {
        _process = process;
        _viaHank = viaHank;
        Pid = process.Id;
        _usage = new(process.Id);
        Exited = WaitAsync();
    }

    public int Pid { get; private set; }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    /// <summary>Completes with the exit code, after everything the process left behind is cleaned up.</summary>
    public Task<int> Exited { get; }
    public StreamWriter Input => _process.StandardInput;
    public StreamReader Output => _process.StandardOutput;

    public static string Sibling(string name) => Path.Combine(AppContext.BaseDirectory, "ModernIIS." + name + (OperatingSystem.IsWindows() ? ".exe" : ""));
    public static string OwnRuntime => Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

    /// <summary>The process of a site, which carries the name of its application pool.</summary>
    public static ChildProcess StartSite(string pool, string directory, AppCommand command, IReadOnlyDictionary<string, string> environment, Account? account)
    {
        var (host, named) = (ProgramNames.Host(pool), ProgramNames.Name(command, pool));
        try { return Start(named, host); }
        catch (System.ComponentModel.Win32Exception) when (host != Sibling("Hank")) { ProgramNames.GiveUp(); return Start(command, Sibling("Hank")); }

        ChildProcess Start(AppCommand app, string hank) => new(Launcher.Start(ThroughHank(app.Title ?? ProgramNames.For(pool), directory, app.Program, app.Arguments, environment, account, netBind: false, hank: hank)), viaHank: true);
    }

    /// <summary>Another program that helps a site, under its own name.</summary>
    public static ChildProcess StartApp(string directory, AppCommand command, IReadOnlyDictionary<string, string> environment, Account? account) =>
        new(Launcher.Start(ThroughHank(command.Program, directory, command.Program, command.Arguments, environment, account, netBind: false)), viaHank: true);

    /// <summary>One of our own programs that does a single job and stops.</summary>
    public static ChildProcess StartTask(string program, string directory, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, Account? account) =>
        new(Launcher.Start(ThroughHank("ModernIIS." + program, directory, Sibling(program), arguments, environment, account, netBind: false)), viaHank: true);

    public static ChildProcess StartProxy(Account? account)
    {
        var environment = new Dictionary<string, string> { ["DOTNET_ROOT"] = OwnRuntime, ["DOTNET_EnableDiagnostics"] = "0" };
        // Which issuers this computer trusts, when somebody has changed that.
        foreach (var name in new[] { "SSL_CERT_FILE", "SSL_CERT_DIR" }) if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) environment[name] = value;
        if (!OperatingSystem.IsWindows()) return new(Launcher.Start(ThroughHank("ModernIIS.Runkle", "/", Sibling("Runkle"), [], environment, account, netBind: account is not null)), viaHank: true);
        // Hank only switches the account here: the proxy keeps talking to Karen itself.
        if (account is not null) return new(Launcher.Start(ThroughHank("ModernIIS.Runkle", AppContext.BaseDirectory, Sibling("Runkle"), [], environment, account, netBind: false, ownInput: true)), viaHank: false);
        var start = Redirected(new ProcessStartInfo(Sibling("Runkle")));
        foreach (var (key, value) in environment) start.Environment[key] = value;
        return new(Launcher.Start(start), viaHank: false);
    }

    private static ProcessStartInfo ThroughHank(string name, string directory, string program, IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string> environment, Account? account, bool netBind, bool ownInput = false, string? hank = null)
    {
        List<string> options = ["--name", name, "--parent", Environment.ProcessId.ToString(), "--dir", directory];
        if (account is not null && OperatingSystem.IsWindows()) options.AddRange(["--account", account.Title]);
        else if (account is not null) options.AddRange(["--uid", account.Uid.ToString(), "--gid", account.Gid.ToString(), .. account.Shared is { } shared ? new[] { "--group", shared.ToString() } : []]);
        if (netBind) options.Add("--net-bind");
        if (ownInput) options.Add("--own-input");
        var start = Redirected(new ProcessStartInfo(hank ?? Sibling("Hank"), [.. options, "--", program, .. arguments]));
        if (!OperatingSystem.IsWindows()) start.Environment.Clear();
        start.Environment["DOTNET_ROOT"] = OwnRuntime;
        start.Environment["HANK_ACCOUNT"] = account?.Name ?? Environment.UserName;
        foreach (var (key, value) in environment) start.Environment["HANK_ENV_" + key] = value;
        return start;
    }

    private static ProcessStartInfo Redirected(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
        start.WorkingDirectory = AppContext.BaseDirectory;
        return start;
    }

    /// <summary>Keeps reading what the process prints, so that it can never block on a full pipe. Completes after the last line.</summary>
    public Task Capture(Action<bool, string> onLine, bool includeOutput = true)
    {
        var output = !includeOutput ? Task.CompletedTask : ReadAsync(_process.StandardOutput, line =>
        {
            if (OperatingSystem.IsWindows() && line.StartsWith("HANK-PID ", StringComparison.Ordinal) && int.TryParse(line[9..], out var pid)) Pid = pid;
            // The first line, from before the app started, so an app cannot say this.
            else if (OperatingSystem.IsWindows() && _viaHank && _job is null && line.StartsWith("HANK-JOB ", StringComparison.Ordinal) && long.TryParse(line[9..], out var job)) _job = job;
            else onLine(false, line);
        });
        return Task.WhenAll(output, ReadAsync(_process.StandardError, line => onLine(true, line)));
    }

    private static async Task ReadAsync(StreamReader reader, Action<string> onLine)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer)) > 0)
                foreach (var c in buffer.AsMemory(0, count).ToArray())
                {
                    if (c == '\n' || line.Length >= MaxLineLength) { onLine(line.ToString().TrimEnd('\r')); line.Clear(); }
                    if (c != '\n') line.Append(c);
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        if (line.Length > 0) onLine(line.ToString());
    }

    private async Task<int> WaitAsync()
    {
        await _process.WaitForExitAsync();
        if (!OperatingSystem.IsWindows()) kill(-_process.Id, 9); // whatever the app started and left running
        return _process.ExitCode;
    }

    public async Task StopAsync(TimeSpan limit)
    {
        if (Exited.IsCompleted) return;
        try
        {
            if (!_viaHank) Input.Close();
            else if (OperatingSystem.IsWindows()) { await Input.WriteLineAsync("stop"); await Input.FlushAsync(); }
            else kill(_process.Id, 15);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException) { }
        if (await Task.WhenAny(Exited, Task.Delay(limit)) != Exited) Kill();
        await Exited;
    }

    public void Kill()
    {
        if (!OperatingSystem.IsWindows()) kill(-_process.Id, 9);
        try { _process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
    }

    /// <summary>What the app started and still runs, when it was last measured.</summary>
    public ProgramUse[] Others { get; private set; } = [];

    /// <summary>The part of the processor that the app and everything it started used since the last time.</summary>
    /// <param name="all">Every process, on Linux.</param>
    public double Measure(IReadOnlyList<Member> all)
    {
        try
        {
            (List<Member> Members, TimeSpan? Total)? read = OperatingSystem.IsWindows() ? _job is { } job ? Usage.ReadWindows(_process, (nint)job) : null : (_usage.Of(all), null);
            if (read is not { } found) return 0;
            (var cpu, Others) = _usage.Next(found.Members, found.Total, Pid);
            return cpu;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return 0; } // it just stopped
    }

    /// <summary>The name is the one that Task Manager and similar programs show.</summary>
    public (string Name, long Memory) Look()
    {
        try { using var process = Process.GetProcessById(Pid); return (process.ProcessName, process.WorkingSet64); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return ("", 0); }
    }

    [DllImport("libc")] private static extern int kill(int pid, int signal);
}
