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
public sealed class Forwarder(Router router, IHttpForwarder forwarder, Meter meter, Servers servers, Guard guard, SignIn signIn) : IDisposable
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
        guard.Trust(_trusted);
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
        context.Response.OnStarting(NameServerAsync, context);
        if (context.Request.Path.StartsWithSegments("/.well-known/acme-challenge", out var token) && router.ChallengeAnswer(token.Value!.TrimStart('/')) is { } answer)
        {
            context.Response.ContentType = "application/octet-stream";
            await context.Response.WriteAsync(answer, context.RequestAborted);
            return;
        }
        if (router.Table.Status is { } status && connection.LocalPort == status.Port)
        {
            await StatusAsync(context, status);
            return;
        }
        var started = Stopwatch.GetTimestamp();
        SiteRoute? site;
        var patience = Interlocked.Increment(ref _waiting) <= MaxWaiting ? Patience : TimeSpan.Zero;
        var isShared = router.Table.Shared.TryGetValue(connection.LocalPort, out var shared);
        if (isShared) context.Items[typeof(Sharing)] = true;
        try { site = isShared ? await router.FindAsync(shared, patience, context.RequestAborted) : await router.FindAsync(connection.LocalIpAddress, connection.LocalPort, context.Request.Host.Host, patience, context.RequestAborted); }
        catch (OperationCanceledException) { return; }
        finally { Interlocked.Decrement(ref _waiting); }

        if (site is null)
        {
            await ErrorAsync(context, 404, "Not Found", "No website on this server is configured for this address.");
            return;
        }
        var visitor = Visitor.Of(connection.RemoteIpAddress, context.Request.Headers, context.Request.Scheme, context.Request.Host.Value ?? "", _trusted);
        var limits = (site.Traffic ?? SiteTraffic.Plain).Limits;
        var user = new Holder();
        var original = context.Response.Body;
        var sent = new CountingStream(original, guard, site.SiteId, limits.KilobytesPerSecond);
        context.Response.Body = sent;
        // Taken now: the forwarder and the pages of the sign-in can change the request.
        var (method, host, path) = (context.Request.Method, context.Request.Host.Value ?? "", context.Request.Path.Value ?? "/");
        var (agent, referer) = (context.Request.Headers.UserAgent.ToString(), context.Request.Headers.Referer.ToString());
        try { await AnswerAsync(context, site, visitor, user); }
        finally
        {
            context.Response.Body = original;
            if (limits.BlockAttackers && context.Response.StatusCode is 401 or 403 or 404) guard.Failed(visitor.Address, path);
            var question = referer.IndexOf('?');
            var (took, staysOpen) = (Stopwatch.GetElapsedTime(started), StaysOpen(context));
            meter.Add(new RequestEntry(site.SiteId, DateTimeOffset.Now, visitor.Address, user.Name, method, Short(host), Short(path), context.Response.StatusCode,
                Math.Round(took.TotalMilliseconds, 1), sent.Sent, Short(agent), Short(question < 0 ? referer : referer[..question])) { StaysOpen = staysOpen });
            meter.Add(site.SiteId, took, !staysOpen, context.Response.StatusCode >= 500);
        }
    }

    /// <summary>
    /// Looks at the connection itself, and not at what another server tells about it. A server that passes on visitors can have an address
    /// in the home network, and would let the whole internet in. So whatever was passed on is refused, trusted or not.
    /// </summary>
    private bool IsAtHome(HttpContext context) => !Marks.IsShared(context) && context.Connection.RemoteIpAddress is { } address && HomeNetwork.Contains(address)
        && !_trusted.Any(t => t.Contains(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)) && !PassedOn.Any(context.Request.Headers.ContainsKey);
    private static readonly string[] PassedOn = ["X-Forwarded-For", "Forwarded", "X-Real-IP", "CF-Connecting-IP"];

    /// <summary>WebSockets, events and the live images of a camera last for as long as somebody looks at the page.</summary>
    private static bool StaysOpen(HttpContext context) => context.Response.StatusCode == 101 || context.WebSockets.IsWebSocketRequest || context.Request.Method == "CONNECT"
        || context.Response.ContentType is { } type && (type.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase) || type.StartsWith("multipart/x-mixed-replace", StringComparison.OrdinalIgnoreCase));

    /// <summary>Says who answers, instead of what the app was made with. The owner of the site can choose something else.</summary>
    private static Task NameServerAsync(object state)
    {
        var context = (HttpContext)state;
        if ((context.Items[typeof(SiteTraffic)] as SiteTraffic)?.ResponseHeaders.Keys.Contains("Server", StringComparer.OrdinalIgnoreCase) != true) context.Response.Headers.Server = "MIIS";
        return Task.CompletedTask;
    }

    /// <summary>Marks a visitor who came through the service that shares a site for an hour, and so only seems to be on this computer.</summary>
    private static class Marks { public static bool IsShared(HttpContext context) => context.Items.ContainsKey(typeof(Sharing)); }
    private struct Sharing;
    private sealed class Holder { public string Name = ""; }

    private static string Short(string text) => text.Length > 500 ? text[..500] : text;

    private static async Task StatusAsync(HttpContext context, StatusPage page)
    {
        context.Response.Headers.CacheControl = "no-store";
        var asked = System.Text.Encoding.UTF8.GetBytes(context.Request.Path.Value ?? "");
        if (!CryptographicOperations.FixedTimeEquals(asked, System.Text.Encoding.UTF8.GetBytes(page.Path))) { context.Response.StatusCode = 404; return; }
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        await context.Response.WriteAsync(page.Html, context.RequestAborted);
    }

    private async Task AnswerAsync(HttpContext context, SiteRoute site, Visitor visitor, Holder user)
    {
        var traffic = site.Traffic ?? SiteTraffic.Plain;
        context.Items[typeof(SiteTraffic)] = traffic; // for its error pages
        var limits = traffic.Limits;
        if (traffic.HomeOnly && !IsAtHome(context) || !servers.MayVisit(traffic, visitor.Address) || limits.BlockAttackers && guard.IsExiled(visitor.Address))
        {
            await ErrorAsync(context, 403, "Forbidden", "You do not have permission to view this website from this address.");
            return;
        }
        if (!guard.MayAsk(site.SiteId, visitor.Address, limits.RequestsPerMinute))
        {
            // Even a refusal costs work, so whoever goes on far beyond the limit loses the connection.
            if (guard.IsFlooding(site.SiteId, visitor.Address, limits.RequestsPerMinute)) { HangUp(context, visitor); return; }
            context.Response.Headers.RetryAfter = "60";
            await ErrorAsync(context, 429, "Too Many Requests", "You asked too much in a short time. Try again in a minute.");
            return;
        }
        if (limits.UploadMegabytes > 0)
        {
            var most = limits.UploadMegabytes * 1024L * 1024;
            if (context.Request.ContentLength > most) { await ErrorAsync(context, 413, "Content Too Large", $"This website takes at most {limits.UploadMegabytes} MB at once."); return; }
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = most;
        }
        if (!guard.EnterVisitor(site.SiteId, visitor.Address, limits.ConnectionsPerVisitor))
        {
            context.Response.Headers.RetryAfter = "5";
            await ErrorAsync(context, 429, "Too Many Requests", "You asked too much at the same moment. Try again in a few seconds.");
            return;
        }
        try
        {
            if (!guard.Enter(site.SiteId, limits.Connections)) { await ErrorAsync(context, 503, "Service Unavailable", "This website is too busy now."); return; }
            try { await PassAsync(context, site, traffic, visitor, user); }
            finally { guard.Leave(site.SiteId); }
        }
        finally { guard.LeaveVisitor(site.SiteId, visitor.Address, limits.ConnectionsPerVisitor); }
    }

    /// <summary>The connection of a trusted proxy also carries other visitors, so there only this request ends.</summary>
    private static void HangUp(HttpContext context, Visitor visitor)
    {
        context.Response.StatusCode = 429; // for the log
        if (Visitor.Of(context.Connection.RemoteIpAddress, new HeaderDictionary(), "", "", []).Address == visitor.Address && context.Features.Get<Microsoft.AspNetCore.Connections.Features.IConnectionLifetimeFeature>() is { } connection) connection.Abort();
        else context.Abort();
    }

    private static string? RedirectFor(HttpContext context, SiteTraffic traffic, out bool permanent)
    {
        permanent = false;
        if (traffic.Redirects.Count == 0) return null;
        foreach (var rule in traffic.Redirects.OrderByDescending(r => r.Path.Length).ThenByDescending(r => r.Host.Length))
        {
            var rest = context.Request.Path;
            if (rule.Host != "" && !rule.Host.Equals(context.Request.Host.Host, StringComparison.OrdinalIgnoreCase)) continue;
            if (rule.Path is not ("" or "/") && !context.Request.Path.StartsWithSegments(rule.Path, out rest)) continue;
            // example.com to https://www.example.com on the same site would otherwise go round forever.
            if (Uri.TryCreate(rule.To, UriKind.Absolute, out var target) && target.Scheme is "http" or "https" && rule.Host == "" && rule.Path is "" or "/" && target!.Host.Equals(context.Request.Host.Host, StringComparison.OrdinalIgnoreCase)) continue;
            permanent = rule.Permanent;
            return !rule.KeepRest ? rule.To : rule.To.TrimEnd('/') + (rest.HasValue ? rest.ToUriComponent() : rule.To.EndsWith('/') ? "/" : "") + context.Request.QueryString.ToUriComponent() is { Length: > 0 } full ? full : "/";
        }
        return null;
    }

    private async Task PassAsync(HttpContext context, SiteRoute site, SiteTraffic traffic, Visitor visitor, Holder user)
    {
        if (traffic.MissingHeaders.Count > 0) context.Response.OnStarting(() => { AddMissing(context.Response.Headers, traffic); return Task.CompletedTask; });
        if (traffic.ResponseHeaders.Count > 0) context.Response.OnStarting(() => { SetHeaders(context.Response.Headers, traffic.ResponseHeaders); return Task.CompletedTask; });
        var rule = traffic.PathRules.Count == 0 ? null : traffic.PathRules.Where(r => context.Request.Path.StartsWithSegments(r.Path)).MaxBy(r => r.Path.Length);
        if (site.RedirectToHttps && !Marks.IsShared(context) && visitor.Scheme != "https" && RedirectTarget(context, site) is { } target)
        {
            // Temporary and keeping the method, because browsers would remember a permanent redirect after you turn it off.
            context.Response.StatusCode = 307;
            context.Response.Headers.Location = target;
            return;
        }
        if (RedirectFor(context, traffic, out var permanent) is { } elsewhere)
        {
            context.Response.StatusCode = permanent ? 308 : 307;
            context.Response.Headers.Location = elsewhere;
            return;
        }
        // On the server itself the site stays visible, to look whether the work is done.
        if (traffic.Maintenance.On && (Marks.IsShared(context) || !(IPAddress.TryParse(visitor.Address, out var from) && IPAddress.IsLoopback(from))))
        {
            context.Response.Headers.RetryAfter = "600";
            await ErrorAsync(context, 503, "Back Soon", traffic.Maintenance.Message, own: false);
            return;
        }
        context.Request.Headers.Remove(SignIn.UserHeader); // only we say who somebody is
        if (traffic.SignIn.IsOn)
        {
            if (await signIn.CheckAsync(context, site, traffic.SignIn, visitor) is not { } name) return;
            user.Name = name;
            if (name != "") context.Request.Headers[SignIn.UserHeader] = Uri.EscapeDataString(name);
        }
        if (rule?.SiteId is { } id)
        {
            // Another site of this server, with its own app. Its settings for traffic are not used; those of this site are.
            SiteRoute? other;
            try { other = await router.FindAsync(id, Patience, context.RequestAborted); } catch (OperationCanceledException) { return; }
            if (other is not { State: RunState.Started }) await ErrorAsync(context, 503, "Service Unavailable", "The service is unavailable.");
            else
            {
                guard.Enter(other.SiteId, 0); // so that it does not go to sleep
                try { await LocalAsync(context, other, traffic, visitor, rule.RemovePath ? rule.Path : null); }
                finally { guard.Leave(other.SiteId); }
            }
        }
        else if (rule is null && site.State != RunState.Started) await ErrorAsync(context, 503, "Service Unavailable", "The service is unavailable.");
        else if ((site.ForwardTo ?? rule?.ForwardTo) is not null && context.Request.Headers.Via.Any(v => v?.Contains(Mark, StringComparison.Ordinal) == true))
            await ErrorAsync(context, 508, "Loop Detected", "This website forwards to itself.");
        else if (rule is not null || site.ForwardTo is not null) await RemoteAsync(context, site, traffic, rule, visitor);
        else await LocalAsync(context, site, traffic, visitor, null);
    }

    private async Task LocalAsync(HttpContext context, SiteRoute site, SiteTraffic traffic, Visitor visitor, string? removePath)
    {
        var transformer = new Transformer(visitor, traffic, remote: false, removePath: removePath, ownPages: site.IsStatic);
        var error = await forwarder.SendAsync(context, $"http://127.0.0.1:{site.Port}", _client, Request, transformer);
        if (transformer.Replaced is { } replaced) await ErrorAsync(context, replaced, "", "");
        else if (error != ForwarderError.None && !context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
        {
            if (context.Response.StatusCode == 504) await ErrorAsync(context, 504, "Gateway Timeout", "The application took too long to answer.");
            else if (context.Response.StatusCode >= 500) await ErrorAsync(context, 502, "Bad Gateway", "The application stopped before it answered.");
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

    private static void AddMissing(IHeaderDictionary headers, SiteTraffic traffic)
    {
        foreach (var (name, value) in traffic.MissingHeaders)
        {
            if (traffic.ResponseHeaders.Keys.Contains(name, StringComparer.OrdinalIgnoreCase)) continue; // also when it was removed on purpose
            // The newer way to say who may show the page inside another one.
            if (name == "X-Frame-Options" && headers.ContentSecurityPolicy.Any(p => p?.Contains("frame-ancestors", StringComparison.OrdinalIgnoreCase) == true)) continue;
            headers.TryAdd(name, value);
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

    /// <param name="own">Shows the page that the owner of the site made for this error, when there is one.</param>
    private static Task ErrorAsync(HttpContext context, int status, string title, string text, bool own = true)
    {
        var wait = context.Response.Headers.RetryAfter;
        context.Response.Clear();
        context.Response.StatusCode = status;
        if (wait.Count > 0) context.Response.Headers.RetryAfter = wait;
        else if (status == 503) context.Response.Headers.RetryAfter = "5";
        text = WebUtility.HtmlEncode(text);
        context.Response.ContentType = "text/html; charset=utf-8";
        var body = $"""
            <!DOCTYPE html>
            <html><head><title>{title}</title></head>
            <body><h2>{title}</h2><hr><p>{(own ? $"HTTP Error {status}. " : "")}{text}</p></body></html>
            """;
        if (own && context.Items[typeof(SiteTraffic)] is SiteTraffic traffic && traffic.ErrorPages.TryGetValue(status, out var page)) body = page;
        context.Response.ContentLength = System.Text.Encoding.UTF8.GetByteCount(body);
        return HttpMethods.IsHead(context.Request.Method) ? Task.CompletedTask : context.Response.WriteAsync(body, context.RequestAborted);
    }

    /// <summary>The app sees the original host name and the real visitor. Values sent by the visitor are replaced, not trusted.</summary>
    private sealed class Transformer(Visitor visitor, SiteTraffic traffic, bool remote, bool useServerName = false, string? removePath = null, bool ownPages = false) : HttpTransformer
    {
        private static readonly string[] FromVisitor = ["X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host", "X-Forwarded-Prefix", "Forwarded"];

        /// <summary>The status of an answer that makes place for a page of the site itself.</summary>
        public int? Replaced { get; private set; }

        public override async ValueTask<bool> TransformResponseAsync(HttpContext context, HttpResponseMessage? response, CancellationToken token)
        {
            var copy = await base.TransformResponseAsync(context, response, token);
            if (!ownPages || response is null || !traffic.ErrorPages.ContainsKey((int)response.StatusCode)) return copy;
            Replaced = (int)response.StatusCode;
            return false;
        }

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
            foreach (var header in FromVisitor) request.Headers.Remove(header);
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", visitor.Address);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", visitor.Scheme);
            request.Headers.TryAddWithoutValidation("X-Forwarded-Host", visitor.Host);
            if (remote) request.Headers.TryAddWithoutValidation("Via", "1.1 " + Mark);
        }
    }
}
