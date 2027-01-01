using System.Globalization;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Makes a backup every day and removes the oldest ones. A day that was missed, because the computer was off, is made up for.</summary>
internal sealed class DailyBackup(EventLog events, Locations locations, Func<ServerConfig> config, Secrets secrets, Func<string, (long Free, long Total)?> look)
{
    private const string Source = "Backup", Extension = ".backup", TimeFormat = "yyyy-MM-dd-HHmm";
    private static readonly TimeSpan AfterProblem = TimeSpan.FromHours(1);
    /// <summary>With the name of the computer, so that several servers can use one folder.</summary>
    private static readonly string Prefix = $"modern-iis-{Environment.MachineName}-";
    private BackupConfig? _seen;
    private DateTime? _newest;
    private DateTime _tried, _told;

    public BackupState State { get; private set; } = new(null, 0, null, false);

    private string FolderOf(BackupConfig settings) => settings.Folder == "" ? ConfigBackup.FolderIn(locations.Data) : settings.Folder;

    /// <param name="now">The time of this computer.</param>
    public async Task CheckAsync(DateTime now, CancellationToken stop)
    {
        var current = config();
        var settings = current.Backups;
        if (!settings.On) { (_seen, State) = (null, new(null, 0, null, false)); return; }
        if (_seen != settings) { (_seen, _tried, _told) = (settings, default, default); Look(settings); }

        var planned = now.Date + TimeOnly.ParseExact(settings.At, "HH:mm", CultureInfo.InvariantCulture).ToTimeSpan();
        if (planned > now) planned = planned.AddDays(-1);
        if (_newest >= planned || now - _tried < AfterProblem) return;
        _tried = now;
        Look(settings); // perhaps the disk was connected again
        if (_newest >= planned) return;
        State = State with { IsBusy = true };
        try
        {
            var (skipped, size) = await MakeAsync(current, settings, now, stop);
            foreach (var text in skipped.Take(10)) events.Warn(Source, "Left out " + text);
            if (skipped.Count > 10) events.Warn(Source, $"Left out {skipped.Count - 10} more files.");
            events.Info(Source, $"Made the daily backup of {DiskWatch.Size(size)}.");
            Look(settings);
        }
        catch (Exception e) when (e is ConfigException or IOException or UnauthorizedAccessException)
        {
            State = State with { Problem = e.Message, IsBusy = false };
            // Tried again every hour, but told once a day.
            if (_told != planned) events.Error(Source, "The daily backup was not made: " + e.Message);
            _told = planned;
        }
        finally { State = State with { IsBusy = false }; }
    }

    private async Task<(IReadOnlyList<string> Skipped, long Size)> MakeAsync(ServerConfig current, BackupConfig settings, DateTime now, CancellationToken stop)
    {
        var folder = FolderOf(settings);
        if (settings.Folder == "") ConfigBackup.MakePrivate(folder);
        // Never made here: the place of a disk that is not connected would then fill the disk of the system.
        else if (!Directory.Exists(folder)) throw new ConfigException($"The folder {folder} does not exist. Is the disk connected?");
        var password = secrets[Secrets.Backup];
        if (password == "") throw new ConfigException("There is no password. Choose one under Daily Backup.");

        foreach (var unfinished in Directory.GetFiles(folder, Prefix + "*" + Extension + ".new")) File.Delete(unfinished);
        var size = await Task.Run(() => Backup.SizeOf(locations, current, settings.WithSites), stop);
        // After the first time it is known how much smaller the files become.
        if (State.Bytes > 0) size = Math.Min(size, State.Bytes + State.Bytes / 5);
        var (here, there) = (look(locations.Data), look(folder));
        CheckRoom(here, here == there ? size * 2 : size, locations.Data);
        CheckRoom(there, here == there ? size * 2 : size, folder);

        var path = Path.Combine(folder, Prefix + now.ToString(TimeFormat, CultureInfo.InvariantCulture) + Extension);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            IReadOnlyList<string> skipped;
            long written;
            await using (var to = new FileStream(path + ".new", options))
            {
                skipped = await Backup.MakeAsync(locations, current, password, to, stop, settings.WithSites);
                to.Flush(flushToDisk: true);
                written = to.Length;
            }
            // The final name only appears when everything is there.
            File.Move(path + ".new", path, overwrite: true);
            foreach (var (old, _) in Made(folder).Skip(settings.Keep)) File.Delete(old);
            return (skipped, written);
        }
        finally { File.Delete(path + ".new"); }
    }

    private static void CheckRoom((long Free, long Total)? disk, long size, string folder)
    {
        if (disk is { Total: > 0 } d && d.Free - size < Math.Min(d.Total / 20, 1_000_000_000))
            throw new ConfigException($"There is not enough room on the disk with {folder}. The backup can need {DiskWatch.Size(size)}, and {DiskWatch.Size(d.Free)} is free.");
    }

    /// <summary>Newest first, and only what this computer made by itself.</summary>
    private static List<(string Path, DateTime Time)> Made(string folder) => !Directory.Exists(folder) ? [] : [.. Directory.GetFiles(folder, Prefix + "*" + Extension)
        .Select(f => (Path: f, IsOurs: DateTime.TryParseExact(Path.GetFileName(f)[Prefix.Length..^Extension.Length], TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time), Time: time))
        .Where(f => f.IsOurs).Select(f => (f.Path, f.Time)).OrderByDescending(f => f.Time)];

    /// <summary>Not at every check, because that would keep an external disk awake.</summary>
    private void Look(BackupConfig settings)
    {
        try
        {
            var newest = Made(FolderOf(settings)).FirstOrDefault();
            _newest = newest.Path is null ? null : newest.Time;
            State = new(_newest is { } time ? new DateTimeOffset(time) : null, newest.Path is null ? 0 : new FileInfo(newest.Path).Length, null, false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _newest = null; State = new(null, 0, e.Message, false); }
    }
}
