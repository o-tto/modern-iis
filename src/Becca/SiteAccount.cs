using System.Security.Cryptography;
using System.Text;

namespace ModernIIS.Becca;

/// <summary>
/// Every site of the installed server has its own account, named after its application pool. The names and numbers follow
/// from that name, so permissions on folders stay valid after a restart, an update or a new installation.
/// </summary>
public static class SiteAccount
{
    public const string WindowsDomain = "Modern IIS";
    /// <summary>From the range that Windows keeps for this kind of accounts; IIS has 82. Never change it: folders remember it.</summary>
    public const string WindowsAuthority = "S-1-5-104";

    /// <summary>Linux: holds the accounts of all sites, so that a folder can be closed to them in one go.</summary>
    public const string LinuxGroup = "modern-iis-sites";

    public static string WindowsSid(string name)
    {
        var hash = Hash(name);
        return $"{WindowsAuthority}-{string.Join('-', Enumerable.Range(0, 5).Select(i => BitConverter.ToUInt32(hash, i * 4)))}";
    }

    /// <summary>Readable, and different for every pool. Linux allows 32 characters.</summary>
    public static string LinuxName(string pool)
    {
        var readable = string.Concat(pool.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).Take(11));
        return $"modern-iis-{readable}-{Convert.ToHexStringLower(Hash(pool))[..8]}";
    }

    private static byte[] Hash(string name) => SHA256.HashData(Encoding.Unicode.GetBytes(name.ToUpperInvariant()));
}
