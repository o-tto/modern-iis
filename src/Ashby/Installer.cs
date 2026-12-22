using System.Security.Cryptography;
using System.Text.Json;

namespace ModernIIS.Ashby;

/// <summary>
/// Makes the folder of a site look like a release, without touching anything that did not come from a release.
/// Databases, uploads and files that were changed on this server stay. The app must not be running.
/// </summary>
internal static class Installer
{
    public static void Install(string release, string site, string manifestFile)
    {
        Directory.CreateDirectory(site);
        var known = File.Exists(manifestFile) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(manifestFile)) ?? [] : [];
        var wanted = Directory.EnumerateFiles(release, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .ToDictionary(f => Path.GetRelativePath(release, f).Replace('\\', '/'), HashOf);
        if (wanted.Count == 0) throw new StepException("This version holds no files.");

        // Written first: after a crash halfway, the next install still knows which files are ours.
        // A file is ours when it equals the old or the new version, so both are remembered.
        var kept = new List<string>();
        var plan = new List<(string Name, string Target)>();
        foreach (var (name, hash) in wanted)
        {
            var target = Path.Combine(site, name);
            var present = File.Exists(target) ? HashOf(target) : null;
            if (present == hash) continue;
            if (present is not null && !IsOurs(name, present)) { kept.Add(name); continue; }
            plan.Add((name, target));
        }
        var obsolete = known.Keys.Where(k => !wanted.ContainsKey(k)).Select(k => (Name: k, Target: Path.Combine(site, k)))
            .Where(o => File.Exists(o.Target) && IsOurs(o.Name, HashOf(o.Target))).ToList();

        var both = new Dictionary<string, string>(known);
        foreach (var (name, hash) in wanted) both[name] = both.TryGetValue(name, out var old) && old != hash ? $"{old} {hash}" : hash;
        Write(manifestFile, both);

        foreach (var (name, target) in plan)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            // Written next to it and then renamed, so that a file is never half new.
            var temporary = target + ".modern-iis-new";
            File.Copy(Path.Combine(release, name), temporary, overwrite: true);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, File.GetUnixFileMode(temporary) | UnixFileMode.UserWrite);
            Replace(temporary, target);
        }
        foreach (var (_, target) in obsolete)
        {
            File.Delete(target);
            for (var folder = Path.GetDirectoryName(target)!; folder.Length > site.Length && !Directory.EnumerateFileSystemEntries(folder).Any(); folder = Path.GetDirectoryName(folder)!) Directory.Delete(folder);
        }

        // Kept files stay unknown in their new version, so they are recognised as changed the next time as well.
        Write(manifestFile, wanted.ToDictionary(w => w.Key, w => kept.Contains(w.Key) ? known.GetValueOrDefault(w.Key, "") : w.Value));
        Console.WriteLine($"Installed {plan.Count} new or changed file(s), removed {obsolete.Count}, {wanted.Count - plan.Count - kept.Count} were the same.");
        foreach (var name in kept.Take(20)) Console.WriteLine($"Kept {name}, because it was changed on this server.");
        if (kept.Count > 20) Console.WriteLine($"Kept {kept.Count - 20} more.");

        bool IsOurs(string name, string hash) => known.TryGetValue(name, out var hashes) && hashes.Split(' ').Contains(hash);
    }

    /// <summary>On Windows a file of the old process can stay locked for a moment after it ended.</summary>
    private static void Replace(string from, string to)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { File.Move(from, to, overwrite: true); return; }
            catch (Exception e) when (attempt < 50 && e is IOException or UnauthorizedAccessException && attempt < 50) { Thread.Sleep(100); }
        }
    }

    private static string HashOf(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void Write(string file, Dictionary<string, string> manifest)
    {
        File.WriteAllText(file + ".new", JsonSerializer.Serialize(manifest));
        File.Move(file + ".new", file, overwrite: true);
    }
}
