using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Net;
using System.Net.Security;
using System.Reflection;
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
                _loaded[name] = (pfx, WithWholeChain(leaf, [.. all.Where(c => c != leaf)]));
            }
            catch (Exception e) when (e is CryptographicException or FormatException or InvalidOperationException) { Console.Error.WriteLine($"Certificate '{name}' cannot be used: {e.Message}"); }
        }
    }

    /// <summary>
    /// .NET leaves out what this computer does not need itself. When it knows a new root, it drops the certificate that connects that root
    /// to an older one, and then older phones and programs do not trust the website. So visitors get everything that the issuer supplied.
    /// </summary>
    internal static SslStreamCertificateContext WithWholeChain(X509Certificate2 leaf, X509Certificate2Collection others)
    {
        var standard = SslStreamCertificateContext.Create(leaf, others, offline: true);
        if (OperatingSystem.IsWindows()) return standard; // there Windows itself decides what is sent
        var chain = new List<X509Certificate2>();
        for (var last = leaf; ; chain.Add(last))
        {
            // A root is never sent: visitors have it, or do not trust it.
            var next = others.FirstOrDefault(c => c.SubjectName.RawData.AsSpan().SequenceEqual(last.IssuerName.RawData) && !c.SubjectName.RawData.AsSpan().SequenceEqual(c.IssuerName.RawData) && !chain.Contains(c));
            if (next is null) break;
            last = next;
        }
        if (chain.Count <= standard.IntermediateCertificates.Count) return standard;
        // There is no public way to say this. HttpsTests notices when a new version of .NET changes it.
        var create = typeof(SslStreamCertificateContext).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .FirstOrDefault(c => c.GetParameters() is [var target, var intermediates, ..] && target.ParameterType == typeof(X509Certificate2) && intermediates.ParameterType == typeof(ReadOnlyCollection<X509Certificate2>));
        return create is null ? standard : (SslStreamCertificateContext)create.Invoke([leaf, chain.AsReadOnly(), .. new object?[create.GetParameters().Length - 2]]);
    }

    public TlsHandshakeCallbackOptions Handshake => new()
    {
        OnConnection = context =>
        {
            var local = (IPEndPoint)context.Connection.LocalEndPoint!;
            var name = router.CertificateFor(local.Address, local.Port, context.ClientHelloInfo.ServerName);
            if (name is null || !_loaded.TryGetValue(name, out var certificate))
                throw new AuthenticationException($"No certificate for '{context.ClientHelloInfo.ServerName}'.");
            return ValueTask.FromResult(new SslServerAuthenticationOptions { EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13, ServerCertificateContext = certificate.Context, ApplicationProtocols = Protocols });
        },
    };
}
