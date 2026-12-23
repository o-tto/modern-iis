using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>
/// Requests and response times of the last week, per site and for the whole server (0). Every period has its own
/// row of sums, so the memory and the file stay small however busy a site is.
/// </summary>
internal sealed class TrafficHistory
{
    private static readonly Dictionary<StatisticsPeriod, (int Seconds, int Count)> Periods = new()
    {
        [StatisticsPeriod.Minute] = (1, 60), [StatisticsPeriod.Hour] = (60, 60), [StatisticsPeriod.Day] = (900, 96), [StatisticsPeriod.Week] = (7200, 84),
    };
    private readonly Lock _lock = new();
    private readonly string _file;
    // Site, period and the number of the step since 1970.
    private Dictionary<int, Dictionary<StatisticsPeriod, SortedDictionary<long, Traffic>>> _sites = [];
    private bool _changed;

    public TrafficHistory(string file)
    {
        _file = file;
        try { if (File.Exists(file)) _sites = JsonSerializer.Deserialize<Dictionary<int, Dictionary<StatisticsPeriod, SortedDictionary<long, Traffic>>>>(File.ReadAllText(file)) ?? []; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { } // only numbers for a chart
    }

    public void Add(IReadOnlyDictionary<int, Traffic> traffic, DateTimeOffset now)
    {
        lock (_lock)
        {
            _changed = true;
            foreach (var (site, measured) in traffic)
            {
                Add(site, measured);
                Add(0, measured);
            }
        }

        void Add(int site, Traffic measured)
        {
            if (!_sites.TryGetValue(site, out var rows)) _sites[site] = rows = [];
            foreach (var (period, (seconds, count)) in Periods)
            {
                if (!rows.TryGetValue(period, out var row)) rows[period] = row = [];
                var step = now.ToUnixTimeSeconds() / seconds;
                row[step] = row.GetValueOrDefault(step) + measured;
                while (row.Count > 0 && row.First().Key <= step - count) row.Remove(row.First().Key);
            }
        }
    }

    public Statistics Describe(int site, StatisticsPeriod period, DateTimeOffset now)
    {
        var (seconds, count) = Periods[period];
        var first = now.ToUnixTimeSeconds() / seconds - count + 1;
        var points = new Traffic[count];
        lock (_lock)
            if (_sites.GetValueOrDefault(site)?.GetValueOrDefault(period) is { } row)
                foreach (var (step, traffic) in row)
                    if (step >= first && step < first + count) points[step - first] = traffic;
        var total = points.Aggregate((a, b) => a + b);
        return new(DateTimeOffset.FromUnixTimeSeconds(first * seconds), seconds, total.Requests, Average(total), [.. points.Select(p => new StatisticsPoint(p.Requests, Average(p), ResponseTimes.Typical(p.Times)))], total.Errors, ResponseTimes.Typical(total.Times));

        static double? Average(Traffic t) => t.Timed == 0 ? null : t.Milliseconds / t.Timed;
    }

    /// <summary>A new site can get the number of one that was removed.</summary>
    public void Forget(int site) { lock (_lock) _changed |= _sites.Remove(site); }

    public void Save()
    {
        string content;
        lock (_lock)
        {
            if (!_changed) return;
            _changed = false;
            content = JsonSerializer.Serialize(_sites);
        }
        try { ConfigStore.WriteSafely(_file, content); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { lock (_lock) _changed = true; }
    }
}
