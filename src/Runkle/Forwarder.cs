using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Http;
using ModernIIS.Becca;
using Yarp.ReverseProxy.Forwarder;

namespace ModernIIS.Runkle;

/// <summary>Handles one request: find the site, pass it to the app or to another server, or explain why not.</summary>
public sealed class Forwarder(Router router, IHttpForwarder forwarder, Meter meter) : IDisposable
{
    // Marks requests that went through this process, to notice a site that forwards to itself.
    private static readonly string Mark = "modern-iis-" + Guid.NewGuid().ToString("N")[..12];
    private readonly ConcurrentDictionary<string, HttpMessageInvoker> _remote = new();
    private volatile IReadOnlyList<IPNetwork> _trusted = [];

    private const int MaxWaiting = 1000; // the default queue length of an IIS application pool
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly ForwarderRequestConfig Request = new() { ActivityTimeout = TimeSpan.FromMinutes(2), Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
    private readonly HttpMessageInvoker _client = new(Handler());
    private int _waiting;

    public void Replace(RoutingTable table)
    {
        _trusted = Visitor.ParseTrusted(table.TrustedProxies);
        var wanted = table.Sites.Where(s => s.ForwardTo is not null).Select(s => s.ForwardAuthority ?? "").ToHashSet();
        // Not disposed: requests may still be using it.
        foreach (var gone in _remote.Keys.Where(k => !wanted.Contains(k))) _remote.TryRemove(gone, out _);
    }

    private static SocketsHttpHandler Handler() => new()
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    };

    private HttpMessageInvoker RemoteClient(string authority) => _remote.GetOrAdd(authority, static pem =>
    {
        var handler = Handler();
        handler.PooledConnectionLifetime = TimeSpan.FromMinutes(5); // notices a changed DNS record
        if (pem != "")
        {
            var own = new X509Certificate2Collection();
            own.ImportFromPem(pem);
            handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            {
                if (errors == SslPolicyErrors.None) return true;
                if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is not X509Certificate2 leaf) return false; // a wrong name stays wrong
                using var check = new X509Chain();
                check.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                check.ChainPolicy.CustomTrustStore.AddRange(own);
                check.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                check.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // server authentication
                foreach (var element in chain!.ChainElements) check.ChainPolicy.ExtraStore.Add(element.Certificate);
                return check.Build(leaf);
            };
        }
        return new HttpMessageInvoker(handler);
    });

    public void Dispose()
    {
        _client.Dispose();
        foreach (var client in _remote.Values) client.Dispose();
    }

    public async Task HandleAsync(HttpContext context)
    {
        var connection = context.Connection;
        if (context.Request.Path.StartsWithSegments("/.well-known/acme-challenge", out var token) && router.ChallengeAnswer(token.Value!.TrimStart('/')) is { } answer)
        {
            context.Response.ContentType = "application/octet-stream";
            await context.Response.WriteAsync(answer, context.RequestAborted);
            return;
        }
        var started = Stopwatch.GetTimestamp();
        SiteRoute? site;
        var patience = Interlocked.Increment(ref _waiting) <= MaxWaiting ? Patience : TimeSpan.Zero;
        try { site = await router.FindAsync(connection.LocalIpAddress, connection.LocalPort, context.Request.Host.Host, patience, context.RequestAborted); }
        catch (OperationCanceledException) { return; }
        finally { Interlocked.Decrement(ref _waiting); }

        if (site is null)
        {
            await ErrorAsync(context, 404, "Not Found", "No website on this server is configured for this address.");
            return;
        }
        try { await AnswerAsync(context, site); }
        finally
        {
            var endless = context.Response.StatusCode == 101 || context.WebSockets.IsWebSocketRequest || context.Request.Method == "CONNECT"
                || context.Response.ContentType?.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) == true;
            meter.Add(site.SiteId, Stopwatch.GetElapsedTime(started), !endless);
        }
    }

    private async Task AnswerAsync(HttpContext context, SiteRoute site)
    {
        var visitor = Visitor.Of(context.Connection.RemoteIpAddress, context.Request.Headers, context.Request.Scheme, context.Request.Host.Value ?? "", _trusted);
        if (site.RedirectToHttps && visitor.Scheme != "https" && RedirectTarget(context, site) is { } target)
        {
            // Temporary and keeping the method, because browsers would remember a permanent redirect after you turn it off.
            context.Response.StatusCode = 307;
            context.Response.Headers.Location = target;
        }
        else if (site.State != RunState.Started) await ErrorAsync(context, 503, "Service Unavailable", "The service is unavailable.");
        else if (site.ForwardTo is not null && context.Request.Headers.Via.Any(v => v?.Contains(Mark, StringComparison.Ordinal) == true))
            await ErrorAsync(context, 508, "Loop Detected", "This website forwards to itself.");
        else
        {
            var remote = site.ForwardTo is not null;
            var error = await forwarder.SendAsync(context, site.ForwardTo ?? $"http://127.0.0.1:{site.Port}", remote ? RemoteClient(site.ForwardAuthority ?? "") : _client, Request, new Transformer(visitor, remote));
            if (error != ForwarderError.None && !context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            {
                if (remote && context.Response.StatusCode >= 500)
                {
                    LogRemoteProblem(site, context.GetForwarderErrorFeature()?.Exception);
                    await ErrorAsync(context, context.Response.StatusCode == 504 ? 504 : 502, "Bad Gateway", "The server behind this website did not answer.");
                }
                else if (context.Response.StatusCode == 504) await ErrorAsync(context, 504, "Gateway Timeout", "The application took too long to answer.");
                else if (context.Response.StatusCode >= 500) await ErrorAsync(context, 502, "Bad Gateway", "The application stopped before it answered.");
            }
        }
    }

    private long _lastProblem;

    /// <summary>For the event log; at most once per minute, because every request fails while the other server is away.</summary>
    private void LogRemoteProblem(SiteRoute site, Exception? problem)
    {
        var now = Environment.TickCount64;
        var last = Interlocked.Read(ref _lastProblem);
        if (last != 0 && now - last < 60_000 || Interlocked.CompareExchange(ref _lastProblem, now, last) != last) return;
        while (problem?.InnerException is { } inner) problem = inner;
        Console.Error.WriteLine($"{site.ForwardTo} did not answer. {problem?.Message}");
    }

    /// <summary>The same address on the https binding that fits this host name, or else on the first one.</summary>
    private static string? RedirectTarget(HttpContext context, SiteRoute site)
    {
        var secure = site.Bindings.Where(b => b.Protocol == "https").ToList();
        var host = context.Request.Host.Host;
        var binding = secure.FirstOrDefault(b => b.Host == "" || b.Host.Equals(host, StringComparison.OrdinalIgnoreCase)
            || (b.Host.StartsWith("*.", StringComparison.Ordinal) && host.EndsWith(b.Host[1..], StringComparison.OrdinalIgnoreCase)));
        if (binding is null)
        {
            binding = secure.FirstOrDefault(b => !b.Host.StartsWith("*.", StringComparison.Ordinal));
            if (binding is null) return null;
            host = binding.Host;
        }
        var target = new HostString(host, binding.Port);
        return $"https://{(binding.Port == 443 ? new HostString(host).ToUriComponent() : target.ToUriComponent())}{context.Request.PathBase.ToUriComponent()}{context.Request.Path.ToUriComponent()}{context.Request.QueryString.ToUriComponent()}";
    }

    private static Task ErrorAsync(HttpContext context, int status, string title, string text)
    {
        context.Response.Clear();
        context.Response.StatusCode = status;
        if (status == 503) context.Response.Headers.RetryAfter = "5";
        context.Response.ContentType = "text/html; charset=utf-8";
        var body = $"""
            <!DOCTYPE html>
            <html><head><title>{title}</title></head>
            <body><h2>{title}</h2><hr><p>HTTP Error {status}. {text}</p></body></html>
            """;
        context.Response.ContentLength = System.Text.Encoding.UTF8.GetByteCount(body);
        return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.WriteAsync(body, context.RequestAborted);
    }

    /// <summary>The app sees the original host name and the real visitor. Values sent by the visitor are replaced, not trusted.</summary>
    private sealed class Transformer(Visitor visitor, bool remote) : HttpTransformer
    {
        public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage request, string destination, CancellationToken token)
        {
            await base.TransformRequestAsync(context, request, destination, token);
            request.Headers.Host = context.Request.Host.Value;
            foreach (var header in new[] { "X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host", "X-Forwarded-Prefix", "Forwarded" }) request.Headers.Remove(header);
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", visitor.Address);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", visitor.Scheme);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", visitor.Host);
            if (remote) request.Headers.TryAddWithoutValidation("Via", "1.1 " + Mark);
        }
    }
}
