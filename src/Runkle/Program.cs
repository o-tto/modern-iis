using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModernIIS.Becca;
using ModernIIS.Runkle;
using Yarp.ReverseProxy.Forwarder;

// Karen decides when this process stops, by closing standard input. Ctrl+C in a console reaches both.
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, signal => signal.Cancel = true);

var json = new JsonSerializerOptions(ConfigStore.Json) { WriteIndented = false };
using var services = new ServiceCollection().AddLogging().AddHttpForwarder().BuildServiceProvider();
var router = new Router();
var meter = new Meter();
var servers = new Servers();
var guard = new Guard();
using var signIn = new SignIn(router, guard);
using var forwarder = new Forwarder(router, services.GetRequiredService<IHttpForwarder>(), meter, servers, guard, signIn);
servers.ClientFor = forwarder.RemoteClient;
var certificates = new Certificates(router);
await using var listeners = new Listeners(forwarder.HandleAsync, certificates, guard);
await using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
using var input = new StreamReader(Console.OpenStandardInput());

var writing = new SemaphoreSlim(1); // reports and measurements share the pipe
var asked = new System.Collections.Concurrent.ConcurrentDictionary<int, long>();
router.Wake = site =>
{
    // Many visitors can wait for the same site; asking once per second is enough.
    var now = Environment.TickCount64;
    if (asked.TryGetValue(site, out var last) && now - last < 1000) return;
    asked[site] = now;
    _ = WriteAsync(new ProxyMessage { Wake = site });
};
guard.Report = text => _ = WriteAsync(new ProxyMessage { Blocked = text });
using var ending = new CancellationTokenSource();
var measuring = ReportTrafficAsync();
var checking = servers.CheckAsync(ending.Token);

RoutingTable? table = null;
var next = input.ReadLineAsync();
while (true)
{
    // A port that was taken may come free, so failed ports are tried again.
    if (listeners.Failed.Count > 0 && await Task.WhenAny(next, Task.Delay(5000)) != next)
    {
        await listeners.ApplyAsync(table!);
        await ReportAsync(ready: true);
        continue;
    }
    if (await next is not { } line) break;
    table = JsonSerializer.Deserialize<RoutingTable>(line, json)!;
    next = input.ReadLineAsync();
    certificates.Replace(table.Certificates);
    forwarder.Replace(table);
    router.Replace(table);
    await ReportAsync(ready: false); // from here on no new request goes to an old app process
    await listeners.ApplyAsync(table);
    await ReportAsync(ready: true);
}

await listeners.DisposeAsync(); // so that the last requests are counted too
ending.Cancel();
await measuring;
await checking;

Task ReportAsync(bool ready) => WriteAsync(new ProxyMessage(Routing: new(table!.Version, listeners.Failed, ready)));

async Task ReportTrafficAsync()
{
    while (true)
    {
        try { await Task.Delay(1000, ending.Token); } catch (OperationCanceledException) { }
        if (servers.Changes() is { } down) await WriteAsync(new ProxyMessage(Down: down));
        if (meter.Take() is { Count: > 0 } traffic) await WriteAsync(new ProxyMessage(Traffic: traffic));
        if (meter.TakeEntries() is { Entries.Count: > 0 } log) await WriteAsync(new ProxyMessage { Requests = log.Entries, Skipped = log.Skipped });
        if (guard.TakeBusy() is { Count: > 0 } busy) await WriteAsync(new ProxyMessage { Busy = busy });
        guard.Clean();
        if (ending.IsCancellationRequested) return;
    }
}

async Task WriteAsync(ProxyMessage message)
{
    await writing.WaitAsync();
    try { await output.WriteLineAsync(JsonSerializer.Serialize(message, json)); }
    catch (IOException) { } // Karen is gone, and the end of the input will tell
    finally { writing.Release(); }
}
