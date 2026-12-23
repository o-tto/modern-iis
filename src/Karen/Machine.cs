using System.Globalization;
using System.Runtime.InteropServices;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>How busy and how full the computer itself is.</summary>
internal sealed class Machine(string data)
{
    private readonly Lock _lock = new();
    private (double Idle, double Total)? _before;
    private long _measured;
    private double _cpu;

    public MachineState Describe(long proxyMemory)
    {
        var (total, free) = Memory();
        long diskTotal = 0, diskFree = 0;
        try { var disk = new DriveInfo(data); (diskTotal, diskFree) = (disk.TotalSize, disk.AvailableFreeSpace); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return new(Cpu(), total - free, total, diskFree, diskTotal, proxyMemory);
    }

    /// <summary>In percent, since the last time somebody asked, but never over less than a second.</summary>
    private double Cpu()
    {
        lock (_lock)
        {
            if (_before is not null && Environment.TickCount64 - _measured < 1000) return _cpu;
            if (Times() is not { } now) return 0;
            if (_before is { } b && now.Total > b.Total) _cpu = Math.Clamp(100 * (1 - (now.Idle - b.Idle) / (now.Total - b.Total)), 0, 100);
            (_before, _measured) = (now, Environment.TickCount64);
            return _cpu;
        }
    }

    private static (double Idle, double Total)? Times()
    {
        if (OperatingSystem.IsWindows()) return GetSystemTimes(out var idle, out var kernel, out var user) ? (idle, kernel + (double)user) : null; // kernel includes idle
        try
        {
            // cpu user nice system idle iowait irq softirq steal
            var parts = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Take(8).Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            return (parts[3] + parts[4], parts.Sum());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException or InvalidOperationException) { return null; }
    }

    private static (long Total, long Free) Memory()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            return GlobalMemoryStatusEx(ref status) ? ((long)status.Total, (long)status.Available) : (0, 0);
        }
        try
        {
            var lines = File.ReadLines("/proc/meminfo").Select(l => l.Split([':', ' '], StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 1 && p[0] is "MemTotal" or "MemAvailable").ToDictionary(p => p[0], p => long.Parse(p[1], CultureInfo.InvariantCulture) * 1024);
            return (lines.GetValueOrDefault("MemTotal"), lines.GetValueOrDefault("MemAvailable"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { return (0, 0); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended; }
    [DllImport("kernel32", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32", SetLastError = true)] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}
