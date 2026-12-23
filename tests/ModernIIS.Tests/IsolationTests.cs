using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace ModernIIS.Tests;

// The promise of milestone 1: whatever dies, only that part is affected, and it comes back.
// Two classes, so that xunit runs them side by side.

public sealed class CrashTests
{
    private static void Kill(int pid) { using var process = Process.GetProcessById(pid); process.Kill(); }

    [Fact]
    public async Task A_crashing_app_restarts_and_leaves_the_other_site_alone()
    {
        await using var server = await TestServer.StartAsync();
        var shop = await server.AddSiteAsync("Shop");
        var blog = await server.AddSiteAsync("Blog");
        var blogPid = await server.GetAsync(blog.Port, "/pid");
        var shopPid = await server.GetAsync(shop.Port, "/pid");

        Kill(int.Parse(shopPid));
        // Requests wait for the restart instead of failing; only the moment of the crash itself may show.
        await server.UntilAsync(async () => await server.StatusAsync(shop.Port, "/") == HttpStatusCode.OK && await server.GetAsync(shop.Port, "/pid") != shopPid);
        Assert.Equal(blogPid, await server.GetAsync(blog.Port, "/pid"));

        Assert.NotEqual(HttpStatusCode.OK, await server.StatusAsync(shop.Port, "/crash"));
        await server.UntilAsync(async () => await server.StatusAsync(shop.Port, "/") == HttpStatusCode.OK);
        Assert.Equal(blogPid, await server.GetAsync(blog.Port, "/pid"));
        // .NET sends a request again when the connection breaks before any answer. When the app is back that fast, it crashes once more.
        Assert.InRange((await server.PoolAsync("Shop")).RecentFailures, 2, 3);
    }

    [Fact]
    public async Task A_killed_proxy_restarts_and_the_apps_never_notice()
    {
        await using var server = await TestServer.StartAsync();
        var site = await server.AddSiteAsync("Shop");
        var pid = await server.GetAsync(site.Port, "/pid");
        var proxy = (await server.Control.GetStateAsync()).ProxyPid!.Value;

        Kill(proxy);
        await server.UntilAsync(async () =>
        {
            try { return await server.GetAsync(site.Port, "/pid") == pid; } catch (HttpRequestException) { return false; }
        });
        Assert.NotEqual(proxy, (await server.Control.GetStateAsync()).ProxyPid);
    }

    [Fact]
    public async Task A_killed_supervisor_leaves_nothing_behind_and_starts_cleanly_again()
    {
        await using var server = await TestServer.StartAsync();
        var site = await server.AddSiteAsync("Shop");
        var app = int.Parse(await server.GetAsync(site.Port, "/pid"));
        var proxy = (await server.Control.GetStateAsync()).ProxyPid!.Value;

        server.Process.Kill();
        await server.UntilAsync(() => Task.FromResult(!TestServer.IsAlive(app) && !TestServer.IsAlive(proxy)));

        await server.StartProcessAsync();
        await server.WaitForPoolAsync("Shop", RunState.Started);
        Assert.NotEqual(app, int.Parse(await server.GetAsync(site.Port, "/pid")));
    }

    [Fact]
    public async Task An_app_that_keeps_crashing_is_stopped_and_can_be_repaired()
    {
        await using var server = await TestServer.StartAsync();
        var site = await server.AddSiteAsync("Shop");
        await server.Control.UpdatePoolAsync(new() { Name = "Shop", RapidFailMaxFailures = 3, Environment = new Dictionary<string, string> { ["CRASH_AT_START"] = "1" } });
        // Recycling into broken settings keeps the working process.
        await server.UntilAsync(async () => (await server.Control.GetStateAsync()).Events.Any(e => e.Message.StartsWith("Recycling failed")));
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync(site.Port, "/"));

        await server.Control.PoolActionAsync("Shop", "stop");
        await server.WaitForPoolAsync("Shop", RunState.Stopped);
        await server.Control.PoolActionAsync("Shop", "start");
        await server.WaitForPoolAsync("Shop", RunState.Failed);
        Assert.Contains("Hank forgot his manuscript.", (await server.PoolAsync("Shop")).Problem);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await server.StatusAsync(site.Port, "/"));

        await server.Control.UpdatePoolAsync(new() { Name = "Shop" });
        await server.WaitForPoolAsync("Shop", RunState.Started);
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync(site.Port, "/"));
    }
}

public sealed class SiteTests
{
    [Fact]
    public async Task Recycling_under_load_loses_no_request()
    {
        await using var server = await TestServer.StartAsync();
        var site = await server.AddSiteAsync("Shop");
        var before = await server.GetAsync(site.Port, "/pid");
        var slow = server.StatusAsync(site.Port, "/slow/2500");

        using var stop = new CancellationTokenSource();
        var load = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            var statuses = new List<HttpStatusCode>();
            while (!stop.IsCancellationRequested) statuses.Add(await server.StatusAsync(site.Port, "/slow/5"));
            return statuses;
        })).ToList();
        await server.Control.PoolActionAsync("Shop", "recycle");
        await server.UntilAsync(async () => await server.GetAsync(site.Port, "/pid") != before);
        await Task.Delay(300);
        await stop.CancelAsync();

        var all = (await Task.WhenAll(load)).SelectMany(s => s).ToList();
        Assert.True(all.Count > 50, $"Only {all.Count} requests were made.");
        Assert.All(all, s => Assert.Equal(HttpStatusCode.OK, s));
        Assert.Equal(HttpStatusCode.OK, await slow); // started in the old process, and finished there
        await server.UntilAsync(() => Task.FromResult(!TestServer.IsAlive(int.Parse(before))));
        Assert.DoesNotContain((await server.Control.GetStateAsync()).Events, e => e.Level == "Error");
    }

    /// <summary>The proxy once missed that a site had started, when another one started at the same moment.</summary>
    [Fact]
    public async Task Sites_that_start_at_the_same_moment_are_all_reachable()
    {
        await using var server = await TestServer.StartAsync();
        var folder = Directory.CreateDirectory(Path.Combine(server.Data, "page")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "hello");
        var port = TestServer.FreePort();
        string[] names = [.. Enumerable.Range(1, 8).Select(i => $"site{i}")];
        foreach (var name in names) await server.Control.AddSiteAsync(new(name, folder, new() { Port = port, Host = name + ".test" }, true));
        for (var round = 0; round < 6; round++)
        {
            await Task.WhenAll(names.Select(n => server.Control.PoolActionAsync(n, "stop")));
            foreach (var name in names) await server.WaitForPoolAsync(name, RunState.Stopped);
            await Task.WhenAll(names.Select(n => server.Control.PoolActionAsync(n, "start")));
            foreach (var name in names) await server.WaitForPoolAsync(name, RunState.Started);
            foreach (var name in names) Assert.Equal("hello", await server.GetAsync(port, "/", name + ".test").WaitAsync(TimeSpan.FromSeconds(5)));
        }
    }

    /// <summary>So that everybody can see in Task Manager or top which process belongs to which site.</summary>
    [Fact]
    public async Task Every_process_has_the_name_of_its_site()
    {
        // An app on another disk than the server runs under the ordinary name.
        await using var server = await TestServer.StartAsync(sameDisk: true);
        var folder = Directory.CreateDirectory(Path.Combine(server.Data, "page")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), "<html><title>My &amp;\n page</title>hello");
        await server.AddSiteAsync("Shop");
        await server.AddSiteAsync("Mé 2");
        var page = await server.AddSiteAsync("Page", path: folder);
        foreach (var name in new[] { "Shop", "Mé 2", "Page" })
        {
            var pool = await server.PoolAsync(name);
            using var process = Process.GetProcessById(pool.Pid!.Value);
            Assert.Equal("ModernIIS." + name, process.ProcessName);
            Assert.Equal(process.ProcessName, pool.ProcessName);
        }
        var answer = await server.Control.GetAnswerAsync(page.Id);
        Assert.Equal((CheckLevel.Good, "My & page"), (answer.Level, answer.Title));

        // The same name for another app, while the old process still runs.
        var site = (await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == page.Id).Config;
        await server.Control.UpdateSiteAsync(site with { Type = SiteType.App, PhysicalPath = TestServer.SampleApp });
        await server.UntilAsync(async () => (await server.GetAsync(page.Port, "/")).StartsWith("Hello from process"));
        Assert.Equal("ModernIIS.Page", (await server.PoolAsync("Page")).ProcessName);
    }

    [Fact]
    public async Task Sites_share_a_port_by_host_name_and_stop_separately()
    {
        await using var server = await TestServer.StartAsync();
        var shop = await server.AddSiteAsync("Shop", "shop.test");
        await server.AddSiteAsync("Blog", "blog.test", shop.Port);
        Assert.NotEqual(await server.GetAsync(shop.Port, "/pid", "shop.test"), await server.GetAsync(shop.Port, "/pid", "blog.test"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(shop.Port, "/", "other.test"));

        await server.Control.SiteActionAsync(shop.Id, "stop");
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(shop.Port, "/", "shop.test"));
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync(shop.Port, "/", "blog.test"));
        await server.Control.SiteActionAsync(shop.Id, "start");
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync(shop.Port, "/", "shop.test"));

        await server.Control.RemoveSiteAsync(shop.Id);
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(shop.Port, "/", "shop.test"));
        Assert.Single((await server.Control.GetStateAsync()).Pools);
        Assert.True(File.Exists(Path.Combine(TestServer.SampleApp, "ModernIIS.SampleApp.dll")));
    }

    [Fact]
    public async Task The_app_sees_the_real_visitor_and_its_settings()
    {
        await using var server = await TestServer.StartAsync();
        var site = await server.AddSiteAsync("Shop");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{site.Port}/seen") { Headers = { { "X-Forwarded-For", "6.6.6.6" }, { "X-Forwarded-Proto", "https" } } };
        request.Headers.Host = "shop.test";
        var seen = await (await http.SendAsync(request)).Content.ReadAsStringAsync();
        Assert.Contains("\"host\":\"shop.test\"", seen);
        Assert.Contains("127.0.0.1", seen);
        Assert.DoesNotContain("6.6.6.6", seen);
        Assert.Contains("\"scheme\":\"http\"", seen);

        using var body = new ByteArrayContent(new byte[20_000_000]);
        Assert.Equal("20000000", await (await http.PostAsync($"http://127.0.0.1:{site.Port}/size", body)).Content.ReadAsStringAsync());

        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new($"ws://127.0.0.1:{site.Port}/ws"), default);
        await socket.SendAsync(Encoding.UTF8.GetBytes("hi"), WebSocketMessageType.Text, true, default);
        var buffer = new byte[10];
        Assert.Equal(2, (await socket.ReceiveAsync(buffer, default)).Count);

        await server.Control.UpdatePoolAsync(new() { Name = "Shop", Environment = new Dictionary<string, string> { ["GREETING"] = "hello, 'world' = \"ü\"" } });
        await server.UntilAsync(async () => await server.GetAsync(site.Port, "/env/GREETING") == "hello, 'world' = \"ü\"");
        Assert.Equal("(not set)", await server.GetAsync(site.Port, "/env/HANK_ENV_GREETING"));
    }

    [Fact]
    public async Task Problems_are_explained()
    {
        await using var server = await TestServer.StartAsync();
        using var other = new System.Net.Sockets.TcpListener(IPAddress.Any, 0);
        other.Start();
        var taken = ((IPEndPoint)other.LocalEndpoint).Port;
        var site = await server.AddSiteAsync("Shop", port: taken);
        await server.UntilAsync(async () => (await server.Control.GetStateAsync()).Sites[0].Problem?.Contains("already used") == true);
        other.Stop();
        await server.UntilAsync(async () => (await server.Control.GetStateAsync()).Sites[0].Problem is null);
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync(taken, "/"));

        var empty = Directory.CreateTempSubdirectory("empty-").FullName;
        var result = await server.Control.AddSiteAsync(new("Empty", empty, new() { Port = TestServer.FreePort() }, true));
        Assert.Contains("no published .NET app", result.Warning);
        Directory.Delete(empty);
        Assert.Contains("already used by site", (await Assert.ThrowsAsync<ControlException>(() => server.AddSiteAsync("Third", port: taken))).Message);
    }
}
