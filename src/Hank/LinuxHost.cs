using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ModernIIS.Hank;

internal static unsafe class LinuxHost
{
    private const int SetParentDeathSignal = 1, SetKeepCapabilities = 8, SetNoNewPrivileges = 38, AmbientCapability = 47, AmbientRaise = 2;
    private const int NetBindService = 10, SigKill = 9;

    public static int Run(Options options)
    {
        setsid(); // own process group, so that Karen can clean up everything the app started

        if (options.Uid is { } uid && options.Gid is { } gid)
        {
            Check(setgroups(0, 0), "drop groups");
            Check(setgid(gid), "switch group");
            if (options.NetBind) Check(prctl(SetKeepCapabilities, 1, 0, 0, 0), "keep capabilities");
            Check(setuid(uid), "switch account");
            if (options.NetBind) KeepOnlyNetBind();
            Check(prctl(SetNoNewPrivileges, 1, 0, 0, 0), "block new privileges");
        }

        // After the account switch, because the kernel clears this setting when the account changes.
        Check(prctl(SetParentDeathSignal, SigKill, 0, 0, 0), "follow the supervisor");
        if (getppid() != options.Parent) return 125; // Karen was already gone

        if (chdir(options.Directory) != 0)
        {
            Console.Error.WriteLine($"The account '{Environment.GetEnvironmentVariable("HANK_ACCOUNT")}' cannot open {options.Directory} ({new Win32Exception(Marshal.GetLastPInvokeError()).Message}). "
                + "Give it read access, or move the app out of your home folder, for example to /srv.");
            return 126;
        }

        // The first argument is only a label; it is what tools like ps and htop show.
        string?[] arguments = [options.Name, .. options.Arguments, null];
        string?[] environment = [.. Options.AppEnvironment().Select(e => $"{e.Key}={e.Value}"), null];
        execve(options.Program, arguments, environment);
        Console.Error.WriteLine($"Cannot run {options.Program}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}.");
        return 127;
    }

    private static void KeepOnlyNetBind()
    {
        var header = new CapabilityHeader { Version = 0x20080522 };
        var data = stackalloc CapabilityData[2];
        data[0] = new() { Effective = 1u << NetBindService, Permitted = 1u << NetBindService, Inheritable = 1u << NetBindService };
        data[1] = default;
        Check(capset(&header, data), "limit capabilities");
        Check(prctl(AmbientCapability, AmbientRaise, NetBindService, 0, 0), "allow ports below 1024");
    }

    private static void Check(int result, string action)
    {
        if (result != 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), $"cannot {action}: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}");
    }

    [StructLayout(LayoutKind.Sequential)] private struct CapabilityHeader { public uint Version; public int Pid; }
    [StructLayout(LayoutKind.Sequential)] private struct CapabilityData { public uint Effective, Permitted, Inheritable; }

    [DllImport("libc")] private static extern int setsid();
    [DllImport("libc")] private static extern int getppid();
    [DllImport("libc", SetLastError = true)] private static extern int setgroups(nuint size, nint list);
    [DllImport("libc", SetLastError = true)] private static extern int setgid(uint gid);
    [DllImport("libc", SetLastError = true)] private static extern int setuid(uint uid);
    [DllImport("libc", SetLastError = true)] private static extern int capset(CapabilityHeader* header, CapabilityData* data);
    [DllImport("libc", SetLastError = true)] private static extern int prctl(int option, nuint a, nuint b, nuint c, nuint d);
    [DllImport("libc", SetLastError = true)] private static extern int chdir([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
    [DllImport("libc", SetLastError = true)]
    private static extern int execve([MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        // LPStr means UTF-8 on Linux.
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] arguments,
        [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPStr)] string?[] environment);
}
