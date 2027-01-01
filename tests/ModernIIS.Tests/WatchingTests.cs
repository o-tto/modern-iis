using System.Net;
using ModernIIS.Karen;
using Microsoft.Extensions.Logging.Abstractions;

namespace ModernIIS.Tests;

/// <summary>What the server tells by itself when nobody looks.</summary>
public sealed class WatchingTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("watching-").FullName;
    private readonly Locations _locations;
    private readonly EventLog _events;
    private readonly List<string> _log = [];
    private readonly Secrets _secrets;
    private ServerConfig _config = new();

    public WatchingTests()
    {
        _locations = Locations.At(_data);
        _events = new(NullLogger<EventLog>.Instance, _locations);
        _events.Added += e => { lock (_log) _log.Add($"{e.Level} {e.Source}: {e.Message}"); };
        _secrets = new(_locations.Secrets);
    }
    public void Dispose() => Directory.Delete(_data, recursive: true);

    /// <summary>The internet, as the test wants it.</summary>
    private sealed class Answers(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            try { return Task.FromResult(answer(request)); } catch (Exception e) { return Task.FromException<HttpResponseMessage>(e); }
        }
    }

    [Fact]
    public async Task An_address_is_reported_once_when_it_stops_and_once_when_it_is_back()
    {
        var status = HttpStatusCode.NotFound;
        var watch = new AddressWatch(_events, () => ["http://other/"], new(new Answers(_ => status == 0 ? throw new HttpRequestException("no route") : new(status))));
        await watch.CheckAsync(default);
        Assert.Null(watch.Describe().Single().Problem); // a server that works
        status = HttpStatusCode.BadGateway;
        await watch.CheckAsync(default);
        await watch.CheckAsync(default);
        Assert.Empty(_log);
        Assert.Contains("502", watch.Describe().Single().Problem);
        status = 0;
        for (var i = 0; i < 5; i++) await watch.CheckAsync(default);
        Assert.Contains("no route", Assert.Single(_log));
        Assert.StartsWith("Error Watch (http://other/)", _log[0]);
        status = HttpStatusCode.OK;
        for (var i = 0; i < 3; i++) await watch.CheckAsync(default);
        Assert.Contains("answers again", Assert.Single(_log.Skip(1)));
    }

    [Fact]
    public void A_full_disk_is_reported_once_a_day_and_once_per_disk()
    {
        var free = 900_000_000L;
        var disks = new DiskWatch(_events, () => ["/a", "/b", "/gone"], f => f == "/gone" ? null : (free, 100_000_000_000));
        var now = DateTimeOffset.Now;
        disks.Check(now);
        disks.Check(now.AddHours(23));
        Assert.StartsWith("Error Disk", Assert.Single(_log));
        disks.Check(now.AddHours(25));
        Assert.Equal(2, _log.Count);
        free = 5_100_000_000; // hardly better
        disks.Check(now.AddHours(26));
        Assert.Equal(2, _log.Count);
        free = 50_000_000_000;
        disks.Check(now.AddHours(27));
        disks.Check(now.AddHours(28));
        Assert.Contains("enough room", Assert.Single(_log.Skip(2)));
        Assert.True(DiskWatch.Look(_data) is { Total: > 0, Free: > 0 });
    }

    [Fact]
    public async Task A_new_version_is_told_once_and_only_when_the_message_arrives()
    {
        var file = Path.Combine(_data, "told.txt");
        var (works, sent, asked) = (false, new List<string>(), 0);
        HttpResponseMessage Newest(HttpRequestMessage request)
        {
            asked++;
            Assert.Equal(Release.Latest, request.RequestUri!.ToString());
            return new(HttpStatusCode.OK) { Content = new StringContent($$"""{ "tag_name": "v9.1.0", "assets": [{ "name": "{{Release.FileName}}", "size": 5, "browser_download_url": "https://github.com/x", "digest": "sha256:{{new string('a', 64)}}" }] }""") };
        }
        VersionWatch Watch() => new(_events, new(new Answers(Newest)), file, (subject, _) => { if (!works) throw new ConfigException("no mail"); sent.Add(subject); return Task.CompletedTask; });
        var (watch, now) = (Watch(), DateTimeOffset.Now.AddMinutes(5));
        await Assert.ThrowsAsync<ConfigException>(() => watch.CheckAsync(now, new(0, 7, 0), default));
        works = true;
        await watch.CheckAsync(now.AddHours(2), new(0, 7, 0), default);
        Assert.Equal(1, asked); // once a day
        await watch.CheckAsync(now.AddHours(25), new(0, 7, 0), default);
        await watch.CheckAsync(now.AddHours(50), new(0, 7, 0), default);
        await Watch().CheckAsync(now.AddHours(75), new(0, 7, 0), default); // after a restart
        Assert.Contains("9.1.0", Assert.Single(sent));
        File.Delete(file);
        await Watch().CheckAsync(now, new(9, 1, 0), default); // it has this one already
        Assert.Single(sent);
    }

    [Fact]
    public async Task Messages_wait_until_there_is_a_connection()
    {
        var (online, received) = (false, new List<string>());
        var notifier = new Notifier(_events, () => new() { PushAddress = "https://push.example/x" }, _secrets, new(new Answers(r =>
        {
            if (!online) throw new HttpRequestException("offline");
            received.Add(r.Content!.ReadAsStringAsync().Result);
            return new(HttpStatusCode.OK);
        })));
        // As if it happened a while ago, because messages of a few seconds are taken together.
        void Hear(string level, string source, string text) => notifier.Hear(new(DateTimeOffset.Now.AddMinutes(-1), level, source, text));
        Hear("Error", "Disk", "full");
        Hear("Information", "Watch (http://other/)", "back");
        Hear("Information", "Karen", "nothing special");
        await notifier.SendWaitingAsync();
        Assert.Empty(received);
        Assert.StartsWith("Warning Notifications", Assert.Single(_log));
        online = true;
        await notifier.SendWaitingAsync();
        Assert.Empty(received); // not at once, because then it would try every few seconds
        notifier.Retry();
        await notifier.SendWaitingAsync();
        var text = Assert.Single(received);
        Assert.Contains("full", text);
        Assert.Contains("back", text);
        Assert.DoesNotContain("special", text);
        notifier.Retry();
        await notifier.SendWaitingAsync();
        Assert.Single(received);
    }

    private DailyBackup NewBackup(Func<string, (long, long)?>? look = null) => new(_events, _locations, () => _config, _secrets, look ?? DiskWatch.Look);

    [Fact]
    public async Task A_backup_is_made_every_day_and_the_oldest_are_removed()
    {
        var (site, target) = (Directory.CreateDirectory(Path.Combine(_data, "site")).FullName, Directory.CreateDirectory(Path.Combine(_data, "disk")).FullName);
        File.WriteAllText(Path.Combine(site, "index.html"), "inhoud");
        _config = new()
        {
            Sites = [new() { Id = 1, Name = "Site", PhysicalPath = site, ApplicationPool = "Site", Type = SiteType.Static, Bindings = [new() { Port = 80 }] }], ApplicationPools = [new() { Name = "Site" }],
            Backups = new() { On = true, At = "02:00", Keep = 2, Folder = target },
        };
        _secrets.Set(Secrets.Backup, "een lang wachtwoord");
        // Somebody else's files stay, also those that look like ours.
        var others = new[] { "holiday.jpg", $"modern-iis-{Environment.MachineName}-old.backup", "modern-iis-other-2020-01-01-0200.backup" }.Select(n => Path.Combine(target, n)).ToList();
        others.ForEach(f => File.WriteAllText(f, "x"));
        string[] Made() => [.. Directory.GetFiles(target).Except(others).Select(f => Path.GetFileName(f)[^22..^7]).Order()];

        var backup = NewBackup();
        var day = new DateTime(2026, 5, 1, 15, 0, 0);
        await backup.CheckAsync(day, default); // the first one at once
        Assert.Equal(["2026-05-01-1500"], Made());
        await backup.CheckAsync(day.AddHours(5), default);
        await backup.CheckAsync(day.Date.AddDays(1).AddHours(1), default);
        Assert.Single(Made());
        await backup.CheckAsync(day.Date.AddDays(1).AddHours(2), default);
        // After a restart, and with a day that was missed.
        backup = NewBackup();
        await backup.CheckAsync(day.Date.AddDays(1).AddHours(4), default);
        Assert.Equal(["2026-05-01-1500", "2026-05-02-0200"], Made());
        await backup.CheckAsync(day.Date.AddDays(4).AddHours(1), default);
        Assert.Equal(["2026-05-02-0200", "2026-05-05-0100"], Made());
        Assert.All(others, f => Assert.True(File.Exists(f)));
        Assert.True(backup.State is { Problem: null, IsBusy: false, Bytes: > 0 });
        Assert.DoesNotContain(_log, l => !l.StartsWith("Information", StringComparison.Ordinal));

        // It is a real backup. The folder for backups does not exist on the new computer.
        var made = Directory.GetFiles(target).Except(others).Order().Last();
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(made));
        var copy = File.ReadAllBytes(made);
        Directory.Delete(site, recursive: true);
        Directory.Delete(target, recursive: true);
        var second = Locations.At(Directory.CreateDirectory(Path.Combine(_data, "second")).FullName);
        Directory.CreateDirectory(second.Certificates);
        var restored = await Backup.RestoreAsync(second, "een lang wachtwoord", new MemoryStream(copy), (_, _) => { }, default);
        Assert.Equal("inhoud", File.ReadAllText(Path.Combine(restored.Sites.Single().PhysicalPath, "index.html")));
        Assert.True(restored.Backups is { On: true, Folder: "" });
    }

    [Fact]
    public async Task A_backup_that_fails_is_told_once_a_day_and_leaves_nothing_behind()
    {
        var target = Path.Combine(_data, "usb");
        _config = new() { Backups = new() { On = true, Folder = target } };
        _secrets.Set(Secrets.Backup, "een lang wachtwoord");
        var now = new DateTime(2026, 5, 1, 3, 0, 0);
        var backup = NewBackup();
        await backup.CheckAsync(now, default);
        await backup.CheckAsync(now.AddHours(2), default);
        Assert.Contains("Is the disk connected?", Assert.Single(_log));
        Assert.False(Directory.Exists(target));
        await backup.CheckAsync(now.AddDays(1), default);
        Assert.Equal(2, _log.Count);
        Assert.NotNull(backup.State.Problem);
        // The disk is back: at the next try, and not tomorrow.
        Directory.CreateDirectory(target);
        await backup.CheckAsync(now.AddDays(1).AddHours(1), default);
        Assert.Single(Directory.GetFiles(target));
        Assert.Null(backup.State.Problem);

        var full = NewBackup(_ => (1_200_000_000 / 1000, 100_000_000_000));
        await full.CheckAsync(now.AddDays(5), default);
        Assert.Contains("not enough room", _log[^1]);
        Assert.Single(Directory.GetFiles(target));
        Assert.Empty(Directory.GetFiles(_data, "*.tmp"));
    }

    [Theory]
    [InlineData("2 uur", "", 7, "must look like")]
    [InlineData("02:00", "backups", 7, "full path")]
    [InlineData("02:00", "", 0, "between 1 and 365")]
    [InlineData("02:00", "inside", 7, "inside the folder")]
    [InlineData("02:00", "beside", 7, null)]
    public void Settings_of_the_daily_backup_are_checked(string at, string folder, int keep, string? error)
    {
        var site = Path.Combine(_data, "site");
        folder = folder switch { "inside" => Path.Combine(site, "deep"), "beside" => site + "-backups", _ => folder };
        var config = new ServerConfig
        {
            Sites = [new() { Id = 1, Name = "Site", PhysicalPath = site, ApplicationPool = "Site", Type = SiteType.Static, Bindings = [new() { Port = 80 }] }], ApplicationPools = [new() { Name = "Site" }],
            Backups = new() { On = true, At = at, Folder = folder, Keep = keep }, WatchedAddresses = ["https://www.example.com/health"],
        };
        var errors = ConfigValidator.Validate(config);
        if (error is null) Assert.Empty(errors); else Assert.Contains(error, Assert.Single(errors));
        Assert.Contains("not an address to watch", Assert.Single(ConfigValidator.Validate(new() { WatchedAddresses = ["example.com"] })));
    }
}
