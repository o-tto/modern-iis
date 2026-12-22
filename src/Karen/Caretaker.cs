using System.Net;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Looks after apps that run: whether they still answer, how much memory they use, and whether anybody needs them.</summary>
internal sealed class Caretaker(Supervisor supervisor)
{
    private const int WrongAnswers = 3;
    private static readonly TimeSpan Round = TimeSpan.FromSeconds(5), BetweenChecks = TimeSpan.FromSeconds(30);

    private sealed class Notes
    {
        public DateTimeOffset LastVisit = DateTimeOffset.Now, LastCheck, Since;
        public int Pid, Wrong, TooMuch;
        public DateOnly Recycled;
        public readonly Queue<LoadPoint> Load = new();
        public (int Pid, TimeSpan Used, DateTimeOffset Time)? Measured;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Notes> _notes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };

    public void Visited(string pool) => Of(pool).LastVisit = DateTimeOffset.Now;
    public void Forget(string pool) => _notes.TryRemove(pool, out _);
    public LoadPoint[] Load(string pool) { var notes = Of(pool); lock (notes.Load) return [.. notes.Load]; }

    /// <summary>The last hour, one point every five seconds.</summary>
    private static void Measure(Notes notes, PoolState state)
    {
        double part = 0;
        var before = notes.Measured;
        notes.Measured = null;
        if (state.Pid is { } pid)
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(pid);
                var (used, now) = (process.TotalProcessorTime, DateTimeOffset.Now);
                if (before is { } b && b.Pid == pid) part = Math.Clamp((used - b.Used) / (now - b.Time) / Environment.ProcessorCount * 100, 0, 100);
                notes.Measured = (pid, used, now);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        lock (notes.Load) { notes.Load.Enqueue(new(DateTimeOffset.Now, Math.Round(part, 1), state.MemoryBytes)); if (notes.Load.Count > 720) notes.Load.Dequeue(); }
    }

    private Notes Of(string pool) => _notes.GetOrAdd(pool, _ => new());

    public async Task RunAsync(Func<IEnumerable<Pool>> pools, CancellationToken stop)
    {
        var before = TimeOnly.FromDateTime(DateTime.Now);
        while (!stop.IsCancellationRequested)
        {
            try { await Task.Delay(Round, stop); } catch (OperationCanceledException) { break; }
            var now = TimeOnly.FromDateTime(DateTime.Now);
            await Task.WhenAll(pools().Select(p => CheckAsync(p, before, now, stop)));
            before = now;
        }
        _http.Dispose();
    }

    private async Task CheckAsync(Pool pool, TimeOnly before, TimeOnly now, CancellationToken stop)
    {
        var state = pool.Describe();
        Measure(Of(pool.Config.Name), state);
        if (state.State != RunState.Started || state.Pid is not { } pid) return;
        var (config, notes, source) = (pool.Config, Of(pool.Config.Name), $"Hank ({pool.Config.Name})");
        if (notes.Pid != pid) { (notes.Pid, notes.Wrong, notes.TooMuch, notes.LastCheck, notes.Since) = (pid, 0, 0, DateTimeOffset.Now, DateTimeOffset.Now); return; }

        if (config.RecycleAt != "" && TimeOnly.ParseExact(config.RecycleAt, "HH:mm") is var time && time.IsBetween(before, now) && notes.Recycled != DateOnly.FromDateTime(DateTime.Now))
        {
            notes.Recycled = DateOnly.FromDateTime(DateTime.Now);
            supervisor.Events.Info(source, $"Recycling, because it is {config.RecycleAt}.");
            pool.Recycle();
            return;
        }
        // Twice in a row, because memory can be high for a moment.
        notes.TooMuch = config.MaxMemoryMegabytes > 0 && state.MemoryBytes > config.MaxMemoryMegabytes * 1024L * 1024 ? notes.TooMuch + 1 : 0;
        if (notes.TooMuch >= 2)
        {
            notes.TooMuch = 0;
            // An app that needs this much from the start would otherwise be recycled forever.
            if (DateTimeOffset.Now - notes.Since < TimeSpan.FromMinutes(1)) { supervisor.Events.Warn(source, $"The app uses {state.MemoryBytes / 1024 / 1024} MB right after it started, which is more than its limit of {config.MaxMemoryMegabytes} MB."); notes.Since = DateTimeOffset.Now; return; }
            supervisor.Events.Warn(source, $"Recycling, because the app uses {state.MemoryBytes / 1024 / 1024} MB. The limit is {config.MaxMemoryMegabytes} MB.");
            pool.Recycle();
            return;
        }
        if (config.IdleMinutes > 0 && DateTimeOffset.Now - Later(notes.LastVisit, notes.Since) > TimeSpan.FromMinutes(config.IdleMinutes)) { pool.Sleep(); return; }
        if (config.HealthPath == "" || DateTimeOffset.Now - notes.LastCheck < BetweenChecks) return;
        notes.LastCheck = DateTimeOffset.Now;
        if (await AskAsync(pool.Port, config.HealthPath, stop) is not { } problem) { notes.Wrong = 0; return; }
        if (stop.IsCancellationRequested) return;
        notes.Wrong++;
        supervisor.Events.Warn(source, $"The health check {config.HealthPath} failed: {problem} ({notes.Wrong} of {WrongAnswers})");
        if (notes.Wrong < WrongAnswers) return;
        notes.Wrong = 0;
        supervisor.Events.Error(source, "Recycling, because the app does not pass its health check.");
        pool.Recycle();
    }

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private async Task<string?> AskAsync(int port, string path, CancellationToken stop)
    {
        try
        {
            using var answer = await _http.GetAsync($"http://127.0.0.1:{port}{path}", HttpCompletionOption.ResponseHeadersRead, stop);
            return answer.StatusCode < HttpStatusCode.BadRequest ? null : $"status {(int)answer.StatusCode}";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return e is OperationCanceledException ? "no answer within 10 seconds" : e.Message; }
    }
}
