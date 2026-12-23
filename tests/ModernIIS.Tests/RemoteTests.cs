using System.Diagnostics;

namespace ModernIIS.Tests;

/// <summary>Managing Modern IIS on another server.</summary>
public sealed class RemoteTests : IDisposable
{
    private static readonly string Karen = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ModernIIS.Karen.exe" : "ModernIIS.Karen");
    private readonly string _folder = Directory.CreateTempSubdirectory("remote-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData("-oProxyCommand=calc", "root", 22)]
    [InlineData("host name", "root", 22)]
    [InlineData("", "root", 22)]
    [InlineData("example.com", "-v", 22)]
    [InlineData("example.com", "a b", 22)]
    [InlineData("example.com", "root", 0)]
    public void An_address_cannot_be_an_option_of_ssh(string host, string user, int port) => Assert.Throws<ConfigException>(() => new RemoteServer(new(host, user, port), Karen));

    [Theory]
    [InlineData("root@h: Permission denied (publickey,password).", "password", false)]
    [InlineData("@@@\nWARNING: REMOTE HOST IDENTIFICATION HAS CHANGED!\nHost key verification failed.", "ssh-keygen -R \"[h]:2222\"", false)]
    [InlineData("No ED25519 host key is known for h.\nHost key verification failed.", "does not know", false)]
    [InlineData("sudo: a password is required", "sudo without a password", false)]
    [InlineData("ssh: connect to host h port 2222: Connection refused", "Connection refused", true)]
    [InlineData("", "ended the connection", true)]
    public void Problems_are_explained_and_a_refusal_is_not_repeated(string error, string expected, bool mayRetry)
    {
        var (text, retry) = RemoteServer.Explain(error, new("h", "root", 2222, "Web server 2"));
        Assert.Contains(expected, text);
        Assert.Contains("Web server 2", text);
        Assert.Equal(mayRetry, retry);
    }

    [Fact]
    public async Task The_relay_passes_everything_on()
    {
        await using var server = await TestServer.StartAsync();
        var start = new ProcessStartInfo(Karen, ["--relay"]) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true };
        start.Environment[Locations.DataVariable] = server.Data;
        using var relay = Process.Start(start)!;
        Assert.Equal("READY", await relay.StandardOutput.ReadLineAsync());
        await relay.StandardInput.WriteAsync("GET /state HTTP/1.1\r\nHost: karen\r\nConnection: close\r\n\r\n");
        await relay.StandardInput.FlushAsync();
        Assert.Contains("\"machine\"", await relay.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(20)));
        await relay.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); // it does not stay behind
    }

    /// <summary>A script plays ssh, and runs the command here.</summary>
    [Fact]
    public async Task The_state_of_the_other_server_is_known_before_it_is_used()
    {
        if (OperatingSystem.IsWindows()) return; // the other server is always Linux
        await using var server = await TestServer.StartAsync();
        var ssh = Path.Combine(_folder, "ssh");
        File.WriteAllText(ssh, $"#!/bin/sh\nexport {Locations.DataVariable}='{server.Data}'\nfor last; do :; done\necho 'Welcome to this server'\nexec sh -c \"$last\"\n");
        File.SetUnixFileMode(ssh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var installed = Directory.CreateDirectory(Path.Combine(_folder, "it's here")).FullName.Replace("it's here", "installed");
        using var remote = new RemoteServer(new("h"), Karen) { Program = ssh, Folder = installed };

        await remote.ConnectAsync(null);
        Assert.Equal(RemoteState.NotInstalled, remote.State);
        await Assert.ThrowsAsync<ControlException>(remote.Control.GetStateAsync);

        Directory.CreateDirectory(installed);
        Directory.CreateSymbolicLink(Path.Combine(installed, "server"), AppContext.BaseDirectory);
        File.WriteAllText(Path.Combine(installed, "version.txt"), "0.1.0\nbuild");
        await remote.ConnectAsync(null);
        Assert.Equal((RemoteState.OtherVersion, new Version(0, 1, 0)), (remote.State, remote.Version));

        File.WriteAllText(Path.Combine(installed, "version.txt"), $"{Release.Own}\nbuild");
        await remote.ConnectAsync(null);
        Assert.Equal(RemoteState.Connected, remote.State);
        var states = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => remote.Control.GetStateAsync()));
        Assert.All(states, s => Assert.Equal(RunState.Started, s.Proxy));
        // An answer of the server is not a lost connection.
        Assert.Null((await Assert.ThrowsAsync<ControlException>(() => remote.Control.RemoveSiteAsync(99))).InnerException);

        // With a quote in the name, which must not end the command.
        var folder = Path.Combine(_folder, "it's here");
        Assert.Null(await remote.HasAccessAsync(Path.Combine(_folder, "nowhere"), "nobody"));
        Assert.False(await remote.HasAccessAsync(folder, "nobody")); // only this user can open the folder above it

        await server.Control.ShutdownAsync();
        await remote.ConnectAsync(null);
        Assert.Equal(RemoteState.Stopped, remote.State);
    }

    /// <summary>With a real server: see build/check-remote.sh.</summary>
    [Fact]
    public async Task A_clean_server_can_be_installed_and_managed()
    {
        if (Environment.GetEnvironmentVariable("MODERNIIS_CHECK_PACKAGE") is not { Length: > 0 } package) return;
        var questions = new List<RemoteQuestion>();
        RemoteServer Server(string user = "root") => new(new("127.0.0.1", user, 2222, "Web server 2"), Karen) { Options = [$"UserKnownHostsFile={_folder}/known"] };
        Func<RemoteQuestion, Task<string?>> Answer(string password, string key = "yes") => question => { questions.Add(question); return Task.FromResult<string?>(question.IsConfirmation ? key : password); };

        using (var stranger = Server())
        {
            Assert.Contains("does not know", (await Assert.ThrowsAsync<ControlException>(() => stranger.ConnectAsync(null))).Message);
            await Assert.ThrowsAsync<ControlException>(() => stranger.ConnectAsync(Answer("wrong-password")));
            Assert.Equal([true, false], questions.Select(q => q.IsConfirmation)); // the key, and the password only once
            Assert.False(stranger.MayRetry);
        }

        using var remote = Server();
        await remote.ConnectAsync(Answer("right-password"));
        Assert.Equal(RemoteState.NotInstalled, remote.State);
        var told = new List<string>();
        await remote.InstallAsync(package, told.Add);
        Assert.Contains(told, t => t.EndsWith("100%", StringComparison.Ordinal));
        Assert.Equal(RemoteState.Connected, remote.State);
        Assert.True((await remote.Control.GetStateAsync()).IsInstalled);

        var state = await remote.Control.GetStateAsync();
        Assert.NotEmpty(state.Addresses);
        await remote.Control.UpdateSettingsAsync(state.Settings with { StatusPage = new() { On = true, Port = 8090 } });
        await UntilAsync(async () => await StatusPageAsync((await remote.Control.GetStateAsync()).StatusPath));

        await remote.ServiceAsync("restart");
        Assert.Equal(RemoteState.Connected, remote.State);
        await remote.ServiceAsync("stop");
        Assert.Equal(RemoteState.Stopped, remote.State);
        await remote.ServiceAsync("start");
        await remote.InstallAsync(package, _ => { });
        Assert.True((await remote.Control.GetStateAsync()).Settings.StatusPage.On); // an update keeps the settings
        await UntilAsync(async () => await StatusPageAsync((await remote.Control.GetStateAsync()).StatusPath));

        using var visitor = Server("visitor");
        var refused = await Assert.ThrowsAsync<ControlException>(() => visitor.ConnectAsync(Answer("right-password")));
        Assert.Contains("may not manage", refused.Message);
        Assert.Contains("sudo", (await Assert.ThrowsAsync<ControlException>(() => visitor.InstallAsync(package, _ => { }))).Message);
    }

    private static async Task UntilAsync(Func<Task<bool>> condition)
    {
        for (var wait = Stopwatch.StartNew(); !await condition(); await Task.Delay(300)) Assert.True(wait.Elapsed < TimeSpan.FromSeconds(40), "It took too long.");
    }

    private static async Task<bool> StatusPageAsync(string path)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        try { return path != "" && (await http.GetAsync("http://127.0.0.1:8090" + path)).IsSuccessStatusCode; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }
}
