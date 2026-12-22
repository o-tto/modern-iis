namespace ModernIIS.Tests;

public sealed class ConfigTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("becca-").FullName;
    private string File_ => Path.Combine(_folder, "modern-iis.json");
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private ServerConfig WithSite(string name = "Shop", string host = "", int port = 80, string address = "*") => new()
    {
        Sites = [new() { Id = 1, Name = name, PhysicalPath = _folder, ApplicationPool = "Shop", Bindings = [new() { Host = host, Port = port, Address = address }] }],
        ApplicationPools = [new() { Name = "Shop", Environment = new Dictionary<string, string> { ["A"] = "1" } }],
    };

    [Fact]
    public void Saved_configuration_loads_again()
    {
        new ConfigStore(File_).Save(WithSite(host: "shop.example.com"));
        var loaded = new ConfigStore(File_).Current;
        Assert.Equal("shop.example.com", loaded.Sites[0].Bindings[0].Host);
        Assert.Equal("1", loaded.ApplicationPools[0].Environment["A"]);
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(File_));
    }

    [Fact]
    public void Edits_made_by_hand_are_never_overwritten()
    {
        var store = new ConfigStore(File_);
        store.Save(WithSite());
        File.AppendAllText(File_, "\n");
        Assert.Contains("edited outside", Assert.Throws<ConfigException>(() => store.Save(WithSite(port: 81))).Message);
    }

    [Theory]
    [InlineData("""{ "sites": [], "aplicationPools": [] }""")]
    [InlineData("""{ "sites": [ { "id": 1 } ] }""")]
    [InlineData("not json")]
    public void Broken_files_are_refused(string content)
    {
        File.WriteAllText(File_, content);
        Assert.Throws<ConfigException>(() => new ConfigStore(File_));
    }

    [Theory]
    [InlineData("..", "", 80, "*")]
    [InlineData("a/b", "", 80, "*")]
    [InlineData("", "", 80, "*")]
    [InlineData("Shop", "bad host", 80, "*")]
    [InlineData("Shop", "a.*.com", 80, "*")]
    [InlineData("Shop", "", 0, "*")]
    [InlineData("Shop", "", 80, "somewhere")]
    public void Invalid_sites_are_refused(string name, string host, int port, string address) =>
        Assert.NotEmpty(ConfigValidator.Validate(WithSite(name, host, port, address)));

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("shop.example.com")]
    [InlineData("*.example.com")]
    public void Normal_host_names_are_accepted(string host) => Assert.Empty(ConfigValidator.Validate(WithSite(host: host)));

    [Fact]
    public void Every_change_with_a_description_can_be_undone()
    {
        var store = new ConfigStore(File_);
        store.Save(WithSite(), "Added site 'Shop'");
        store.Save(WithSite(port: 81), "Changed site 'Shop'");
        store.Save(WithSite(port: 82)); // starting and stopping are not worth remembering
        var history = new ConfigStore(File_).History();
        Assert.Equal(["Changed site 'Shop'", "Added site 'Shop'"], history.Select(h => h.Description));
        Assert.Equal(80, store.FindHistory(history[0].Id).Before.Sites[0].Bindings[0].Port);
        Assert.Empty(history[1].Before.Sites);
        for (var i = 0; i < 105; i++) store.Save(WithSite(port: 100 + i), $"Change {i}");
        Assert.Equal(100, store.History().Count);
        Assert.Equal("Change 104", store.History()[0].Description);
    }

    [Theory]
    [InlineData(CertificateSource.Local, "shop.local", "shop.local", null)]
    [InlineData(CertificateSource.Local, "*.shop.local", "www.shop.local", null)]
    [InlineData(CertificateSource.Local, "*.shop.local", "a.b.shop.local", "not valid for")]
    [InlineData(CertificateSource.Local, "192.168.1.5", "", null)]
    [InlineData(CertificateSource.LetsEncrypt, "shop.example.com", "shop.example.com", null)]
    [InlineData(CertificateSource.LetsEncrypt, "shop.example.com", "blog.example.com", "not valid for")]
    [InlineData(CertificateSource.LetsEncrypt, "localhost", "localhost", "public domain")]
    [InlineData(CertificateSource.LetsEncrypt, "nas.local", "nas.local", "public domain")]
    [InlineData(CertificateSource.LetsEncrypt, "*.example.com", "a.example.com", "wildcards")]
    public void Certificates_must_fit_their_binding(CertificateSource source, string certificateHost, string host, string? error)
    {
        var config = WithSite();
        config = config with
        {
            LetsEncrypt = new() { AcceptedTerms = true },
            Certificates = [new() { Name = "C", Source = source, Hosts = [certificateHost] }],
            Sites = [config.Sites[0] with { Bindings = [new() { Protocol = "https", Port = 443, Host = host, Certificate = "C" }] }],
        };
        var errors = ConfigValidator.Validate(config);
        if (error is null) Assert.Empty(errors); else Assert.Contains(error, Assert.Single(errors));
        Assert.Contains("does not exist", Assert.Single(ConfigValidator.Validate(config with { Certificates = [] })));
    }

    [Theory]
    [InlineData("o-tto/shop", "", "", null)]
    [InlineData("https://github.com/o-tto/shop.git", "claude/new-page", "src/Shop", null)]
    [InlineData("https://user:secret@github.com/o-tto/shop", "", "", "Leave the password")]
    [InlineData("http://example.com/shop", "", "", "is not a repository")]
    [InlineData("--upload-pack=evil", "", "", "is not a repository")]
    [InlineData("o-tto/shop", "--upload-pack=evil", "", "not a valid branch")]
    [InlineData("o-tto/shop", "", "../other", "inside the repository")]
    public void Repositories_are_checked(string repository, string branch, string project, string? error)
    {
        var config = WithSite();
        var errors = ConfigValidator.Validate(config with { Sites = [config.Sites[0] with { Deployment = new() { Repository = DeploymentConfig.FullAddress(repository), Branch = branch, Project = project, Folder = "Shop" } }] });
        if (error is null) Assert.Empty(errors); else Assert.Contains(error, Assert.Single(errors));
    }

    [Theory]
    [InlineData("http://10.8.0.2:8080", null)]
    [InlineData("https://home.example.com/", null)]
    [InlineData("10.8.0.2:8080", "needs the address")]
    [InlineData("http://10.8.0.2/app", "without a path")]
    public void Forwarding_needs_a_plain_address(string target, string? error)
    {
        var config = WithSite();
        var errors = ConfigValidator.Validate(config with { ApplicationPools = [], Sites = [config.Sites[0] with { Type = SiteType.Proxy, PhysicalPath = "", ApplicationPool = "", ForwardTo = target }] });
        if (error is null) Assert.Empty(errors); else Assert.Contains(error, Assert.Single(errors));
        Assert.Contains("not an IP address", Assert.Single(ConfigValidator.Validate(config with { TrustedProxies = ["10.8.0.1", "10.8.0.0/24", "fd00::/8", "vpn"] })));
    }

    [Fact]
    public void One_port_is_either_http_or_https()
    {
        var config = WithSite(host: "a.test", port: 443);
        var secure = new BindingConfig { Protocol = "https", Port = 443, Host = "b.test", Certificate = "C" };
        config = config with { Certificates = [new() { Name = "C", Hosts = ["b.test"] }], Sites = [config.Sites[0] with { Bindings = [.. config.Sites[0].Bindings, secure] }] };
        Assert.Contains("both http and https", Assert.Single(ConfigValidator.Validate(config)));
    }

    [Fact]
    public void Two_sites_cannot_share_a_binding()
    {
        var config = WithSite();
        config = config with
        {
            Sites = [.. config.Sites, config.Sites[0] with { Id = 2, Name = "Blog", ApplicationPool = "Blog" }],
            ApplicationPools = [.. config.ApplicationPools, new() { Name = "Blog" }],
        };
        Assert.Contains("already used", Assert.Single(ConfigValidator.Validate(config)));
    }
}
