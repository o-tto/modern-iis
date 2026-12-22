using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ModernIIS.Becca;

namespace ModernIIS.Abby;

/// <summary>A certificate with its key and the certificates that lead to its issuer, as PEM.</summary>
public sealed record IssuedCertificate(string ChainPem, string KeyPem)
{
    /// <summary>The certificate itself, without its key.</summary>
    public X509Certificate2 Read() => X509Certificate2.CreateFromPem(ChainPem);

    /// <summary>The names that a certificate from a file is for.</summary>
    public IReadOnlyList<string> Hosts()
    {
        using var read = Read();
        var names = read.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames().Concat(e.EnumerateIPAddresses().Select(a => a.ToString()))).ToList();
        if (names.Count == 0 && read.GetNameInfo(X509NameType.DnsName, forIssuer: false) is { Length: > 0 } name) names.Add(name);
        return [.. names.Select(n => n.ToLowerInvariant()).Distinct()];
    }

    /// <summary>Reads a .pfx file, or a PEM file that also holds the key.</summary>
    public static IssuedCertificate FromFile(byte[] file, string password)
    {
        var text = Encoding.UTF8.GetString(file);
        if (text.Contains("-----BEGIN CERTIFICATE", StringComparison.Ordinal))
        {
            try
            {
                var pem = new X509Certificate2Collection();
                pem.ImportFromPem(text);
                using var leaf = text.Contains("ENCRYPTED PRIVATE KEY", StringComparison.Ordinal) ? X509Certificate2.CreateFromEncryptedPem(text, text, password) : X509Certificate2.CreateFromPem(text, text);
                return From(leaf, pem);
            }
            catch (Exception e) when (e is CryptographicException or ArgumentException) { throw new CertificateException("The file needs the certificate and its private key together, and the right password if the key has one."); }
        }
        X509Certificate2Collection all;
        try { all = X509CertificateLoader.LoadPkcs12Collection(file, password, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet); }
        catch (CryptographicException) { throw new CertificateException("The file cannot be opened. Check the password, and that it is a .pfx or .pem file."); }
        return all.FirstOrDefault(c => c.HasPrivateKey) is { } own ? From(own, all) : throw new CertificateException("The file does not hold the private key of the certificate.");
    }

    private static IssuedCertificate From(X509Certificate2 leaf, X509Certificate2Collection all)
    {
        using var key = (AsymmetricAlgorithm?)leaf.GetRSAPrivateKey() ?? leaf.GetECDsaPrivateKey() ?? throw new CertificateException("Only certificates with an RSA or ECDSA key can be used.");
        byte[] plain;
        try { plain = key.ExportPkcs8PrivateKey(); }
        catch (CryptographicException)
        {
            // Windows gives some keys away only when they are encrypted.
            var once = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
            var hidden = key.ExportEncryptedPkcs8PrivateKey(once, new(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1));
            using AsymmetricAlgorithm copy = key is RSA ? RSA.Create() : ECDsa.Create();
            copy.ImportEncryptedPkcs8PrivateKey(once, hidden, out _);
            plain = copy.ExportPkcs8PrivateKey();
        }
        var chain = new StringBuilder(leaf.ExportCertificatePem());
        foreach (var other in all.Where(c => c.Thumbprint != leaf.Thumbprint)) chain.Append('\n').Append(other.ExportCertificatePem());
        return new(chain.ToString(), PemEncoding.WriteString("PRIVATE KEY", plain));
    }

    public string ToPfx()
    {
        using var leaf = X509Certificate2.CreateFromPem(ChainPem, KeyPem);
        var chain = new X509Certificate2Collection();
        chain.ImportFromPem(ChainPem);
        chain[0].Dispose();
        chain[0] = leaf;
        return Convert.ToBase64String(chain.Export(X509ContentType.Pkcs12)!);
    }
}

/// <summary>Keeps keys in a folder that only the owner of the server can open.</summary>
public sealed class CertificateFiles
{
    private readonly string _folder;

    public CertificateFiles(string folder)
    {
        _folder = folder;
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Depends on what the certificate is for, so undoing a removal finds the same key again.</summary>
    public static string IdOf(CertificateConfig config, LetsEncryptConfig settings)
    {
        var text = $"{config.Source}|{string.Join(',', config.Hosts.Select(h => h.ToLowerInvariant()).Order(StringComparer.Ordinal))}";
        if (config.Source == CertificateSource.LetsEncrypt) text += "|" + settings.Directory;
        if (config.Source == CertificateSource.Imported) text += "|" + config.Name;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32].ToLowerInvariant();
    }

    private string PathOf(string id) => Path.Combine(_folder, id + ".pem");

    public IssuedCertificate? Load(string id)
    {
        if (ReadText(id) is not { } text) return null;
        var split = text.IndexOf("-----BEGIN CERTIFICATE", StringComparison.Ordinal);
        if (split < 0) return null;
        var issued = new IssuedCertificate(text[split..], text[..split]);
        try { using var check = X509Certificate2.CreateFromPem(issued.ChainPem, issued.KeyPem); return issued; }
        catch (Exception e) when (e is CryptographicException or ArgumentException) { return null; } // damaged; a new one is made
    }

    public void Save(string id, IssuedCertificate certificate) => ConfigStore.WriteSafely(PathOf(id), certificate.KeyPem.Trim() + "\n" + certificate.ChainPem.Trim() + "\n");
    public string? ReadText(string id) => File.Exists(PathOf(id)) ? File.ReadAllText(PathOf(id)) : null;
    public void SaveText(string id, string text) => ConfigStore.WriteSafely(PathOf(id), text);
}
