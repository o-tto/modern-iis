using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

internal static class Read
{
    public static int Number(TextBox box) => string.IsNullOrWhiteSpace(box.Text) ? 0 : int.TryParse(box.Text, out var value) ? value : throw new ConfigException($"'{box.Text}' is not a whole number.");
    public static TextBox Box(int value, double width = 80) => new() { Text = value.ToString(), Width = width };
    public static TextBox Lines(IEnumerable<string> lines, string example, double height = 80) => new() { Text = string.Join('\n', lines), AcceptsReturn = true, Height = height, PlaceholderText = example };
    public static string Text(TextBox box) => box.Text?.Trim() ?? "";
}

/// <summary>A list with Add, Edit and Remove. Every change is saved at once, as with the bindings.</summary>
internal abstract class ListDialog<TItem, TRow> : Dialog where TItem : class where TRow : class
{
    private readonly ObservableCollection<TRow> _rows = [];
    private List<TItem> _items;
    private readonly DataGrid _list;

    protected ListDialog(string title, double width, string help, string explanation, IEnumerable<TItem> items, params (string, string, double)[] columns) : base(title, width, canCancel: false, ok: "Close", help: help)
    {
        _items = [.. items];
        _list = Ui.List(columns);
        _list.ItemsSource = _rows;
        _list.Height = 180;
        _list.BorderThickness = new Thickness(1);
        var add = Ui.DialogButton("Add...", () => _ = Editor(null, item => SaveAllAsync([.. _items, item])).ShowDialog<bool?>(this));
        var edit = Ui.DialogButton("Edit...", () => { if (Selected is { } old) _ = Editor(old, item => SaveAllAsync([.. _items.Select(i => i == old ? item : i)])).ShowDialog<bool?>(this); });
        var remove = Ui.DialogButton("Remove", () => { if (Selected is { } old) _ = RemoveAsync(old); });
        void Update() => edit.IsEnabled = remove.IsEnabled = _list.SelectedItem is not null;
        _list.SelectionChanged += (_, _) => Update();
        var buttons = Ui.Column(6, add, edit, remove);
        foreach (var button in buttons.Children) button.HorizontalAlignment = HorizontalAlignment.Stretch;
        buttons.Margin = new Thickness(10, 0, 0, 0);
        List = Ui.Column(8, Ui.Text(explanation), new Grid { ColumnDefinitions = new("*,Auto"), Children = { _list, buttons.At(0, 1) } });
        Update();
    }

    protected StackPanel List { get; }
    protected IReadOnlyList<TItem> Items => _items;
    protected abstract TRow Row(TItem item);
    protected abstract Dialog Editor(TItem? item, Func<TItem, Task> save);
    protected abstract Task SaveListAsync(IReadOnlyList<TItem> items);

    protected void Fill() { _rows.Clear(); foreach (var item in _items) _rows.Add(Row(item)); }
    private TItem? Selected => _list.SelectedIndex is >= 0 and var i && _list.SelectedItem is TRow row && _rows.IndexOf(row) is >= 0 and var at ? _items[at] : null;

    private async Task RemoveAsync(TItem old)
    {
        try { await SaveAllAsync([.. _items.Where(i => i != old)]); }
        catch (ControlException e) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
    }

    private async Task SaveAllAsync(List<TItem> items) { await SaveListAsync(items); _items = items; Fill(); }
}

// ---- Sign-in ----

internal sealed record UserRow(string Name);

internal sealed class SignInDialog : ListDialog<SiteUser, UserRow>
{
    private readonly ControlClient _control;
    private SiteConfig _site;
    private readonly (CheckBox Box, string Name)[] _providers;
    private readonly TextBox _people, _open;

    public SignInDialog(ControlClient control, SiteConfig site, ProviderConfig providers) : base("Sign-in", 520, "sign-in", "Users who can open this website with a name and a password. Without users and accounts, everybody can open it.", site.SignIn.Users, ("User name", "Name", 0))
    {
        (_control, _site) = (control, site);
        _providers = [.. new[] { ("Google", "google"), ("Microsoft", "microsoft"), ("GitHub", "github") }.Select(p => (new CheckBox { Content = p.Item1, IsChecked = site.SignIn.Providers.Contains(p.Item2), IsEnabled = providers.ClientIdOf(p.Item2) != "" || site.SignIn.Providers.Contains(p.Item2) }, p.Item2))];
        _people = Read.Lines(site.SignIn.People, "jan@example.com");
        _open = Read.Lines(site.SignIn.OpenPaths, "/health", 50);
        Fill();
        SetBody(Ui.Column(12, List,
            Ui.Field("Sign in with an account of:", Ui.Row([.. _providers.Select(p => p.Box)]), "sign-in#accounts", "First set these up on the server page, with Sign-in Providers."),
            Ui.Field("People who may sign in with such an account, one per line:", _people, "sign-in#people", "E-mail addresses, *@example.com for everybody there, or GitHub user names."),
            Ui.Field("Paths that stay open for everybody (optional):", _open, "sign-in#open", "Such as /health, or an address that another program visits.")));
    }

    protected override UserRow Row(SiteUser item) => new(item.Name);
    protected override Dialog Editor(SiteUser? item, Func<SiteUser, Task> save) => new SiteUserDialog(item, save);
    protected override Task SaveListAsync(IReadOnlyList<SiteUser> items) => StoreAsync(_site.SignIn with { Users = items });

    protected override Task SaveAsync()
    {
        var next = _site.SignIn with { Providers = [.. _providers.Where(p => p.Box.IsChecked == true).Select(p => p.Name)], People = [.. ReverseProxyDialog.Lines(_people).Distinct()], OpenPaths = [.. ReverseProxyDialog.Lines(_open).Distinct()] };
        var same = next.Providers.SequenceEqual(_site.SignIn.Providers) && next.People.SequenceEqual(_site.SignIn.People) && next.OpenPaths.SequenceEqual(_site.SignIn.OpenPaths);
        return same ? Task.CompletedTask : StoreAsync(next);
    }

    private async Task StoreAsync(SignInConfig next) { var changed = _site with { SignIn = next }; await _control.UpdateSiteAsync(changed); _site = changed; }
}

internal sealed class SiteUserDialog : Dialog
{
    private readonly TextBox _name, _password = new() { PasswordChar = '*' }, _again = new() { PasswordChar = '*' };
    private readonly SiteUser? _old;
    private readonly Func<SiteUser, Task> _save;

    public SiteUserDialog(SiteUser? old, Func<SiteUser, Task> save) : base(old is null ? "Add User" : "Edit User", 380, help: "sign-in#users")
    {
        (_old, _save) = (old, save);
        _name = new() { Text = old?.Name };
        SetBody(Ui.Column(10, Ui.Field("User name:", _name, "sign-in#users"),
            Ui.Field("Password:", _password, "sign-in#users", old is null ? "At least 8 characters. It is not kept in a readable way, so nobody can look it up later." : "Leave this empty to keep the password as it is."), Ui.Labeled("Password again:", _again)));
        Opened += (_, _) => _name.Focus();
    }

    protected override Task SaveAsync()
    {
        var password = _password.Text ?? "";
        if (password != (_again.Text ?? "")) throw new ConfigException("The two passwords are not the same.");
        if (password == "" && _old is not null) return _save(_old with { Name = Read.Text(_name) });
        if (password.Length < 8) throw new ConfigException("Choose a password of at least 8 characters.");
        return _save(new(Read.Text(_name), Passwords.Hash(password)));
    }
}

// ---- Redirects ----

internal sealed record RedirectRow(string From, string To, string Kind);

internal sealed class RedirectsDialog : ListDialog<RedirectRule, RedirectRow>
{
    private readonly ControlClient _control;
    private SiteConfig _site;

    public RedirectsDialog(ControlClient control, SiteConfig site) : base("Redirects", 620, "redirects", "Sends visitors to another address, for example after a page was renamed. Changes are saved at once.", site.Redirects, ("From", "From", 210), ("To", "To", 0), ("Kind", "Kind", 85))
    { (_control, _site) = (control, site); Fill(); SetBody(List); }

    protected override RedirectRow Row(RedirectRule r) => new((r.Host == "" ? "" : r.Host) + (r.Path == "" ? r.Host == "" ? "Whole website" : "" : r.Path), r.To, r.Permanent ? "Permanent" : "Temporary");
    protected override Dialog Editor(RedirectRule? item, Func<RedirectRule, Task> save) => new RedirectDialog(item, save);
    protected override async Task SaveListAsync(IReadOnlyList<RedirectRule> items) { var changed = _site with { Redirects = items }; await _control.UpdateSiteAsync(changed); _site = changed; }
}

internal sealed class RedirectDialog : Dialog
{
    private readonly TextBox _host, _path, _to;
    private readonly CheckBox _keep, _permanent;
    private readonly Func<RedirectRule, Task> _save;

    public RedirectDialog(RedirectRule? old, Func<RedirectRule, Task> save) : base(old is null ? "Add Redirect" : "Edit Redirect", 460, help: "redirects")
    {
        _save = save;
        _path = new() { Text = old?.Path, PlaceholderText = "/old" };
        _host = new() { Text = old?.Host, PlaceholderText = "example.com" };
        _to = new() { Text = old?.To, PlaceholderText = "https://www.example.com" };
        _keep = new() { Content = "Keep the rest of the address", IsChecked = old?.KeepRest ?? true };
        _permanent = new() { Content = "Permanent", IsChecked = old?.Permanent == true };
        SetBody(Ui.Column(10,
            Ui.Field("Path (optional):", _path, "redirects#path", "Such as /old, with everything below it. Leave it empty for the whole website."),
            Ui.Field("Only for this host name (optional):", _host, "redirects#host", "Useful to send example.com to www.example.com. Both names need a binding."),
            Ui.Field("Send visitors to:", _to, "redirects#to", "A full address with http or https, or a path on this website such as /new."),
            Ui.Option(_keep, "redirects#rest", "On: /old/page goes to /new/page. Off: everything goes to exactly the address above."),
            Ui.Option(_permanent, "redirects#permanent", "Browsers and search engines remember it, also after you remove it. Turn this on when you are sure.")));
        Opened += (_, _) => _path.Focus();
    }

    protected override Task SaveAsync() => _save(new() { Path = Read.Text(_path).TrimEnd('/'), Host = Read.Text(_host).ToLowerInvariant(), To = Read.Text(_to), KeepRest = _keep.IsChecked == true, Permanent = _permanent.IsChecked == true });
}

// ---- One dialog each ----

internal sealed class LimitsDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _upload, _connections, _speed, _requests, _visitor;
    private readonly CheckBox _attackers;

    public LimitsDialog(ControlClient control, SiteConfig site) : base("Limits", 480, help: "limits")
    {
        (_control, _site) = (control, site);
        var l = site.Limits;
        (_upload, _connections, _speed, _requests) = (Read.Box(l.UploadMegabytes), Read.Box(l.Connections), Read.Box(l.KilobytesPerSecond), Read.Box(l.RequestsPerMinute));
        _visitor = Read.Box(l.ConnectionsPerVisitor);
        _attackers = new() { Content = "Shut out attackers", IsChecked = l.BlockAttackers };
        SetBody(Ui.Column(12, Ui.Text("A limit of 0 means that there is no limit."),
            PoolSettingsDialog.Limit("Largest upload (MB)", _upload, "limits#upload", "Bigger requests are refused before the app gets them."),
            PoolSettingsDialog.Limit("Requests per minute for one visitor", _requests, "limits#requests", "One page can be many requests. For a website that people visit, use at least 300."),
            PoolSettingsDialog.Limit("At the same moment for one visitor", _visitor, "limits#visitor", "Keeps one visitor from taking all places. 100 is enough for any page."),
            PoolSettingsDialog.Limit("Requests at the same moment", _connections, "limits#connections", "For all visitors together. The rest gets \"Service Unavailable\"."),
            PoolSettingsDialog.Limit("Speed for all visitors (KB per second)", _speed, "limits#speed", "Keeps large downloads from filling your internet connection."),
            Ui.Option(_attackers, "limits#attackers", "An address that keeps looking for weak spots, or guessing passwords, cannot visit this website for an hour.")));
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { Limits = new() { UploadMegabytes = Read.Number(_upload), Connections = Read.Number(_connections), KilobytesPerSecond = Read.Number(_speed), RequestsPerMinute = Read.Number(_requests), ConnectionsPerVisitor = Read.Number(_visitor), BlockAttackers = _attackers.IsChecked == true } });
}

internal sealed class StaticFilesDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _start, _types;
    private readonly CheckBox _browse;

    public StaticFilesDialog(ControlClient control, SiteConfig site) : base("Static Files", 460, help: "static-files")
    {
        (_control, _site) = (control, site);
        _start = new() { Text = site.Files.StartPage, Width = 220 };
        _browse = new() { Content = "Show the contents of folders", IsChecked = site.Files.Browse };
        _types = Read.Lines(site.Files.Types.Select(t => $"{t.Key} {t.Value}"), ".glb model/gltf-binary");
        SetBody(Ui.Column(12,
            Ui.Field("Start page:", _start, "static-files#start", "The file that a visitor gets for a folder, normally index.html."),
            Ui.Option(_browse, "static-files#browse", "For a folder without a start page, visitors see a list of its files. Everybody can then find every file."),
            Ui.Field("Extra file types (MIME), one per line:", _types, "static-files#types", "Files of an unknown type are not sent. Enter the extension and its type, such as .glb model/gltf-binary.")));
    }

    protected override Task SaveAsync()
    {
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ReverseProxyDialog.Lines(_types))
        {
            var parts = line.Split((char[])[' ', '\t', '='], 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2) throw new ConfigException($"'{line}' is not in the form .glb model/gltf-binary.");
            if (!types.TryAdd("." + parts[0].TrimStart('.').ToLowerInvariant(), parts[1])) throw new ConfigException($"'{parts[0]}' is listed twice.");
        }
        return _control.UpdateSiteAsync(_site with { Files = new() { StartPage = Read.Text(_start), Browse = _browse.IsChecked == true, Types = types } });
    }
}

internal sealed class ErrorPagesDialog : Dialog
{
    private static readonly (int Status, string Text)[] Kinds = [(404, "Not Found"), (403, "Forbidden"), (429, "Too Many Requests"), (502, "Bad Gateway"), (503, "Service Unavailable"), (504, "Gateway Timeout")];
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly FileField[] _files;

    public ErrorPagesDialog(ControlClient control, SiteConfig site) : base("Error Pages", 500, help: "error-pages")
    {
        (_control, _site) = (control, site);
        _files = [.. Kinds.Select(k => new FileField(site.ErrorPages.GetValueOrDefault(k.Status, ""), control.Remote is null, "Select an HTML file", "*.html", "*.htm"))];
        var body = Ui.Column(8, Ui.Text("Shows your own page instead of the plain one of the server. " + (control.Remote is null ? "Choose an HTML file for each error, or leave it empty." : "Enter the path of an HTML file on the server for each error, or leave it empty.")));
        for (var i = 0; i < Kinds.Length; i++) body.Children.Add(Ui.Field($"{Kinds[i].Status} {Kinds[i].Text}:", _files[i], "error-pages#page"));
        body.Children.Add(Ui.Note("The page must be complete by itself: a picture or style sheet of a website that does not work cannot be shown either."));
        SetBody(body);
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { ErrorPages = Kinds.Select((k, i) => (k.Status, _files[i].Value)).Where(p => p.Value != "").ToDictionary(p => p.Status, p => p.Value) });
}

internal sealed class MaintenanceDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly CheckBox _on;
    private readonly TextBox _message;

    public MaintenanceDialog(ControlClient control, SiteConfig site) : base("Maintenance Page", 460, help: "error-pages#maintenance")
    {
        (_control, _site) = (control, site);
        _on = new() { Content = "Show the maintenance page", IsChecked = site.Maintenance.On };
        _message = new() { Text = site.Maintenance.Message, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 70 };
        SetBody(Ui.Column(12, Ui.Option(_on, "error-pages#maintenance", "Visitors see the message below instead of the website. On this computer itself you still see the website, so that you can look whether it works."),
            Ui.Field("Message:", _message, "error-pages#maintenance")));
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { Maintenance = new() { On = _on.IsChecked == true, Message = Read.Text(_message) } });
}

internal sealed class RecyclingDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly PoolConfig _pool;
    private readonly TextBox _health, _memory, _time, _idle;

    public RecyclingDialog(ControlClient control, PoolConfig pool) : base("Recycling - " + pool.Name, 500, help: "application-pools#recycling")
    {
        (_control, _pool) = (control, pool);
        (_memory, _idle) = (Read.Box(pool.MaxMemoryMegabytes), Read.Box(pool.IdleMinutes));
        _time = new() { Text = pool.RecycleAt, Width = 80, PlaceholderText = "03:00" };
        _health = new() { Text = pool.HealthPath, Width = 220, PlaceholderText = "/health" };
        SetBody(Ui.Column(12, Ui.Text("When the app gets a new process by itself. Visitors do not notice it. Leave a field empty or at 0 when you do not need it."),
            PoolSettingsDialog.Limit("Memory limit (MB)", _memory, "application-pools#memory", "Recycles an app that uses more than this."),
            PoolSettingsDialog.Limit("Every day at", _time, "application-pools#time", "A time such as 03:00, for an app that gets slower after some days."),
            PoolSettingsDialog.Limit("Sleep after (minutes without visitors)", _idle, "application-pools#sleep", "Stops the app to save memory. The next visitor starts it again, and waits a few seconds for that."),
            Ui.Field("Health check:", _health, "application-pools#health", "An address of the app that is asked every 30 seconds. After three wrong answers the app is recycled.")));
    }

    protected override Task SaveAsync() => _control.UpdatePoolAsync(_pool with { MaxMemoryMegabytes = Read.Number(_memory), IdleMinutes = Read.Number(_idle), RecycleAt = Read.Text(_time), HealthPath = Read.Text(_health) });
}

/// <summary>A file on this computer.</summary>
internal sealed class FileField : Grid
{
    private readonly TextBox _path;

    /// <param name="browse">False for a file on another server, which can only be typed.</param>
    public FileField(string path, bool browse, string title, params string[] patterns)
    {
        ColumnDefinitions = new("*,Auto");
        _path = new() { Text = path };
        var button = Ui.DialogButton("...", () => _ = BrowseAsync(title, patterns));
        button.MinWidth = 28;
        button.Margin = new Thickness(5, 0, 0, 0);
        button.IsVisible = browse;
        Children.Add(_path);
        Children.Add(button.At(0, 1));
    }

    public string Value => Read.Text(_path);

    private async Task BrowseAsync(string title, string[] patterns)
    {
        var files = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFilePickerAsync(new() { Title = title, FileTypeFilter = [new(title) { Patterns = patterns }, FilePickerFileTypes.All] });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) _path.Text = path;
    }
}

// ---- Copies ----

internal sealed class CopySiteDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly SiteConfig _site;
    private readonly bool _test;
    private readonly TextBox _name, _branch;
    private readonly PathField _path = new("", remote: null); // on another server this kind of website is not copied
    private readonly BindingFields _binding;
    public SaveResult? Result { get; private set; }

    public CopySiteDialog(ControlClient control, ServerState state, SiteConfig site, bool test) : base(test ? "Add Test Version" : "Copy Website", 480, help: test ? "github#test" : "websites#copy")
    {
        (_control, _state, _site, _test) = (control, state, site, test);
        _name = new() { Text = site.Name + (test ? " test" : " copy"), Width = 260 };
        _branch = new() { Text = site.Deployment?.Branch, Width = 260, PlaceholderText = "default branch" };
        _binding = new(control, state, new BindingConfig { Port = Enumerable.Range(8080, 200).First(p => state.Sites.All(s => s.Config.Bindings.All(b => b.Port != p))) });
        var body = Ui.Column(12, Ui.Text(test ? "Runs another branch of the same repository at its own address, next to the website itself. When it is good, you put it in use with one click."
            : "Makes a second website with the same settings. It has its own address, its own process and its own files."), Ui.Field("Site name:", _name, "websites#name"));
        if (site.Deployment is not null) body.Children.Add(Ui.Field("Branch:", _branch, "github#branch", test ? "The branch with the new version, such as develop." : null));
        else if (site.Type != SiteType.Proxy) body.Children.Add(Ui.Field("Folder for the copy:", _path, "websites#copy", "An empty or new folder gets a copy of the files. A folder that already holds a website is used as it is."));
        body.Children.Add(_binding);
        SetBody(body);
    }

    protected override async Task SaveAsync()
    {
        var name = Read.Text(_name);
        if (_site.Type != SiteType.Proxy && _site.Deployment is null)
        {
            if (!Path.IsPathFullyQualified(_path.Value)) throw new ConfigException("Choose the folder for the copy.");
            if (SiteFiles.IsInside(_path.Value, _site.PhysicalPath)) throw new ConfigException("Choose a folder outside the one of the website itself.");
            try
            {
                Directory.CreateDirectory(_path.Value);
                if (!Directory.EnumerateFileSystemEntries(_path.Value).Any()) await Task.Run(() => SiteFiles.Copy(_site.PhysicalPath, _path.Value));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ConfigException("The files were not copied: " + e.Message); }
            await _path.OfferAccessAsync(_control, PoolConfig.NameFor(name, _state.Pools.Select(p => p.Config.Name)));
        }
        Result = await _control.CopySiteAsync(_site.Id, new(name, await _binding.ReadAsync(), _path.Value, Read.Text(_branch), _test));
    }
}

/// <summary>Files that come from a folder or a zip file on this computer. The user of the manager does this, and not the server.</summary>
internal static class SiteFiles
{
    public static bool IsInside(string folder, string parent) => (Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    /// <summary>Puts a folder or zip file in a folder. A zip file with one folder in it is the content of that folder.</summary>
    public static void Place(string source, string to)
    {
        if (Directory.Exists(source)) { Copy(source, to); return; }
        var temporary = Directory.CreateTempSubdirectory("modern-iis-").FullName;
        try
        {
            System.IO.Compression.ZipFile.ExtractToDirectory(source, temporary);
            var root = temporary;
            while (Directory.GetFiles(root).Length == 0 && Directory.GetDirectories(root) is [var only] && Path.GetFileName(only) != "wwwroot") root = only;
            Copy(root, to);
        }
        finally { Directory.Delete(temporary, recursive: true); }
    }

    /// <summary>Replaces the files of a site. Files that are only in the site stay, because they can be the data of the app.</summary>
    public static async Task UpdateAsync(ControlClient control, SiteState site, PoolState pool, string source)
    {
        if (Directory.Exists(source) && (IsInside(source, site.Config.PhysicalPath) || IsInside(site.Config.PhysicalPath, source))) throw new ConfigException("This is the folder of the website itself.");
        var name = pool.Config.Name;
        var ran = pool.State is not (RunState.Stopped or RunState.Failed);
        if (ran)
        {
            await control.PoolActionAsync(name, "stop"); // a running app locks its files on Windows
            for (var i = 0; i < 300 && (await control.GetStateAsync()).Pools.First(p => p.Config.Name == name).State != RunState.Stopped; i++) await Task.Delay(200);
        }
        try { await Task.Run(() => Place(source, site.Config.PhysicalPath)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { throw new ConfigException("Not all files were replaced: " + e.Message); }
        finally { if (ran) await control.PoolActionAsync(name, "start"); }
    }
}

// ---- Checks ----

/// <summary>What was looked at, with the problems first.</summary>
internal sealed class CheckDialog : Dialog
{
    public CheckDialog(string title, string good, IEnumerable<CheckItem> found, string help, string? action = null, Func<Task>? run = null) : base(title, 560, canCancel: false, ok: "Close", help: help)
    {
        var items = found.OrderByDescending(i => i.Level).ToList();
        var list = Ui.Column(0);
        foreach (var item in items)
        {
            var (sign, color) = item.Level switch { CheckLevel.Problem => ("✕", "#C42B1C"), CheckLevel.Warning => ("!", "#9A6700"), _ => ("✓", "#237023") };
            var mark = Ui.Text(sign, 14, bold: true, color: color);
            mark.VerticalAlignment = VerticalAlignment.Top;
            Control heading = item.Help == "" ? Ui.Text(item.Title, bold: true) : Ui.Row(Ui.Text(item.Title, bold: true), Help.Icon(item.Help));
            list.Children.Add(new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 6), Child = new Grid { ColumnDefinitions = new("22,*"), Children = { mark, Ui.Column(1, heading, Ui.Text(item.Text)).At(0, 1) } } });
        }
        var count = items.Count(i => i.Level == CheckLevel.Problem);
        var body = Ui.Column(8, Ui.Text(count > 0 ? $"{count} problem{(count == 1 ? "" : "s")} found. Start at the top." : items.Any(i => i.Level == CheckLevel.Warning) ? "Nothing is broken, but look at the points with a !." : good, bold: true),
            new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(1, 1, 1, 0), Background = Look.Brush("#FFFFFF"), Child = list });
        if (action is not null)
        {
            Button? button = null;
            button = Ui.DialogButton(action, () => _ = RunAsync());
            button.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Add(button);
            async Task RunAsync()
            {
                button!.IsEnabled = false;
                try { await run!(); await MessageDialog.ShowAsync(this, title, "Done."); }
                catch (ControlException e) { await MessageDialog.ShowAsync(this, title, e.Message); button.IsEnabled = true; }
            }
        }
        SetBody(body);
    }
}

internal sealed class QrDialog : Dialog
{
    public QrDialog(string name, IReadOnlyList<Uri> addresses) : base("QR Code - " + name, 360, canCancel: false, ok: "Close", help: "websites#qr")
    {
        var choice = new ComboBox { ItemsSource = addresses, SelectedIndex = 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var image = new Image { Width = 260, Height = 260, HorizontalAlignment = HorizontalAlignment.Center };
        void Show() => image.Source = Picture((Uri)choice.SelectedItem!);
        choice.SelectionChanged += (_, _) => Show();
        Show();
        SetBody(Ui.Column(10, Ui.Text("Point the camera of a phone at this picture to open the website. The phone must be able to reach this address."), choice, image));
    }

    internal static Avalonia.Media.Imaging.Bitmap Picture(Uri address)
    {
        using var maker = new QRCoder.QRCodeGenerator();
        using var data = maker.CreateQrCode(address.ToString(), QRCoder.QRCodeGenerator.ECCLevel.M);
        return new(new MemoryStream(new QRCoder.PngByteQRCode(data).GetGraphic(8)));
    }

    /// <summary>A phone cannot use "localhost", so a site without a name gets the address of this computer in the network.</summary>
    public static IReadOnlyList<Uri> AddressesOf(SiteConfig site, string? shared, RemoteServer? server)
    {
        if (server is not null) return [.. (shared is null ? [] : new[] { new Uri(shared) }).Concat(site.Bindings.Select(b => Ui.Address(b, server))).Distinct()];
        var own = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Count > 0).SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))?.ToString();
        return [.. (shared is null ? [] : new[] { new Uri(shared) }).Concat(site.Bindings.Select(b => b is { Host: "", Address: "*" } && own is not null ? new UriBuilder(b.Protocol, own, b.Port).Uri : Ui.Address(b))).Distinct()];
    }
}
