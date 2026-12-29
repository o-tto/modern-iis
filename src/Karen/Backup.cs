using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>
/// One file with everything: settings, certificates, passwords and the folders of the sites. Always encrypted, because it
/// holds private keys. Restoring never overwrites the files of a site that are already on this machine.
/// </summary>
internal static class Backup
{
    private const int Block = 1 << 20, Rounds = 210_000, TagSize = 16;
    private static readonly byte[] Magic = "MODERNIIS-BACKUP-1\n"u8.ToArray();
    private const string Settings = "modern-iis.json", Map = "folders.json";
    private static readonly string[] Private = ["secrets.json", "github.token"];
    private static readonly EnumerationOptions Everything = new() { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };

    public static async Task<IReadOnlyList<string>> MakeAsync(Locations from, ServerConfig config, string password, Stream to, CancellationToken stop, bool withSites = true)
    {
        List<string> skipped = [];
        var temporary = Temporary(from);
        try
        {
            using (var zip = new ZipArchive(File.Create(temporary), ZipArchiveMode.Create))
            {
                await AddTextAsync(zip, Settings, JsonSerializer.Serialize(config, ConfigStore.Json));
                foreach (var name in Private.Where(n => File.Exists(Path.Combine(from.Data, n)))) await AddAsync(zip, Path.Combine(from.Data, name), name, stop);
                if (Directory.Exists(from.Certificates)) foreach (var file in Directory.EnumerateFiles(from.Certificates, "*.pem")) await AddAsync(zip, file, "certificates/" + Path.GetFileName(file), stop);
                foreach (var site in config.Sites.Where(s => withSites && s.Type != SiteType.Proxy))
                {
                    var folder = FolderOf(from, site);
                    if (!Directory.Exists(folder)) { skipped.Add($"{site.Name}: {folder} does not exist"); continue; }
                    foreach (var file in Directory.EnumerateFiles(folder, "*", Everything))
                        try { await AddAsync(zip, file, $"sites/{site.Id}/{Path.GetRelativePath(folder, file).Replace('\\', '/')}", stop); }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { skipped.Add($"{file}: {e.Message}"); }
                }
            }
            await using var source = File.OpenRead(temporary);
            await EncryptAsync(source, to, password, stop);
            return skipped;
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>The folder above www also holds the list of installed files.</summary>
    private static string FolderOf(Locations from, SiteConfig site) => site.Deployment is { } d ? from.Site(d.Folder) : site.PhysicalPath;

    /// <summary>How large a backup can become. The settings and certificates are too small to matter.</summary>
    public static long SizeOf(Locations from, ServerConfig config, bool withSites)
    {
        long size = 1_000_000;
        foreach (var folder in config.Sites.Where(s => withSites && s.Type != SiteType.Proxy).Select(s => FolderOf(from, s)).Where(Directory.Exists))
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", Everything))
                try { size += file.Length; } catch (IOException) { } // gone in the meantime
        return size;
    }

    /// <summary>Puts the folders in place and returns the configuration, which the caller then applies.</summary>
    public static async Task<ServerConfig> RestoreAsync(Locations to, string password, Stream from, Action<string, SiteConfig> placed, CancellationToken stop)
    {
        var temporary = Temporary(to);
        try
        {
            await using (var target = File.Create(temporary)) await DecryptAsync(from, target, password, stop);
            using var zip = ZipFile.OpenRead(temporary);
            var text = await ReadTextAsync(zip.GetEntry(Settings) ?? throw new ConfigException("This backup holds no settings."));
            ServerConfig config;
            try { config = JsonSerializer.Deserialize<ServerConfig>(text, ConfigStore.Json) ?? throw new ConfigException("The backup is empty."); }
            catch (JsonException e) { throw new ConfigException($"This backup is from another version of Modern IIS: {e.Message}"); }

            // Decided first, so that a backup that does not fit changes nothing.
            var folders = new Dictionary<int, string>();
            config = config with { Sites = [.. config.Sites.Select(site =>
            {
                if (site.Type == SiteType.Proxy) return site;
                if (site.Deployment is { } d) { folders[site.Id] = to.Site(d.Folder); return site with { PhysicalPath = Path.Combine(to.Site(d.Folder), "www") }; }
                if (Path.IsPathFullyQualified(site.PhysicalPath) && Directory.Exists(site.PhysicalPath)) return site;
                // Paths of another machine or another system mean nothing here.
                var name = string.Concat(site.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or ' ' or '.' ? c : '-')).Trim(' ', '.');
                var folder = Path.Combine(to.Site($"{name} {site.Id}"), "www");
                folders[site.Id] = folder;
                return site with { PhysicalPath = folder };
            })] };
            if (config.Backups.Folder != "" && !Directory.Exists(config.Backups.Folder)) config = config with { Backups = config.Backups with { Folder = "" } };
            ConfigValidator.ThrowIfInvalid(config);

            foreach (var name in Private) if (zip.GetEntry(name) is { } secret) ConfigStore.WriteSafely(Path.Combine(to.Data, name), await ReadTextAsync(secret));
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("certificates/", StringComparison.Ordinal)))
            {
                var name = entry.FullName["certificates/".Length..];
                if (name.EndsWith(".pem", StringComparison.Ordinal) && name[..^4].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) ConfigStore.WriteSafely(Path.Combine(to.Certificates, name), await ReadTextAsync(entry));
            }
            foreach (var (id, folder) in folders.Where(f => !Directory.Exists(f.Value)))
            {
                var prefix = $"sites/{id}/";
                Directory.CreateDirectory(folder);
                foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal) && !e.FullName.EndsWith('/')))
                {
                    var file = Path.GetFullPath(Path.Combine(folder, entry.FullName[prefix.Length..]));
                    if (!file.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal)) throw new ConfigException("This backup holds a file that does not belong in it.");
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    entry.ExtractToFile(file);
                }
                placed(folder, config.Sites.First(s => s.Id == id));
            }
            return config;
        }
        catch (InvalidDataException) { throw new ConfigException("This backup is damaged."); }
        finally { File.Delete(temporary); }
    }

    private static string Temporary(Locations locations)
    {
        var file = Path.Combine(locations.Data, $"backup-{Guid.NewGuid():N}.tmp");
        ConfigStore.WriteSafely(file, ""); // private from the start
        return file;
    }

    private static async Task AddAsync(ZipArchive zip, string file, string name, CancellationToken stop)
    {
        await using var from = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using var to = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        await from.CopyToAsync(to, stop);
    }

    private static async Task AddTextAsync(ZipArchive zip, string name, string text) { await using var writer = new StreamWriter(zip.CreateEntry(name).Open()); await writer.WriteAsync(text); }
    private static async Task<string> ReadTextAsync(ZipArchiveEntry entry) { using var reader = new StreamReader(entry.Open()); return await reader.ReadToEndAsync(); }

    // ---- Encryption: blocks with a number, so that none can be changed, moved or left out. The last one says that it is. ----

    private static byte[] KeyOf(string password, byte[] salt) => Rfc2898DeriveBytes.Pbkdf2(password, salt, Rounds, HashAlgorithmName.SHA512, 32);

    private static byte[] Nonce(long number, bool last)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteInt64LittleEndian(nonce, number);
        nonce[11] = last ? (byte)1 : (byte)0;
        return nonce;
    }

    internal static async Task EncryptAsync(Stream from, Stream to, string password, CancellationToken stop)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        await to.WriteAsync(Magic, stop);
        await to.WriteAsync(salt, stop);
        using var aes = new AesGcm(KeyOf(password, salt), TagSize);
        byte[] plain = new byte[Block], next = new byte[Block];
        var count = await from.ReadAtLeastAsync(plain, Block, throwOnEndOfStream: false, stop);
        for (long number = 0; ; number++)
        {
            var following = await from.ReadAtLeastAsync(next, Block, throwOnEndOfStream: false, stop);
            var sealedBlock = new byte[4 + TagSize + count];
            BinaryPrimitives.WriteInt32LittleEndian(sealedBlock, following == 0 ? -count - 1 : count);
            aes.Encrypt(Nonce(number, following == 0), plain.AsSpan(0, count), sealedBlock.AsSpan(4 + TagSize), sealedBlock.AsSpan(4, TagSize));
            await to.WriteAsync(sealedBlock, stop);
            if (following == 0) return;
            (plain, next, count) = (next, plain, following);
        }
    }

    internal static async Task DecryptAsync(Stream from, Stream to, string password, CancellationToken stop)
    {
        try
        {
            var head = new byte[Magic.Length + 16];
            await from.ReadExactlyAsync(head, stop);
            if (!head.AsSpan(0, Magic.Length).SequenceEqual(Magic)) throw new ConfigException("This is not a backup of Modern IIS.");
            using var aes = new AesGcm(KeyOf(password, head[Magic.Length..]), TagSize);
            var front = new byte[4 + TagSize];
            for (long number = 0; ; number++)
            {
                await from.ReadExactlyAsync(front, stop);
                var size = BinaryPrimitives.ReadInt32LittleEndian(front);
                var last = size < 0;
                if (last) size = -(size + 1);
                if (size > Block) throw new ConfigException("This backup is damaged.");
                byte[] hidden = new byte[size], plain = new byte[size];
                await from.ReadExactlyAsync(hidden, stop);
                aes.Decrypt(Nonce(number, last), hidden, front.AsSpan(4), plain);
                await to.WriteAsync(plain, stop);
                if (last) return;
            }
        }
        catch (AuthenticationTagMismatchException) { throw new ConfigException("The password is not right, or the backup is damaged."); }
        catch (EndOfStreamException) { throw new ConfigException("This is not a complete backup of Modern IIS."); }
    }
}
