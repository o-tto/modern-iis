using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <param name="Spent">Processor time. On Linux with that of the programs that it started and that already stopped.</param>
/// <param name="Memory">Without what it shares with others, because that would count more than once.</param>
internal sealed record Member(int Pid, long Start, int Parent, int Session, string Name, TimeSpan Spent, long Memory);

/// <summary>
/// What an app uses together with everything it started. Hank puts all of that in one group: a session on Linux and a job on Windows.
/// </summary>
internal sealed class Usage(int root)
{
    private Dictionary<(int Pid, long Start), Member> _before = [];
    private (TimeSpan? Total, long Time)? _last;

    /// <param name="total">The processor time of the whole group, when the system keeps it.</param>
    /// <returns>In percent of the whole computer, and the programs next to the app itself. The first time, only the memory is known.</returns>
    public (double Cpu, ProgramUse[] Others) Next(IReadOnlyCollection<Member> members, TimeSpan? total, int app)
    {
        var (now, before, last) = (Stopwatch.GetTimestamp(), _before, _last);
        _before = members.ToDictionary(m => (m.Pid, m.Start));
        _last = (total, now);
        double Percent(TimeSpan spent) => last is not { } l ? 0 : Math.Clamp(spent / Stopwatch.GetElapsedTime(l.Time, now) / Environment.ProcessorCount * 100, 0, 100);
        TimeSpan Since(Member m) => before.TryGetValue((m.Pid, m.Start), out var old) ? m.Spent - old.Spent : m.Spent;

        var spent = total is { } t ? t - (last?.Total ?? t) : Sum(members.Select(Since)) - Sum(Moved());
        // Without memory, it already stopped and only waits until its parent looks.
        return (Percent(spent), [.. members.Where(m => m.Pid != app && m.Memory > 0).GroupBy(m => m.Name, StringComparer.Ordinal)
            .Select(g => new ProgramUse(g.Key, g.Count(), Math.Round(Percent(Sum(g.Select(Since))), 1), g.Sum(m => m.Memory)))
            .OrderByDescending(p => p.Cpu).ThenByDescending(p => p.Memory).ThenBy(p => p.Name, StringComparer.Ordinal)]);

        // Counted before, and since then added to the parent that saw them stop.
        IEnumerable<TimeSpan> Moved()
        {
            var parents = before.Values.Select(m => m.Pid).ToHashSet();
            return before.Values.Where(m => !_before.ContainsKey((m.Pid, m.Start)) && parents.Contains(m.Parent)).Select(m => m.Spent);
        }
    }

    private static TimeSpan Sum(IEnumerable<TimeSpan> times) => times.Aggregate(TimeSpan.Zero, (a, b) => a + b);

    /// <summary>The members of this group in a list of all processes.</summary>
    public List<Member> Of(IEnumerable<Member> all) => [.. all.Where(m => m.Session == root)];

    /// <summary>Every process on Linux. One list serves all apps.</summary>
    public static List<Member> ReadLinux()
    {
        List<Member> all = [];
        foreach (var folder in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(folder), NumberStyles.None, CultureInfo.InvariantCulture, out var pid)) continue;
            try { if (Parse(pid, File.ReadAllText(folder + "/stat"), File.ReadAllText(folder + "/statm"), Environment.SystemPageSize) is { } member) all.Add(member); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it stopped in the meantime
        }
        return all;
    }

    /// <summary>See "man proc". The name is between brackets and may contain anything, brackets and spaces too.</summary>
    internal static Member? Parse(int pid, string stat, string statm, int pageSize)
    {
        var (from, to) = (stat.IndexOf('('), stat.LastIndexOf(')'));
        if (from < 0 || to < from) return null;
        var (parts, pages) = (stat[(to + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries), statm.Split(' '));
        if (parts.Length < 20 || pages.Length < 3) return null;
        long Number(string text) => long.Parse(text, CultureInfo.InvariantCulture);
        // The kernel always reports in hundredths of a second.
        var spent = TimeSpan.FromMilliseconds(10 * (Number(parts[11]) + Number(parts[12]) + Number(parts[13]) + Number(parts[14])));
        return new(pid, Number(parts[19]), (int)Number(parts[1]), (int)Number(parts[3]), stat[(from + 1)..to], spent, Math.Max(0, Number(pages[1]) - Number(pages[2])) * pageSize);
    }

    /// <param name="hank">The process that made the job.</param>
    /// <param name="job">Its handle, which only means something inside that process.</param>
    public static (List<Member> Members, TimeSpan Total)? ReadWindows(Process hank, nint job)
    {
        const uint query = 4;
        // Only for a moment: the job, with everything in it, ends when the last handle closes.
        if (!DuplicateHandle(hank.Handle, job, GetCurrentProcess(), out var own, query, false, 0)) return null;
        try
        {
            if (!QueryInformationJobObject(own, 1, out Accounting times, Marshal.SizeOf<Accounting>(), 0)) return null;
            List<Member> members = [];
            foreach (var pid in Pids(own))
            {
                if (pid == hank.Id) continue;
                try
                {
                    using var process = Process.GetProcessById(pid);
                    if (process.ProcessName == "conhost") continue; // Windows adds one to every console program
                    members.Add(new(pid, process.StartTime.Ticks, 0, 0, process.ProcessName, process.TotalProcessorTime, Math.Min(process.WorkingSet64, process.PrivateMemorySize64)));
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { }
            }
            return (members, TimeSpan.FromTicks(times.User + times.Kernel));
        }
        finally { CloseHandle(own); }
    }

    private static IEnumerable<int> Pids(nint job)
    {
        // Two counts of 32 bits, and then one number of the size of a pointer per process.
        for (var room = 64; ; room *= 4)
        {
            var list = new nint[room + 8 / nint.Size];
            if (!QueryInformationJobObject(job, 3, list, list.Length * nint.Size, 0) && Marshal.GetLastPInvokeError() != 234 /* more data */) return [];
            var counts = MemoryMarshal.Cast<nint, int>(list.AsSpan());
            var (all, inList) = (counts[0], counts[1]);
            if (inList >= all || room > 10_000) return list.Skip(8 / nint.Size).Take(inList).Select(p => (int)p).ToArray();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Accounting { public long User, Kernel, PeriodUser, PeriodKernel; public uint Faults, Processes, Active, Terminated; }

    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32", SetLastError = true)] private static extern bool DuplicateHandle(nint source, nint handle, nint target, out nint result, uint access, bool inherit, uint options);
    [DllImport("kernel32", SetLastError = true)] private static extern bool QueryInformationJobObject(nint job, int kind, out Accounting result, int size, nint length);
    [DllImport("kernel32", SetLastError = true)] private static extern bool QueryInformationJobObject(nint job, int kind, [Out] nint[] result, int size, nint length);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
