using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Keeps Runkle running and tells him where requests go. Apps are untouched when he restarts.</summary>
internal sealed class ProxyManager(EventLog events, Accounts accounts, Action<IReadOnlyDictionary<int, Traffic>> onTraffic, Action<ProxyMessage> onOther)
{
    private static readonly JsonSerializerOptions Json = new(ConfigStore.Json) { WriteIndented = false };
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<(long Version, bool PortsToo, TaskCompletionSource Done)> _waiting = [];
    private RoutingTable _table = new(0, []);
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _running = Task.CompletedTask;
    private ChildProcess? _process;

    public RunState State { get; private set; } = RunState.Stopped;
    public int? Pid => _process?.Pid;
    public IReadOnlyDictionary<int, string> FailedPorts { get; private set; } = new Dictionary<int, string>();

    /// <summary>Other servers that do not answer, with the reason.</summary>
    public IReadOnlyDictionary<string, string> Down { get; private set; } = new Dictionary<string, string>();

    public void Start() => _running = Task.Run(RunAsync);
    public Task StopAsync() { _stop.Cancel(); return _running; }

    /// <summary>Completes when Runkle uses the new routes, or after a few seconds when he does not answer.</summary>
    public Task PublishAsync(RoutingTable table, bool untilPortsAreOpen)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _table = table with { Version = _table.Version + 1 };
            _waiting.Add((_table.Version, untilPortsAreOpen, done));
            _changed.TrySetResult();
        }
        return Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(5)));
    }

    private async Task RunAsync()
    {
        var delay = TimeSpan.Zero;
        while (!_stop.IsCancellationRequested)
        {
            State = RunState.Starting;
            var started = DateTimeOffset.Now;
            try
            {
                var process = _process = ChildProcess.StartProxy(accounts.Proxy);
                _ = process.Capture((_, line) => events.Warn("Runkle", line), includeOutput: false);
                _ = ReadReportsAsync(process);
                await SendAsync(process);
                if (_stop.IsCancellationRequested)
                {
                    State = RunState.Stopping;
                    process.Input.Close();
                    if (await Task.WhenAny(process.Exited, Task.Delay(TimeSpan.FromSeconds(5))) != process.Exited) process.Kill();
                    await process.Exited;
                    break;
                }
                events.Error("Runkle", $"The proxy stopped unexpectedly with exit code {await process.Exited}. Starting it again; the apps keep running.");
            }
            catch (Exception e) { events.Error("Runkle", "The proxy could not be started: " + e.Message); }
            _process = null;
            State = RunState.Starting;
            // Immediately after a long run, slower when it keeps failing, but never giving up.
            delay = DateTimeOffset.Now - started > TimeSpan.FromMinutes(1) ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2 + 0.25));
            try { await Task.Delay(delay, _stop.Token); } catch (OperationCanceledException) { }
        }
        _process = null;
        State = RunState.Stopped;
    }

    private async Task SendAsync(ChildProcess process)
    {
        var stop = Task.Delay(Timeout.Infinite, _stop.Token);
        long sent = -1;
        while (!process.Exited.IsCompleted && !_stop.IsCancellationRequested)
        {
            RoutingTable table;
            Task changed;
            lock (_lock)
            {
                table = _table;
                if (_changed.Task.IsCompleted) _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                changed = _changed.Task;
            }
            if (table.Version != sent)
            {
                try { await process.Input.WriteLineAsync(JsonSerializer.Serialize(table, Json)); await process.Input.FlushAsync(); sent = table.Version; }
                catch (IOException) { await process.Exited; return; }
            }
            await Task.WhenAny(changed, process.Exited, stop);
        }
    }

    private async Task ReadReportsAsync(ChildProcess process)
    {
        try
        {
            while (await process.Output.ReadLineAsync() is { } line)
            {
                var message = JsonSerializer.Deserialize<ProxyMessage>(line, Json)!;
                if (message.Traffic is { } traffic) onTraffic(traffic);
                if (message.Blocked is { } blocked) events.Warn("Runkle", blocked);
                if (message.Requests is not null || message.Busy is not null || message.Wake is not null) onOther(message);
                if (message.Down is { } down)
                {
                    foreach (var (server, reason) in down.Where(d => !Down.ContainsKey(d.Key))) events.Warn("Runkle", $"{server} did not answer. {reason}");
                    foreach (var server in Down.Keys.Where(s => !down.ContainsKey(s))) events.Info("Runkle", $"{server} answers again.");
                    Down = down;
                }
                if (message.Routing is not { } report) continue;
                if (report.ListenersReady)
                {
                    foreach (var (port, reason) in report.FailedPorts)
                        if (!FailedPorts.ContainsKey(port)) events.Error("Runkle", reason);
                    FailedPorts = report.FailedPorts;
                    if (_process == process) State = RunState.Started;
                }
                lock (_lock)
                {
                    bool IsDone((long Version, bool PortsToo, TaskCompletionSource) w) => w.Version <= report.Version && (report.ListenersReady || !w.PortsToo);
                    foreach (var (_, _, done) in _waiting.Where(IsDone)) done.TrySetResult();
                    _waiting.RemoveAll(IsDone);
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        catch (JsonException) { events.Error("Runkle", "The proxy sent something that is not a report. Restarting it."); process.Kill(); }
    }
}
