using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace ModernIIS.Hank;

/// <summary>Runs the app as the account of its site. .NET itself can only do that for accounts with a password. Needs LocalSystem.</summary>
internal static unsafe class WindowsAccount
{
    private const int Service = 5, VirtualAccount = 4, Inherit = 1, UseStandardHandles = 0x100, UnicodeEnvironment = 0x400;
    private const int AccessDenied = 5, BadDirectory = 267;

    /// <param name="account">Domain\name.</param>
    public static int Run(Options options, string account, Action started)
    {
        var parts = account.Split('\\');
        // LocalSystem has these rights, but they have to be switched on.
        foreach (var right in new[] { "SeTcbPrivilege", "SeAssignPrimaryTokenPrivilege", "SeIncreaseQuotaPrivilege", "SeBackupPrivilege", "SeRestorePrivilege" }) SwitchOn(right);
        if (!LogonUserExExW(parts[1], parts[0], null, Service, parts[0] == "NT AUTHORITY" ? 0 : VirtualAccount, 0, out var token, 0, 0, 0, 0)) throw Problem($"cannot sign in as '{account}'");
        fixed (char* name = parts[1])
        {
            // The app gets its own folders for temporary files and keys, such as those of login cookies.
            var profile = new ProfileInfo { Size = sizeof(ProfileInfo), Flags = 1 /* no messages on the screen */, User = (nint)name };
            if (!LoadUserProfileW(token, ref profile)) throw Problem($"cannot open the profile of '{account}'");
            try { return Start(options, account, token, started); }
            finally { UnloadUserProfile(token, profile.Profile); }
        }
    }

    private static void SwitchOn(string right)
    {
        const uint adjustAndQuery = 0x28;
        if (!OpenProcessToken(GetCurrentProcess(), adjustAndQuery, out var token)) throw Problem("cannot open the own account");
        var change = new RightChange { Count = 1, State = 2 };
        if (!LookupPrivilegeValueW(null, right, out change.Id) || !AdjustTokenPrivileges(token, false, ref change, 0, 0, 0) || Marshal.GetLastPInvokeError() != 0) throw Problem($"has no {right}");
        CloseHandle(token);
    }

    private static int Start(Options options, string account, nint token, Action started)
    {
        using var nothing = new FileStream("NUL", FileMode.Open, FileAccess.Read);
        nint own = GetStdHandle(-10), output = GetStdHandle(-11), error = GetStdHandle(-12), input = options.OwnInput ? own : nothing.SafeFileHandle.DangerousGetHandle();
        // The app must not hold the line to Karen, unless it is meant for the app.
        SetHandleInformation(own, Inherit, 0);
        foreach (var handle in new[] { input, output, error }) SetHandleInformation(handle, Inherit, Inherit);
        var startup = new StartupInfo { Size = sizeof(StartupInfo), Flags = UseStandardHandles, Input = input, Output = output, Error = error };
        var command = new StringBuilder(Quote(options.Program));
        foreach (var argument in options.Arguments) command.Append(' ').Append(Quote(argument));

        ProcessInfo process;
        fixed (char* environment = EnvironmentFor(token))
            if (!CreateProcessAsUserW(token, null, command, 0, 0, true, UnicodeEnvironment, (nint)environment, options.Directory, ref startup, out process))
            {
                if (Marshal.GetLastPInvokeError() is AccessDenied or BadDirectory)
                {
                    Console.Error.WriteLine($"The account '{account}' cannot open {options.Directory}. Open Basic Settings of the site and choose OK, and the manager offers to give it access.");
                    return 126;
                }
                throw Problem($"cannot run {options.Program}");
            }
        CloseHandle(process.Thread);
        if (!options.OwnInput) WindowsHost.Tell("PID", process.Id);
        started();
        _ = WaitForSingleObject(process.Process, uint.MaxValue);
        GetExitCodeProcess(process.Process, out var code);
        return (int)code;
    }

    private static string EnvironmentFor(nint token)
    {
        if (!CreateEnvironmentBlock(out var block, token, inherit: false)) throw Problem("cannot read the environment of the account");
        var all = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var next = (char*)block; *next != 0;)
        {
            var line = new string(next);
            next += line.Length + 1;
            var split = line.IndexOf('=', 1); // names such as "=C:" begin with one
            // Settings of this machine for .NET are not meant for the apps.
            if (split > 0 && !line.StartsWith("ASPNETCORE_", StringComparison.OrdinalIgnoreCase) && !line.StartsWith("DOTNET_", StringComparison.OrdinalIgnoreCase)) all[line[..split]] = line[(split + 1)..];
        }
        DestroyEnvironmentBlock(block);
        foreach (var (name, value) in Options.AppEnvironment()) all[name] = value;
        return string.Concat(all.Select(v => $"{v.Key}={v.Value}\0")) + "\0";
    }

    /// <summary>The way in which Windows programs take their arguments apart again.</summary>
    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"')) return argument;
        var result = new StringBuilder("\"");
        var slashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\') { slashes++; continue; }
            result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return result.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static Win32Exception Problem(string what)
    {
        var code = Marshal.GetLastPInvokeError();
        return new(code, $"{what}: {new Win32Exception(code).Message}");
    }

    private struct ProfileInfo { public int Size, Flags; public nint User, Path, DefaultPath, Server, Policy, Profile; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct RightChange { public int Count; public long Id; public int State; }
    private struct ProcessInfo { public nint Process, Thread; public int Id, ThreadId; }
    private struct StartupInfo
    {
        public int Size;
        public nint Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, MoreSize;
        public nint More, Input, Output, Error;
    }

    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LogonUserExExW(string user, string domain, string? password, int type, int provider, nint groups, out nint token, nint sid, nint profile, nint length, nint quota);
    [DllImport("advapi32", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out nint token);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LookupPrivilegeValueW(string? system, string name, out long id);
    [DllImport("advapi32", SetLastError = true)] private static extern bool AdjustTokenPrivileges(nint token, bool disableAll, ref RightChange change, int length, nint previous, nint needed);
    [DllImport("kernel32")] private static extern nint GetCurrentProcess();
    [DllImport("userenv", SetLastError = true)] private static extern bool LoadUserProfileW(nint token, ref ProfileInfo profile);
    [DllImport("userenv", SetLastError = true)] private static extern bool UnloadUserProfile(nint token, nint profile);
    [DllImport("userenv", SetLastError = true)] private static extern bool CreateEnvironmentBlock(out nint block, nint token, bool inherit);
    [DllImport("userenv")] private static extern bool DestroyEnvironmentBlock(nint block);
    [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(nint token, string? application, StringBuilder command, nint processAttributes, nint threadAttributes, bool inherit, uint flags, nint environment, string directory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32")] private static extern nint GetStdHandle(int which);
    [DllImport("kernel32")] private static extern bool SetHandleInformation(nint handle, uint mask, uint flags);
    [DllImport("kernel32")] private static extern uint WaitForSingleObject(nint handle, uint milliseconds);
    [DllImport("kernel32")] private static extern bool GetExitCodeProcess(nint process, out uint code);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
