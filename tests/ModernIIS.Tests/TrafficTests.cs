using System.Net;

namespace ModernIIS.Tests;

/// <summary>What can be set for the traffic of a site: several servers, path rules, headers and restrictions.</summary>
public sealed class TrafficTests
{
    private static async Task<(int Id, int Port)> ProxyAsync(TestServer server, string first, ForwardingConfig options)
    {
        var port = TestServer.FreePort();
        var id = (await server.Control.AddSiteAsync(new("Front", "", new() { Port = port }, true, SiteType.Proxy, ForwardTo: first))).SiteId;
        await ChangeAsync(server, id, s => s with { Forwarding = options });
        return (id, port);
    }

    private static async Task ChangeAsync(TestServer server, int id, Func<SiteConfig, SiteConfig> change) =>
        await server.Control.UpdateSiteAsync(change((await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == id).Config));

    private static async Task<string> StaticAsync(TestServer server, string name)
    {
        var folder = Directory.CreateDirectory(Path.Combine(server.Data, "www-" + name)).FullName; // removed together with the server
        await File.WriteAllTextAsync(Path.Combine(folder, "index.html"), name);
        return $"http://127.0.0.1:{(await server.AddSiteAsync(name, path: folder)).Port}";
    }

    [Fact]
    public async Task Several_servers_share_the_work_and_replace_each_other()
    {
        await using var server = await TestServer.StartAsync();
        var (a, b) = (await StaticAsync(server, "A"), await StaticAsync(server, "B"));
        var front = await ProxyAsync(server, a, new() { MoreServers = [b] });
        var seen = new List<string>();
        for (var i = 0; i < 6; i++) seen.Add(await server.GetAsync(front.Port, "/"));
        Assert.Equal(3, seen.Count(s => s == "A"));

        // The cookie keeps a visitor in one place.
        await ChangeAsync(server, front.Id, s => s with { Forwarding = s.Forwarding with { Sticky = true } });
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
        var same = new HashSet<string>();
        for (var i = 0; i < 6; i++) same.Add(await client.GetStringAsync($"http://127.0.0.1:{front.Port}/"));
        Assert.Single(same);

        // Nobody notices that one is gone, except the administrator.
        await ChangeAsync(server, front.Id, s => s with { Forwarding = s.Forwarding with { Sticky = false } });
        await server.Control.SiteActionAsync(1, "stop");
        for (var i = 0; i < 6; i++) Assert.Equal("B", await server.GetAsync(front.Port, "/"));
        await server.UntilAsync(async () => (await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == front.Id).Problem?.Contains(a) == true);

        // A health check notices by itself when it is back.
        await ChangeAsync(server, front.Id, s => s with { Forwarding = s.Forwarding with { HealthPath = "/", Balancing = Balancing.Failover } });
        await server.Control.SiteActionAsync(1, "start");
        await server.UntilAsync(async () => await server.GetAsync(front.Port, "/") == "A" && (await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == front.Id).Problem is null);
    }

    [Fact]
    public async Task A_path_can_go_to_another_server()
    {
        await using var server = await TestServer.StartAsync();
        await StaticAsync(server, "Front end");
        var port = (await server.Control.GetStateAsync()).Sites[0].Config.Bindings[0].Port;
        var app = await server.AddSiteAsync("Api");
        await ChangeAsync(server, 1, s => s with { PathRules = [new() { Path = "/api", ForwardTo = $"http://127.0.0.1:{app.Port}", RemovePath = true }] });
        Assert.Equal("Front end", await server.GetAsync(port, "/"));
        Assert.Contains($"\"host\":\"127.0.0.1:{port}\"", await server.GetAsync(port, "/api/seen?x=1"));
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(port, "/apiary"));
    }

    [Fact]
    public async Task Headers_and_restrictions_apply_to_every_kind_of_site()
    {
        await using var server = await TestServer.StartAsync();
        var app = await server.AddSiteAsync("App");
        await ChangeAsync(server, app.Id, s => s with { ResponseHeaders = new Dictionary<string, string> { ["X-Frame-Options"] = "DENY", ["Content-Type"] = "" } });
        using (var response = await server.SendAsync(app.Port, "/"))
        {
            Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
            Assert.Null(response.Content.Headers.ContentType);
        }
        await ChangeAsync(server, app.Id, s => s with { AllowedAddresses = ["10.0.0.0/8"] });
        Assert.Equal(HttpStatusCode.Forbidden, await server.StatusAsync(app.Port, "/"));
        await ChangeAsync(server, app.Id, s => s with { AllowedAddresses = ["10.0.0.0/8", "127.0.0.1"] });
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync(app.Port, "/"));

        await Assert.ThrowsAsync<ControlException>(() => ChangeAsync(server, app.Id, s => s with { RequestHeaders = new Dictionary<string, string> { ["X-Forwarded-For"] = "1.2.3.4" } }));
        await Assert.ThrowsAsync<ControlException>(() => ChangeAsync(server, app.Id, s => s with { PathRules = [new() { Path = "api", ForwardTo = "http://localhost" }] }));
    }
}
