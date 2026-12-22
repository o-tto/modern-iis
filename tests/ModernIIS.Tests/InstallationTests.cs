using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using ModernIIS.Karen;

namespace ModernIIS.Tests;

/// <summary>The parts of the installer that work without administrator rights. CI also installs the real thing.</summary>
public sealed class InstallationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("install-").FullName;
    private string Folder(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void A_service_takes_over_the_sites_of_the_user()
    {
        if (!OperatingSystem.IsWindows()) return;
        var (from, to) = (Folder("user"), Folder("service"));
        var outside = Folder("outside");
        var store = new ConfigStore(Path.Combine(from, "modern-iis.json"));
        SiteConfig Site(int id, string name, string path) => new() { Id = id, Name = name, PhysicalPath = path, ApplicationPool = name, Bindings = [new() { Port = 8000 + id }] };
        var first = new ServerConfig { Sites = [Site(1, "built", Path.Combine(from, "sites", "built", "www"))], ApplicationPools = [new() { Name = "built" }] };
        store.Save(first);
        store.Save(first with { Sites = [.. first.Sites, Site(2, "own", outside)], ApplicationPools = [.. first.ApplicationPools, new() { Name = "own" }] }, "Added site 'own'");
        Directory.CreateDirectory(Path.Combine(from, "sites", "built", "www"));
        File.WriteAllText(Path.Combine(from, "sites", "built", "www", "app.db"), "data");
        File.WriteAllText(Path.Combine(from, "karen.lock"), "");

        Assert.True(Installation.Adopt(from, to));

        var adopted = new ConfigStore(Path.Combine(to, "modern-iis.json"));
        var built = Path.Combine(to, "sites", "built", "www");
        Assert.Equal([built, outside], adopted.Current.Sites.Select(s => s.PhysicalPath));
        Assert.Equal(built, Assert.Single(adopted.History()).Before.Sites[0].PhysicalPath);
        Assert.Equal("data", File.ReadAllText(Path.Combine(built, "app.db")));
        Assert.False(File.Exists(Path.Combine(to, "karen.lock")));
        Assert.True(File.Exists(Path.Combine(from, "sites", "built", "www", "app.db")));

        // An update must not bring back what the user had before the first installation.
        Assert.False(Installation.Adopt(from, to));
    }

    [Fact]
    public void Only_apps_may_write_in_their_folder()
    {
        if (!OperatingSystem.IsWindows()) return;
        Check(Folder("static"), FileSystemRights.ReadAndExecute);
        var app = Folder("app");
        File.WriteAllText(Path.Combine(app, "app.runtimeconfig.json"), "{}");
        Check(app, FileSystemRights.Modify);
    }

    [SupportedOSPlatform("windows")]
    private static void Check(string folder, FileSystemRights expected)
    {
        var account = new SecurityIdentifier("S-1-5-80-1-2-3-4-5"); // a service that does not exist
        // Cut off from the folder above, which on some machines is open to everybody.
        var directory = new DirectoryInfo(folder);
        var security = directory.GetAccessControl();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new(WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(security);

        Assert.False(InstalledService.HasAccess(folder, account));
        InstalledService.GiveAccess(folder, account.Value);
        Assert.True(InstalledService.HasAccess(folder, account));
        var rule = directory.GetAccessControl().GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().Single(r => r.IdentityReference == account);
        Assert.Equal(expected, rule.FileSystemRights & ~FileSystemRights.Synchronize);
    }
}

public sealed class SiteAccountTests
{
    [Fact]
    public void Accounts_never_change_because_folders_remember_them()
    {
        Assert.Equal(SiteAccount.WindowsSid("Shop"), SiteAccount.WindowsSid("shop"));
        Assert.NotEqual(SiteAccount.WindowsSid("Shop"), SiteAccount.WindowsSid("Shop 2"));
        Assert.Equal("S-1-5-104-3838362261-2519829067-476431067-3317948565-4215097017", SiteAccount.WindowsSid("shop"));
        Assert.Equal("modern-iis-shop-95c2c8e4", SiteAccount.LinuxName("shop"));
        Assert.All(["Ünï çödé ✓", new string('x', 64), "a.b-c"], n => Assert.Matches("^modern-iis-[a-z0-9]{0,11}-[0-9a-f]{8}$", SiteAccount.LinuxName(n)));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("", "\"\"")]
    [InlineData(@"C:\My sites\", @"""C:\My sites\\""")]
    [InlineData(@"say ""hi""", @"""say \""hi\""""")]
    public void Arguments_arrive_whole(string argument, string expected) => Assert.Equal(expected, Hank.WindowsAccount.Quote(argument));
}
