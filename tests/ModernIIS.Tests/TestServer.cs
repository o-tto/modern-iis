using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

namespace ModernIIS.Tests;

/// <summary>A real Karen in her own process, with her own folder.</summary>
public sealed class TestServer : IAsyncDisposable
{
    public static string SampleApp { get; } = typeof(TestServer).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "SampleApp").Value!;

    private readonly string _data;
    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(40) };
    private readonly System.Text.StringBuilder _log = new();
    private Process? _process;

    public ControlClient Control { get; private set; } = null!;
    public Process Process => _process!;
    public string Log { get { lock (_log) return _log.ToString(); } }

    public string Data => _data;
    private IReadOnlyDictionary<string, string> _environment = new Dictionary<string, string>();

    private TestServer(string data) => _data = data;

    /// <param name="sameDisk">Windows only: keep the data on the disk of the programs. On GitHub the temporary folder is on another one.</param>
    public static async Task<TestServer> StartAsync(IReadOnlyDictionary<string, string>? environment = null, bool sameDisk = false)
    {
        var server = new TestServer(sameDisk && OperatingSystem.IsWindows() ? Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data", Guid.NewGuid().ToString("N"))).FullName : Directory.CreateTempSubdirectory("karen-").FullName);
        if (environment is not null) server._environment = environment;
        // The app account must be able to reach the folder when the tests run as root.
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(server._data, (UnixFileMode)0b111_101_101);
        try { await server.StartProcessAsync(); }
        catch { await server.DisposeAsync(); throw; }
        return server;
    }

    public async Task StartProcessAsync()
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "ModernIIS.Karen.exe" : "ModernIIS.Karen"))
        { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        start.Environment[Locations.DataVariable] = _data;
        foreach (var (name, value) in _environment) start.Environment[name] = value;
        _process = Process.Start(start)!;
        void Append(object _, DataReceivedEventArgs e) { lock (_log) _log.AppendLine(e.Data); }
        _process.OutputDataReceived += Append;
        _process.ErrorDataReceived += Append;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();

        var saved = Environment.GetEnvironmentVariable(Locations.DataVariable);
        string endpoint;
        lock (typeof(TestServer))
        {
            Environment.SetEnvironmentVariable(Locations.DataVariable, _data);
            endpoint = Locations.ForServer().ControlEndpoint;
            Environment.SetEnvironmentVariable(Locations.DataVariable, saved);
        }
        Control?.Dispose();
        Control = new ControlClient(endpoint);
        await UntilAsync(async () => { try { return (await Control.GetStateAsync()).Proxy == RunState.Started; } catch (ControlException) { return false; } });
    }

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async Task<(int Id, int Port)> AddSiteAsync(string name, string host = "", int? port = null, string? path = null, bool wait = true)
    {
        port ??= FreePort();
        var result = await Control.AddSiteAsync(new(name, path ?? SampleApp, new() { Port = port.Value, Host = host }, StartImmediately: true));
        if (wait) await WaitForPoolAsync(name, RunState.Started);
        return (result.SiteId, port.Value);
    }

    public async Task<PoolState> PoolAsync(string name) => (await Control.GetStateAsync()).Pools.Single(p => p.Config.Name == name);
    public Task WaitForPoolAsync(string name, RunState state) => UntilAsync(async () => (await PoolAsync(name)).State == state);

    public Task<string> GetAsync(int port, string path, string? host = null) => ReadAsync(port, path, host);
    public async Task<HttpStatusCode> StatusAsync(int port, string path, string? host = null) { using var r = await SendAsync(port, path, host); return r.StatusCode; }
    private async Task<string> ReadAsync(int port, string path, string? host)
    {
        using var response = await SendAsync(port, path, host);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {text}");
        return text;
    }

    public Task<HttpResponseMessage> SendAsync(int port, string path, string? host = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{path}");
        if (host is not null) request.Headers.Host = host;
        return _http.SendAsync(request);
    }

    public async Task UntilAsync(Func<Task<bool>> condition)
    {
        var limit = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(25), "Waited too long.\n" + Log);
            await Task.Delay(50);
        }
    }

    public static bool IsAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process!.HasExited) _process.Kill();
        await _process.WaitForExitAsync();
        Control.Dispose();
        _http.Dispose();
        for (var i = 0; i < 20; i++)
        {
            try { Directory.Delete(_data, recursive: true); break; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(100); }
        }
    }
}
