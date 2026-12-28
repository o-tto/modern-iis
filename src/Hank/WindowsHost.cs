using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ModernIIS.Hank;

internal static class WindowsHost
{
    private const uint KillOnJobClose = 0x2000;
    private const int ExtendedLimitInformation = 9;

    public static int Run(Options options)
    {
        // Everything in this job dies with this process, including what the app starts itself.
        var job = CreateJobObjectW(0, null);
        var limits = new ExtendedLimits { Basic = new() { LimitFlags = KillOnJobClose } };
        if (job == 0 || !SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf<ExtendedLimits>())
            || !AssignProcessToJobObject(job, GetCurrentProcess()))
            throw new Win32Exception();
        // So that Karen can ask Windows what everything in the job uses.
        if (!options.OwnInput) Tell("JOB", job);

        SetConsoleCtrlHandler(0, false); // the app must notice Ctrl+C even if this process was told to ignore it

        if (options.Account is { } account) return WindowsAccount.Run(options, account, () => Listen(options));

        var start = new ProcessStartInfo(options.Program, options.Arguments) { WorkingDirectory = options.Directory, UseShellExecute = false, RedirectStandardInput = true };
        start.Environment.Clear();
        foreach (var (name, value) in Options.AppEnvironment()) start.Environment[name] = value;
        using var app = Process.Start(start)!;
        app.StandardInput.Close();
        Tell("PID", app.Id);
        Listen(options);
        app.WaitForExit();
        return app.ExitCode;
    }

    public static void Tell(string what, long number)
    {
        Console.Out.WriteLine($"HANK-{what} {number}");
        Console.Out.Flush();
    }

    private static void Listen(Options options)
    {
        SetConsoleCtrlHandler(0, true);
        if (options.OwnInput) return;
        new Thread(() =>
        {
            // "stop" asks for a clean stop. End of input means Karen is gone.
            if (Console.In.ReadLine() == "stop") GenerateConsoleCtrlEvent(0, 0);
            else Environment.Exit(125);
            if (Console.In.ReadLine() is null) Environment.Exit(125);
        }) { IsBackground = true }.Start();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long PerProcessTime, PerJobTime;
        public uint LimitFlags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern nint CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetInformationJobObject(nint job, int kind, ref ExtendedLimits limits, int size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32")] private static extern bool SetConsoleCtrlHandler(nint handler, bool add);
    [DllImport("kernel32")] private static extern bool GenerateConsoleCtrlEvent(uint kind, uint group);
}
