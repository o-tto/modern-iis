using System.Security.Cryptography;
using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>
/// Asks GitHub once a day for the newest version. This is the only thing that Modern IIS asks the internet by itself.
/// It sends nothing about this computer, and it can be turned off in the Help menu. Nothing is installed without a click.
/// </summary>
internal static class Updates
{
    private sealed record Memory(bool Automatic = true, DateTimeOffset Checked = default, string? Newest = null);

    /// <summary>What the manager remembers for this user.</summary>
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "ModernIIS Manager");
    private static readonly string File = Path.Combine(Folder, "updates.json");
    private static Memory _memory = Load();

    /// <summary>A newer version than this one, or null.</summary>
    public static Version? Available => Setup.IsPacked && Release.ParseVersion(_memory.Newest) is { } newest && newest > Release.Own ? newest : null;

    public static bool Automatic { get => _memory.Automatic; set => Save(_memory with { Automatic = value }); }

    /// <summary>Silent, because a computer without internet is no problem.</summary>
    public static async Task CheckDailyAsync()
    {
        if (!Setup.IsPacked || !Automatic || DateTimeOffset.Now - _memory.Checked < TimeSpan.FromDays(1)) return;
        Save(_memory with { Checked = DateTimeOffset.Now });
        try { await CheckAsync(); }
        catch (SetupException) { }
    }

    public static async Task<Release> CheckAsync()
    {
        var release = await FindAsync(Release.Latest, Release.FileName);
        Save(_memory with { Checked = DateTimeOffset.Now, Newest = release.Version.ToString() });
        return release;
    }

    private static async Task<Release> FindAsync(string address, string fileName)
    {
        using var client = Client(TimeSpan.FromSeconds(15));
        try
        {
            using var response = await client.GetAsync(address);
            // GitHub also says this about a repository that is private.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw new SetupException("This version was not published.");
            response.EnsureSuccessStatusCode();
            return Release.Parse(await response.Content.ReadAsStringAsync(), fileName);
        }
        catch (FormatException e) { throw new SetupException(e.Message); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { throw new SetupException("GitHub cannot be reached. " + e.Message); }
    }

    /// <summary>Downloads the newest version into a folder of its own, and only returns it when it is exactly what was published.</summary>
    public static async Task<string> DownloadAsync(Action<int> progress)
    {
        var release = await CheckAsync();
        if (release.Version <= Release.Own) throw new SetupException("This is already the newest version.");
        return await DownloadAsync(release, Release.FileName, progress);
    }

    /// <summary>This same version for another server, which can have another processor.</summary>
    /// <returns>The file, and whether it has to be removed afterwards.</returns>
    public static async Task<(string Path, bool IsTemporary)> GetOwnVersionAsync(string fileName, Action<int> progress)
    {
        if (Setup.IsPacked && !OperatingSystem.IsWindows() && fileName == Release.FileName) return (Environment.ProcessPath!, false);
        return (await DownloadAsync(await FindAsync(Release.At(Release.Own), fileName), fileName, progress), true);
    }

    private static async Task<string> DownloadAsync(Release release, string fileName, Action<int> progress)
    {
        var folder = Directory.CreateTempSubdirectory("modern-iis-").FullName;
        var path = Path.Combine(folder, fileName);
        try
        {
            using var client = Client(TimeSpan.FromMinutes(30));
            using var response = await client.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var from = await response.Content.ReadAsStreamAsync())
            await using (var to = System.IO.File.Create(path))
            {
                var buffer = new byte[1 << 17];
                long total = 0;
                for (int count; (count = await from.ReadAsync(buffer)) > 0;)
                {
                    if ((total += count) > release.Size) throw new SetupException("The download is larger than what was published, so it was not used.");
                    hash.AppendData(buffer, 0, count);
                    await to.WriteAsync(buffer.AsMemory(0, count));
                    progress((int)(total * 100 / release.Size));
                }
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) throw new SetupException("The download is damaged, so it was not used. Try again.");
            if (!OperatingSystem.IsWindows()) System.IO.File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return path;
        }
        catch (Exception e)
        {
            Remove(path);
            if (e is HttpRequestException or TaskCanceledException) throw new SetupException("The download stopped. " + e.Message);
            throw;
        }
    }

    public static void Remove(string path)
    {
        try { Directory.Delete(Path.GetDirectoryName(path)!, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the system cleans its temporary files
    }

    private static HttpClient Client(TimeSpan limit)
    {
        var client = new HttpClient { Timeout = limit };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ModernIIS"); // GitHub refuses requests without a name
        return client;
    }

    private static Memory Load()
    {
        try { return JsonSerializer.Deserialize<Memory>(System.IO.File.ReadAllText(File)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    private static void Save(Memory memory)
    {
        _memory = memory;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(memory));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // then it asks again next time
    }
}
