using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>Watching, checking, copying and sharing sites, and the settings of the server.</summary>
public sealed partial class MainWindow
{
    private sealed record RequestRow(string Time, string Address, string Method, string Page, int Status, string Duration, string Size, bool Slow, RequestEntry Entry);
    private sealed record PageRow(string Path, string Requests, string Errors, string Average, string Slowest);
    private sealed record ErrorRow(string Count, string Last, string First, string Text);
    private sealed record TaskRow(string Name, string Site, string Task, string When, string LastRun, string Result);

    private static readonly (string Name, string Value)[] SafeHeaders =
        [("X-Content-Type-Options", "nosniff"), ("Referrer-Policy", "strict-origin-when-cross-origin"), ("X-Frame-Options", "SAMEORIGIN"), ("Strict-Transport-Security", "max-age=31536000")];

    private RequestEntry[] _requests = [];
    private PageStatistics[] _slowest = [];
    private ErrorGroup[] _errors = [];
    private LoadCharts? _load;
    private string _shareShown = "";

    private async Task LoadToolsAsync()
    {
        var (page, site) = (_location.Page, CurrentSite);
        var pool = PoolOf(site)?.Config.Name;
        _requests = page == "requests" && site is not null ? await _control.GetRequestsAsync(site.Config.Id) : [];
        _slowest = page == "slowest" && site is not null ? await _control.GetPagesAsync(site.Config.Id) : [];
        _errors = page == "errors" && pool is not null ? await _control.GetErrorsAsync(pool) : [];
        if (_load is { } charts && pool is not null) charts.Show(await _control.GetLoadAsync(pool));
    }

    private Control? ToolPage()
    {
        _load = null;
        switch (_location.Page)
        {
            case "requests":
                _list = List(row => _ = MessageDialog.ShowAsync(this, "Request", Details(((RequestRow)row).Entry)), ("Time", "Time", 70), ("Visitor", "Address", 100), ("Method", "Method", 58), ("Address", "Page", 0), ("Status", "Status", 50), ("Duration", "Duration", 65), ("Size", "Size", 62));
                // Failed is red, wrong is yellow and slow is blue. The rows are used again for other data, so every one is set.
                _list.LoadingRow += (_, e) => e.Row.Background = e.Row.DataContext is not RequestRow r ? Brushes.Transparent : r.Status >= 500 ? Failed : r.Status >= 400 ? Wrong : r.Slow ? Slow : Brushes.Transparent;
                return _list;
            case "slowest": return _list = List(null, ("Page", "Path", 0), ("Requests", "Requests", 85), ("Errors", "Errors", 75), ("Average", "Average", 95), ("Slowest", "Slowest", 95));
            case "errors": return _list = List(row => _ = MessageDialog.ShowAsync(this, "Error", ((ErrorRow)row).Text), ("Count", "Count", 60), ("Last time", "Last", 130), ("First time", "First", 130), ("Message", "Text", 0));
            case "load": return _load = new LoadCharts();
            case "tasks": return _list = List(row => _ = RunAsync(() => EditTaskAsync(((TaskRow)row).Name)), ("Name", "Name", 100), ("Website", "Site", 85), ("Task", "Task", 110), ("When", "When", 90), ("Last run", "LastRun", 95), ("Result", "Result", 0));
            default: return null;
        }
    }

    private static readonly IBrush Failed = Look.Brush("#FBD5D5"), Wrong = Look.Brush("#FFF3C4"), Slow = Look.Brush("#DCEBFA");

    private System.Collections.IList? ToolRows() => _location.Page switch
    {
        "requests" => _requests.OrderByDescending(r => r.Time).Select(r => new RequestRow(r.Time.ToLocalTime().ToString("HH:mm:ss"), r.Address, r.Method, r.Host + r.Path, r.Status, Duration(r.Milliseconds), Size(r.Bytes), r.Milliseconds >= 1000 && !r.StaysOpen, r)).ToList(),
        "slowest" => _slowest.Select(p => new PageRow(p.Path, p.Requests.ToString("N0"), p.Errors.ToString("N0"), Duration(p.Average), Duration(p.Slowest))).ToList(),
        "errors" => _errors.Select(e => new ErrorRow(e.Count.ToString("N0"), Moment(e.Last), Moment(e.First), e.Text)).ToList(),
        "tasks" => _state!.Tasks.Select(t => new TaskRow(t.Config.Name, _state.Sites.FirstOrDefault(s => s.Config.Id == t.Config.SiteId)?.Config.Name ?? "", t.Config.Command != "" ? t.Config.Command : "Visit " + t.Config.Path,
            !t.Config.Enabled ? "Disabled" : t.Config.EveryMinutes > 0 ? $"Every {t.Config.EveryMinutes} min" : "Daily at " + t.Config.At, t.LastRun is { } last ? last.ToLocalTime().ToString("MM-dd HH:mm") : "", t.IsBusy ? "Running..." : t.Result is null ? "" : (t.Failed ? "Failed: " : "") + t.Result)).ToList(),
        _ => null,
    };

    private static string Moment(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
    private static string Duration(double ms) => ms >= 1000 ? $"{ms / 1000:N1} s" : $"{ms:N0} ms";
    private static string Size(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024:N1} MB" : bytes >= 1024 ? $"{bytes / 1024.0:N0} KB" : $"{bytes} B";
    private static string Details(RequestEntry r) => $"{r.Method} {r.Host}{r.Path}\n\nTime: {Moment(r.Time)}\nVisitor: {r.Address}{(r.User == "" ? "" : $" ({r.User})")}\nStatus: {r.Status}\nDuration: {Duration(r.Milliseconds)}{(r.StaysOpen ? " (the connection stayed open)" : "")}\nSize: {Size(r.Bytes)}{(r.Agent == "" ? "" : $"\nBrowser: {r.Agent}")}{(r.Referer == "" ? "" : $"\nCame from: {r.Referer}")}";

    // ---- Site ----

    private IEnumerable<Feature> MoreSiteFeatures(SiteConfig site)
    {
        yield return new("Sign-in", "users", null, s => new SignInDialog(_control, s, _state!.Settings.SignInProviders));
        yield return new("Redirects", "redirects", null, s => new RedirectsDialog(_control, s));
        yield return new("Limits", "limits", null, s => new LimitsDialog(_control, s));
        if (site.Type == SiteType.Static) yield return new("Static Files", "files", null, s => new StaticFilesDialog(_control, s));
        yield return new("Error Pages", "errorpages", null, s => new ErrorPagesDialog(_control, s));
        yield return new("Maintenance Page", "maintenance", null, s => new MaintenanceDialog(_control, s));
        if (site.Type != SiteType.Proxy) yield return new("Recycling", "recycling", null, s => new RecyclingDialog(_control, PoolOf(CurrentSite)!.Config));
    }

    private IEnumerable<Feature> WatchFeatures(SiteConfig site)
    {
        yield return new("Requests", "requests", _location with { Page = "requests" });
        yield return new("Slowest Pages", "slowest", _location with { Page = "slowest" });
        if (site.Type == SiteType.Proxy) yield break;
        yield return new("Errors", "errors", _location with { Page = "errors" });
        yield return new("Performance", "load", _location with { Page = "load" });
    }

    private IEnumerable<ActionLink> ToolLinks(SiteState site)
    {
        var config = site.Config;
        yield return ActionLink.Header("Check Website");
        yield return new("Why Doesn't It Work?", "check", async () => await ShowCheckAsync("Check Website - " + config.Name, "Everything looks good.", "troubleshooting", _control.CheckSiteAsync(config.Id)), Tip: "Looks at the ports, the app, the domain name, the certificate and the firewall.");
        yield return new("Security Check", "restrict", () => SecurityAsync(config), Tip: "Looks at what makes this website easy to attack.");
        yield return new("Open the Firewall", "unlock", async () =>
        {
            if (!await MessageDialog.AskAsync(this, "Open the Firewall", config.HomeOnly ? "Computers in the home network can then reach this website, and others cannot. Continue?" : _server.Remote is null && OperatingSystem.IsWindows() ? "Other computers can then reach all websites on this server. Continue?" : "Other computers can then reach the ports of this website. Continue?")) return;
            await _control.OpenFirewallAsync(config.Id);
            await MessageDialog.ShowAsync(this, "Open the Firewall", config.HomeOnly ? "The firewall of the server now lets the home network in." : "The firewall of the server now lets visitors in.");
        }, Tip: "Lets visitors on other computers in.");
        yield return ActionLink.Header("Share and Copy");
        var share = _state!.Shares.FirstOrDefault(s => s.SiteId == config.Id);
        if (share is null) yield return new("Share for an Hour...", "share", () => ShareAsync(config), site.State == RunState.Started, "Gives this website a temporary address on the internet.");
        else yield return new("Stop Sharing", "share", () => _control.StopSharingAsync(config.Id), Tip: share.Address);
        yield return new("QR Code...", "qr", () => new QrDialog(config.Name, QrDialog.AddressesOf(config, share?.Address, _server.Remote)).ShowDialog<bool?>(this), Tip: "Opens this website on a phone.");
        var hasFolder = config.Type != SiteType.Proxy && config.Deployment is null;
        if (_server.Remote is null || !hasFolder) yield return new("Copy Website...", "files", () => CopyAsync(config, test: false), Tip: "Makes a second website with the same settings and files.");
        if (config.Deployment is not null && config.TestOf is null) yield return new("Add Test Version...", "deploy", () => CopyAsync(config, test: true), Tip: "Runs another branch at its own address, next to this website.");
        if (config.TestOf is not null)
            yield return new("Put Test Version in Use", "start", async () =>
            {
                var real = _state.Sites.FirstOrDefault(s => s.Config.Id == config.TestOf)?.Config.Name;
                if (await MessageDialog.AskAsync(this, "Put Test Version in Use", $"Visitors of '{real}' get this version from now on, and the version they have now becomes the test version. Each website keeps its own data. Both are built again, and you can put it back in the same way. Continue?")) await _control.SwapTestAsync(config.Id);
            }, site.State == RunState.Started, "The two websites change branches.");
        if (_server.Remote is null && hasFolder) yield return new("Update from Zip File...", "folder", () => UpdateFromZipAsync(site), Tip: "Replaces the files of this website. You can also drop a folder or zip file on this window.");
    }

    private async Task ShowCheckAsync(string title, string good, string help, Task<CheckItem[]> check, string? action = null, Func<Task>? run = null)
    {
        _status.Text = "Checking...";
        await new CheckDialog(title, good, await check, help, action, run).ShowDialog<bool?>(this);
    }

    private async Task SecurityAsync(SiteConfig config)
    {
        var found = await _control.CheckSecurityAsync(config.Id);
        var missing = SafeHeaders.Where(h => found.Any(i => i.Title == h.Name && i.Level != CheckLevel.Good)).ToList();
        var (l, safe) = (config.Limits, SafeSettings.LimitsFor(config.Type));
        var open = !l.BlockAttackers || l.RequestsPerMinute == 0 || l.ConnectionsPerVisitor == 0;
        await ShowCheckAsync("Security Check - " + config.Name, "No weak spots were found by this check.", "security#check", Task.FromResult(found), missing.Count == 0 && !open ? null : "Use Safe Settings", () =>
        {
            // The headers that every new website gets are only added when the app does not send them. The others are chosen here.
            var standard = SafeSettings.HeadersFor(config.Type);
            var own = config.ResponseHeaders.Concat(missing.Where(h => !standard.ContainsKey(h.Name)).Select(h => KeyValuePair.Create(h.Name, h.Value))).DistinctBy(h => h.Key, StringComparer.OrdinalIgnoreCase).ToDictionary();
            return _control.UpdateSiteAsync(config with { SafeHeaders = true, ResponseHeaders = own, Limits = l with { BlockAttackers = true, RequestsPerMinute = l.RequestsPerMinute > 0 ? l.RequestsPerMinute : safe.RequestsPerMinute, ConnectionsPerVisitor = l.ConnectionsPerVisitor > 0 ? l.ConnectionsPerVisitor : safe.ConnectionsPerVisitor } });
        });
    }

    private async Task ShareAsync(SiteConfig config)
    {
        if (!await MessageDialog.AskAsync(this, "Share for an Hour", $"'{config.Name}' gets a temporary address on the internet, for everybody who knows it. All its traffic goes through the free service localhost.run, which can read it. After an hour it stops by itself. Continue?")) return;
        _shareShown = "";
        await _control.ShareAsync(config.Id);
    }

    /// <summary>The address comes a few seconds later, so it is shown when it is there.</summary>
    private string? ShareText(SiteState site)
    {
        if (_state?.Shares.FirstOrDefault(s => s.SiteId == site.Config.Id) is not { } share) return null;
        if (share.Problem is { } problem) return "Sharing does not work: " + problem;
        if (share.Address is not { } address) return "Making a temporary address...";
        if (_shareShown != address) { _shareShown = address; _ = Clipboard?.SetTextAsync(address); }
        return $"Shared until {share.Until.ToLocalTime():HH:mm} at {address} (copied)";
    }

    private async Task CopyAsync(SiteConfig config, bool test)
    {
        var dialog = new CopySiteDialog(_control, _state!, config, test);
        if (await dialog.ShowDialog<bool?>(this) != true) return;
        await RefreshAsync();
        Go(new("site", dialog.Result!.SiteId));
        await WarnAsync(dialog.Result);
    }

    // ---- Files that are dropped on the window ----

    private void AcceptFiles()
    {
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, (_, e) => e.DragEffects = e.DataTransfer.Contains(DataFormat.File) && _state is not null ? DragDropEffects.Copy : DragDropEffects.None);
        DragDrop.AddDropHandler(this, (_, e) => { if (e.DataTransfer.TryGetFiles() is { Length: > 0 } files && files[0].TryGetLocalPath() is { } path) _ = RunAsync(() => DropAsync(path)); });
    }

    private async Task DropAsync(string source)
    {
        if (_state is null) return;
        try
        {
            if (_server.Remote is { } remote) throw new ConfigException($"Files can only be dropped on a server on this computer. Copy them to {remote.Address.Title} yourself, or let it get the website from GitHub.");
            if (!Directory.Exists(source) && !source.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) throw new ConfigException("Drop a folder or a zip file with a website.");
            if (CurrentSite is { Config: { Type: not SiteType.Proxy, Deployment: null } } site) await UpdateFilesAsync(site, source);
            else await AddDroppedAsync(source);
        }
        catch (Exception e) when (e is ControlException or ConfigException) { await MessageDialog.ShowAsync(this, "Website Files", e.Message); }
        await RefreshAsync();
    }

    private async Task AddDroppedAsync(string source)
    {
        if (!Directory.Exists(source))
        {
            var chosen = await StorageProvider.OpenFolderPickerAsync(new() { Title = "Choose the folder for the files of the new website" });
            if (chosen.Count == 0 || chosen[0].TryGetLocalPath() is not { } parent) return;
            var target = Path.Combine(parent, Path.GetFileNameWithoutExtension(source));
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) throw new ConfigException($"{target} already has files in it. Choose another folder.");
            _status.Text = "Unpacking...";
            try { await Task.Run(() => SiteFiles.Place(source, target)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { throw new ConfigException("The file was not unpacked: " + e.Message); }
            source = target;
        }
        await AddSiteAsync(source);
    }

    private async Task UpdateFromZipAsync(SiteState site)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Select the new version of the website", FileTypeFilter = [new("Zip files") { Patterns = ["*.zip"] }] });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) await UpdateFilesAsync(site, path);
    }

    private async Task UpdateFilesAsync(SiteState site, string source)
    {
        if (!await MessageDialog.AskAsync(this, "Update Website", $"Replace the files of '{site.Config.Name}' with those in {Path.GetFileName(source)}? Files that are only in the website stay, such as a database. Files with the same name are replaced and cannot be put back. Visitors wait for a moment.")) return;
        _status.Text = "Replacing the files...";
        await SiteFiles.UpdateAsync(_control, site, PoolOf(site)!, source);
    }

    // ---- Server ----

    private IEnumerable<ActionLink> ServerSettingLinks()
    {
        yield return new("Notifications...", "mail", () => new NotificationsDialog(_control, _state!).ShowDialog<bool?>(this), Tip: "E-mail or a message on your phone when something is wrong.");
        yield return new("Watch Addresses...", "check", () => new WatchDialog(_control, _state!).ShowDialog<bool?>(this), Tip: "Tells you when a website, or another server, no longer answers.");
        yield return new("Sign-in Providers...", "users", () => new SignInProvidersDialog(_control, _state!).ShowDialog<bool?>(this), Tip: "For websites where people sign in with Google, Microsoft or GitHub.");
        yield return new("Dynamic DNS...", "globe", () => new DynamicDnsDialog(_control, _state!).ShowDialog<bool?>(this), Tip: "Keeps your domain name leading to this server when your internet address changes.");
        yield return new("Status Page...", "load", () => new StatusPageDialog(_control, _state!).ShowDialog<bool?>(this), Tip: "One page for your phone that shows whether everything works.");
        yield return ActionLink.Header("Backup");
        yield return new("Daily Backup...", "recycling", () => new DailyBackupDialog(_control, _state!).ShowDialog<bool?>(this), Tip: "Makes a backup by itself every day, and keeps the last few.");
        yield return new("Back Up Server...", "files", BackupAsync, Tip: "Puts all settings, certificates and websites in one file.");
        yield return new("Restore Backup...", "history", RestoreBackupAsync, Tip: "Also moves everything from another computer to this one.");
    }

    private async Task BackupAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new() { Title = "Back Up Server", SuggestedFileName = $"modern-iis-{DateTime.Now:yyyy-MM-dd}.backup" });
        if (file is not null && await new BackupDialog(_control, file, restore: false).ShowDialog<bool?>(this) == true)
            await MessageDialog.ShowAsync(this, "Back Up Server", "The backup is ready. Keep a copy on another computer or disk, and keep the password somewhere else.");
    }

    private async Task RestoreBackupAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Select a backup of Modern IIS", FileTypeFilter = [new("Backups") { Patterns = ["*.backup"] }, FilePickerFileTypes.All] });
        if (files.Count == 0 || !await MessageDialog.AskAsync(this, "Restore Backup", "This replaces all websites and settings of this server with those in the backup. Websites that are not in the backup are removed from the server; their files stay. Continue?")) return;
        if (await new BackupDialog(_control, files[0], restore: true).ShowDialog<bool?>(this) == true) await MessageDialog.ShowAsync(this, "Restore Backup", "The backup was restored.");
    }

    private IEnumerable<ActionLink> TaskLinks(string? selected)
    {
        yield return new("Add Task...", "add", () => EditTaskAsync(null), _state!.Sites.Count > 0);
        if (_state.Tasks.FirstOrDefault(t => t.Config.Name == selected) is not { } task) yield break;
        yield return ActionLink.Header("Task");
        yield return new("Run Now", "start", () => _control.RunTaskAsync(task.Config.Name), !task.IsBusy);
        yield return new("Edit...", "settings", () => EditTaskAsync(task.Config.Name));
        yield return new("View Result", "console", () => MessageDialog.ShowAsync(this, task.Config.Name, task.Result!), !string.IsNullOrEmpty(task.Result));
        yield return new("Remove", "remove", async () =>
        {
            if (await MessageDialog.AskAsync(this, "Confirm Remove", $"Are you sure you want to remove the task '{task.Config.Name}'?")) await _control.UpdateTasksAsync([.. _state.Tasks.Select(t => t.Config).Where(t => t.Name != task.Config.Name)]);
        });
    }

    private async Task EditTaskAsync(string? name)
    {
        var all = _state!.Tasks.Select(t => t.Config).ToList();
        var old = all.FirstOrDefault(t => t.Name == name);
        await new TaskDialog(old, _state.Sites.Select(s => s.Config), task => _control.UpdateTasksAsync(old is null ? [.. all, task] : [.. all.Select(t => t == old ? task : t)])).ShowDialog<bool?>(this);
        await RefreshAsync();
    }
}

/// <summary>Processor and memory of one app in the last hour.</summary>
internal sealed class LoadCharts : UserControl
{
    private readonly Chart _cpu = new("Processor", "#8A5AB8", n => n.ToString("N0") + "%", 10), _memory = new("Memory", "#C2701E", n => n.ToString("N0") + " MB", 50);
    private readonly TextBlock _empty = Ui.Text("", color: "#555555");

    public LoadCharts() => Content = Ui.Column(12, _empty, _cpu, _memory);

    public void Show(LoadPoint[] points)
    {
        _empty.Text = points.Length == 0 ? "Nothing was measured yet. The first values come a few seconds after the app starts." : "The last hour, measured every 5 seconds.";
        if (points.Length == 0) return;
        // A moment at which the app did not run is a gap.
        const int step = 5;
        var values = new LoadPoint?[(int)Math.Round((points[^1].Time - points[0].Time).TotalSeconds / step) + 1];
        foreach (var p in points) values[(int)Math.Round((p.Time - points[0].Time).TotalSeconds / step)] = p;
        _cpu.Show([.. values.Select(p => p?.Cpu)], points[0].Time, step, points[^1].Cpu);
        _memory.Show([.. values.Select(p => p?.Memory / 1024.0 / 1024)], points[0].Time, step, points[^1].Memory / 1024.0 / 1024);
    }
}
