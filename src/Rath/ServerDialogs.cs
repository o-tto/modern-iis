using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

// The settings of the server as a whole. Passwords and keys can be set here, but never read back.

internal sealed class NotificationsDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly TextBox _to, _from, _server, _port, _user, _password, _push;
    private readonly CheckBox _versions;

    public NotificationsDialog(ControlClient control, ServerState state) : base("Notifications", 500, help: "notifications")
    {
        (_control, _state) = (control, state);
        var n = state.Settings.Notifications;
        _to = new() { Text = n.MailTo, PlaceholderText = "you@example.com" };
        _from = new() { Text = n.MailFrom, PlaceholderText = "server@example.com" };
        _server = new() { Text = n.MailServer, PlaceholderText = "smtp.example.com", Width = 300 };
        _port = Read.Box(n.MailPort, 70);
        _user = new() { Text = n.MailUser, Width = 210 };
        _password = new() { PasswordChar = '*', Width = 210, PlaceholderText = state.Secrets.Contains("mail") ? "is set" : "" };
        _push = new() { Text = n.PushAddress, PlaceholderText = "https://ntfy.sh/a-name-nobody-guesses" };
        _versions = new() { Content = "Tell me about new versions of Modern IIS", IsChecked = n.NewVersions };
        Buttons.Children.Insert(0, Ui.DialogButton("Send Test", () => _ = TestAsync()));
        SetBody(Ui.Column(12, Ui.Text("Tells you when a website stops, an update or backup fails, a certificate cannot be renewed or the disk is almost full."),
            Ui.Field("Send e-mail to (optional):", _to, "notifications#mail", "Leave this empty when you do not want e-mail."),
            Ui.Field("From:", _from, "notifications#mail", "Usually the address that belongs to the user name below."),
            Ui.Column(3, Ui.Row(Ui.Field("Mail server:", _server, "notifications#mail"), Ui.Field("Port:", _port, "notifications#mail")), Ui.Note("Your e-mail provider calls this the SMTP server. The port is usually 587.")),
            Ui.Column(3, Ui.Row(Ui.Field("User name:", _user, "notifications#mail"), Ui.Field("Password:", _password, "notifications#mail")), Ui.Note("Leave the password empty to keep the one that is set.")),
            Ui.Field("Send messages to this address (optional):", _push, "notifications#phone", "For a phone: install the app ntfy, and enter https://ntfy.sh/ with a name that nobody can guess."),
            Ui.Option(_versions, "notifications#versions", "The server then asks GitHub once a day. It installs nothing by itself.")));
    }

    protected override async Task SaveAsync()
    {
        await _control.UpdateSettingsAsync(_state.Settings with { Notifications = new() { MailTo = Read.Text(_to), MailFrom = Read.Text(_from), MailServer = Read.Text(_server), MailPort = Read.Number(_port), MailUser = Read.Text(_user), PushAddress = Read.Text(_push), NewVersions = _versions.IsChecked == true } });
        if (!string.IsNullOrEmpty(_password.Text)) await _control.SetSecretAsync("mail", _password.Text);
    }

    private async Task TestAsync()
    {
        try { await SaveAsync(); await _control.TestNotificationAsync(); await MessageDialog.ShowAsync(this, Title!, "The test was sent. Look whether it arrives."); }
        catch (Exception e) when (e is ControlException or ConfigException) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
    }
}

internal sealed class SignInProvidersDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly TextBox _tenant;
    private readonly (string Name, TextBox Id, TextBox Secret)[] _fields;

    public SignInProvidersDialog(ControlClient control, ServerState state) : base("Sign-in Providers", 520, help: "sign-in#providers")
    {
        (_control, _state) = (control, state);
        var p = state.Settings.SignInProviders;
        _fields = [.. ConfigValidator.Providers.Select(n => (n, new TextBox { Text = p.ClientIdOf(n) }, new TextBox { PasswordChar = '*', PlaceholderText = state.Secrets.Contains(n) ? "is set" : "" }))];
        _tenant = new() { Text = p.MicrosoftTenant };
        var body = Ui.Column(10, Ui.Text("Lets visitors sign in with an account that they already have. Register this server with the provider first; the help shows how. You only need the ones that you want to use."));
        foreach (var (name, id, secret) in _fields)
        {
            var title = name switch { "google" => "Google", "microsoft" => "Microsoft", _ => "GitHub" };
            var grid = new Grid { ColumnDefinitions = new("*,8,*"), Children = { Ui.Field($"{title} client ID:", id, "sign-in#providers"), Ui.Field("Client secret:", secret, "sign-in#providers").At(0, 2) } };
            body.Children.Add(grid);
            if (name == "microsoft") body.Children.Add(Ui.Field("Microsoft tenant ID:", _tenant, "sign-in#tenant", "The ID of your organisation, or consumers for personal Microsoft accounts."));
        }
        body.Children.Add(Ui.Note("The provider asks for a redirect address. That is the address of your website with /.modern-iis/callback/google, /microsoft or /github behind it."));
        SetBody(body);
    }

    protected override async Task SaveAsync()
    {
        string Id(string name) => Read.Text(_fields.First(f => f.Name == name).Id);
        await _control.UpdateSettingsAsync(_state.Settings with { SignInProviders = new() { GoogleClientId = Id("google"), MicrosoftClientId = Id("microsoft"), GitHubClientId = Id("github"), MicrosoftTenant = Read.Text(_tenant) is { Length: > 0 } t ? t : "consumers" } });
        foreach (var (name, id, secret) in _fields)
            if (Read.Text(id) == "" && _state.Secrets.Contains(name)) await _control.SetSecretAsync(name, "");
            else if (!string.IsNullOrWhiteSpace(secret.Text)) await _control.SetSecretAsync(name, secret.Text.Trim());
    }
}

internal sealed class DynamicDnsDialog : Dialog
{
    private static readonly (string Name, string Address)[] Known =
    [
        ("Another provider", ""), ("DuckDNS", "https://www.duckdns.org/update?domains={host}&token={token}&ip={ip}"),
        ("Dynu", "https://api.dynu.com/nic/update?hostname={host}&myip={ip}&password={token}"),
    ];
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly TextBox _address, _hosts, _token;

    public DynamicDnsDialog(ControlClient control, ServerState state) : base("Dynamic DNS", 520, help: "dynamic-dns")
    {
        (_control, _state) = (control, state);
        var d = state.Settings.DynamicDns;
        _address = new() { Text = d.UpdateAddress, PlaceholderText = "https://..." };
        _hosts = Read.Lines(d.Hosts, "myserver.duckdns.org", 50);
        _token = new() { PasswordChar = '*', PlaceholderText = state.Secrets.Contains("dns") ? "is set" : "" };
        var provider = new ComboBox { ItemsSource = Known.Select(k => k.Name).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(Known, k => k.Address != "" && k.Address == d.UpdateAddress)), Width = 220 };
        provider.SelectionChanged += (_, _) => { if (Known[provider.SelectedIndex].Address is { Length: > 0 } known) _address.Text = known; };
        SetBody(Ui.Column(12, Ui.Text("For a connection at home, where the provider sometimes changes the internet address. The server looks every 5 minutes and tells your domain provider the new address."),
            Ui.Field("Provider:", provider, "dynamic-dns#provider"),
            Ui.Field("Address to report to:", _address, "dynamic-dns#address", "The server fills in {host}, {ip} and {token}."),
            Ui.Field("Domain names, one per line:", _hosts, "dynamic-dns#hosts"),
            Ui.Field("Token or password:", _token, "dynamic-dns#token", "From the website of the provider. Leave it empty to keep the one that is set."),
            Ui.Text(state.Dns.Problem is { } problem ? problem : state.Dns.Address is { } now ? $"The names lead to {now} since {state.Dns.Updated?.ToLocalTime():yyyy-MM-dd HH:mm}." : d.IsOn ? "Not reported yet." : "", color: state.Dns.Problem is null ? "#555555" : "#A80000")));
    }

    protected override async Task SaveAsync()
    {
        // The token first, so that it is there when the first report goes out.
        if (!string.IsNullOrWhiteSpace(_token.Text)) await _control.SetSecretAsync("dns", _token.Text.Trim());
        await _control.UpdateSettingsAsync(_state.Settings with { DynamicDns = new() { UpdateAddress = Read.Text(_address), Hosts = [.. ReverseProxyDialog.Lines(_hosts).Select(h => h.ToLowerInvariant()).Distinct()] } });
    }
}

internal sealed class StatusPageDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly CheckBox _on;
    private readonly TextBox _port;

    public StatusPageDialog(ControlClient control, ServerState state) : base("Status Page", 480, help: "status-page")
    {
        (_control, _state) = (control, state);
        var s = state.Settings.StatusPage;
        _on = new() { Content = "Make a status page", IsChecked = s.On };
        _port = Read.Box(s.Port);
        var body = Ui.Column(12, Ui.Option(_on, "status-page", "One page that shows whether every website works, for example on your phone. Nothing can be changed there."), Ui.Field("Port:", _port, "status-page#port", "A port that no website uses. The firewall and the router must let it through."));
        if (state.StatusPath != "" && QrDialog.AddressesOf(new() { Name = "", PhysicalPath = "", ApplicationPool = "", Bindings = [new() { Port = s.Port }] }, null, control.Remote) is [var root, ..])
        {
            var address = new Uri(root, state.StatusPath);
            body.Children.Add(Ui.Field("Address:", new TextBox { Text = address.ToString(), IsReadOnly = true }, "status-page#address", "Only people who know this address can see the page, so do not share it with everybody."));
            body.Children.Add(new Image { Source = QrDialog.Picture(address), Width = 200, Height = 200, HorizontalAlignment = HorizontalAlignment.Center });
        }
        else if (!s.On) body.Children.Add(Ui.Note("Choose OK and open this window again to see the address."));
        SetBody(body);
    }

    protected override Task SaveAsync() => _control.UpdateSettingsAsync(_state.Settings with { StatusPage = new() { On = _on.IsChecked == true, Port = Read.Number(_port) } });
}

/// <summary>Shows how the addresses are doing now, and changes the list.</summary>
internal sealed class WatchDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly TextBox _addresses;

    public WatchDialog(ControlClient control, ServerState state) : base("Watch Addresses", 540, help: "watch")
    {
        (_control, _state) = (control, state);
        _addresses = Read.Lines(state.Settings.WatchedAddresses, "https://www.example.com", 90);
        var body = Ui.Column(12, Ui.Text("A server that is cut off cannot tell you that itself. Let this server visit the websites of another server every minute, and the other server those of this one."),
            Ui.Field("Addresses, one per line:", _addresses, "watch#addresses", "Three wrong answers in a row send a notification, and so does the first good one after that."));
        foreach (var w in state.Watched)
            body.Children.Add(Ui.Text(w.Address + ": " + (w.Checked is not { } time ? "not visited yet" : (w.Problem ?? "answers") + $" ({time.ToLocalTime():HH:mm:ss})"), color: w.Problem is null ? "#555555" : "#A80000"));
        if (!state.Settings.Notifications.IsOn) body.Children.Add(Ui.Note("Notifications are off, so a problem is only written to the event log. Turn them on under Notifications."));
        SetBody(body);
    }

    protected override Task SaveAsync() => _control.UpdateSettingsAsync(_state.Settings with { WatchedAddresses = [.. ReverseProxyDialog.Lines(_addresses).Distinct()] });
}

internal sealed class DailyBackupDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly CheckBox _on, _sites;
    private readonly TextBox _at, _keep, _folder;
    private readonly TextBox _password, _again = new() { PasswordChar = '*' };

    public DailyBackupDialog(ControlClient control, ServerState state) : base("Daily Backup", 500, help: "backup#daily")
    {
        (_control, _state) = (control, state);
        var (b, now) = (state.Settings.Backups, state.Backup);
        _on = new() { Content = "Make a backup every day", IsChecked = b.On };
        _at = new() { Text = b.At, Width = 80 };
        _keep = Read.Box(b.Keep, 60);
        _folder = new() { Text = b.Folder, PlaceholderText = "the folder backups of the server" };
        _sites = new() { Content = "With the files of the websites", IsChecked = b.WithSites };
        _password = new() { PasswordChar = '*', PlaceholderText = state.Secrets.Contains("backup") ? "is set" : "" };
        var body = Ui.Column(12, Ui.Option(_on, "backup#daily", "The first one is made at once, so that you can see whether it works."),
            Ui.Row(Ui.Field("At:", _at, "backup#daily"), Ui.Field("Keep the last:", _keep, "backup#daily")),
            Ui.Field("Folder on the server (optional):", _folder, "backup#folder", "Best on another disk. A backup on the same disk is lost together with it."),
            Ui.Option(_sites, "backup#sites", "Turn this off when they are very large and you copy them in another way."),
            Ui.Field("Password:", _password, "backup#password", "At least 8 characters. Without it nobody can open the backups, so also keep it somewhere else. Leave it empty to keep the one that is set."),
            Ui.Labeled("Password again:", _again));
        var text = now.IsBusy ? "A backup is being made now." : now.Problem ?? (now.Last is { } last ? $"The last one is from {last.ToLocalTime():yyyy-MM-dd HH:mm} and is {Math.Max(1, now.Bytes / 1024 / 1024):N0} MB." : b.On ? "No backup was made yet." : "");
        if (text != "") body.Children.Add(Ui.Text(text, color: now.Problem is null || now.IsBusy ? "#555555" : "#A80000"));
        SetBody(body);
    }

    protected override async Task SaveAsync()
    {
        var password = _password.Text ?? "";
        if (password != (_again.Text ?? "")) throw new ConfigException("The two passwords are not the same.");
        // First, so that it is there when the first backup starts.
        if (password != "") await _control.SetSecretAsync("backup", password);
        await _control.UpdateSettingsAsync(_state.Settings with { Backups = new() { On = _on.IsChecked == true, At = Read.Text(_at), Keep = Read.Number(_keep), Folder = Read.Text(_folder), WithSites = _sites.IsChecked == true } });
    }
}

internal sealed class TaskDialog : Dialog
{
    private sealed record Choice(int Id, string Name) { public override string ToString() => Name; }
    private readonly TaskConfig? _old;
    private readonly Func<TaskConfig, Task> _save;
    private readonly TextBox _name, _what, _at, _every;
    private readonly ComboBox _site, _kind, _when;
    private readonly CheckBox _enabled;

    public TaskDialog(TaskConfig? old, IEnumerable<SiteConfig> sites, Func<TaskConfig, Task> save) : base(old is null ? "Add Task" : "Edit Task", 480, help: "tasks")
    {
        (_old, _save) = (old, save);
        _name = new() { Text = old?.Name, Width = 260 };
        var choices = sites.Select(s => new Choice(s.Id, s.Name)).ToList();
        _site = new() { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(c => c.Id == old?.SiteId) ?? choices.FirstOrDefault(), Width = 260 };
        _kind = new() { ItemsSource = new[] { "Visit an address of the website", "Run a command" }, SelectedIndex = old is { Command: not "" } ? 1 : 0, Width = 260 };
        _what = new() { Text = old is null ? "" : old.Command != "" ? old.Command : old.Path };
        _when = new() { ItemsSource = new[] { "Every day at a time", "Every number of minutes" }, SelectedIndex = old is { EveryMinutes: > 0 } ? 1 : 0, Width = 260 };
        _at = new() { Text = old?.At is { Length: > 0 } at ? at : "03:00", Width = 80 };
        _every = Read.Box(old?.EveryMinutes is > 0 and var e ? e : 60);
        _enabled = new() { Content = "Enabled", IsChecked = old?.Enabled ?? true };
        var note = Ui.Note("");
        void Update()
        {
            (_at.IsVisible, _every.IsVisible) = (_when.SelectedIndex == 0, _when.SelectedIndex == 1);
            var command = _kind.SelectedIndex == 1;
            note.Text = command ? "Such as node cleanup.js. It runs in the folder of the website, as the user of the website and with its environment variables." : "Such as /jobs/clean. An answer with status 400 or higher counts as failed.";
            _what.PlaceholderText = command ? "node cleanup.js" : "/jobs/clean";
        }
        _kind.SelectionChanged += (_, _) => Update();
        _when.SelectionChanged += (_, _) => Update();
        Update();
        SetBody(Ui.Column(12, Ui.Field("Name:", _name, "tasks"), Ui.Field("Website:", _site, "tasks#website"), Ui.Column(3, Ui.Field("Task:", _kind, "tasks#kinds"), _what, note),
            Ui.Field("When:", Ui.Row(_when, _at, _every), "tasks#when"), Ui.Option(_enabled, "tasks#when", "Turn this off to keep the task without running it.")));
        Opened += (_, _) => _name.Focus();
    }

    protected override Task SaveAsync()
    {
        if (_site.SelectedItem is not Choice site) throw new ConfigException("Add a website first.");
        var (command, daily) = (_kind.SelectedIndex == 1, _when.SelectedIndex == 0);
        return _save(new() { Name = Read.Text(_name), SiteId = site.Id, Path = command ? "" : Read.Text(_what), Command = command ? Read.Text(_what) : "", At = daily ? Read.Text(_at) : "", EveryMinutes = daily ? 0 : Read.Number(_every), Enabled = _enabled.IsChecked == true });
    }
}

/// <summary>Asks a password, and shows that a long copy is busy.</summary>
internal sealed class BackupDialog : Dialog
{
    private readonly TextBox _password = new() { PasswordChar = '*' }, _again = new() { PasswordChar = '*' };
    private readonly TextBlock _busy = Ui.Note("");
    private readonly ControlClient _control;
    private readonly IStorageFile _file;
    private readonly bool _restore;

    public BackupDialog(ControlClient control, IStorageFile file, bool restore) : base(restore ? "Restore Backup" : "Back Up Server", 460, ok: restore ? "Restore" : "Back Up", help: "backup")
    {
        (_control, _file, _restore) = (control, file, restore);
        var body = Ui.Column(12, Ui.Text(restore ? $"Replaces all websites and settings of this server with those in {file.Name}. Folders of websites that are already on this computer stay as they are."
                : "Puts the settings, certificates, passwords and files of all websites in one file. With it, you can move everything to another computer."),
            Ui.Field("Password:", _password, "backup#password", restore ? "The one that was chosen when the backup was made." : "At least 8 characters. The file holds private keys, so it is encrypted. Without this password, nobody can open it, also not you."));
        if (!restore) body.Children.Add(Ui.Labeled("Password again:", _again));
        body.Children.Add(_busy);
        SetBody(body);
        Opened += (_, _) => _password.Focus();
    }

    protected override async Task SaveAsync()
    {
        var password = _password.Text ?? "";
        if (!_restore && password != (_again.Text ?? "")) throw new ConfigException("The two passwords are not the same.");
        if (password.Length < 8) throw new ConfigException("The password has at least 8 characters.");
        _busy.Text = "Busy... This can take minutes when the websites are large.";
        try
        {
            if (_restore) { await using var from = await _file.OpenReadAsync(); await _control.RestoreBackupAsync(password, from); }
            else { await using var to = await _file.OpenWriteAsync(); to.SetLength(0); await _control.BackupAsync(password, to); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ConfigException(e.Message); }
        finally { _busy.Text = ""; }
    }
}

internal sealed class ImportCertificateDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly FileField _file = new("", true, "Select a certificate", "*.pfx", "*.p12", "*.pem");
    private readonly TextBox _password = new() { PasswordChar = '*' };

    public ImportCertificateDialog(ControlClient control) : base("Import Certificate", 460, help: "certificates#import")
    {
        _control = control;
        SetBody(Ui.Column(12, Ui.Text("For a certificate that you bought or got from your organisation. Importing a newer one for the same names replaces the old one, and the bindings stay."),
            Ui.Field("Certificate file:", _file, "certificates#import", "A .pfx or .p12 file, or a .pem file that also holds the private key."),
            Ui.Field("Password of the file:", _password, "certificates#import", "Leave it empty when the file has none.")));
    }

    protected override async Task SaveAsync()
    {
        byte[] file;
        try { file = new FileInfo(_file.Value) is { Exists: true, Length: < 5_000_000 } ? await File.ReadAllBytesAsync(_file.Value) : throw new ConfigException("Choose the file of the certificate."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { throw new ConfigException(e.Message); }
        await _control.ImportCertificateAsync(new(file, _password.Text ?? ""));
    }
}
