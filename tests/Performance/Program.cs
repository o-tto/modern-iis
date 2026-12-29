// Compares the sample app on its own with the same app in Modern IIS:  dotnet run -c Release --project tests/Performance
// Add an address to measure a website of your own:                     dotnet run -c Release --project tests/Performance http://localhost:8080/
// To compare a change with what was there before, on the same computer. The numbers say little on another one.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

const int Connections = 64, Seconds = 4;
using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
if (args.Length > 0) { await ShowAsync(args[0], args[0]); return; }

var app = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../SampleApp/bin", new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name, "net10.0"));
var data = Directory.CreateTempSubdirectory("performance-").FullName;
var (own, hosted) = (FreePort(), FreePort());
File.WriteAllText(Path.Combine(data, "modern-iis.json"), JsonSerializer.Serialize(new
{
    sites = new[] { new { id = 1, name = "app", physicalPath = app, applicationPool = "app", bindings = new[] { new { port = hosted } } } },
    applicationPools = new[] { new { name = "app" } },
}));
var started = new List<Process>();
try
{
    Start("dotnet", Path.Combine(app, "ModernIIS.SampleApp.dll"), "ASPNETCORE_URLS", $"http://127.0.0.1:{own}");
    Start(Path.Combine(AppContext.BaseDirectory, "ModernIIS.Karen" + (OperatingSystem.IsWindows() ? ".exe" : "")), "", "MODERNIIS_DATA", data);
    await ShowAsync("The app on its own", $"http://127.0.0.1:{own}/");
    await ShowAsync("In Modern IIS", $"http://127.0.0.1:{hosted}/");
}
finally
{
    foreach (var process in started) { process.Kill(entireProcessTree: true); process.WaitForExit(); }
    for (var i = 0; i < 20; i++) // Windows can hold on to a file for a moment
    {
        try { Directory.Delete(data, recursive: true); break; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
    }
}

void Start(string program, string argument, string name, string value)
{
    var start = new ProcessStartInfo(program, argument == "" ? [] : [argument]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = app };
    start.Environment[name] = value;
    var process = Process.Start(start)!;
    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    started.Add(process);
}

async Task ShowAsync(string name, string address)
{
    for (var wait = Stopwatch.StartNew(); ;)
    {
        try { (await http.GetAsync(address)).EnsureSuccessStatusCode(); break; }
        catch (HttpRequestException) when (wait.Elapsed < TimeSpan.FromSeconds(20)) { await Task.Delay(100); }
    }
    await MeasureAsync(address, Connections, 2); // .NET makes the code faster while it runs
    var many = await MeasureAsync(address, Connections, Seconds);
    var one = await MeasureAsync(address, 1, 1);
    Console.WriteLine($"{name,-20} {many,9:N0} requests per second, {1000 / one:N2} ms for one request");
}

async Task<double> MeasureAsync(string address, int connections, int seconds)
{
    var clock = Stopwatch.StartNew();
    var counts = await Task.WhenAll(Enumerable.Range(0, connections).Select(_ => Task.Run(async () =>
    {
        var count = 0;
        for (; clock.Elapsed.TotalSeconds < seconds; count++) await http.GetByteArrayAsync(address);
        return count;
    })));
    return counts.Sum() / clock.Elapsed.TotalSeconds;
}

static int FreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    return ((IPEndPoint)listener.LocalEndpoint).Port;
}
