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
public sealed class Forwarder(Router router, IHttpForwarder forwarder, Meter meter, Servers servers) : IDisposable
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
        servers.Replace(table);
        var wanted = table.Sites.Where(s => s.ForwardTo is not null).Select(s => s.ForwardAuthority ?? "").Append("").ToHashSet(); // path rules use the public authorities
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

    internal HttpMessageInvoker RemoteClient(string authority) => _remote.GetOrAdd(authority, static pem =>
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
        var traffic = site.Traffic ?? SiteTraffic.Plain;
        if (traffic.AllowedAddresses.Count > 0 && !servers.MayVisit(traffic, visitor.Address))
        {
            await ErrorAsync(context, 403, "Forbidden", "You do not have permission to view this website from this address.");
            return;
        }
        if (traffic.ResponseHeaders.Count > 0) context.Response.OnStarting(() => { SetHeaders(context.Response.Headers, traffic.ResponseHeaders); return Task.CompletedTask; });
        var rule = traffic.PathRules.Where(r => context.Request.Path.StartsWithSegments(r.Path)).MaxBy(r => r.Path.Length);
        if (site.RedirectToHttps && visitor.Scheme != "https" && RedirectTarget(context, site) is { } target)
        {
            // Temporary and keeping the method, because browsers would remember a permanent redirect after you turn it off.
            context.Response.StatusCode = 307;
            context.Response.Headers.Location = target;
        }
        else if (rule is null && site.State != RunState.Started) await ErrorAsync(context, 503, "Service Unavailable", "The service is unavailable.");
        else if ((site.ForwardTo ?? rule?.ForwardTo) is not null && context.Request.Headers.Via.Any(v => v?.Contains(Mark, StringComparison.Ordinal) == true))
            await ErrorAsync(context, 508, "Loop Detected", "This website forwards to itself.");
        else if (rule is not null || site.ForwardTo is not null) await RemoteAsync(context, site, traffic, rule, visitor);
        else
        {
            var error = await forwarder.SendAsync(context, $"http://127.0.0.1:{site.Port}", _client, Request, new Transformer(visitor, traffic, remote: false));
            if (error != ForwarderError.None && !context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            {
                if (context.Response.StatusCode == 504) await ErrorAsync(context, 504, "Gateway Timeout", "The application took too long to answer.");
                else if (context.Response.StatusCode >= 500) await ErrorAsync(context, 502, "Bad Gateway", "The application stopped before it answered.");
            }
        }
    }

    /// <summary>Tries the next server when one is down, unless the visitor sent something that may have arrived already.</summary>
    private async Task RemoteAsync(HttpContext context, SiteRoute site, SiteTraffic traffic, PathRule? rule, Visitor visitor)
    {
        var tried = new HashSet<Server>();
        var options = rule is null ? traffic.Forwarding : new ForwardingConfig();
        var request = Request with { ActivityTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds) };
        while (true)
        {
            var server = rule is null ? servers.Choose(context, site, options, tried) : servers.Get(rule.ForwardTo);
            tried.Add(server);
            ForwarderError error;
            var began = Stopwatch.GetTimestamp();
            server.Enter();
            try { error = await forwarder.SendAsync(context, server.Address, RemoteClient(rule is null ? site.ForwardAuthority ?? "" : ""), request, new Transformer(visitor, traffic, remote: true, options.UseServerName, rule is { RemovePath: true } ? rule.Path : null)); }
            finally { server.Leave(); }
            if (error == ForwarderError.None) { server.Works(); return; }
            if (context.RequestAborted.IsCancellationRequested || context.Response.HasStarted) return;
            var status = context.Response.StatusCode;
            if (status < 500) return; // the visitor did something wrong
            var problem = context.GetForwarderErrorFeature()?.Exception;
            while (problem?.InnerException is { } inner) problem = inner;
            // A machine that is switched off does not refuse a connection, it just never reacts. That takes less than the time limit.
            var slow = status == 504 && Stopwatch.GetElapsedTime(began) >= request.ActivityTimeout;
            if (!slow) server.Fails(status == 504 ? "It does not react." : problem?.Message ?? "It broke off the connection.");
            var harmless = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method) || HttpMethods.IsOptions(context.Request.Method);
            var bodyless = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestBodyDetectionFeature>()?.CanHaveBody != true;
            if (rule is null && !slow && harmless && bodyless && !context.WebSockets.IsWebSocketRequest && servers.HasOther(site, options, tried))
            {
                context.Response.Clear();
                continue;
            }
            await ErrorAsync(context, status == 504 ? 504 : 502, status == 504 ? "Gateway Timeout" : "Bad Gateway", "The server behind this website did not answer.");
            return;
        }
    }

    private static void SetHeaders(IHeaderDictionary headers, IReadOnlyDictionary<string, string> wanted)
    {
        foreach (var (name, value) in wanted) if (value == "") headers.Remove(name); else headers[name] = value;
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
    private sealed class Transformer(Visitor visitor, SiteTraffic traffic, bool remote, bool useServerName = false, string? removePath = null) : HttpTransformer
    {
        public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage request, string destination, CancellationToken token)
        {
            await base.TransformRequestAsync(context, request, destination, token);
            request.Headers.Host = useServerName ? null : context.Request.Host.Value;
            if (removePath is not null)
            {
                context.Request.Path.StartsWithSegments(removePath, out var rest);
                request.RequestUri = RequestUtilities.MakeDestinationAddress(destination, rest.HasValue ? rest : "/", context.Request.QueryString);
            }
            foreach (var (name, value) in traffic.RequestHeaders)
            {
                request.Headers.Remove(name);
                request.Content?.Headers.Remove(name);
                if (value != "" && !request.Headers.TryAddWithoutValidation(name, value)) request.Content?.Headers.TryAddWithoutValidation(name, value);
            }
            foreach (var header in new[] { "X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host", "X-Forwarded-Prefix", "Forwarded" }) request.Headers.Remove(header);
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", visitor.Address);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", visitor.Scheme);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", visitor.Host);
            if (remote) request.Headers.TryAddWithoutValidation("Via", "1.1 " + Mark);
        }
    }
}
