using System.Net;
using ModernIIS.Runkle;

namespace ModernIIS.Tests;

public sealed class RouterTests
{
    private static SiteRoute Site(int id, string host = "", string address = "*", int port = 80, RunState state = RunState.Started) =>
        new(id, [new() { Host = host, Address = address, Port = port }], state, 5000);

    private static int? Find(string host, string address, int port, params SiteRoute[] sites) =>
        Router.Match(new(1, sites), IPAddress.Parse(address), port, host)?.Site.SiteId;

    [Fact]
    public void The_most_specific_binding_wins()
    {
        SiteRoute[] sites = [Site(1), Site(2, "*.example.com"), Site(3, "*.shop.example.com"), Site(4, "www.example.com"), Site(5, address: "10.0.0.1")];
        Assert.Equal(1, Find("other.com", "10.0.0.2", 80, sites));
        Assert.Equal(2, Find("a.EXAMPLE.com", "10.0.0.2", 80, sites));
        Assert.Equal(3, Find("a.shop.example.com", "10.0.0.2", 80, sites));
        Assert.Equal(4, Find("WWW.example.com", "10.0.0.2", 80, sites));
        Assert.Equal(5, Find("other.com", "10.0.0.1", 80, sites));
        Assert.Equal(5, Find("other.com", "::ffff:10.0.0.1", 80, sites));
        Assert.Null(Find("other.com", "10.0.0.2", 81, sites));
    }

    [Fact]
    public void A_wildcard_does_not_match_the_bare_domain_or_a_lookalike()
    {
        Assert.Null(Find("example.com", "10.0.0.1", 80, Site(1, "*.example.com")));
        Assert.Null(Find("badexample.com", "10.0.0.1", 80, Site(1, "*.example.com")));
    }

    [Fact]
    public async Task Requests_wait_while_the_app_starts()
    {
        var router = new Router();
        router.Replace(new(1, [Site(1, state: RunState.Starting)]));
        var waiting = router.FindAsync(IPAddress.Loopback, 80, "x", TimeSpan.FromSeconds(20), default);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        router.Replace(new(2, [Site(1)]));
        Assert.Equal(RunState.Started, (await waiting)!.State);
        router.Replace(new(3, [Site(1, state: RunState.Starting)]));
        Assert.Equal(RunState.Starting, (await router.FindAsync(IPAddress.Loopback, 80, "x", TimeSpan.FromMilliseconds(50), default))!.State);
    }
}
