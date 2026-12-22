using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace ModernIIS.Runkle;

/// <summary>Picks the certificate for each https connection. A renewed one is used from the next connection on.</summary>
public sealed class Certificates(Router router)
{
    private static readonly List<SslApplicationProtocol> Protocols = [SslApplicationProtocol.Http2, SslApplicationProtocol.Http11];
    private readonly ConcurrentDictionary<string, (string Pfx, SslStreamCertificateContext Context)> _loaded = new(StringComparer.OrdinalIgnoreCase);

    public void Replace(IReadOnlyDictionary<string, string>? certificates)
    {
        foreach (var name in _loaded.Keys.Where(k => certificates?.ContainsKey(k) != true)) _loaded.TryRemove(name, out _);
        foreach (var (name, pfx) in certificates ?? new Dictionary<string, string>())
        {
            if (_loaded.TryGetValue(name, out var known) && known.Pfx == pfx) continue;
            try
            {
                var all = X509CertificateLoader.LoadPkcs12Collection(Convert.FromBase64String(pfx), null);
                var leaf = all.First(c => c.HasPrivateKey);
                _loaded[name] = (pfx, SslStreamCertificateContext.Create(leaf, [.. all.Where(c => c != leaf)], offline: true));
            }
            catch (Exception e) when (e is CryptographicException or FormatException or InvalidOperationException) { Console.Error.WriteLine($"Certificate '{name}' cannot be used: {e.Message}"); }
        }
    }

    public TlsHandshakeCallbackOptions Handshake => new()
    {
        OnConnection = context =>
        {
            var local = (IPEndPoint)context.Connection.LocalEndPoint!;
            var name = router.CertificateFor(local.Address, local.Port, context.ClientHelloInfo.ServerName);
            if (name is null || !_loaded.TryGetValue(name, out var certificate))
                throw new AuthenticationException($"No certificate for '{context.ClientHelloInfo.ServerName}'.");
            return ValueTask.FromResult(new SslServerAuthenticationOptions { ServerCertificateContext = certificate.Context, ApplicationProtocols = Protocols });
        },
    };
}
