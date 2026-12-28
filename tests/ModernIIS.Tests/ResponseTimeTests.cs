using ModernIIS.Karen;

namespace ModernIIS.Tests;

/// <summary>Response times that say how fast a site is, whatever else happens on it.</summary>
public sealed class ResponseTimeTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("times-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Requests_that_are_added_one_by_one_give_the_same_as_together()
    {
        var meter = new ModernIIS.Runkle.Meter();
        double[] times = [0.2, 3, 50, 50, 999, 60_000];
        foreach (var ms in times) meter.Add(1, TimeSpan.FromMilliseconds(ms), true, ms == 999);
        meter.Add(1, TimeSpan.FromHours(1), false, false); // stayed open
        meter.Add(2, TimeSpan.FromHours(1), false, false);
        var taken = meter.Take();
        var expected = times.Select(One).Aggregate((a, b) => a + b);
        Assert.Equal(expected.Times, taken[1].Times);
        Assert.Equal((7, 6, 1), (taken[1].Requests, taken[1].Timed, taken[1].Errors));
        Assert.Equal(expected.Milliseconds, taken[1].Milliseconds, 0.001);
        Assert.Null(taken[2].Times);
        Assert.Empty(meter.Take());
    }

    private static Traffic One(double ms) => new(1, 1, ms) { Times = ResponseTimes.Of(ms) };

    [Fact]
    public void A_few_slow_requests_do_not_change_what_is_typical()
    {
        var most = Enumerable.Repeat(20.0, 90).Concat(Enumerable.Repeat(5000.0, 10)).Select(One).Aggregate((a, b) => a + b);
        Assert.InRange(ResponseTimes.Typical(most.Times)!.Value, 16, 25);
        Assert.Equal(518, most.Milliseconds / most.Timed, 0.1);
        Assert.Null(ResponseTimes.Typical(null));
        // Every time stays within a quarter of the truth, and nothing falls outside.
        foreach (var ms in new[] { 0, 0.4, 1, 3, 50, 999, 60_000 }) Assert.InRange(ResponseTimes.Typical(ResponseTimes.Of(ms))!.Value, ms / 1.25 - 0.01, ms * 1.25 + 1);
        Assert.NotNull(ResponseTimes.Typical(ResponseTimes.Of(double.MaxValue)));
    }

    [Fact]
    public void Numbers_of_an_earlier_version_stay_and_new_ones_are_kept()
    {
        var (file, now) = (Path.Combine(_folder, "traffic.json"), DateTimeOffset.Now);
        var step = now.ToUnixTimeSeconds() / 7200;
        File.WriteAllText(file, $$$"""{"1":{"Week":{"{{{step}}}":{"Requests":4,"Timed":4,"Milliseconds":400,"Errors":1} } } }""");
        var history = new TrafficHistory(file);
        Assert.True(history.Describe(1, StatisticsPeriod.Week, now) is { Requests: 4, Milliseconds: 100, Errors: 1, Typical: null });
        history.Add(new Dictionary<int, Traffic> { [1] = One(10) }, now);
        history.Save();
        var again = new TrafficHistory(file).Describe(1, StatisticsPeriod.Week, now);
        Assert.Equal(5, again.Requests);
        Assert.InRange(again.Typical!.Value, 8, 12.5);
    }

    [Fact]
    public async Task Connections_that_stay_open_are_not_slow()
    {
        await using var server = await TestServer.StartAsync();
        var app = await server.AddSiteAsync("Camera");
        using (var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }))
        using (var live = await client.GetAsync($"http://127.0.0.1:{app.Port}/live", HttpCompletionOption.ResponseHeadersRead)) await Task.Delay(1500);
        using (var socket = new System.Net.WebSockets.ClientWebSocket())
        {
            await socket.ConnectAsync(new($"ws://127.0.0.1:{app.Port}/ws"), default);
            await Task.Delay(1500);
            await socket.SendAsync("hi"u8.ToArray(), System.Net.WebSockets.WebSocketMessageType.Text, true, default);
            await socket.ReceiveAsync(new byte[10], default);
            await socket.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, null, default);
        }
        for (var i = 0; i < 5; i++) await server.GetAsync(app.Port, "/slow/100");
        await server.UntilAsync(async () => (await server.Control.GetStatisticsAsync(app.Id, StatisticsPeriod.Hour)).Requests == 7);

        var statistics = await server.Control.GetStatisticsAsync(app.Id, StatisticsPeriod.Hour);
        Assert.InRange(statistics.Milliseconds!.Value, 95, 1000);
        Assert.InRange(statistics.Typical!.Value, 80, 1000);
        Assert.Equal(statistics.Typical, (await server.Control.GetOverviewAsync(StatisticsPeriod.Hour)).Sites.Single().Typical);
        Assert.Equal("/slow/{id}", Assert.Single(await server.Control.GetPagesAsync(app.Id)).Path);
        // They do show in the list of requests, with the time that they were open.
        var open = (await server.Control.GetRequestsAsync(app.Id)).Where(r => r.StaysOpen).ToList();
        Assert.Equal(["/live", "/ws"], open.Select(r => r.Path).Order());
        Assert.All(open, r => Assert.True(r.Milliseconds > 1000));
    }
}
