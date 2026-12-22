using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Counts requests per site until they are taken to Karen, once per second.</summary>
public sealed class Meter
{
    private readonly Lock _lock = new();
    private Dictionary<int, Traffic> _traffic = [];

    public void Add(int site, TimeSpan duration, bool timed)
    {
        lock (_lock) _traffic[site] = _traffic.GetValueOrDefault(site) + new Traffic(1, timed ? 1 : 0, timed ? duration.TotalMilliseconds : 0);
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
