using System.Net;
using ModernIIS.Karen;

namespace ModernIIS.Tests;

/// <summary>Websites that are only for the home network, and the firewall in front of them.</summary>
public sealed class HomeOnlyTests
{
    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("::ffff:192.168.1.20", true)]
    [InlineData("10.8.0.2", true)]
    [InlineData("172.31.255.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::ffff:8.8.8.8", false)]
    [InlineData("2001:db8::1", false)]
    public void Addresses_of_the_internet_are_not_at_home(string address, bool home) => Assert.Equal(home, HomeNetwork.Contains(IPAddress.Parse(address)));

    [Fact]
    public async Task A_site_for_at_home_refuses_what_another_server_passes_on()
    {
        await using var server = await TestServer.StartAsync();
        var port = TestServer.FreePort();
        var id = (await server.Control.AddSiteAsync(new("Home", TestServer.SampleApp, new() { Port = port }, true, HomeOnly: true))).SiteId;
        await server.WaitForPoolAsync("Home", RunState.Started);
        async Task<HttpStatusCode> AskAsync(string? header = null, string value = "192.168.1.20")
        {
            using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false });
            using var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/");
            if (header is not null) request.Headers.TryAddWithoutValidation(header, value);
            using var answer = await client.SendAsync(request);
            return answer.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await AskAsync());
        // Also when somebody on the internet says to be at home.
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync("X-Forwarded-For"));
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync("Forwarded", "for=192.168.1.20"));
        // A trusted proxy is refused, with and without telling who the visitor is.
        await server.Control.UpdateTrustedProxiesAsync(["127.0.0.1"]);
        await server.UntilAsync(async () => await AskAsync() == HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Forbidden, await AskAsync("X-Forwarded-For"));

        // Through another website of Modern IIS, as from a server on the internet.
        await server.Control.UpdateTrustedProxiesAsync([]);
        await server.UntilAsync(async () => await AskAsync() == HttpStatusCode.OK);
        var front = TestServer.FreePort();
        await server.Control.AddSiteAsync(new("Front", "", new() { Port = front }, true, SiteType.Proxy, ForwardTo: $"http://127.0.0.1:{port}"));
        Assert.Equal(HttpStatusCode.Forbidden, await server.StatusAsync(front, "/"));
        Assert.Contains("home network", (await Assert.ThrowsAsync<ControlException>(() => server.Control.ShareAsync(id))).Message);

        // Everybody again, and other websites were never limited.
        var sites = (await server.Control.GetStateAsync()).Sites;
        Assert.False(sites.Single(s => s.Config.Id != id).Config.HomeOnly);
        await server.Control.UpdateSiteAsync(sites.Single(s => s.Config.Id == id).Config with { HomeOnly = false });
        await server.UntilAsync(async () => await server.StatusAsync(front, "/") == HttpStatusCode.OK);
    }

    private static readonly SiteConfig Everybody = new() { Name = "Site", PhysicalPath = "", ApplicationPool = "", Bindings = [new() { Port = 80 }] };
    private static CheckItem Judge(SiteConfig site, IReadOnlyList<string> sources) => Firewall.Judge(site, new Dictionary<int, IReadOnlyList<string>> { [80] = sources });

    [Fact]
    public void A_firewall_that_lets_in_some_addresses_is_understood()
    {
        const string rules = """
            rule family="ipv4" source address="192.168.1.0/24" port port="80" protocol="tcp" accept
            rule family="ipv4" source address="10.8.0.2" port port="80" protocol="tcp" reject
            rule family="ipv4" source address="10.9.0.0/16" port port="8000-8100" protocol="tcp" accept
            rule family="ipv4" source address="10.7.0.0/16" service name="https" log prefix="x" accept
            rule family="ipv4" source NOT address="10.6.0.0/16" port port="81" protocol="tcp" accept
            """;
        Assert.Equal(["192.168.1.0/24"], Firewall.SourcesInRichRules(rules, 80));
        Assert.Equal(["10.9.0.0/16"], Firewall.SourcesInRichRules(rules, 8080));
        Assert.Equal(["10.7.0.0/16"], Firewall.SourcesInRichRules(rules, 443));
        Assert.Empty(Firewall.SourcesInRichRules(rules, 81));
        Assert.Empty(Firewall.SourcesInRichRules(rules, 8));

        const string status = """
            Status: active

            To                         Action      From
            --                         ------      ----
            80/tcp                     ALLOW       192.168.1.0/24
            443                        ALLOW       Anywhere
            443 (v6)                   ALLOW       Anywhere (v6)
            8000:8100/tcp              ALLOW IN    10.9.0.0/16
            81/tcp                     DENY        Anywhere
            53/udp                     ALLOW       Anywhere
            """;
        Assert.Equal(["192.168.1.0/24"], Firewall.SourcesInUfw(status, 80));
        Assert.Equal([""], Firewall.SourcesInUfw(status, 443));
        Assert.Equal(["10.9.0.0/16"], Firewall.SourcesInUfw(status, 8050));
        Assert.Empty(Firewall.SourcesInUfw(status, 81));
        Assert.Empty(Firewall.SourcesInUfw(status, 53));

        Assert.Equal(CheckLevel.Good, Judge(Everybody with { HomeOnly = true }, ["192.168.1.0/24"]).Level);
        Assert.Equal(CheckLevel.Good, Judge(Everybody with { AllowedAddresses = ["192.168.1.0/24"] }, ["192.168.1.0/24"]).Level);
        var limited = Judge(Everybody, ["192.168.1.0/24"]);
        Assert.Equal(CheckLevel.Warning, limited.Level);
        Assert.Contains("192.168.1.0/24", limited.Text);
        Assert.Equal(CheckLevel.Good, Judge(Everybody, [""]).Level);
        Assert.Equal(CheckLevel.Warning, Judge(Everybody with { HomeOnly = true }, []).Level);
    }

    [Fact]
    public void What_is_opened_for_the_home_network_is_recognized_and_nothing_else_is_opened()
    {
        Assert.Equal(["--add-port=80/tcp"], Firewall.FirewalldOptions(80, homeOnly: false));
        var options = Firewall.FirewalldOptions(80, homeOnly: true).ToList();
        Assert.All(options, o => Assert.StartsWith("--add-rich-rule=rule family=", o));
        Assert.Equal(HomeNetwork.Ranges, Firewall.SourcesInRichRules(string.Join('\n', options.Select(o => o["--add-rich-rule=".Length..])), 80));
        Assert.All(Firewall.UfwRules(80, homeOnly: true), r => Assert.Contains("from", r));
    }
}
