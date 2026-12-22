using System.Net;
using System.Net.WebSockets;

namespace ModernIIS.Tests;

/// <summary>Two real servers: "datacenter" takes the visitors, "home" runs the app.</summary>
public sealed class ForwardingTests
{
    [Fact]
    public async Task A_site_can_run_on_another_server()
    {
        await using var home = await TestServer.StartAsync();
        await using var datacenter = await TestServer.StartAsync();
        var app = await home.AddSiteAsync("Shop", "shop.test");
        var port = TestServer.FreePort();
        var certificate = await datacenter.Control.AddCertificateAsync(new(CertificateSource.Local, ["shop.test"]));
        var added = await datacenter.Control.AddSiteAsync(new("Shop", "", new() { Protocol = "https", Port = port, Host = "shop.test", Certificate = certificate }, true, SiteType.Proxy, ForwardTo: $"http://127.0.0.1:{app.Port}"));
        Assert.Null(added.Warning);
        Assert.Empty((await datacenter.Control.GetStateAsync()).Pools);
        using var client = HttpsTests.ClientTrusting(await datacenter.Control.GetAuthorityAsync());

        // Home does not know the datacenter yet, so it only believes what it sees itself.
        Assert.Contains("\"scheme\":\"http\"", await client.GetStringAsync($"https://shop.test:{port}/seen"));
        await home.Control.UpdateTrustedProxiesAsync(["127.0.0.1"]);
        var seen = await client.GetStringAsync($"https://shop.test:{port}/seen");
        Assert.Contains("\"scheme\":\"https\"", seen);
        Assert.Contains($"\"host\":\"shop.test:{port}\"", seen);

        // A redirect to https at home must not send visitors round in circles, because they already use https.
        var config = (await home.Control.GetStateAsync()).Sites[0].Config;
        var homeSecure = TestServer.FreePort();
        var homeCertificate = await home.Control.AddCertificateAsync(new(CertificateSource.Local, ["shop.test"]));
        await home.Control.UpdateSiteAsync(config with { RedirectToHttps = true, Bindings = [.. config.Bindings, new() { Protocol = "https", Port = homeSecure, Host = "shop.test", Certificate = homeCertificate }] });
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"https://shop.test:{port}/")).StatusCode);
        Assert.Equal(HttpStatusCode.TemporaryRedirect, await home.StatusAsync(app.Port, "/", "shop.test"));

        // Encrypted between the servers: refused until the authority of home is trusted.
        var site = (await datacenter.Control.GetStateAsync()).Sites[0].Config with { ForwardTo = $"https://127.0.0.1:{homeSecure}" };
        await datacenter.Control.UpdateSiteAsync(site);
        Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync($"https://shop.test:{port}/")).StatusCode);
        await datacenter.Control.UpdateSiteAsync(site with { ForwardAuthority = await home.Control.GetAuthorityAsync() });
        Assert.Contains("https://shop.test", await client.GetStringAsync($"https://shop.test:{port}/"));

        // Home counts the visit too, and going down gives an understandable error.
        await home.UntilAsync(async () => (await home.Control.GetStatisticsAsync(app.Id, StatisticsPeriod.Hour)).Requests >= 4);
        await home.Control.SiteActionAsync(app.Id, "stop");
        Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync($"https://shop.test:{port}/")).StatusCode);
        await datacenter.UntilAsync(async () => (await datacenter.Control.GetStateAsync()).Events.Any(e => e.Message.Contains("did not answer")));
    }

    [Fact]
    public async Task Web_sockets_are_forwarded_and_loops_are_stopped()
    {
        await using var server = await TestServer.StartAsync();
        var app = await server.AddSiteAsync("App");
        var (front, loop) = (TestServer.FreePort(), TestServer.FreePort());
        await server.Control.AddSiteAsync(new("Front", "", new() { Port = front }, true, SiteType.Proxy, ForwardTo: $"http://127.0.0.1:{app.Port}"));
        using var socket = new ClientWebSocket();
        socket.Options.Proxy = null;
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{front}/ws"), default);
        Assert.Equal(WebSocketState.Open, socket.State);
        socket.Abort();
        await server.Control.AddSiteAsync(new("Loop", "", new() { Port = loop }, true, SiteType.Proxy, ForwardTo: $"http://127.0.0.1:{loop}"));
        Assert.Equal((HttpStatusCode)508, await server.StatusAsync(loop, "/"));
        var nobody = await server.Control.AddSiteAsync(new("Nobody", "", new() { Port = TestServer.FreePort() }, true, SiteType.Proxy, ForwardTo: $"http://127.0.0.1:{TestServer.FreePort()}"));
        Assert.Contains("does not answer", nobody.Warning);
    }

    [Fact]
    public async Task Requests_are_counted_and_timed()
    {
        await using var server = await TestServer.StartAsync();
        var a = await server.AddSiteAsync("A");
        var b = await server.AddSiteAsync("B");
        for (var i = 0; i < 4; i++) await server.GetAsync(a.Port, "/slow/200");
        await server.GetAsync(b.Port, "/");
        await server.UntilAsync(async () => (await server.Control.GetStatisticsAsync(0, StatisticsPeriod.Hour)).Requests == 5);
        var statistics = await server.Control.GetStatisticsAsync(a.Id, StatisticsPeriod.Minute);
        Assert.Equal(4, statistics.Requests);
        Assert.InRange(statistics.Milliseconds!.Value, 195, 2000);

        // Stopping cleanly keeps the numbers, and the port comes free.
        await server.Control.ShutdownAsync();
        await server.Process.WaitForExitAsync();
        Assert.Equal(0, server.Process.ExitCode);
        await server.StartProcessAsync();
        Assert.Equal(5, (await server.Control.GetStatisticsAsync(0, StatisticsPeriod.Week)).Requests);
        Assert.Contains("Stopped.", string.Concat(Directory.GetFiles(Path.Combine(server.Data, "logs")).Select(File.ReadAllText)));
    }
}
