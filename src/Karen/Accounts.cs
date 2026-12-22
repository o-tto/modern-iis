using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <param name="Uid">Linux only, like the groups.</param>
/// <param name="Shared">The group of all sites, for the account of a site.</param>
/// <param name="BuiltIn">One of the two accounts that Windows has for services.</param>
internal sealed record Account(string Name, uint Uid = 0, uint Gid = 0, uint? Shared = null, bool BuiltIn = false)
{
    /// <summary>What file permissions know the account by.</summary>
    public string Identity => !OperatingSystem.IsWindows() ? Name : BuiltIn ? (Name == "LocalService" ? "S-1-5-19" : "S-1-5-20") : SiteAccount.WindowsSid(Name);
    /// <summary>What a person knows it by.</summary>
    public string Title => !OperatingSystem.IsWindows() ? Name : $@"{(BuiltIn ? "NT AUTHORITY" : SiteAccount.WindowsDomain)}\{Name}";
}

/// <summary>
/// The restricted accounts: one for every site, one for the proxy and one for builds. Used by the background service
/// (LocalSystem or root), and created when missing. Otherwise everything runs under the account that started Karen.
/// </summary>
internal sealed class Accounts
{
    public const string AdminGroup = "modern-iis-admins";
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Account> _known = [];
    private bool _separate;

    public Account? Proxy { get; private set; }
    /// <summary>Runs the code in repositories while they are built, so it cannot touch the running apps.</summary>
    public Account? Build { get; private set; }
    public uint? AdminGid { get; private init; }

    public static Accounts Prepare()
    {
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!identity.IsSystem) return new Accounts();
            WindowsAccounts.Prepare();
            return new Accounts().Separate();
        }
        if (!Environment.IsPrivilegedProcess) return new Accounts();
        foreach (var group in new[] { AdminGroup, SiteAccount.LinuxGroup }) if (FindGid(group) is null) Execute("groupadd", "--system", group);
        return new Accounts { AdminGid = FindGid(AdminGroup) }.Separate();
    }

    private Accounts Separate()
    {
        _separate = true;
        // A pool name cannot contain a dollar sign, so no site ever gets one of these.
        Proxy = Ensure(OperatingSystem.IsWindows() ? "proxy$" : "modern-iis-proxy");
        Build = Ensure(OperatingSystem.IsWindows() ? "build$" : "modern-iis-build");
        return this;
    }

    /// <summary>The account of one site. Null when Karen has no right to make accounts.</summary>
    public Account? For(string pool) => !_separate ? null : OperatingSystem.IsWindows() ? Ensure(pool) : Ensure(SiteAccount.LinuxName(pool)) with { Shared = FindGid(SiteAccount.LinuxGroup) };

    /// <summary>The user that was chosen for this pool, or else its own account.</summary>
    public Account? Of(PoolConfig pool)
    {
        if (!_separate || pool.RunAs == "") return For(pool.Name);
        if (OperatingSystem.IsWindows()) return new(pool.RunAs, BuiltIn: true);
        var user = Find(pool.RunAs) ?? throw new InvalidOperationException($"There is no user '{pool.RunAs}' on this machine.");
        // A mistake in a website would otherwise be a mistake with all rights.
        return user.Uid == 0 || user.Name == Proxy?.Name || user.Name == Build?.Name ? throw new InvalidOperationException($"A site cannot run as '{pool.RunAs}'.") : user;
    }

    /// <summary>What the manager shows. Does not make the account.</summary>
    public string TitleFor(PoolConfig pool) => _separate && pool.RunAs != "" ? pool.RunAs : TitleFor(pool.Name);
    private string TitleFor(string pool) => !_separate ? Environment.UserName : new Account(OperatingSystem.IsWindows() ? pool : SiteAccount.LinuxName(pool)).Title;

    private Account Ensure(string name)
    {
        lock (_lock)
        {
            if (_known.TryGetValue(name, out var known)) return known;
            if (OperatingSystem.IsWindows()) { WindowsAccounts.Ensure(name); return _known[name] = new(name); }
            if (Find(name) is null) Execute("useradd", "--system", "--user-group", "--no-create-home", "--home-dir", "/nonexistent", "--shell", "/usr/sbin/nologin", name);
            return _known[name] = Find(name) ?? throw new InvalidOperationException($"The account '{name}' could not be created.");
        }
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

/// <summary>
/// Accounts without a password that only exist inside Windows, the same kind as "IIS APPPOOL\name".
/// Windows forgets the names at a restart, so they are given again; the numbers stay the same.
/// </summary>
[SupportedOSPlatform("windows")]
internal static unsafe class WindowsAccounts
{
    public static void Prepare() => Map(null, SiteAccount.WindowsAuthority);

    public static void Ensure(string name)
    {
        var sid = SiteAccount.WindowsSid(name);
        var status = Map(name, sid);
        // Refused when the name is already known, so what counts is where it leads.
        try { if (new NTAccount(SiteAccount.WindowsDomain, name).Translate(typeof(SecurityIdentifier)).Value != sid) throw new IdentityNotMappedException(); }
        catch (IdentityNotMappedException) { throw new InvalidOperationException($"Windows did not make the account '{name}' (0x{status:X})."); }
        AllowServiceLogon(sid);
    }

    private static uint Map(string? name, string sid)
    {
        fixed (char* domain = SiteAccount.WindowsDomain) fixed (char* account = name) fixed (byte* bytes = Bytes(sid))
        {
            var input = new MappingInput { Domain = Text(domain, SiteAccount.WindowsDomain.Length), Account = Text(account, name?.Length ?? 0), Sid = (nint)bytes };
            nint output = 0;
            var status = LsaManageSidNameMapping(0, &input, &output);
            if (output != 0) LsaFreeMemory(output);
            return status;
        }
    }

    private static void AllowServiceLogon(string sid)
    {
        const string right = "SeServiceLogonRight";
        const uint createAccount = 0x10, lookupNames = 0x800;
        var attributes = stackalloc byte[48];
        new Span<byte>(attributes, 48).Clear();
        var status = LsaOpenPolicy(0, attributes, createAccount | lookupNames, out var policy);
        if (status == 0)
        {
            fixed (char* text = right) fixed (byte* bytes = Bytes(sid)) { var name = Text(text, right.Length); status = LsaAddAccountRights(policy, bytes, &name, 1); }
            LsaClose(policy);
        }
        if (status != 0) throw new InvalidOperationException($"Windows did not let the accounts of the sites start in the background (0x{status:X}).");
    }

    private static byte[] Bytes(string sid)
    {
        var identifier = new SecurityIdentifier(sid);
        var bytes = new byte[identifier.BinaryLength];
        identifier.GetBinaryForm(bytes, 0);
        return bytes;
    }

    private static UnicodeText Text(char* text, int length) => new() { Length = (ushort)(length * 2), Maximum = (ushort)(length * 2), Buffer = (nint)text };

    [StructLayout(LayoutKind.Sequential)] private struct UnicodeText { public ushort Length, Maximum; public nint Buffer; }
    [StructLayout(LayoutKind.Sequential)] private struct MappingInput { public UnicodeText Domain, Account; public nint Sid; public uint Flags; }

    [DllImport("advapi32")] private static extern uint LsaManageSidNameMapping(int operation, MappingInput* input, nint* output);
    [DllImport("advapi32")] private static extern uint LsaFreeMemory(nint memory);
    [DllImport("advapi32")] private static extern uint LsaOpenPolicy(nint system, byte* attributes, uint access, out nint policy);
    [DllImport("advapi32")] private static extern uint LsaAddAccountRights(nint policy, byte* sid, UnicodeText* rights, uint count);
    [DllImport("advapi32")] private static extern uint LsaClose(nint policy);
}
