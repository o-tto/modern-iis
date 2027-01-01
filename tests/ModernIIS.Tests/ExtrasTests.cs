using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using ModernIIS.Karen;

namespace ModernIIS.Tests;

/// <summary>What the server does besides hosting.</summary>
public sealed class ExtrasTests
{
    private static async Task<SiteConfig> SiteAsync(TestServer server, int id) => (await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == id).Config;

    [Fact]
    public async Task Tasks_ask_an_address_or_run_a_command()
    {
        await using var server = await TestServer.StartAsync();
        var (id, _) = await server.AddSiteAsync("Jobs");
        await server.Control.PoolActionAsync("Jobs", "sleep");
        await server.WaitForPoolAsync("Jobs", RunState.Sleeping);
        await server.Control.UpdateTasksAsync([new() { Name = "Visit", SiteId = id, Path = "/pid", At = "03:00" }, new() { Name = "Wrong", SiteId = id, Path = "/nothing", EveryMinutes = 60 },
            new() { Name = "Command", SiteId = id, Command = "dotnet --list-runtimes", EveryMinutes = 60 }]);
        foreach (var name in new[] { "Visit", "Wrong", "Command" }) await server.Control.RunTaskAsync(name);
        TaskState Of(ServerState state, string name) => state.Tasks.Single(t => t.Config.Name == name);
        await server.UntilAsync(async () => (await server.Control.GetStateAsync()).Tasks.All(t => t is { IsBusy: false, Result: not null }));
        var state = await server.Control.GetStateAsync();
        Assert.False(Of(state, "Visit").Failed);
        Assert.Contains("404", Of(state, "Wrong").Result);
        Assert.False(Of(state, "Command").Failed, Of(state, "Command").Result);
        Assert.Contains(await server.Control.GetOutputAsync("Jobs"), l => l.Text.Contains("Microsoft.NETCore.App"));
        await server.Control.RemoveSiteAsync(id);
        Assert.Empty((await server.Control.GetStateAsync()).Tasks);
    }

    [Fact]
    public async Task A_backup_brings_everything_back_on_another_server()
    {
        await using var first = await TestServer.StartAsync();
        var folder = Directory.CreateTempSubdirectory("backup-site-").FullName;
        var file = new MemoryStream();
        try
        {
            Directory.CreateDirectory(Path.Combine(folder, "deep"));
            File.WriteAllText(Path.Combine(folder, "index.html"), "inhoud");
            File.WriteAllBytes(Path.Combine(folder, "deep", "large.bin"), [.. Enumerable.Range(0, 3_000_000).Select(i => (byte)(i * 7))]);
            var (_, port) = await first.AddSiteAsync("Moved", path: folder);
            await first.Control.SetSecretAsync("mail", "geheim");
            await Assert.ThrowsAsync<ControlException>(() => first.Control.BackupAsync("kort", new MemoryStream()));
            await first.Control.BackupAsync("een lang wachtwoord", file);
            await first.DisposeAsync();
            Directory.Delete(folder, recursive: true);

            await using var second = await TestServer.StartAsync();
            await Assert.ThrowsAsync<ControlException>(() => second.Control.RestoreBackupAsync("een ander wachtwoord", new MemoryStream(file.ToArray())));
            Assert.Empty((await second.Control.GetStateAsync()).Sites);
            await second.Control.RestoreBackupAsync("een lang wachtwoord", new MemoryStream(file.ToArray()));
            await second.WaitForPoolAsync("Moved", RunState.Started);
            Assert.Equal("inhoud", await second.GetAsync(port, "/"));
            Assert.Contains("mail", (await second.Control.GetStateAsync()).Secrets);
            var site = (await second.Control.GetStateAsync()).Sites.Single().Config;
            Assert.StartsWith(second.Data, site.PhysicalPath);
            Assert.Equal(3_000_000, new FileInfo(Path.Combine(site.PhysicalPath, "deep", "large.bin")).Length);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task A_server_makes_backups_and_watches_others_by_itself()
    {
        await using var server = await TestServer.StartAsync(new Dictionary<string, string> { ["MODERNIIS_LOOK_SECONDS"] = "1" });
        var (_, port) = await server.AddSiteAsync("Watched");
        var settings = (await server.Control.GetStateAsync()).Settings with { Backups = new() { On = true }, WatchedAddresses = [$"http://127.0.0.1:{port}/", $"http://127.0.0.1:{TestServer.FreePort()}/"] };
        await Assert.ThrowsAsync<ControlException>(() => server.Control.UpdateSettingsAsync(settings)); // no password
        await Assert.ThrowsAsync<ControlException>(() => server.Control.SetSecretAsync("backup", "kort"));
        await server.Control.SetSecretAsync("backup", "een lang wachtwoord");
        await server.Control.UpdateSettingsAsync(settings);
        await server.UntilAsync(async () => await server.Control.GetStateAsync() is { Backup: { Last: not null, IsBusy: false }, Watched: [{ Checked: not null, Problem: null }, { Problem: not null }] } s && s.Events.Any(e => e.Level == "Error" && e.Source.StartsWith("Watch", StringComparison.Ordinal)));
        Assert.Single(Directory.GetFiles(Path.Combine(server.Data, "backups"), "*.backup"));
    }

    [Fact]
    public async Task A_copy_has_the_same_settings_and_its_own_process()
    {
        await using var server = await TestServer.StartAsync();
        var (id, port) = await server.AddSiteAsync("Original");
        var pool = (await server.PoolAsync("Original")).Config;
        await server.Control.UpdatePoolAsync(pool with { Environment = new Dictionary<string, string> { ["COLOUR"] = "blue" }, SecretVariables = ["COLOUR"] });
        var other = TestServer.FreePort();
        await server.Control.CopySiteAsync(id, new("Second", new() { Port = other }, TestServer.SampleApp));
        await server.WaitForPoolAsync("Second", RunState.Started);
        Assert.Contains("blue", await server.GetAsync(other, "/env/COLOUR"));
        Assert.NotEqual(await server.GetAsync(port, "/pid"), await server.GetAsync(other, "/pid"));
        await server.UntilAsync(async () => (await server.Control.GetLoadAsync("Second")).Any(p => p.Memory > 1_000_000));
    }

    [Fact]
    public async Task Programs_that_an_app_starts_count_with_the_app()
    {
        await using var server = await TestServer.StartAsync();
        var (_, port) = await server.AddSiteAsync("Busy");
        await server.AddSiteAsync("Quiet");
        await server.UntilAsync(async () => (await server.Control.GetLoadAsync("Busy")).Any(p => p.Memory > 1_000_000));
        Assert.Empty((await server.PoolAsync("Busy")).Others);
        await server.GetAsync(port, "/work?count=2&seconds=11");

        // At most one core each, of the whole computer. Other tests may take a part.
        var core = 100.0 / Environment.ProcessorCount;
        PoolState state = null!;
        await server.UntilAsync(async () => (state = await server.PoolAsync("Busy")).Others is [{ Count: 2 } two] && two.Cpu > core * 0.5);
        var work = Assert.Single(state.Others);
        Assert.StartsWith("ModernIIS.Sampl", work.Name);
        Assert.InRange(work.Memory, 120_000_000, 400_000_000);
        Assert.InRange(work.Cpu, core * 0.5, core * 2.2);
        Assert.True(state.TotalMemoryBytes >= state.MemoryBytes + 120_000_000);
        var load = (await server.Control.GetLoadAsync("Busy")).Last();
        Assert.True(load.Memory > 120_000_000);
        Assert.InRange(load.Cpu, core * 0.5, Math.Min(100, core * 3.5));
        Assert.Empty((await server.PoolAsync("Quiet")).Others);
        Assert.InRange((await server.Control.GetLoadAsync("Quiet")).Max(p => p.Memory), 1, 120_000_000);

        // And they are gone again when they stop.
        await server.UntilAsync(async () => (await server.PoolAsync("Busy")).Others.Count == 0);
        var last = (await server.Control.GetLoadAsync("Busy")).Last();
        Assert.InRange(last.Memory, 1, 120_000_000);

        // One that lives shorter than the time between two measurements counts too, and once.
        var before = (await server.Control.GetLoadAsync("Busy")).Length;
        await server.GetAsync(port, "/work-and-wait?seconds=2");
        await server.UntilAsync(async () => (await server.Control.GetLoadAsync("Busy")).Length >= before + 2);
        var points = await server.Control.GetLoadAsync("Busy");
        var spent = Enumerable.Range(before, points.Length - before).Sum(i => points[i].Cpu / core * (points[i].Time - points[i - 1].Time).TotalSeconds);
        Assert.True(spent is > 1.8 and < 3.5, $"Measured {spent:0.00} seconds of the processor instead of about 2: {string.Join(", ", points.Skip(before - 1))}");
    }

    [Fact]
    public async Task The_checks_find_what_is_wrong()
    {
        await using var server = await TestServer.StartAsync();
        var (id, port) = await server.AddSiteAsync("Checked", host: "app.localhost");
        var items = await server.Control.CheckSiteAsync(id);
        Assert.DoesNotContain(items, i => i.Level == CheckLevel.Problem);
        Assert.Contains(items, i => i is { Title: "Start page", Level: CheckLevel.Good });
        Assert.Contains(await server.Control.CheckSecurityAsync(id), i => i is { Title: "X-Content-Type-Options", Level: CheckLevel.Warning });
        await server.Control.UpdateSiteAsync(await SiteAsync(server, id) with { ResponseHeaders = new Dictionary<string, string> { ["X-Content-Type-Options"] = "nosniff" } });
        Assert.Contains(await server.Control.CheckSecurityAsync(id), i => i is { Title: "X-Content-Type-Options", Level: CheckLevel.Good });

        using var taken = new TcpListener(IPAddress.Any, 0);
        taken.Start();
        var busy = ((IPEndPoint)taken.LocalEndpoint).Port;
        var before = await server.Control.CheckNewAsync(new("New", Path.Combine(server.Data, "nothing"), new() { Port = busy }, true));
        Assert.Contains(before, i => i.Title == $"Port {busy}");
        Assert.Contains(before, i => i.Title == "Folder");
        Assert.DoesNotContain(await server.Control.CheckNewAsync(new("New", TestServer.SampleApp, new() { Port = port, Host = "two.localhost" }, true)), i => i.Level != CheckLevel.Good);
        await server.Control.PoolActionAsync("Checked", "stop");
        await server.WaitForPoolAsync("Checked", RunState.Stopped);
        Assert.Contains(await server.Control.CheckSiteAsync(id), i => i is { Title: "App", Level: CheckLevel.Problem });
    }

    [Fact]
    public async Task The_status_page_needs_its_secret_address()
    {
        await using var server = await TestServer.StartAsync();
        await server.AddSiteAsync("Shown");
        var port = TestServer.FreePort();
        var settings = (await server.Control.GetStateAsync()).Settings;
        await server.Control.UpdateSettingsAsync(settings with { StatusPage = new() { On = true, Port = port } });
        var path = (await server.Control.GetStateAsync()).StatusPath;
        Assert.True(path.Length > 30);
        var page = await server.GetAsync(port, path);
        Assert.Contains("Shown", page);
        Assert.Contains("Works", page);
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(port, "/"));
    }

    [Fact]
    public async Task A_shared_site_shows_what_other_visitors_see()
    {
        var folder = Directory.CreateTempSubdirectory("share-").FullName;
        var (program, seen) = (Path.Combine(folder, OperatingSystem.IsWindows() ? "ssh.cmd" : "ssh"), Path.Combine(folder, "seen.txt"));
        File.WriteAllText(program, OperatingSystem.IsWindows() ? $"@echo %* > \"{seen}\"\r\n@echo tunneled, https://abc-1.lhr.life\r\n@ping -n 60 127.0.0.1 > nul\r\n" : $"#!/bin/sh\necho \"$*\" > '{seen}'\necho tunneled, https://abc-1.lhr.life\nsleep 60\n");
        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(program, (UnixFileMode)0b111_101_101); File.SetUnixFileMode(folder, (UnixFileMode)0b111_111_111); }
        await using var server = await TestServer.StartAsync(new Dictionary<string, string> { ["MODERNIIS_SSH"] = program });
        var (id, _) = await server.AddSiteAsync("Shared", host: "only.example.test");
        await server.Control.ShareAsync(id);
        await server.UntilAsync(async () => (await server.Control.GetStateAsync()).Shares is [{ Address: "https://abc-1.lhr.life" }]);
        var port = int.Parse(File.ReadAllText(seen).Split("80:127.0.0.1:")[1].Split(' ')[0]);
        // This service answers at once, and a real one never does. So the proxy can still be opening the port.
        await server.UntilAsync(async () => { try { await server.StatusAsync(port, "/", "abc-1.lhr.life"); return true; } catch (HttpRequestException) { return false; } });
        Assert.StartsWith("Hello", await server.GetAsync(port, "/", "abc-1.lhr.life"));
        await server.Control.UpdateSiteAsync(await SiteAsync(server, id) with { Maintenance = new() { On = true } });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await server.StatusAsync(port, "/", "abc-1.lhr.life"));
        await server.Control.StopSharingAsync(id);
        Assert.Empty((await server.Control.GetStateAsync()).Shares);
        await server.UntilAsync(async () => { try { await server.StatusAsync(port, "/"); return false; } catch (HttpRequestException) { return true; } });
    }

    private sealed class Fake(Func<HttpRequestMessage, string> answer) : HttpMessageHandler
    {
        public List<string> Asked { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Asked.Add(request.RequestUri + (request.Content is null ? "" : " " + await request.Content.ReadAsStringAsync(token)));
            return new(HttpStatusCode.OK) { Content = new StringContent(answer(request)) };
        }
    }

    [Fact]
    public async Task Messages_are_put_together_and_a_domain_name_follows_the_address()
    {
        var data = Directory.CreateTempSubdirectory("extras-").FullName;
        var events = new EventLog(NullLogger<EventLog>.Instance, new(data, ""));
        var secrets = new Secrets(Path.Combine(data, "secrets.json"));
        secrets.Set(Secrets.Dns, "t&ken");
        var push = new Fake(_ => "");
        var notifier = new Notifier(events, () => new() { PushAddress = "https://push.example.test/topic" }, secrets, new(push));
        notifier.Hear(new(DateTimeOffset.Now.AddMinutes(-1), "Error", "Hank (Shop)", "It stopped."));
        notifier.Hear(new(DateTimeOffset.Now, "Error", "Hank (Shop)", "Again."));
        notifier.Hear(new(DateTimeOffset.Now, "Information", "Hank (Shop)", "Unimportant."));
        await notifier.SendWaitingAsync();
        notifier.Hear(new(DateTimeOffset.Now.AddMinutes(-1), "Error", "Hank (Shop)", "Too soon."));
        await notifier.SendWaitingAsync();
        var message = Assert.Single(push.Asked);
        Assert.Contains("It stopped.", message);
        Assert.Contains("Again.", message);
        Assert.DoesNotContain("Unimportant", message);

        var reply = "OK";
        var web = new Fake(r => r.RequestUri!.Host == "api.ipify.org" ? "203.0.113.7" : reply);
        var config = new DynamicDnsConfig { UpdateAddress = "https://dns.example.test/update?host={host}&ip={ip}&token={token}", Hosts = ["home.example.test"] };
        var dns = new DynamicDns(events, () => config, secrets, new(web));
        await dns.CheckAsync();
        Assert.Contains("https://dns.example.test/update?host=home.example.test&ip=203.0.113.7&token=t%26ken", web.Asked);
        Assert.Equal("203.0.113.7", dns.State.Address);
        reply = "badauth";
        dns.Hurry();
        await dns.CheckAsync();
        Assert.Contains("badauth", dns.State.Problem);
        Assert.DoesNotContain("t%26ken", string.Join('\n', events.Recent().Select(e => e.Message)));
        Directory.Delete(data, recursive: true);
    }

    [Theory]
    [InlineData("^20.19.0 || >=22.12.0", "20.9.0", false)]
    [InlineData("^20.19.0 || >=22.12.0", "20.19.1", true)]
    [InlineData("^20.19.0 || >=22.12.0", "21.0.0", false)]
    [InlineData("^20.19.0 || >=22.12.0", "24.1.0", true)]
    [InlineData(">= 18 < 21", "20.9.0", true)]
    [InlineData("18.x", "20.9.0", false)]
    [InlineData("*", "20.9.0", true)]
    [InlineData("~20.9", "20.10.0", false)]
    [InlineData("lts/iron", "20.9.0", null)]
    public void Ranges_of_node_versions_are_understood(string range, string version, bool? allowed) => Assert.Equal(allowed, Ashby.NodeVersion.Allows(range, version));
}
