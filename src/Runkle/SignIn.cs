using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using ModernIIS.Becca;

namespace ModernIIS.Runkle;

/// <summary>Asks visitors who they are, before the app sees anything of them.</summary>
public sealed class SignIn(Router router, Guard guard) : IDisposable
{
    public const string Root = "/.modern-iis", UserHeader = "X-Signed-In-User";
    private const string Cookie = "ModernIIS-SignIn", StateCookie = "ModernIIS-State";
    private static readonly TimeSpan Session = TimeSpan.FromDays(7);
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
    // Checking a password is slow on purpose, so programs that send it with every request are remembered for a moment.
    private readonly ConcurrentDictionary<string, long> _known = new();
    private readonly SemaphoreSlim _checking = new(Math.Max(1, Environment.ProcessorCount / 2));

    private sealed record Ticket(int Site, string User, string Stamp, long Until);
    private sealed record Attempt(int Site, string Provider, string State, string Verifier, string Back, long Until);

    /// <summary>The name of the visitor, or null when this method already answered.</summary>
    public async Task<string?> CheckAsync(HttpContext context, SiteRoute site, SignInConfig settings, Visitor visitor)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments(Root, out var rest))
        {
            await OwnPageAsync(context, site, settings, visitor, rest.Value ?? "");
            return null;
        }
        if (settings.OpenPaths.Any(p => path.StartsWithSegments(p.TrimEnd('/')))) return "";
        if (Read<Ticket>(context.Request.Cookies[Cookie]) is { } ticket && ticket.Site == site.SiteId && ticket.Until > Now && ticket.Stamp == Stamp(settings, ticket.User)) return ticket.User;
        if (settings.Users.Count > 0 && AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var header) && header is { Scheme: "Basic", Parameter: { } parameter })
        {
            string text;
            try { text = Encoding.UTF8.GetString(Convert.FromBase64String(parameter)); } catch (FormatException) { text = ""; }
            var colon = text.IndexOf(':');
            if (colon > 0 && await IsRightAsync(site, settings, text[..colon], text[(colon + 1)..], visitor))
            {
                context.Request.Headers.Authorization = default; // the password is ours, not the app's
                return settings.Users.First(u => u.Name.Equals(text[..colon], StringComparison.OrdinalIgnoreCase)).Name;
            }
        }
        // A page is shown to people. Scripts and programs get a plain refusal.
        if (HttpMethods.IsGet(context.Request.Method) && context.Request.Headers.Accept.ToString().Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.Redirect($"{Root}/sign-in?back={Uri.EscapeDataString(path + context.Request.QueryString)}");
            context.Response.Headers.CacheControl = "no-store";
        }
        else
        {
            context.Response.StatusCode = 401;
            if (settings.Users.Count > 0) context.Response.Headers.WWWAuthenticate = "Basic realm=\"This website\", charset=\"UTF-8\"";
        }
        return null;
    }

    private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>Changes when somebody gets another password or is taken off the list, and that ends the session.</summary>
    private static string? Stamp(SignInConfig settings, string user)
    {
        if (user.IndexOf(':') is var colon && colon > 0)
            return settings.Providers.Contains(user[..colon]) && IsInvited(settings, user[(colon + 1)..]) ? "invited" : null;
        return settings.Users.FirstOrDefault(u => u.Name.Equals(user, StringComparison.OrdinalIgnoreCase)) is { } found ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(found.PasswordHash)))[..16] : null;
    }

    private static bool IsInvited(SignInConfig settings, string person) => settings.People.Any(p => p.StartsWith("*@", StringComparison.Ordinal)
        ? person.EndsWith(p[1..], StringComparison.OrdinalIgnoreCase) && person.Count(c => c == '@') == 1 : p.Equals(person, StringComparison.OrdinalIgnoreCase));

    private async Task<bool> IsRightAsync(SiteRoute site, SignInConfig settings, string name, string password, Visitor visitor)
    {
        if (password.Length > 1000 || !guard.MayTryPassword(visitor.Address)) return false;
        var user = settings.Users.FirstOrDefault(u => u.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        // An unknown name takes as long as a known one, so that the time does not tell which names exist.
        var hash = user?.PasswordHash ?? settings.Users[0].PasswordHash;
        var key = Convert.ToHexString(HMACSHA256.HashData(Key, Encoding.UTF8.GetBytes($"{site.SiteId}\n{hash}\n{user?.Name}\n{password}")));
        if (user is not null && _known.TryGetValue(key, out var until) && until > Environment.TickCount64) return true;
        await _checking.WaitAsync();
        bool right;
        try { right = await Task.Run(() => Passwords.Matches(password, hash)) && user is not null; }
        finally { _checking.Release(); }
        if (!right) { guard.WrongPassword(visitor.Address, site.Traffic?.Limits.BlockAttackers == true); return false; }
        if (_known.Count > 1000) _known.Clear();
        _known[key] = Environment.TickCount64 + 300_000;
        return true;
    }

    // ---- Our own pages ----

    private async Task OwnPageAsync(HttpContext context, SiteRoute site, SignInConfig settings, Visitor visitor, string page)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.XFrameOptions = "DENY";
        var back = Back(context.Request.Query["back"]);
        if (page == "/sign-out")
        {
            context.Response.Cookies.Delete(Cookie, new() { Path = "/" });
            await PageAsync(context, 200, "Signed out", "<p>You are signed out.</p><p><a href=\"/\">Sign in again</a></p>");
        }
        else if (page == "/sign-in" && HttpMethods.IsGet(context.Request.Method)) await FormAsync(context, settings, back, null);
        else if (page == "/sign-in" && HttpMethods.IsPost(context.Request.Method) && settings.Users.Count > 0)
        {
            // Another website must not be able to sign a visitor in here.
            if (context.Request.Headers.Origin.ToString() is { Length: > 0 } origin && (!Uri.TryCreate(origin, UriKind.Absolute, out var from) || !from.Authority.Equals(visitor.Host, StringComparison.OrdinalIgnoreCase))) { context.Response.StatusCode = 403; return; }
            if (context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size) size.MaxRequestBodySize = 16 * 1024;
            if (!context.Request.HasFormContentType) { context.Response.StatusCode = 400; return; }
            IFormCollection form;
            try { form = await context.Request.ReadFormAsync(context.RequestAborted); }
            catch (Exception e) when (e is BadHttpRequestException or InvalidDataException) { context.Response.StatusCode = 400; return; }
            back = Back(form["back"]);
            string name = form["name"].ToString().Trim(), password = form["password"].ToString();
            if (!guard.MayTryPassword(visitor.Address)) await FormAsync(context, settings, back, "Too many wrong passwords. Try again in ten minutes.", 429);
            else if (!await IsRightAsync(site, settings, name, password, visitor)) await FormAsync(context, settings, back, "The user name or password is not correct.", 401);
            else Enter(context, site, settings, settings.Users.First(u => u.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Name, back, visitor);
        }
        else if (page.StartsWith("/with/", StringComparison.Ordinal) && settings.Providers.Contains(page[6..])) Leave(context, site, page[6..], back, visitor);
        else if (page.StartsWith("/callback/", StringComparison.Ordinal) && settings.Providers.Contains(page[10..])) await ReturnAsync(context, site, settings, page[10..], visitor);
        else context.Response.StatusCode = 404;
    }

    /// <summary>Only a path of this site, because a link could otherwise lead somebody elsewhere after signing in.</summary>
    private static string Back(string? text) => text is { Length: > 0 and < 2000 } && text[0] == '/' && !(text.Length > 1 && text[1] is '/' or '\\') && !text.Any(char.IsControl) && !text.StartsWith(Root, StringComparison.Ordinal) ? text : "/";

    private void Enter(HttpContext context, SiteRoute site, SignInConfig settings, string user, string back, Visitor visitor)
    {
        var ticket = new Ticket(site.SiteId, user, Stamp(settings, user)!, DateTimeOffset.UtcNow.Add(Session).ToUnixTimeSeconds());
        context.Response.Cookies.Append(Cookie, Write(ticket), new() { HttpOnly = true, Secure = visitor.Scheme == "https", SameSite = SameSiteMode.Lax, Path = "/", MaxAge = Session });
        context.Response.Redirect(back);
    }

    private static Task FormAsync(HttpContext context, SignInConfig settings, string back, string? problem, int status = 200)
    {
        var html = new StringBuilder();
        if (problem is not null) html.Append($"<p class=\"wrong\">{WebUtility.HtmlEncode(problem)}</p>");
        if (settings.Users.Count > 0)
            html.Append($"""<form method="post" action="{Root}/sign-in"><input type="hidden" name="back" value="{WebUtility.HtmlEncode(back)}"><label>User name<input name="name" autocomplete="username" autofocus required></label><label>Password<input name="password" type="password" autocomplete="current-password" required></label><button>Sign in</button></form>""");
        foreach (var provider in settings.Providers)
            html.Append($"""<p><a class="button" href="{Root}/with/{provider}?back={Uri.EscapeDataString(back)}">Sign in with {Title(provider)}</a></p>""");
        return PageAsync(context, status, "Sign in", html.ToString());
    }

    private static string Title(string provider) => provider switch { "google" => "Google", "microsoft" => "Microsoft", _ => "GitHub" };

    private static Task PageAsync(HttpContext context, int status, string title, string html)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; frame-ancestors 'none'; base-uri 'none'";
        return context.Response.WriteAsync($$"""
            <!DOCTYPE html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>{{title}}</title><style>
            body{font:15px "Segoe UI",Ubuntu,sans-serif;background:#f0f0f0;color:#222;margin:12vh auto 0;width:300px}main{background:#fff;border:1px solid #a0b4c8;padding:8px 24px 20px}
            h1{font-size:20px;font-weight:400;color:#1e395b}label{display:block;margin:12px 0}input{display:block;box-sizing:border-box;width:100%;padding:6px;font:inherit;margin-top:3px}
            button,.button{display:block;box-sizing:border-box;width:100%;padding:7px;font:inherit;text-align:center;background:#e1e1e1;border:1px solid #adadad;color:#222;text-decoration:none;cursor:pointer}.wrong{color:#b00}
            </style></head><body><main><h1>{{title}}</h1>{{html}}</main></body></html>
            """, context.RequestAborted);
    }

    // ---- Google, Microsoft and GitHub ----

    private static string Callback(Visitor visitor, string provider) => $"{visitor.Scheme}://{visitor.Host}{Root}/callback/{provider}";

    private void Leave(HttpContext context, SiteRoute site, string provider, string back, Visitor visitor)
    {
        var settings = router.Table.Providers;
        var attempt = new Attempt(site.SiteId, provider, Random(), Random(), back, Now + 600);
        context.Response.Cookies.Append(StateCookie, Write(attempt), new() { HttpOnly = true, Secure = visitor.Scheme == "https", SameSite = SameSiteMode.Lax, Path = Root, MaxAge = TimeSpan.FromMinutes(10) });
        var (address, scope) = provider switch
        {
            "google" => ("https://accounts.google.com/o/oauth2/v2/auth", "openid email"),
            "microsoft" => ($"https://login.microsoftonline.com/{settings.MicrosoftTenant}/oauth2/v2.0/authorize", "openid email profile"),
            _ => ("https://github.com/login/oauth/authorize", ""),
        };
        var query = new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientIdOf(provider), ["redirect_uri"] = Callback(visitor, provider), ["response_type"] = "code", ["scope"] = scope, ["state"] = attempt.State,
            ["code_challenge"] = Text(SHA256.HashData(Encoding.ASCII.GetBytes(attempt.Verifier))), ["code_challenge_method"] = "S256",
        };
        context.Response.Redirect(address + "?" + string.Join('&', query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}")));
    }

    private async Task ReturnAsync(HttpContext context, SiteRoute site, SignInConfig settings, string provider, Visitor visitor)
    {
        var attempt = Read<Attempt>(context.Request.Cookies[StateCookie]);
        context.Response.Cookies.Delete(StateCookie, new() { Path = Root });
        string code = context.Request.Query["code"].ToString(), state = context.Request.Query["state"].ToString();
        if (attempt is null || attempt.Site != site.SiteId || attempt.Provider != provider || attempt.Until < Now || code == ""
            || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(attempt.State), Encoding.UTF8.GetBytes(state)))
        {
            await FormAsync(context, settings, "/", "Signing in did not work. Please try again.", 400);
            return;
        }
        string? person;
        try { person = await PersonAsync(provider, code, attempt.Verifier, Callback(visitor, provider), context.RequestAborted); }
        catch (Exception e) when (e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or TaskCanceledException)
        {
            Console.Error.WriteLine($"Signing in with {Title(provider)} failed: {e.Message}");
            person = null;
        }
        if (person is null) await FormAsync(context, settings, attempt.Back, $"{Title(provider)} did not confirm who you are. Please try again.", 502);
        else if (!IsInvited(settings, person)) await FormAsync(context, settings, attempt.Back, $"{person} has no access to this website.", 403);
        else Enter(context, site, settings, $"{provider}:{person}", attempt.Back, visitor);
    }

    /// <summary>Asks the provider itself, over https, so its answer needs no further proof.</summary>
    private async Task<string?> PersonAsync(string provider, string code, string verifier, string callback, CancellationToken token)
    {
        var table = router.Table;
        var tenant = table.Providers.MicrosoftTenant;
        var address = provider switch
        {
            "google" => "https://oauth2.googleapis.com/token",
            "microsoft" => $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token",
            _ => "https://github.com/login/oauth/access_token",
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, address)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = table.Providers.ClientIdOf(provider), ["client_secret"] = table.ProviderSecrets.GetValueOrDefault(provider) ?? "", ["code"] = code,
                ["redirect_uri"] = callback, ["grant_type"] = "authorization_code", ["code_verifier"] = verifier,
            }),
        };
        request.Headers.Accept.Add(new("application/json"));
        using var answer = await _http.SendAsync(request, token);
        answer.EnsureSuccessStatusCode();
        using var tokens = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(token));
        if (provider == "github")
        {
            using var who = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/user");
            who.Headers.Authorization = new("Bearer", tokens.RootElement.GetProperty("access_token").GetString());
            who.Headers.UserAgent.ParseAdd("ModernIIS");
            using var user = await _http.SendAsync(who, token);
            user.EnsureSuccessStatusCode();
            using var details = JsonDocument.Parse(await user.Content.ReadAsStringAsync(token));
            return details.RootElement.GetProperty("login").GetString();
        }
        using var claims = JsonDocument.Parse(Bytes(tokens.RootElement.GetProperty("id_token").GetString()!.Split('.')[1]));
        var root = claims.RootElement;
        if (root.GetProperty("aud").GetString() != table.Providers.ClientIdOf(provider)) return null;
        if (provider == "google") return root.TryGetProperty("email_verified", out var verified) && verified.ValueKind == JsonValueKind.True ? root.GetProperty("email").GetString() : null;
        // Personal accounts all live in this one organisation, where addresses are checked.
        var expected = tenant == "consumers" ? "9188040d-6c67-4c5b-b112-36a304b66dad" : tenant;
        if (!expected.Equals(root.GetProperty("tid").GetString(), StringComparison.OrdinalIgnoreCase)) return null;
        return root.TryGetProperty("email", out var mail) ? mail.GetString() : root.GetProperty("preferred_username").GetString();
    }

    // ---- Cookies that only this server can make ----

    private byte[] Key => Convert.FromBase64String(router.Table.CookieKey);
    private static string Random() => Text(RandomNumberGenerator.GetBytes(32));
    private static string Text(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] Bytes(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));

    private string Write<T>(T value)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(value);
        return Text(content) + "." + Text(Sign<T>(content));
    }

    // The kind is part of the signature, so that one cookie can never pass for the other.
    private byte[] Sign<T>(byte[] content) => HMACSHA256.HashData(Key, (byte[])[.. Encoding.ASCII.GetBytes(typeof(T).Name + "\n"), .. content]);

    private T? Read<T>(string? cookie) where T : class
    {
        if (cookie?.Split('.') is not [var first, var second]) return null;
        try
        {
            var content = Bytes(first);
            return CryptographicOperations.FixedTimeEquals(Sign<T>(content), Bytes(second)) ? JsonSerializer.Deserialize<T>(content) : null;
        }
        catch (Exception e) when (e is FormatException or JsonException) { return null; }
    }

    public void Dispose() { _http.Dispose(); _checking.Dispose(); }
}
