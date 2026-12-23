using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Who asked for what. One file per site and day in the format that IIS uses, and the last requests for the manager.</summary>
internal sealed class RequestLog(string folder, Func<int, string?> nameOf) : IDisposable
{
    private const int KeptDays = 30, Recent = 500, MaxPaths = 500;
    private const long MaxFile = 200L * 1024 * 1024; // per site and day, so that an attack does not fill the disk
    private const long MaxAll = 1024L * 1024 * 1024; // per site, for all days together
    private readonly Lock _lock = new();
    private readonly Dictionary<int, SiteLog> _sites = [];

    private sealed class SiteLog
    {
        public readonly Queue<RequestEntry> Recent = new();
        public readonly Dictionary<string, PathTotal> Paths = new(StringComparer.Ordinal);
        public DateOnly Day;
        public StreamWriter? Writer;
        public long Written;
        public bool Full;
    }
    private sealed class PathTotal { public long Count, Timed, Errors; public double Total, Slowest; }

    public void Add(IReadOnlyList<RequestEntry> entries, long skipped)
    {
        lock (_lock)
        {
            foreach (var group in entries.GroupBy(e => e.Site))
            {
                if (nameOf(group.Key) is null) continue;
                if (!_sites.TryGetValue(group.Key, out var site)) _sites[group.Key] = site = new();
                foreach (var entry in group)
                {
                    site.Recent.Enqueue(entry);
                    if (site.Recent.Count > Recent) site.Recent.Dequeue();
                    var path = PathOf(entry.Path);
                    if (!site.Paths.TryGetValue(path, out var total)) { if (site.Paths.Count >= MaxPaths) path = "(other addresses)"; if (!site.Paths.TryGetValue(path, out total)) site.Paths[path] = total = new(); }
                    total.Count++;
                    if (!entry.StaysOpen)
                    {
                        total.Timed++;
                        total.Total += entry.Milliseconds;
                        total.Slowest = Math.Max(total.Slowest, entry.Milliseconds);
                    }
                    if (entry.Status >= 500) total.Errors++;
                }
                try { Write(site, group); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { site.Writer?.Dispose(); site.Writer = null; } // a full disk must not stop the server
            }
            if (skipped > 0 && entries.Count > 0 && _sites.GetValueOrDefault(entries[^1].Site)?.Writer is { } writer) try { writer.WriteLine($"#Remark: {skipped} requests were left out"); writer.Flush(); } catch (IOException) { }
        }
    }

    /// <summary>/orders/12 and /orders/13 are the same page.</summary>
    private static string PathOf(string path) => string.Join('/', path.Split('/').Select(p => p.Length > 0 && (p.All(char.IsAsciiDigit) || Guid.TryParse(p, out _)) ? "{id}" : p));

    private string FolderOf(int site) => Path.Combine(folder, "requests", site.ToString(CultureInfo.InvariantCulture));

    private void Write(SiteLog site, IGrouping<int, RequestEntry> entries)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        if (site.Writer is null || site.Day != today)
        {
            site.Writer?.Dispose();
            var home = FolderOf(entries.Key);
            // Addresses of visitors are personal, so nobody else on this computer may read them.
            if (OperatingSystem.IsWindows()) Directory.CreateDirectory(home); else Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            CleanUp(home, KeptDays, MaxAll);
            var file = Path.Combine(home, $"{today:yyyy-MM-dd}.log");
            site.Written = File.Exists(file) ? new FileInfo(file).Length : 0;
            (site.Day, site.Full) = (today, false);
            site.Writer = new(new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete), new UTF8Encoding(false));
            if (site.Written == 0) site.Writer.WriteLine($"#Software: Modern IIS\n#Version: 1.0\n#Date: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}\n#Remark: {Clean(nameOf(entries.Key))}\n#Fields: date time c-ip cs-username cs-method cs-host cs-uri-stem sc-status sc-bytes time-taken cs(User-Agent) cs(Referer)");
        }
        if (site.Written > MaxFile) { if (!site.Full) { site.Full = true; site.Writer.WriteLine("#Remark: this file is full, so the rest of the day is left out"); site.Writer.Flush(); } return; }
        foreach (var e in entries)
        {
            var line = string.Create(CultureInfo.InvariantCulture, $"{e.Time.UtcDateTime:yyyy-MM-dd HH:mm:ss} {Clean(e.Address)} {Clean(e.User)} {Clean(e.Method)} {Clean(e.Host)} {Clean(e.Path)} {e.Status} {e.Bytes} {e.Milliseconds:0} {Clean(e.Agent)} {Clean(e.Referer)}");
            site.Writer.WriteLine(line);
            site.Written += line.Length + 1;
        }
        site.Writer.Flush();
    }

    /// <summary>Keeps the newest files. The names are dates, so they sort by age.</summary>
    internal static void CleanUp(string folder, int days, long size)
    {
        foreach (var file in new DirectoryInfo(folder).GetFiles("*.log").OrderByDescending(f => f.Name, StringComparer.Ordinal).Select((f, i) => (File: f, Index: i)))
            if (file.Index >= days || (size -= file.File.Length) < 0) file.File.Delete();
    }

    /// <summary>A visitor chooses this text, so it must not be able to add a line or a column.</summary>
    private static string Clean(string? text) => string.IsNullOrEmpty(text) ? "-" : string.Concat(text.Select(c => c == ' ' ? '+' : char.IsControl(c) || char.IsWhiteSpace(c) ? '_' : c));

    public RequestEntry[] Latest(int site) { lock (_lock) return _sites.TryGetValue(site, out var log) ? [.. log.Recent] : []; }

    public PageStatistics[] Pages(int site)
    {
        lock (_lock) return _sites.TryGetValue(site, out var log) ? [.. log.Paths.Where(p => p.Value.Timed > 0).Select(p => new PageStatistics(p.Key, p.Value.Count, p.Value.Errors, p.Value.Total / p.Value.Timed, p.Value.Slowest)).OrderByDescending(p => p.Average)] : [];
    }

    public string FolderFor(int site) => FolderOf(site);

    /// <summary>A new site can get the number of one that was removed.</summary>
    public void Forget(int site)
    {
        lock (_lock)
        {
            if (_sites.Remove(site, out var log)) log.Writer?.Dispose();
            try { if (Directory.Exists(FolderOf(site))) Directory.Delete(FolderOf(site), recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose() { lock (_lock) foreach (var site in _sites.Values) site.Writer?.Dispose(); }
}

/// <summary>Puts the same errors of an app together, however often they come back.</summary>
internal sealed partial class ErrorGroups
{
    private const int Max = 200;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (DateTimeOffset First, DateTimeOffset Last, long Count, string Text)> _groups = [];

    // Numbers, codes and texts between quotes differ every time.
    [GeneratedRegex(@"0x[0-9a-fA-F]+|[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}|\d+|'[^']*'|""[^""]*""")]
    private static partial Regex Variable();
    [GeneratedRegex(@"\b[A-Za-z.]*(Exception|Error)\b|^(fail|crit|error|fatal)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Sign();

    public void Add(string line)
    {
        var text = line.Trim();
        // Lines below an error say where it was. The error itself is one line.
        if (text.Length == 0 || text.StartsWith("at ", StringComparison.Ordinal) || text.StartsWith("---", StringComparison.Ordinal) || !Sign().IsMatch(text)) return;
        if (text.Length > 500) text = text[..500];
        var key = Variable().Replace(text, "#");
        var now = DateTimeOffset.Now;
        lock (_lock)
        {
            if (_groups.TryGetValue(key, out var known)) { _groups[key] = known with { Last = now, Count = known.Count + 1, Text = text }; return; }
            if (_groups.Count >= Max) _groups.Remove(_groups.MinBy(g => g.Value.Last).Key);
            _groups[key] = (now, now, 1, text);
        }
    }

    public ErrorGroup[] List() { lock (_lock) return [.. _groups.Values.OrderByDescending(g => g.Last).Select(g => new ErrorGroup(g.Text, g.Count, g.First, g.Last))]; }
}
