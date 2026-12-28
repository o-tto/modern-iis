using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Counts requests per site until they are taken to Karen, once per second.</summary>
public sealed class Meter
{
    private readonly Lock _lock = new();
    private Dictionary<int, Total> _traffic = [];

    /// <summary>Changed in place, because every request passes here while the others wait.</summary>
    private sealed class Total { public long Requests, Timed, Failed; public double Milliseconds; public int[] Times = []; }

    public void Add(int site, TimeSpan duration, bool timed, bool failed)
    {
        lock (_lock)
        {
            if (!_traffic.TryGetValue(site, out var total)) _traffic[site] = total = new();
            total.Requests++;
            if (failed) total.Failed++;
            if (!timed) return;
            total.Timed++;
            total.Milliseconds += duration.TotalMilliseconds;
            ResponseTimes.AddTo(ref total.Times, duration.TotalMilliseconds);
        }
    }

    private const int MaxEntries = 2000; // per second, so that an attack cannot fill the memory
    private List<RequestEntry> _entries = [];
    private long _skipped;

    public void Add(RequestEntry entry) { lock (_lock) if (_entries.Count < MaxEntries) _entries.Add(entry); else _skipped++; }

    public (List<RequestEntry> Entries, long Skipped) TakeEntries()
    {
        lock (_lock)
        {
            var result = (_entries, _skipped);
            (_entries, _skipped) = ([], 0);
            return result;
        }
    }

    public Dictionary<int, Traffic> Take()
    {
        Dictionary<int, Total> taken;
        lock (_lock)
        {
            if (_traffic.Count == 0) return [];
            (taken, _traffic) = (_traffic, []);
        }
        return taken.ToDictionary(t => t.Key, t => new Traffic(t.Value.Requests, t.Value.Timed, t.Value.Milliseconds, t.Value.Failed) { Times = t.Value.Timed > 0 ? t.Value.Times : null });
    }
}
