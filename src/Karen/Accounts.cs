using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ModernIIS.Karen;

internal sealed record Account(string Name, uint Uid, uint Gid);

/// <summary>
/// The restricted accounts for apps and proxy. Used when Karen runs as root, and created when missing.
/// Without root, everything runs under the account that started Karen.
/// </summary>
internal sealed class Accounts
{
    public const string AdminGroup = "modern-iis-admins";

    public Account? App { get; private init; }
    public Account? Proxy { get; private init; }
    /// <summary>Runs the code in repositories while they are built, so it cannot touch the running apps.</summary>
    public Account? Build { get; private init; }
    public uint? AdminGid { get; private init; }
    public string AppName => App?.Name ?? Environment.UserName;

    public static Accounts Prepare()
    {
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.IsSystem) throw new InvalidOperationException("Karen cannot run as LocalSystem yet, because the apps would get full control of this machine. Start her from a normal account, or install Modern IIS.");
            return new Accounts();
        }
        if (!Environment.IsPrivilegedProcess) return new Accounts();
        if (FindGid(AdminGroup) is null) Execute("groupadd", "--system", AdminGroup);
        return new Accounts { App = Ensure("modern-iis-app"), Proxy = Ensure("modern-iis-proxy"), Build = Ensure("modern-iis-build"), AdminGid = FindGid(AdminGroup) };
    }

    private static Account Ensure(string name)
    {
        if (Find(name) is { } existing) return existing;
        Execute("useradd", "--system", "--user-group", "--no-create-home", "--home-dir", "/nonexistent", "--shell", "/usr/sbin/nologin", name);
        return Find(name) ?? throw new InvalidOperationException($"The account '{name}' could not be created.");
    }

    private static Account? Find(string name) => File.ReadLines("/etc/passwd").Select(l => l.Split(':'))
        .Where(f => f.Length > 3 && f[0] == name).Select(f => new Account(name, uint.Parse(f[2]), uint.Parse(f[3]))).FirstOrDefault();

    private static uint? FindGid(string name) => File.ReadLines("/etc/group").Select(l => l.Split(':'))
        .Where(f => f.Length > 2 && f[0] == name).Select(f => (uint?)uint.Parse(f[2])).FirstOrDefault();

    private static void Execute(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardError = true })!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException($"{program} failed: {error.Trim()}");
    }

    public static void GiveTo(string path, uint? uid, uint? gid)
    {
        if (lchown(path, uid ?? uint.MaxValue, gid ?? uint.MaxValue) != 0) throw new IOException($"Cannot change the owner of {path}.");
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int lchown([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint uid, uint gid);
}
