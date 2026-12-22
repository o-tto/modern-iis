using System.Net;
using Microsoft.AspNetCore.Http;
using ModernIIS.Karen;
using ModernIIS.Runkle;

namespace ModernIIS.Tests;

public sealed class VisitorTests
{
    private static Visitor Ask(string connection, string forwardedFor, string trusted = "10.8.0.1", string proto = "https", string host = "") =>
        Visitor.Of(IPAddress.Parse(connection), new HeaderDictionary { ["X-Forwarded-For"] = forwardedFor, ["X-Forwarded-Proto"] = proto, ["X-Forwarded-Host"] = host }, "http", "shop.test", Visitor.ParseTrusted(trusted.Split(' ')));

    [Theory]
    [InlineData("203.0.113.9", "1.1.1.1", "203.0.113.9", "http")] // a stranger is not believed
    [InlineData("10.8.0.1", "203.0.113.9", "203.0.113.9", "https")]
    [InlineData("::ffff:10.8.0.1", "203.0.113.9", "203.0.113.9", "https")]
    [InlineData("10.8.0.1", "1.1.1.1, 203.0.113.9", "203.0.113.9", "https")] // the first one was invented by the visitor
    [InlineData("10.8.0.1", "203.0.113.9:4711", "203.0.113.9", "https")]
    [InlineData("10.8.0.1", "nonsense", "10.8.0.1", "https")]
    [InlineData("10.8.0.1", "", "10.8.0.1", "https")]
    public void Only_trusted_proxies_are_believed(string connection, string forwardedFor, string address, string scheme)
    {
        var visitor = Ask(connection, forwardedFor);
        Assert.Equal((address, scheme, "shop.test"), (visitor.Address, visitor.Scheme, visitor.Host));
    }

    [Fact]
    public void A_chain_of_trusted_proxies_leads_to_the_visitor()
    {
        Assert.Equal("203.0.113.9", Ask("10.8.0.1", "9.9.9.9, 203.0.113.9, 10.8.0.77", "10.8.0.0/24").Address);
        Assert.Equal("http", Ask("10.8.0.1", "1.2.3.4", proto: "javascript").Scheme);
        Assert.Equal("www.test", Ask("10.8.0.1", "1.2.3.4", host: "www.test").Host);
    }

    [Fact]
    public void Traffic_is_kept_for_a_week_and_survives_a_restart()
    {
        var file = Path.Combine(Directory.CreateTempSubdirectory("traffic-").FullName, "statistics.json");
        var now = new DateTimeOffset(2026, 12, 22, 12, 0, 30, TimeSpan.Zero);
        var history = new TrafficHistory(file);
        history.Add(new Dictionary<int, Traffic> { [1] = new(5, 5, 500) }, now.AddDays(-8));
        history.Add(new Dictionary<int, Traffic> { [1] = new(4, 4, 400) }, now.AddDays(-3));
        history.Add(new Dictionary<int, Traffic> { [1] = new(3, 3, 300) }, now.AddHours(-5));
        history.Add(new Dictionary<int, Traffic> { [1] = new(2, 1, 10), [2] = new(1, 1, 30) }, now);
        history.Save();
        history = new TrafficHistory(file);
        Assert.Equal([3, 3, 6, 10], Enum.GetValues<StatisticsPeriod>().Select(p => history.Describe(0, p, now).Requests));
        var minute = history.Describe(1, StatisticsPeriod.Minute, now);
        Assert.Equal((2L, 10d, 60), (minute.Requests, minute.Milliseconds, minute.Points.Count));
        Assert.Equal((2L, 10d), (minute.Points[^1].Requests, minute.Points[^1].Milliseconds));
        Assert.Null(minute.Points[0].Milliseconds);
        Assert.Equal(0, history.Describe(1, StatisticsPeriod.Minute, now.AddMinutes(2)).Requests);
        history.Forget(1);
        Assert.Equal(0, history.Describe(1, StatisticsPeriod.Week, now).Requests);
        Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);
    }
}
