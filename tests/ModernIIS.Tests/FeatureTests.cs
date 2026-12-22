using System.Net;
using System.Text;

namespace ModernIIS.Tests;

/// <summary>What the proxy does for a site, tried with a real server.</summary>
public sealed class FeatureTests
{
    private static HttpClient Client(bool cookies = false) => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = cookies });

    private static HttpRequestMessage Ask(int port, string path, string? from = null, string? host = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}{path}");
        if (from is not null) request.Headers.Add("X-Forwarded-For", from);
        if (host is not null) request.Headers.Host = host;
        return request;
    }

    private static async Task ChangeAsync(TestServer server, int id, Func<SiteConfig, SiteConfig> change) =>
        await server.Control.UpdateSiteAsync(change((await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == id).Config));

    private static string CopyOfApp(TestServer server, string name)
    {
        var folder = Path.Combine(server.Data, name);
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(TestServer.SampleApp)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        return folder;
    }

    [Fact]
    public async Task A_port_in_the_settings_of_an_app_does_not_matter()
    {
        await using var server = await TestServer.StartAsync();
        var folder = CopyOfApp(server, "fixed");
        File.WriteAllText(Path.Combine(folder, "appsettings.json"), $$"""{ "Urls": "http://0.0.0.0:{{TestServer.FreePort()}}" }""");
        var (_, port) = await server.AddSiteAsync("Fixed", path: folder);
        Assert.StartsWith("Hello", await server.GetAsync(port, "/"));
    }

    [Fact]
    public async Task Requests_are_logged_without_their_secrets()
    {
        await using var server = await TestServer.StartAsync();
        var (id, port) = await server.AddSiteAsync("Logged");
        await server.GetAsync(port, "/env/PATH?token=geheim");
        await server.StatusAsync(port, "/orders/12");
        await server.StatusAsync(port, "/orders/13");
        await server.UntilAsync(async () => (await server.Control.GetRequestsAsync(id)).Length == 3);
        var first = (await server.Control.GetRequestsAsync(id))[0];
        Assert.Equal(("127.0.0.1", "GET", "/env/PATH", 200), (first.Address, first.Method, first.Path, first.Status));
        Assert.True(first.Bytes > 0);
        Assert.Contains(await server.Control.GetPagesAsync(id), p => p is { Path: "/orders/{id}", Requests: 2 });
        var file = Directory.GetFiles(Path.Combine(server.Data, "logs", "requests", id.ToString())).Single();
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var text = await reader.ReadToEndAsync();
        Assert.Contains("#Fields: date time c-ip", text);
        Assert.Contains("GET 127.0.0.1:" + port + " /env/PATH 200", text);
        Assert.DoesNotContain("geheim", text);
    }

    [Fact]
    public async Task A_site_with_a_password_only_opens_for_its_users()
    {
        await using var server = await TestServer.StartAsync();
        var (id, port) = await server.AddSiteAsync("Private");
        await ChangeAsync(server, id, s => s with { SignIn = new() { Users = [new("anna", Passwords.Hash("goed wachtwoord"))], OpenPaths = ["/pid"] } });
        using var browser = Client(cookies: true);
        async Task<HttpResponseMessage> PageAsync(string path) { var r = Ask(port, path); r.Headers.Accept.ParseAdd("text/html"); return await browser.SendAsync(r); }

        Assert.Equal(HttpStatusCode.Unauthorized, await server.StatusAsync(port, "/seen"));
        Assert.Equal(HttpStatusCode.OK, await server.StatusAsync(port, "/pid"));
        var away = await PageAsync("/seen?x=1");
        Assert.Equal("/.modern-iis/sign-in?back=%2Fseen%3Fx%3D1", away.Headers.Location!.ToString());
        Assert.Contains("name=\"password\"", await (await PageAsync(away.Headers.Location.ToString())).Content.ReadAsStringAsync());

        async Task<HttpResponseMessage> EnterAsync(string password, string back, string? origin = null)
        {
            var post = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{port}/.modern-iis/sign-in") { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["name"] = "Anna", ["password"] = password, ["back"] = back }) };
            if (origin is not null) post.Headers.Add("Origin", origin);
            return await browser.SendAsync(post);
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await EnterAsync("fout", "/seen")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await EnterAsync("goed wachtwoord", "/seen", "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await PageAsync("/seen")).StatusCode);
        // A link must not be able to lead somebody elsewhere after signing in.
        Assert.Equal("/", (await EnterAsync("goed wachtwoord", "//evil.example")).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await PageAsync("/seen")).StatusCode);
        await server.UntilAsync(async () => (await server.Control.GetRequestsAsync(id)).Any(r => r.User == "anna"));

        // Programs send the password with every request.
        using var program = Client();
        var basic = Ask(port, "/seen");
        basic.Headers.Authorization = new("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("anna:goed wachtwoord")));
        Assert.Equal(HttpStatusCode.OK, (await program.SendAsync(basic)).StatusCode);

        // Another password ends every session.
        await ChangeAsync(server, id, s => s with { SignIn = s.SignIn with { Users = [new("anna", Passwords.Hash("nieuw"))] } });
        Assert.Equal(HttpStatusCode.Redirect, (await PageAsync("/seen")).StatusCode);
        for (var i = 0; i < 10; i++) await EnterAsync("raden", "/");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await EnterAsync("nieuw", "/")).StatusCode);
    }

    [Fact]
    public async Task Visitors_are_sent_on_limited_and_shut_out()
    {
        await using var server = await TestServer.StartAsync();
        var (id, port) = await server.AddSiteAsync("Shop");
        await server.Control.UpdateTrustedProxiesAsync(["127.0.0.1"]); // so that the test can be several visitors
        using var http = Client();
        async Task<HttpResponseMessage> GetAsync(string path, string from = "192.0.2.1", string? host = null) => await http.SendAsync(Ask(port, path, from, host));

        await ChangeAsync(server, id, s => s with { Redirects = [new() { Path = "/old", To = "/new", Permanent = true }, new() { Host = "example.test", To = "https://www.example.test" }], BlockedAddresses = ["203.0.113.0/24"] });
        var moved = await GetAsync("/old/page?a=b");
        Assert.Equal((HttpStatusCode.PermanentRedirect, "/new/page?a=b"), (moved.StatusCode, moved.Headers.Location!.ToString()));
        Assert.Equal("https://www.example.test/x", (await GetAsync("/x", host: "example.test")).Headers.Location!.ToString());
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/pid")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/pid", "203.0.113.9")).StatusCode);

        await ChangeAsync(server, id, s => s with { Limits = new() { RequestsPerMinute = 3, UploadMegabytes = 1 } });
        for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await GetAsync("/pid", "192.0.2.2")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync("/pid", "192.0.2.2")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/pid", "192.0.2.3")).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await http.PostAsync($"http://127.0.0.1:{port}/size", new ByteArrayContent(new byte[2_000_000]))).StatusCode);

        await ChangeAsync(server, id, s => s with { Limits = new() { BlockAttackers = true } });
        foreach (var hole in new[] { "/.env", "/wp-login.php", "/.git/config" }) Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(hole, "192.0.2.66")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync("/pid", "192.0.2.66")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await GetAsync("/pid", "192.0.2.67")).StatusCode);
        await server.UntilAsync(async () => (await server.Control.GetStateAsync()).Events.Any(e => e.Message.Contains("Shut out 192.0.2.66")));

        var page = Path.Combine(server.Data, "sorry.html");
        File.WriteAllText(page, "<h1>Onze eigen pagina</h1>");
        await ChangeAsync(server, id, s => s with { Maintenance = new() { On = true, Message = "Terug om <12> uur" }, ErrorPages = new Dictionary<int, string> { [403] = page } });
        var closed = await GetAsync("/pid");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, closed.StatusCode);
        Assert.Contains("Terug om &lt;12&gt; uur", await closed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Ask(port, "/pid"))).StatusCode); // on the server itself
        Assert.Contains("eigen pagina", await (await GetAsync("/pid", "203.0.113.9")).Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Two_apps_share_one_address()
    {
        await using var server = await TestServer.StartAsync();
        var (main, port) = await server.AddSiteAsync("Main");
        var (api, own) = await server.AddSiteAsync("Api");
        await ChangeAsync(server, main, s => s with { PathRules = [new() { Path = "/api", SiteId = api, RemovePath = true }] });
        await ChangeAsync(server, api, s => s with { Bindings = [] });
        Assert.NotEqual(await server.GetAsync(port, "/pid"), await server.GetAsync(port, "/api/pid"));
        await Assert.ThrowsAsync<HttpRequestException>(() => server.StatusAsync(own, "/"));
        await Assert.ThrowsAsync<ControlException>(() => server.Control.RemoveSiteAsync(api));
    }

    [Fact]
    public async Task A_sleeping_app_wakes_up_for_a_visitor()
    {
        await using var server = await TestServer.StartAsync();
        var (_, port) = await server.AddSiteAsync("Sleepy");
        var before = await server.GetAsync(port, "/pid");
        await server.Control.PoolActionAsync("Sleepy", "sleep");
        await server.UntilAsync(async () => await server.PoolAsync("Sleepy") is { State: RunState.Sleeping, Pid: null });
        Assert.False(TestServer.IsAlive(int.Parse(before)));
        Assert.NotEqual(before, await server.GetAsync(port, "/pid"));
        Assert.Equal(RunState.Started, (await server.PoolAsync("Sleepy")).State);
    }
}
