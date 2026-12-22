namespace ModernIIS.Becca;

/// <summary>Keeps the settings as they were before another version of Modern IIS uses them for the first time.</summary>
public static class ConfigBackup
{
    private const int Kept = 10;
    private const string VersionFile = "last-version.txt";
    public static string FolderIn(string data) => Path.Combine(data, "backups");

    /// <summary>
    /// The server calls this before it opens the configuration. It does this itself, with its own rights:
    /// an administrator who copies files here could be led to another place by an app.
    /// </summary>
    /// <returns>The folder of the copy, or null when nothing was needed.</returns>
    public static string? Make(Locations locations, Version version)
    {
        var marker = Path.Combine(locations.Data, VersionFile);
        var last = File.Exists(marker) ? File.ReadAllText(marker).Trim() : "";
        if (last == version.ToString()) return null;
        string? folder = null;
        if (File.Exists(locations.ConfigFile))
        {
            var name = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + (Release.ParseVersion(last) is { } known ? $"-from-{known}" : "");
            folder = Path.Combine(FolderIn(locations.Data), name);
            MakePrivate(FolderIn(locations.Data));
            // The final name only appears when everything is there.
            var unfinished = folder + ".new";
            MakePrivate(unfinished);
            foreach (var file in new[] { locations.ConfigFile, locations.GitHubToken }.Where(File.Exists)) File.Copy(file, Path.Combine(unfinished, Path.GetFileName(file)));
            foreach (var source in new[] { locations.Certificates, Path.Combine(locations.Data, "history") }.Where(Directory.Exists)) Copy(source, Path.Combine(unfinished, Path.GetFileName(source)));
            Directory.Move(unfinished, folder);
            foreach (var old in Directory.GetDirectories(FolderIn(locations.Data)).Order(StringComparer.Ordinal).SkipLast(Kept)) Directory.Delete(old, recursive: true);
        }
        ConfigStore.WriteSafely(marker, version.ToString());
        return folder;
    }

    private static void Copy(string from, string to)
    {
        MakePrivate(to);
        foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        foreach (var folder in Directory.GetDirectories(from)) Copy(folder, Path.Combine(to, Path.GetFileName(folder)));
    }

    /// <summary>It holds keys and passwords. On Windows the folder with all data is closed already.</summary>
    private static void MakePrivate(string folder)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(folder);
        else Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
