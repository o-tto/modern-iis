using System.Net;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Visits addresses of this or another server every minute, because a server that is cut off cannot tell that itself.</summary>
internal sealed class AddressWatch(EventLog events, Func<IReadOnlyList<string>> addresses, HttpClient http)
{
    /// <summary>One request can always go wrong. Three in a row is a problem.</summary>
    private const int Wrong = 3;
    private sealed class Notes { public int Failures; public DateTimeOffset? Checked; public DateTimeOffset Since; public string? Reason; public bool Told; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Notes> _notes = new(StringComparer.Ordinal);

    /// <summary>For the server: without proxies or other pages, so that the answer is really from that address.</summary>
    public static HttpClient Client() => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(2) }) { Timeout = TimeSpan.FromSeconds(10) };

    public IReadOnlyList<WatchState> Describe() => [.. addresses().Select(a => _notes.TryGetValue(a, out var n) ? new WatchState(a, n.Checked, n.Reason) : new(a, null, null))];

    /// <summary>Whether an address was just added.</summary>
    public bool HasNew => addresses().Any(a => !_notes.ContainsKey(a));

    public async Task CheckAsync(CancellationToken stop)
    {
        var now = addresses();
        foreach (var gone in _notes.Keys.Except(now)) _notes.TryRemove(gone, out _);
        await Task.WhenAll(now.Select(a => CheckAsync(a, stop)));
    }

    private async Task CheckAsync(string address, CancellationToken stop)
    {
        var problem = await AskAsync(address, stop);
        if (stop.IsCancellationRequested) return;
        var notes = _notes.GetOrAdd(address, _ => new());
        notes.Checked = DateTimeOffset.Now;
        var source = $"{Notifier.Watch} ({address})";
        if (problem is null)
        {
            if (notes.Told) events.Info(source, $"It answers again. It did not since {notes.Since:yyyy-MM-dd HH:mm}.");
            (notes.Failures, notes.Reason, notes.Told) = (0, null, false);
            return;
        }
        if (notes.Failures++ == 0) notes.Since = DateTimeOffset.Now;
        notes.Reason = problem;
        if (notes.Failures < Wrong || notes.Told) return;
        notes.Told = true;
        events.Error(source, $"It does not answer since {notes.Since:HH:mm}: {problem}");
    }

    private async Task<string?> AskAsync(string address, CancellationToken stop)
    {
        try
        {
            using var answer = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, stop);
            // A page that is closed or gone still comes from a server that works.
            return answer.StatusCode < HttpStatusCode.InternalServerError ? null : $"status {(int)answer.StatusCode}.";
        }
        catch (OperationCanceledException) { return "no answer within 10 seconds."; }
        catch (HttpRequestException e) { return e.InnerException?.Message ?? e.Message; }
    }
}

/// <summary>Warns before a disk is full, because then nothing can be saved or logged.</summary>
internal sealed class DiskWatch(EventLog events, Func<IEnumerable<string>> folders, Func<string, (long Free, long Total)?> look)
{
    private static readonly TimeSpan Remind = TimeSpan.FromDays(1);
    private readonly Dictionary<string, DateTimeOffset> _told = new(StringComparer.Ordinal);

    public static (long Free, long Total)? Look(string folder)
    {
        try { var disk = new DriveInfo(folder); return (disk.AvailableFreeSpace, disk.TotalSize); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; } // not connected, or on the network
    }

    public void Check(DateTimeOffset now)
    {
        // Folders on the same disk give the same numbers.
        var disks = folders().Distinct().Select(f => (Folder: f, Space: look(f))).Where(d => d.Space is { Total: > 0 }).GroupBy(d => d.Space).Select(g => (g.First().Folder, Space: g.Key!.Value)).ToList();
        foreach (var (folder, (free, total)) in disks)
        {
            if (MachineState.IsAlmostFull(free, total))
            {
                if (_told.TryGetValue(folder, out var before) && now - before < Remind) continue;
                _told[folder] = now;
                events.Error("Disk", $"The disk with {folder} is almost full: {Size(free)} of {Size(total)} is free. When it is full, websites and the server can no longer save anything.");
            }
            // Clearly better, and not a few bytes more.
            else if (!MachineState.IsAlmostFull((long)(free / 1.2), total) && _told.Remove(folder)) events.Info("Disk", $"The disk with {folder} has enough room again: {Size(free)} is free.");
        }
    }

    internal static string Size(long bytes) => bytes >= 1e10 ? $"{bytes / 1024.0 / 1024 / 1024:N0} GB" : bytes >= 1e9 ? $"{bytes / 1024.0 / 1024 / 1024:N1} GB" : $"{bytes / 1024.0 / 1024:N0} MB";
}

/// <summary>Tells once about every new version of Modern IIS, for a server where nobody opens the manager. Installs nothing.</summary>
internal sealed class VersionWatch(EventLog events, HttpClient http, string file, Func<string, string, Task> send)
{
    private static readonly TimeSpan Every = TimeSpan.FromDays(1), AfterProblem = TimeSpan.FromHours(1);
    private DateTimeOffset _next = DateTimeOffset.Now.AddMinutes(2);

    public async Task CheckAsync(DateTimeOffset now, Version own, CancellationToken stop)
    {
        if (now < _next) return;
        _next = now + AfterProblem;
        Release newest;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, Release.Latest);
            request.Headers.UserAgent.ParseAdd("ModernIIS"); // GitHub refuses requests without a name
            using var answer = await http.SendAsync(request, stop);
            answer.EnsureSuccessStatusCode();
            newest = Release.Parse(await answer.Content.ReadAsStringAsync(stop), Release.FileName);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or FormatException) { return; } // a server without internet is no problem
        _next = now + Every;
        if (newest.Version <= own || File.Exists(file) && File.ReadAllText(file).Trim() == newest.Version.ToString()) return;
        events.Info("Karen", $"Version {newest.Version} of Modern IIS is available.");
        await send($"Modern IIS {newest.Version} is available", $"{Environment.MachineName} has version {own}. Install the new one in the manager, under Components. What is new: https://github.com/{Release.Repository}/releases");
        ConfigStore.WriteSafely(file, newest.Version.ToString()); // only when the message was sent
    }
}
