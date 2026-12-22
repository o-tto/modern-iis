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
