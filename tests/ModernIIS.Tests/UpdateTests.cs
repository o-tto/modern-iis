using System.Net.Http.Json;

namespace ModernIIS.Tests;

/// <summary>An update may never damage the settings.</summary>
public sealed class UpdateTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("update-").FullName;
    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Theory]
    [InlineData("v1.2.0", "1.2.0")]
    [InlineData("1.10.3\n", "1.10.3")]
    [InlineData("1.2", null)]
    [InlineData("1.2.3.4", null)]
    [InlineData("v1.2.0-beta", null)]
    [InlineData(null, null)]
    public void Only_full_versions_count(string? text, string? expected) => Assert.Equal(expected, Release.ParseVersion(text)?.ToString());

    /// <summary>The names that build/release.proj makes and the release workflow publishes.</summary>
    [Fact]
    public void Every_system_gets_its_own_file()
    {
        Assert.Equal("ModernIIS.exe", Release.FileNameFor(windows: true, System.Runtime.InteropServices.Architecture.X64));
        Assert.Equal("ModernIIS", Release.FileNameFor(windows: false, System.Runtime.InteropServices.Architecture.X64));
        Assert.Equal("ModernIIS-arm64", Release.FileNameFor(windows: false, System.Runtime.InteropServices.Architecture.Arm64));
    }

    private static string Answer(string tag = "v1.10.0", string host = "github.com", string digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", string name = "ModernIIS.exe") =>
        $$"""{ "tag_name": "{{tag}}", "assets": [{ "name": "{{name}}", "size": 100, "digest": "{{digest}}", "browser_download_url": "https://{{host}}/o/r/ModernIIS.exe" }] }""";

    [Fact]
    public void Only_a_release_that_can_be_checked_is_offered()
    {
        var release = Release.Parse(Answer(), "ModernIIS.exe");
        Assert.True(release.Version > new Version(1, 9, 0)); // numbers, not text
        Assert.StartsWith("0123", release.Sha256);
        foreach (var wrong in new[] { Answer(tag: "latest"), Answer(host: "example.com"), Answer(digest: ""), Answer(name: "ModernIIS"), "{}", "<html>" })
            Assert.Throws<FormatException>(() => Release.Parse(wrong, "ModernIIS.exe"));
    }

    [Fact]
    public void A_new_version_first_keeps_a_copy()
    {
        var locations = Locations.At(_data);
        Assert.Null(ConfigBackup.Make(locations, new(1, 0, 0))); // nothing to keep yet
        File.WriteAllText(locations.ConfigFile, "first");
        Directory.CreateDirectory(Path.Combine(locations.Certificates, "local"));
        File.WriteAllText(Path.Combine(locations.Certificates, "local", "key.pem"), "key");
        Assert.Null(ConfigBackup.Make(locations, new(1, 0, 0))); // the same version again

        var folder = ConfigBackup.Make(locations, new(1, 1, 0));
        Assert.NotNull(folder);
        Assert.EndsWith("-from-1.0.0", folder);
        Assert.Equal("first", File.ReadAllText(Path.Combine(folder, "modern-iis.json")));
        Assert.Equal("key", File.ReadAllText(Path.Combine(folder, "certificates", "local", "key.pem")));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));

        for (var i = 0; i < 12; i++) ConfigBackup.Make(locations, new(2, i, 0));
        Assert.Equal(10, Directory.GetDirectories(ConfigBackup.FolderIn(_data)).Length);
        Assert.Equal("first", File.ReadAllText(locations.ConfigFile));
    }

    [Fact]
    public async Task A_manager_of_another_version_cannot_change_anything()
    {
        await using var server = await TestServer.StartAsync();
        var before = File.Exists(Path.Combine(server.Data, "modern-iis.json"));
        using var client = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, token) =>
            {
                var endpoint = Locations.At(server.Data).ControlEndpoint;
                if (OperatingSystem.IsWindows())
                {
                    var pipe = new System.IO.Pipes.NamedPipeClientStream(".", endpoint, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
                    await pipe.ConnectAsync(token);
                    return pipe;
                }
                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(endpoint), token);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            },
        });
        client.DefaultRequestHeaders.Add(ControlClient.VersionHeader, "0.0.1");
        using var refused = await client.PutAsJsonAsync("http://karen/trusted-proxies", new[] { "10.0.0.1" });
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("another version", await refused.Content.ReadAsStringAsync());
        Assert.Equal(before, File.Exists(Path.Combine(server.Data, "modern-iis.json")));
        using var allowed = await client.GetAsync("http://karen/state");
        Assert.True(allowed.IsSuccessStatusCode);
        await server.Control.UpdateTrustedProxiesAsync(["10.0.0.1"]); // the right version
    }
}
