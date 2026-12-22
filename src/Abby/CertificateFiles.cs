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
