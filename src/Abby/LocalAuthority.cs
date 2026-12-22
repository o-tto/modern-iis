using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ModernIIS.Becca;

namespace ModernIIS.Abby;

/// <summary>Issues certificates for development and private networks. Its key never leaves this machine.</summary>
public sealed class LocalAuthority(CertificateFiles files)
{
    private const string Id = "local-authority";
    private static readonly HashAlgorithmName Hash = HashAlgorithmName.SHA256;
    private readonly Lock _lock = new();

    /// <summary>The public part, to be trusted by browsers.</summary>
    public string CertificatePem() => GetOrCreate().ChainPem;

    private IssuedCertificate GetOrCreate()
    {
        lock (_lock)
        {
            if (files.Load(Id) is { } existing)
            {
                using var current = existing.Read();
                if (current.NotAfter > DateTime.Now.AddDays(400)) return existing;
            }
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest($"CN=\"Modern IIS Local Authority ({Environment.MachineName.Replace("\"", "")})\"", key, Hash);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
            request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
            request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
            using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
            var created = new IssuedCertificate(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
            files.Save(Id, created);
            return created;
        }
    }

    public IssuedCertificate Issue(IReadOnlyList<string> hosts)
    {
        var pem = GetOrCreate();
        using var authority = X509Certificate2.CreateFromPem(pem.ChainPem, pem.KeyPem);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName($"CN=\"{hosts[0]}\""), key, Hash);
        var names = new SubjectAlternativeNameBuilder();
        foreach (var host in hosts)
            if (IPAddress.TryParse(host, out var address)) names.AddIpAddress(address);
            else names.AddDnsName(host);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(authority, true, false));
        using var certificate = request.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(396), RandomNumberGenerator.GetBytes(16));
        return new(certificate.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }
}
