using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ModernIIS.Tests;

/// <summary>Kinds of sites and what can be set for them.</summary>
public sealed class HostingTests
{
    private static string Folder(TestServer server, string name, params (string File, string Text)[] files)
    {
        var folder = Path.Combine(server.Data, "test-" + name);
        Directory.CreateDirectory(folder);
        foreach (var (file, text) in files) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder, file))!); File.WriteAllText(Path.Combine(folder, file), text); }
        return folder;
    }

    private static async Task<int> AddAsync(TestServer server, string name, SiteType type, string folder, FilesConfig? files = null)
    {
        var port = TestServer.FreePort();
        // The type is guessed, and has to be the right one.
        var id = (await server.Control.AddSiteAsync(new(name, folder, new() { Port = port }, StartImmediately: true, files is null ? null : type))).SiteId;
        var site = (await server.Control.GetStateAsync()).Sites.Single(s => s.Config.Id == id).Config;
        Assert.Equal(type, site.Type);
        await server.WaitForPoolAsync(name, RunState.Started);
        if (files is not null)
        {
            var before = (await server.PoolAsync(name)).Pid;
            await server.Control.UpdateSiteAsync(site with { Files = files });
            await server.UntilAsync(async () => await server.PoolAsync(name) is { State: RunState.Started } now && now.Pid != before);
        }
        return port;
    }

    [Fact]
    public async Task A_node_app_gets_its_port()
    {
        await using var server = await TestServer.StartAsync();
        var folder = Folder(server, "node", ("package.json", """{ "scripts": { "start": "node web.js" } }"""),
            ("web.js", "require('http').createServer((q, r) => r.end('node ' + process.env.NODE_ENV)).listen(process.env.PORT, '127.0.0.1')"));
        Assert.Equal("node production", await server.GetAsync(await AddAsync(server, "Node", SiteType.Node, folder), "/"));
    }

    [Fact]
    public async Task A_python_app_gets_its_port()
    {
        await using var server = await TestServer.StartAsync();
        var folder = Folder(server, "python", ("app.py", """
            import os
            from http.server import BaseHTTPRequestHandler, HTTPServer
            class Handler(BaseHTTPRequestHandler):
                def do_GET(self):
                    self.send_response(200); self.end_headers(); self.wfile.write(b"python")
            HTTPServer((os.environ["HOST"], int(os.environ["PORT"])), Handler).serve_forever()
            """));
        Assert.Equal("python", await server.GetAsync(await AddAsync(server, "Python", SiteType.Python, folder), "/"));
    }

    [Fact]
    public async Task A_folder_can_be_shown_with_its_own_start_page_and_types()
    {
        await using var server = await TestServer.StartAsync();
        var folder = Folder(server, "files", ("start.htm", "begin"), ("model.shape", "x"), ("docs/a b.txt", "text"), ("docs/web.config", "secret"));
        var port = await AddAsync(server, "Files", SiteType.Static, folder, new() { StartPage = "start.htm", Browse = true, Types = new Dictionary<string, string> { [".shape"] = "model/shape" } });
        Assert.Equal("begin", await server.GetAsync(port, "/"));
        using var http = new HttpClient();
        using var shape = await http.GetAsync($"http://127.0.0.1:{port}/model.shape");
        Assert.Equal("model/shape", shape.Content.Headers.ContentType!.MediaType);
        var list = await server.GetAsync(port, "/docs/");
        Assert.Contains("./a%20b.txt", list);
        Assert.DoesNotContain("web.config", list);
        Assert.Equal(HttpStatusCode.NotFound, await server.StatusAsync(port, "/docs/web.config"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_certificate_can_come_from_a_file(bool rsa)
    {
        await using var server = await TestServer.StartAsync();
        using AsymmetricAlgorithm key = rsa ? RSA.Create(2048) : ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] Pfx(int days)
        {
            var request = key is RSA r ? new CertificateRequest("CN=shop.test", r, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) : new CertificateRequest("CN=shop.test", (ECDsa)key, HashAlgorithmName.SHA256);
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("shop.test");
            request.CertificateExtensions.Add(names.Build());
            using var made = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-2), DateTimeOffset.Now.AddDays(days));
            return made.Export(X509ContentType.Pkcs12, "geheim");
        }
        await Assert.ThrowsAsync<ControlException>(() => server.Control.ImportCertificateAsync(new(Pfx(90), "fout")));
        await Assert.ThrowsAsync<ControlException>(() => server.Control.ImportCertificateAsync(new(Pfx(-1), "geheim")));
        var name = await server.Control.ImportCertificateAsync(new(Pfx(90), "geheim"));
        Assert.Equal(name, await server.Control.ImportCertificateAsync(new(Pfx(91), "geheim")));

        var port = TestServer.FreePort();
        await server.Control.AddSiteAsync(new("Shop", Folder(server, "shop", ("index.html", "winkel")), new() { Protocol = "https", Port = port, Host = "shop.test", Certificate = name }, StartImmediately: true));
        string? subject = null;
        using var http = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = async (_, stop) => { var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp); await socket.ConnectAsync(IPAddress.Loopback, port, stop); return new System.Net.Sockets.NetworkStream(socket, true); },
            SslOptions = new() { RemoteCertificateValidationCallback = (_, c, _, _) => { subject = c!.Subject; return true; } },
        });
        await server.UntilAsync(async () => { try { return await http.GetStringAsync($"https://shop.test:{port}/") == "winkel"; } catch (HttpRequestException) { return false; } });
        Assert.Equal("CN=shop.test", subject);
    }
}
