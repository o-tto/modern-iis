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
var forwarder = new Forwarder(router, services.GetRequiredService<IHttpForwarder>());
var certificates = new Certificates(router);
await using var listeners = new Listeners(forwarder.HandleAsync, certificates);
await using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
using var input = new StreamReader(Console.OpenStandardInput());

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
    router.Replace(table);
    await ReportAsync(ready: false); // from here on no new request goes to an old app process
    await listeners.ApplyAsync(table);
    await ReportAsync(ready: true);
}

Task ReportAsync(bool ready) => output.WriteLineAsync(JsonSerializer.Serialize(new RoutingReport(table!.Version, listeners.Failed, ready), json));
