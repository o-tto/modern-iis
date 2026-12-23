using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ModernIIS.Abby;

namespace ModernIIS.Tests;

public sealed class HttpsTests
{
    /// <summary>Connects to this machine for any host name, and trusts only the given authority.</summary>
    internal static HttpClient ClientTrusting(string authorityPem, List<X509Certificate2>? seen = null) => new(new SocketsHttpHandler
    {
        UseProxy = false, AllowAutoRedirect = false,
        ConnectCallback = async (context, token) =>
        {
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
            await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, token);
            return new NetworkStream(socket, ownsSocket: true);
        },
        SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, chain, errors) =>
            {
                if (certificate is null || (errors & SslPolicyErrors.RemoteCertificateNameMismatch) != 0) return false;
                using var check = new X509Chain();
                check.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                check.ChainPolicy.CustomTrustStore.ImportFromPem(authorityPem);
                check.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                foreach (var element in chain!.ChainElements) check.ChainPolicy.ExtraStore.Add(element.Certificate);
                var leaf = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
                seen?.Add(leaf);
                return check.Build(leaf);
            },
        },
    })
    { DefaultRequestVersion = HttpVersion.Version20, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower, Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Let's Encrypt connects its new root to an older one. The server knows the new root, and the visitor only the old one.</summary>
    [Fact]
    public async Task Visitors_get_the_whole_chain_also_what_the_server_does_not_need()
    {
        using ECDsa oldKey = ECDsa.Create(ECCurve.NamedCurves.nistP256), newKey = ECDsa.Create(ECCurve.NamedCurves.nistP256), issuerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256), siteKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        DateTimeOffset from = DateTimeOffset.Now.AddDays(-1), until = DateTimeOffset.Now.AddDays(30);
        CertificateRequest Request(string name, ECDsa key, bool authority)
        {
            var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(authority, false, 0, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            return request;
        }
        using var oldRoot = Request("Old root", oldKey, true).CreateSelfSigned(from, until);
        using var newRoot = Request("New root", newKey, true).CreateSelfSigned(from, until);
        using var bridge = Request("New root", newKey, true).Create(oldRoot, from, until, [1]);
        using var bridgeWithKey = bridge.CopyWithPrivateKey(newKey);
        using var issuer = Request("Issuer", issuerKey, true).Create(bridgeWithKey, from, until, [2]);
        using var issuerWithKey = issuer.CopyWithPrivateKey(issuerKey);
        var request = Request("chain.test", siteKey, false);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("chain.test");
        request.CertificateExtensions.Add(names.Build());
        using var leaf = request.Create(issuerWithKey, from, until, [3]);

        var folder = Directory.CreateTempSubdirectory("roots-").FullName;
        try
        {
            var known = Path.Combine(folder, "roots.pem");
            File.WriteAllText(known, newRoot.ExportCertificatePem());
            await using var server = await TestServer.StartAsync(new Dictionary<string, string> { ["SSL_CERT_FILE"] = known });
            var file = string.Join('\n', leaf.ExportCertificatePem(), issuer.ExportCertificatePem(), bridge.ExportCertificatePem(), siteKey.ExportPkcs8PrivateKeyPem());
            var certificate = await server.Control.ImportCertificateAsync(new(System.Text.Encoding.ASCII.GetBytes(file), ""));
            var port = TestServer.FreePort();
            await server.Control.AddSiteAsync(new("Chain", "", new() { Protocol = "https", Port = port, Host = "chain.test", Certificate = certificate }, true, SiteType.Proxy, ForwardTo: "http://127.0.0.1:1"));
            using var client = ClientTrusting(oldRoot.ExportCertificatePem());
            Assert.Equal(HttpStatusCode.BadGateway, (await client.GetAsync($"https://chain.test:{port}/")).StatusCode);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Fact]
    public async Task Local_certificates_work_per_host_name_and_can_be_renewed()
    {
        await using var server = await TestServer.StartAsync();
        var control = server.Control;
        var port = TestServer.FreePort();
        async Task<BindingConfig> Secure(string host) => new() { Protocol = "https", Port = port, Host = host, Certificate = await control.AddCertificateAsync(new(CertificateSource.Local, [host])) };
        var shop = await control.AddSiteAsync(new("Shop", TestServer.SampleApp, await Secure("shop.test"), true));
        var blog = await control.AddSiteAsync(new("Blog", TestServer.SampleApp, await Secure("blog.test"), true));
        await server.WaitForPoolAsync("Shop", RunState.Started);
        await server.WaitForPoolAsync("Blog", RunState.Started);

        var seen = new List<X509Certificate2>();
        using var client = ClientTrusting(await control.GetAuthorityAsync(), seen);
        var response = await client.GetAsync($"https://shop.test:{port}/seen");
        Assert.Equal(HttpVersion.Version20, response.Version);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"scheme\":\"https\"", text);
        Assert.Contains($"\"host\":\"shop.test:{port}\"", text);
        Assert.Equal(port.ToString(), await client.GetStringAsync($"https://shop.test:{port}/env/ASPNETCORE_HTTPS_PORT"));
        await client.GetStringAsync($"https://blog.test:{port}/");
        Assert.Equal(["CN=shop.test", "CN=blog.test"], seen.Select(c => c.Subject));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetStringAsync($"https://other.test:{port}/"));

        // The key files are out of reach for the accounts that serve visitors.
        if (!OperatingSystem.IsWindows()) Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(Path.Combine(server.Data, "certificates")));

        var name = (await control.GetStateAsync()).Certificates[0].Config.Name;
        Assert.Contains("still uses", (await Assert.ThrowsAsync<ControlException>(() => control.RemoveCertificateAsync(name))).Message);
        await control.RenewCertificateAsync(name);
        await server.UntilAsync(async () =>
        {
            seen.Clear();
            using var fresh = ClientTrusting(await control.GetAuthorityAsync(), seen);
            await fresh.GetStringAsync($"https://shop.test:{port}/");
            return seen[0].Thumbprint == (await control.GetStateAsync()).Certificates[0].Thumbprint;
        });

        // Undo keeps the same key, so nothing changes for visitors.
        await control.RemoveSiteAsync(shop.SiteId);
        await control.RemoveCertificateAsync(name);
        foreach (var _ in Enumerable.Range(0, 2)) await control.RestoreAsync((await control.GetHistoryAsync()).First(h => h.Description.StartsWith("Removed site")).Id);
        await server.WaitForPoolAsync("Shop", RunState.Started);
        Assert.Equal(seen[0].Thumbprint, (await control.GetStateAsync()).Certificates.Single(c => c.Config.Name == name).Thumbprint);
        Assert.NotEqual(0, blog.SiteId);
    }

    [Fact]
    public async Task Http_visitors_are_sent_to_https()
    {
        await using var server = await TestServer.StartAsync();
        var control = server.Control;
        var site = await server.AddSiteAsync("Shop", "shop.test");
        var secure = TestServer.FreePort();
        var certificate = await control.AddCertificateAsync(new(CertificateSource.Local, ["shop.test"]));
        var config = (await control.GetStateAsync()).Sites[0].Config;
        await control.UpdateSiteAsync(config with { RedirectToHttps = true, Bindings = [.. config.Bindings, new() { Protocol = "https", Port = secure, Host = "shop.test", Certificate = certificate }] });
        using var client = ClientTrusting(await control.GetAuthorityAsync());
        var response = await client.GetAsync($"http://shop.test:{site.Port}/a%20b?c=%2F");
        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal($"https://shop.test:{secure}/a%20b?c=%2F", response.Headers.Location!.OriginalString);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"https://shop.test:{secure}/")).StatusCode);
    }

    /// <summary>Needs Pebble, the test server of Let's Encrypt. PEBBLE holds the path of the program.</summary>
    private sealed class PebbleFactAttribute : FactAttribute
    {
        public PebbleFactAttribute() { if (Environment.GetEnvironmentVariable("PEBBLE") is not { Length: > 0 }) Skip = "Set PEBBLE to the Pebble program to run this test."; }
    }

    [PebbleFact]
    public async Task Lets_Encrypt_issues_a_certificate_after_checking_the_domain()
    {
        var folder = Directory.CreateTempSubdirectory("pebble-").FullName;
        var authority = new LocalAuthority(new CertificateFiles(folder));
        var own = authority.Issue(["localhost", "127.0.0.1"]);
        File.WriteAllText(Path.Combine(folder, "cert.pem"), own.ChainPem);
        File.WriteAllText(Path.Combine(folder, "key.pem"), own.KeyPem);
        File.WriteAllText(Path.Combine(folder, "root.pem"), authority.CertificatePem());
        var (acme, management, http) = (TestServer.FreePort(), TestServer.FreePort(), TestServer.FreePort());
        File.WriteAllText(Path.Combine(folder, "config.json"), $$"""
            { "pebble": { "listenAddress": "127.0.0.1:{{acme}}", "managementListenAddress": "127.0.0.1:{{management}}", "certificate": "{{folder}}/cert.pem", "privateKey": "{{folder}}/key.pem",
              "httpPort": {{http}}, "tlsPort": {{TestServer.FreePort()}}, "ocspResponderURL": "", "externalAccountBindingRequired": false } }
            """);
        using var dns = new TcpListener(IPAddress.Loopback, 0);
        dns.Start();
        var domainExists = false;
        _ = AnswerDnsAsync(dns, () => domainExists);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("PEBBLE")!, ["-config", Path.Combine(folder, "config.json"), "-dnsserver", dns.LocalEndpoint.ToString()!]) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["PEBBLE_VA_NOSLEEP"] = "1";
        start.Environment["PEBBLE_WFE_NONCEREJECT"] = "30"; // percent of the requests that must be made again
        using var pebble = Process.Start(start)!;
        pebble.BeginOutputReadLine();
        pebble.BeginErrorReadLine();
        try
        {
            await using var server = await TestServer.StartAsync(new Dictionary<string, string> { ["SSL_CERT_FILE"] = Path.Combine(folder, "root.pem"), ["NO_PROXY"] = "127.0.0.1" });
            var control = server.Control;
            Assert.Contains("Accept the terms", (await Assert.ThrowsAsync<ControlException>(() => control.AddCertificateAsync(new(CertificateSource.LetsEncrypt, ["shop.example.com"])))).Message);
            await control.UpdateLetsEncryptAsync(new() { AcceptedTerms = true, Email = "test@example.com", Directory = $"https://127.0.0.1:{acme}/dir", HttpPort = http });
            var port = TestServer.FreePort();
            var name = await control.AddCertificateAsync(new(CertificateSource.LetsEncrypt, ["shop.example.com"]));
            await control.AddSiteAsync(new("Shop", TestServer.SampleApp, new() { Protocol = "https", Port = port, Host = "shop.example.com", Certificate = name }, true));

            // The domain does not exist yet: explained, and not tried again right away.
            await server.UntilAsync(async () => (await control.GetStateAsync()).Certificates[0].Problem?.Contains("could not check shop.example.com") == true);
            Assert.Contains("next try", (await control.GetStateAsync()).Sites[0].Problem);

            domainExists = true;
            await control.RenewCertificateAsync(name);
            await server.UntilAsync(async () => (await control.GetStateAsync()).Certificates[0] is { Problem: null, Expires: not null });

            using var toPebble = ClientTrusting(authority.CertificatePem());
            using var client = ClientTrusting(await toPebble.GetStringAsync($"https://localhost:{management}/roots/0"));
            // The proxy gets the certificate a moment after it is listed.
            await server.UntilAsync(async () => { try { return (await client.GetStringAsync($"https://shop.example.com:{port}/")).Contains("https://shop.example.com"); } catch (HttpRequestException) { return false; } });
            // The port for the check closes again.
            await server.UntilAsync(async () => { try { await client.GetAsync($"http://shop.example.com:{http}/"); return false; } catch (HttpRequestException) { return true; } });

            // After a restart the saved certificate is used, without a new request.
            var thumbprint = (await control.GetStateAsync()).Certificates[0].Thumbprint;
            server.Process.Kill();
            await server.Process.WaitForExitAsync();
            await server.StartProcessAsync();
            await server.UntilAsync(async () => { try { return (await client.GetAsync($"https://shop.example.com:{port}/")).IsSuccessStatusCode; } catch (HttpRequestException) { return false; } });
            Assert.Equal(thumbprint, (await server.Control.GetStateAsync()).Certificates[0].Thumbprint);
        }
        finally
        {
            pebble.Kill();
            await pebble.WaitForExitAsync();
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>A DNS server (over TCP, as Pebble asks) that sends every name to this machine, once the domain exists.</summary>
    private static async Task AnswerDnsAsync(TcpListener server, Func<bool> exists)
    {
        try { while (true) _ = AnswerAsync(await server.AcceptTcpClientAsync()); }
        catch (Exception e) when (e is ObjectDisposedException or SocketException or InvalidOperationException) { }

        async Task AnswerAsync(TcpClient client)
        {
            using var _ = client;
            var stream = client.GetStream();
            var length = new byte[2];
            while (await stream.ReadAtLeastAsync(length, 2, throwOnEndOfStream: false) == 2)
            {
                var query = new byte[length[0] << 8 | length[1]];
                await stream.ReadExactlyAsync(query);
                var end = 12;
                while (query[end] != 0) end += query[end] + 1;
                end += 5;
                var found = query[end - 3] == 1 && exists(); // only IPv4
                List<byte> answer = [query[0], query[1], 0x81, 0x80, 0, 1, 0, (byte)(found ? 1 : 0), 0, 0, 0, 0, .. query[12..end]];
                if (found) answer.AddRange([0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 0, 0, 4, 127, 0, 0, 1]);
                await stream.WriteAsync((byte[])[(byte)(answer.Count >> 8), (byte)answer.Count, .. answer]);
            }
        }
    }
}

public sealed class StaticSiteTests
{
    private static string CreateSite()
    {
        var folder = Directory.CreateTempSubdirectory("static-").FullName;
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(folder, (UnixFileMode)0b111_101_101);
        File.WriteAllText(Path.Combine(folder, "index.html"), "<h1>Hell-A</h1>");
        File.WriteAllText(Path.Combine(folder, "app.js"), string.Concat(Enumerable.Repeat("console.log('moody');\n", 500)));
        File.WriteAllText(Path.Combine(folder, "appsettings.json"), "secret");
        File.WriteAllText(Path.Combine(folder, "web.config"), "secret");
        File.WriteAllText(Path.Combine(folder, ".env"), "secret");
        File.WriteAllText(Path.Combine(folder, "data.unknown"), "secret");
        return folder;
    }

    [Fact]
    public async Task A_folder_with_a_page_becomes_a_static_site()
    {
        var folder = CreateSite();
        await using var server = await TestServer.StartAsync();
        var site = await server.AddSiteAsync("Blog", path: folder);
        var config = (await server.Control.GetStateAsync()).Sites[0].Config;
        Assert.Equal(SiteType.Static, config.Type);
        Assert.Equal("<h1>Hell-A</h1>", await server.GetAsync(site.Port, "/"));
        foreach (var hidden in new[] { "/appsettings.json", "/web.config", "/WEB.CONFIG", "/.env", "/data.unknown", "/../../etc/passwd", "/%2e%2e/%2e%2e/etc/passwd", "/missing", "/route/1" })
            Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(site.Port, hidden));

        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new($"http://127.0.0.1:{site.Port}") };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/app.js") { Headers = { { "Accept-Encoding", "br" } } };
        var script = await http.SendAsync(request);
        Assert.Equal("br", Assert.Single(script.Content.Headers.ContentEncoding));
        using var again = new HttpRequestMessage(HttpMethod.Get, "/") { Headers = { IfNoneMatch = { (await http.GetAsync("/")).Headers.ETag! } } };
        Assert.Equal(HttpStatusCode.NotModified, (await http.SendAsync(again)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.PostAsync("/", null)).StatusCode);

        // New content shows at once, and front-end routes work after switching them on.
        File.WriteAllText(Path.Combine(folder, "index.html"), "<h1>New</h1>");
        Assert.Equal("<h1>New</h1>", await server.GetAsync(site.Port, "/"));
        await server.Control.UpdateSiteAsync(config with { SinglePageApp = true });
        await server.UntilAsync(async () => await server.StatusAsync(site.Port, "/route/1") == HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(site.Port, "/missing.js"));
        await server.Control.RemoveSiteAsync(site.Id);
        // The app finishes in the background, and then lets go of its folder.
        await server.UntilAsync(() =>
        {
            try { Directory.Delete(folder, recursive: true); return Task.FromResult(true); }
            catch (IOException) { return Task.FromResult(false); }
        });
    }

    [Fact]
    public async Task An_app_is_never_offered_for_download()
    {
        await using var server = await TestServer.StartAsync();
        var result = await server.Control.AddSiteAsync(new("Shop", TestServer.SampleApp, new() { Port = TestServer.FreePort() }, true, SiteType.Static));
        Assert.Contains("holds a .NET app", result.Warning);
    }

    [Fact]
    public async Task Changes_can_be_undone_and_hand_edits_loaded()
    {
        await using var server = await TestServer.StartAsync();
        var control = server.Control;
        var shop = await server.AddSiteAsync("Shop");
        var pid = await server.GetAsync(shop.Port, "/pid");
        await control.UpdatePoolAsync(new() { Name = "Shop", Environment = new Dictionary<string, string> { ["MOOD"] = "bad" } });
        await server.UntilAsync(async () => await server.GetAsync(shop.Port, "/env/MOOD") == "bad");
        var blog = await server.AddSiteAsync("Blog");
        await control.RemoveSiteAsync(shop.Id);
        Assert.Equal(["Removed site 'Shop'", "Added site 'Blog'", "Changed application pool 'Shop'", "Added site 'Shop'"], (await control.GetHistoryAsync()).Select(h => h.Description));

        await control.RestoreAsync((await control.GetHistoryAsync())[0].Id);
        await server.WaitForPoolAsync("Shop", RunState.Started);
        Assert.Equal("bad", await server.GetAsync(shop.Port, "/env/MOOD"));
        var blogPid = await server.GetAsync(blog.Port, "/pid");

        await control.RestoreAsync((await control.GetHistoryAsync()).First(h => h.Description == "Added site 'Blog'").Id);
        // The site is gone at once; its port closes a moment later.
        await server.UntilAsync(async () =>
        {
            try { Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(blog.Port, "/pid")); return false; }
            catch (HttpRequestException) { return true; }
        });
        await control.RestoreAsync((await control.GetHistoryAsync())[0].Id); // undo the undo
        await server.WaitForPoolAsync("Blog", RunState.Started);
        Assert.NotEqual(blogPid, await server.GetAsync(blog.Port, "/pid"));

        var file = Path.Combine(server.Data, "modern-iis.json");
        await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file)).Replace("\"bad\"", "\"good\""));
        Assert.Contains("edited outside", (await Assert.ThrowsAsync<ControlException>(() => control.RemoveSiteAsync(blog.Id))).Message);
        await control.ReloadAsync();
        await server.UntilAsync(async () => await server.GetAsync(shop.Port, "/env/MOOD") == "good");
        Assert.NotEqual(pid, await server.GetAsync(shop.Port, "/pid"));
    }
}
