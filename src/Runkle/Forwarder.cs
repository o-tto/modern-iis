using System.Net;
using Microsoft.AspNetCore.Http;
using ModernIIS.Becca;
using Yarp.ReverseProxy.Forwarder;

namespace ModernIIS.Runkle;

/// <summary>Handles one request: find the site, pass it to the app, or explain why not.</summary>
public sealed class Forwarder(Router router, IHttpForwarder forwarder)
{
    private const int MaxWaiting = 1000; // the default queue length of an IIS application pool
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);
    private static readonly ForwarderRequestConfig Request = new() { ActivityTimeout = TimeSpan.FromMinutes(2), Version = HttpVersion.Version11, VersionPolicy = HttpVersionPolicy.RequestVersionExact };
    private readonly HttpMessageInvoker _client = new(new SocketsHttpHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.None,
        ActivityHeadersPropagator = null,
        ConnectTimeout = TimeSpan.FromSeconds(5),
    });
    private int _waiting;

    public async Task HandleAsync(HttpContext context)
    {
        var connection = context.Connection;
        if (context.Request.Path.StartsWithSegments("/.well-known/acme-challenge", out var token) && router.ChallengeAnswer(token.Value!.TrimStart('/')) is { } answer)
        {
            context.Response.ContentType = "application/octet-stream";
            await context.Response.WriteAsync(answer, context.RequestAborted);
            return;
        }
        SiteRoute? site;
        var patience = Interlocked.Increment(ref _waiting) <= MaxWaiting ? Patience : TimeSpan.Zero;
        try { site = await router.FindAsync(connection.LocalIpAddress, connection.LocalPort, context.Request.Host.Host, patience, context.RequestAborted); }
        catch (OperationCanceledException) { return; }
        finally { Interlocked.Decrement(ref _waiting); }

        if (site is null) await ErrorAsync(context, 404, "Not Found", "No website on this server is configured for this address.");
        else if (site.RedirectToHttps && !context.Request.IsHttps && RedirectTarget(context, site) is { } target)
        {
            // Temporary and keeping the method, because browsers would remember a permanent redirect after you turn it off.
            context.Response.StatusCode = 307;
            context.Response.Headers.Location = target;
        }
        else if (site.State != RunState.Started) await ErrorAsync(context, 503, "Service Unavailable", "The service is unavailable.");
        else
        {
            var error = await forwarder.SendAsync(context, $"http://127.0.0.1:{site.Port}", _client, Request, Transformer.Instance);
            if (error != ForwarderError.None && !context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
            {
                if (context.Response.StatusCode == 504) await ErrorAsync(context, 504, "Gateway Timeout", "The application took too long to answer.");
                else if (context.Response.StatusCode >= 500) await ErrorAsync(context, 502, "Bad Gateway", "The application stopped before it answered.");
            }
        }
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
    private sealed class Transformer : HttpTransformer
    {
        public static readonly Transformer Instance = new();

        public override async ValueTask TransformRequestAsync(HttpContext context, HttpRequestMessage request, string destination, CancellationToken token)
        {
            await base.TransformRequestAsync(context, request, destination, token);
            request.Headers.Host = context.Request.Host.Value;
            foreach (var header in new[] { "X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host", "X-Forwarded-Prefix", "Forwarded" }) request.Headers.Remove(header);
            var address = context.Connection.RemoteIpAddress;
            if (address is not null) request.Headers.TryAddWithoutValidation("X-Forwarded-For", (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString());
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", context.Request.Scheme);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", context.Request.Host.Value);
        }
    }
}
