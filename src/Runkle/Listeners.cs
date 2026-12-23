using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Opens and closes ports as sites start and stop. Every port is its own server, so one failure cannot affect another.</summary>
public sealed class Listeners(RequestDelegate handler, Certificates certificates, Guard guard) : IAsyncDisposable
{
    private readonly Dictionary<(string Address, int Port, bool Https), WebApplication> _open = [];

    public Dictionary<int, string> Failed { get; } = [];

    public async Task ApplyAsync(RoutingTable table)
    {
        // One "all addresses" listener replaces listeners for single addresses on the same port.
        var wanted = table.Sites.SelectMany(s => s.Bindings).GroupBy(b => b.Port)
            .SelectMany(g => g.Any(b => b.Address == "*") ? [("*", g.Key, g.First().Protocol == "https")] : g.Select(b => (b.Address, g.Key, b.Protocol == "https")).Distinct())
            .ToHashSet();
        // Let's Encrypt needs an answer on port 80, even when no site uses it.
        if (table.Challenges is { Count: > 0 } && wanted.All(w => w.Item2 != table.ChallengePort)) wanted.Add(("*", table.ChallengePort, false));

        if (table.Status is { } status && wanted.All(w => w.Item2 != status.Port)) wanted.Add(("*", status.Port, false));

        foreach (var port in table.Shared.Keys) wanted.Add(("127.0.0.1", port, false));

        var closing = _open.Where(l => !wanted.Contains(l.Key)).ToList();
        foreach (var listener in closing) _open.Remove(listener.Key);
        await Task.WhenAll(closing.Select(l => CloseAsync(l.Value)));

        Failed.Clear();
        foreach (var key in wanted.Where(k => !_open.ContainsKey(k)))
        {
            try { _open[key] = await OpenAsync(key.Item1, key.Item2, key.Item3); }
            catch (Exception e)
            {
                Failed[key.Item2] = Root(e) switch
                {
                    AddressInUseException or SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => $"Port {key.Item2} is already used by another program.",
                    SocketException { SocketErrorCode: SocketError.AccessDenied } => $"No permission to open port {key.Item2}.",
                    SocketException { SocketErrorCode: SocketError.AddressNotAvailable } => $"This machine does not have the address {key.Item1}.",
                    var other => other.Message,
                };
            }
        }
    }

    private static Exception Root(Exception e) => e is not AddressInUseException && e.InnerException is { } inner ? Root(inner) : e;

    private async Task<WebApplication> OpenAsync(string address, int port, bool https)
    {
        if (address == "*" && OperatingSystem.IsWindows()) CheckIPv4(port);

        // The empty builder ignores appsettings.json and ASPNETCORE_ variables around this process.
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseKestrelCore().UseKestrelHttpsConfiguration().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = null; // the app decides
            if (address == "*") kestrel.ListenAnyIP(port, Configure);
            else kestrel.Listen(IPAddress.Parse(address), port, Configure);
        });
        builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.Extensions.Hosting", LogLevel.None); // bind failures are reported to Karen
        builder.Services.Configure<Microsoft.Extensions.Logging.Console.ConsoleLoggerOptions>(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(3));
        builder.Services.AddSingleton<IHostLifetime, NoSignals>();
        var app = builder.Build();
        app.Run(handler);
        try { await app.StartAsync(); return app; }
        catch { await app.DisposeAsync(); throw; }

        void Configure(ListenOptions listen)
        {
            listen.Protocols = https ? HttpProtocols.Http1AndHttp2 : HttpProtocols.Http1;
            // Before https, because a handshake is the most expensive part of a connection.
            listen.Use(next => async connection =>
            {
                if (guard.Connect((connection.RemoteEndPoint as IPEndPoint)?.Address) is not { } key) { connection.Abort(); return; }
                try { await next(connection); }
                finally { guard.Disconnect(key); }
            });
            if (https) listen.UseHttps(certificates.Handshake);
        }
    }

    /// <summary>
    /// "All addresses" opens one IPv6 socket that also takes IPv4. When another program already has the
    /// port for IPv4, Windows does not complain but sends the IPv4 visitors to that program.
    /// </summary>
    private static void CheckIPv4(int port)
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Any, port));
    }

    private static async Task CloseAsync(WebApplication app)
    {
        try { await app.StopAsync(); }
        catch (Exception e) { Console.Error.WriteLine("Closing a port: " + e.Message); }
        await app.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        var closing = _open.Values.ToList();
        _open.Clear();
        await Task.WhenAll(closing.Select(CloseAsync));
    }

    private sealed class NoSignals : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken token) => Task.CompletedTask;
        public Task StopAsync(CancellationToken token) => Task.CompletedTask;
    }
}
