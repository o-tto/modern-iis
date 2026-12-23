using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Counts requests per site until they are taken to Karen, once per second.</summary>
public sealed class Meter
{
    private readonly Lock _lock = new();
    private Dictionary<int, Traffic> _traffic = [];

    public void Add(int site, TimeSpan duration, bool timed, bool failed)
    {
        lock (_lock) _traffic[site] = _traffic.GetValueOrDefault(site) + new Traffic(1, timed ? 1 : 0, timed ? duration.TotalMilliseconds : 0, failed ? 1 : 0) { Times = timed ? ResponseTimes.Of(duration.TotalMilliseconds) : null };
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
        lock (_lock)
        {
            var result = _traffic;
            if (result.Count > 0) _traffic = [];
            return result;
        }
    }
}
