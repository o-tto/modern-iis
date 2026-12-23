using System.Net;
using ModernIIS.Karen;
using ModernIIS.Runkle;

namespace ModernIIS.Tests;

/// <summary>What protects a new site without any work, and what keeps one visitor from taking everything.</summary>
public sealed class SafetyTests
{
    private static HttpClient Client() => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
    private static string? Of(HttpResponseMessage answer, string header) => answer.Headers.TryGetValues(header, out var values) ? string.Join(',', values) : null;
    private static async Task ChangeAsync(TestServer server, int id, Func<SiteConfig, SiteConfig> change) =>
        await server.Control.UpdateSiteAsync(change((await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == id).Config));

    [Fact]
    public async Task A_new_site_is_safe_and_the_app_keeps_its_own_headers()
    {
        await using var server = await TestServer.StartAsync();
        using var http = Client();
        // Without the choice, everything stays as it was in earlier versions.
        var app = await server.AddSiteAsync("App");
        using (var plain = await http.GetAsync($"http://127.0.0.1:{app.Port}/pid")) Assert.Equal(("MIIS", null), (Of(plain, "Server"), Of(plain, "X-Content-Type-Options")));

        await ChangeAsync(server, app.Id, s => s with { ResponseHeaders = new Dictionary<string, string> { ["Referrer-Policy"] = "no-referrer", ["Server"] = "mine" } });
        var port = TestServer.FreePort();
        var front = (await server.Control.AddSiteAsync(new("Front", "", new() { Port = port }, true, SiteType.Proxy, ForwardTo: $"http://127.0.0.1:{app.Port}", SafeSettings: true))).SiteId;
        using (var answer = await http.GetAsync($"http://127.0.0.1:{port}/pid"))
        {
            Assert.Equal(("MIIS", "nosniff", "no-referrer"), (Of(answer, "Server"), Of(answer, "X-Content-Type-Options"), Of(answer, "Referrer-Policy")));
            Assert.Null(Of(answer, "X-Frame-Options"));
        }
        var config = (await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == front).Config;
        Assert.Equal((true, 1000, 100, 0), (config.Limits.BlockAttackers, config.Limits.RequestsPerMinute, config.Limits.ConnectionsPerVisitor, config.Limits.UploadMegabytes));

        // A header that was removed on purpose does not come back, and the newer way to say the same is enough.
        await ChangeAsync(server, app.Id, s => s with { SafeHeaders = true, ResponseHeaders = new Dictionary<string, string> { ["Referrer-Policy"] = "", ["Content-Security-Policy"] = "frame-ancestors 'none'", ["Server"] = "" } });
        using (var answer = await http.GetAsync($"http://127.0.0.1:{app.Port}/pid"))
            Assert.Equal((null, null, "nosniff", null), (Of(answer, "Referrer-Policy"), Of(answer, "X-Frame-Options"), Of(answer, "X-Content-Type-Options"), Of(answer, "Server")));
        Assert.Contains(await server.Control.CheckSecurityAsync(front), i => i is { Title: "X-Content-Type-Options", Level: CheckLevel.Good });
    }

    [Fact]
    public async Task One_visitor_cannot_take_all_places_or_go_on_forever()
    {
        await using var server = await TestServer.StartAsync();
        var (id, port) = await server.AddSiteAsync("Shop");
        await server.Control.UpdateTrustedProxiesAsync(["127.0.0.1"]); // so that the test can be several visitors
        await ChangeAsync(server, id, s => s with { Limits = new() { ConnectionsPerVisitor = 5 } });
        using var http = Client();
        async Task<HttpStatusCode> GetAsync(string path, string from)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{path}") { Headers = { { "X-Forwarded-For", from } } };
            using var answer = await http.SendAsync(request);
            return answer.StatusCode;
        }
        var slow = Enumerable.Range(0, 5).Select(_ => GetAsync("/slow/6000", "192.0.2.1")).ToList();
        await Task.Delay(2500); // asking earlier could take one of the places
        Assert.Equal(HttpStatusCode.TooManyRequests, await GetAsync("/pid", "192.0.2.1"));
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/pid", "192.0.2.2"));
        Assert.All(await Task.WhenAll(slow), s => Assert.Equal(HttpStatusCode.OK, s));
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/pid", "192.0.2.1")); // the places are free again

        await ChangeAsync(server, id, s => s with { Limits = new() { RequestsPerMinute = 10 } });
        var (refused, dropped) = (0, 0);
        for (var i = 0; i < 1100; i++)
            try { if (await GetAsync("/pid", "192.0.2.3") == HttpStatusCode.TooManyRequests) refused++; } catch (HttpRequestException) { dropped++; }
        Assert.True(refused is > 900 and < 1000 && dropped > 50, $"{refused} refused, {dropped} dropped");
        Assert.Equal(HttpStatusCode.OK, await GetAsync("/pid", "192.0.2.4"));
    }

    [Fact]
    public void One_address_has_a_limited_number_of_connections()
    {
        var guard = new Guard();
        guard.Trust(Visitor.ParseTrusted(["10.0.0.5"]));
        var (visitor, proxy) = (IPAddress.Parse("192.0.2.1"), IPAddress.Parse("::ffff:10.0.0.5"));
        var keys = Enumerable.Range(0, 1000).Select(_ => guard.Connect(visitor)).ToList();
        Assert.DoesNotContain(null, keys);
        Assert.Null(guard.Connect(visitor));
        Assert.NotNull(guard.Connect(IPAddress.Parse("192.0.2.2")));
        for (var i = 0; i < 1100; i++) Assert.Equal(("", ""), (guard.Connect(proxy), guard.Connect(IPAddress.Loopback)));
        guard.Disconnect(keys[0]!);
        Assert.NotNull(guard.Connect(visitor));
    }

    [Fact]
    public void Old_logs_make_place()
    {
        var folder = Directory.CreateTempSubdirectory("logs-").FullName;
        try
        {
            for (var day = 1; day <= 6; day++) File.WriteAllBytes(Path.Combine(folder, $"2026-01-0{day}.log"), new byte[100]);
            RequestLog.CleanUp(folder, days: 5, size: 350);
            Assert.Equal(["2026-01-04.log", "2026-01-05.log", "2026-01-06.log"], Directory.GetFiles(folder).Select(f => Path.GetFileName(f)).Order());
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task The_overview_tells_how_everything_is_doing()
    {
        await using var server = await TestServer.StartAsync();
        var (id, port) = await server.AddSiteAsync("Shop");
        for (var i = 0; i < 3; i++) await server.GetAsync(port, "/pid");
        try { await server.StatusAsync(port, "/crash"); } catch (HttpRequestException) { }
        Overview seen = null!;
        await server.UntilAsync(async () => (seen = await server.Control.GetOverviewAsync(StatisticsPeriod.Hour)).Sites.Single() is { Requests: >= 4, Errors: >= 1 });
        Assert.Equal(id, seen.Sites[0].SiteId);
        Assert.True(seen.Machine is { MemoryTotal: > 0, MemoryUsed: > 0, DiskTotal: > 0, DiskFree: > 0, ProxyMemory: > 0, Cpu: >= 0 and <= 100 });
    }
}
