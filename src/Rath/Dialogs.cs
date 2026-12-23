using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>A window with OK and Cancel. OK stays open when the server refuses the change.</summary>
internal abstract class Dialog : Window
{
    private readonly Button _ok;

    /// <param name="help">The help topic of this window, for the question mark at the bottom and F1.</param>
    protected Dialog(string title, double width, bool canCancel = true, string ok = "OK", string? help = null)
    {
        Title = title;
        Width = width;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _ok = Ui.DialogButton(ok, () => _ = ConfirmAsync());
        _ok.IsDefault = true;
        Buttons = Ui.Row(_ok);
        if (canCancel)
        {
            var cancel = Ui.DialogButton("Cancel", () => Close(false));
            cancel.IsCancel = true;
            Buttons.Children.Add(cancel);
        }
        else _ok.IsCancel = true;
        Opened += (_, _) => { Activate(); if (FocusManager?.GetFocusedElement() is null) _ok.Focus(); }; // or Enter would do nothing
        Buttons.HorizontalAlignment = HorizontalAlignment.Right;
        _bottom = new DockPanel { Margin = new Thickness(12, 4, 12, 12), Children = { Buttons } };
        if (help is null) return;
        _bottom.Children.Insert(0, Help.Icon(help, 18).DockTo(Dock.Left));
        this.WithF1(() => help);
    }

    private readonly DockPanel _bottom;

    protected StackPanel Buttons { get; }

    protected void SetBody(Control body)
    {
        var margin = new Border { Child = body, Padding = new Thickness(12) };
        // On a small screen the fields scroll, and the buttons stay in sight.
        var height = Screens.Primary is { } screen ? screen.WorkingArea.Height / screen.Scaling : 700;
        Content = Ui.Column(0, new ScrollViewer { Content = margin, MaxHeight = Math.Max(300, height - 90) }, _bottom);
    }

    protected virtual Task SaveAsync() => Task.CompletedTask;

    private async Task ConfirmAsync()
    {
        _ok.IsEnabled = false;
        try { await SaveAsync(); Close(true); }
        catch (OperationCanceledException) { } // the user wants to change something first
        catch (Exception e) when (e is ControlException or ConfigException) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
        finally { _ok.IsEnabled = true; }
    }
}

internal sealed class MessageDialog : Dialog
{
    private MessageDialog(string title, string message, bool question, Control? picture = null) : base(title, 440, question, question ? "Yes" : "OK")
    {
        if (question && Buttons.Children[1] is Button no) no.Content = "No";
        var icon = picture ?? Icons.Get("events", 32);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var text = Ui.Text(message);
        text.Width = picture is null ? 360 : 330;
        SetBody(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { icon, text } });
    }

    public static Task ShowAsync(Window owner, string title, string message, Control? picture = null) => new MessageDialog(title, message, false, picture).ShowDialog<bool?>(owner);
    public static async Task<bool> AskAsync(Window owner, string title, string message) => await new MessageDialog(title, message, true).ShowDialog<bool?>(owner) == true;
}

/// <summary>Type, IP address, port, host name and certificate.</summary>
internal sealed class BindingFields : StackPanel
{
    /// <param name="New">Set for a certificate that is made when the dialog is confirmed.</param>
    private sealed record Choice(string Text, string Name, CertificateSource? New = null) { public override string ToString() => Text; }

    private readonly ComboBox _type = new() { ItemsSource = new[] { "http", "https" }, Width = 80 };
    private readonly ComboBox _address = new() { Width = 200, IsEditable = true };
    private readonly TextBox _port = new() { Width = 70, MaxLength = 5 };
    private readonly TextBox _host = new() { Width = 370, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ComboBox _certificate = new() { Width = 370, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly ControlClient _control;
    private readonly LetsEncryptConfig _letsEncrypt;
    private readonly string _machine;
    private const string AllAddresses = "All Unassigned";

    public BindingFields(ControlClient control, ServerState state, BindingConfig binding)
    {
        _control = control;
        _letsEncrypt = state.LetsEncrypt;
        Spacing = 8;
        _machine = state.Machine;
        _address.ItemsSource = (string[])[AllAddresses, "127.0.0.1", .. state.Addresses];
        _address.Text = binding.Address == "*" ? AllAddresses : binding.Address;
        _port.Text = binding.Port.ToString();
        _host.Text = binding.Host;

        Choice[] choices =
        [
            new("New certificate from Let's Encrypt for this host name", "", CertificateSource.LetsEncrypt),
            new("New local certificate for this host name", "", CertificateSource.Local),
            .. state.Certificates.Select(c => new Choice(c.Config.Name, c.Config.Name)),
        ];
        _certificate.ItemsSource = choices;
        _certificate.SelectedItem = choices.FirstOrDefault(c => c.New is null && c.Name.Equals(binding.Certificate, StringComparison.OrdinalIgnoreCase)) ?? choices[1];
        var secure = Ui.Field("SSL certificate:", _certificate, "bindings#certificate", "Proves to visitors that this is the right website. Let's Encrypt is for public domain names; a local certificate is for testing and private networks.");

        _type.SelectedItem = binding.Protocol;
        secure.IsVisible = binding.Protocol == "https";
        _type.SelectionChanged += (_, _) =>
        {
            var https = _type.SelectedItem is "https";
            secure.IsVisible = https;
            if (_port.Text == (https ? "80" : "443")) _port.Text = https ? "443" : "80";
        };
        Children.Add(Ui.Column(3,
            Ui.Row(Ui.Field("Type:", _type, "bindings#type"), Ui.Field("IP address:", _address, "bindings#address"), Ui.Field("Port:", _port, "bindings#port")),
            Ui.Note("Normal ports are 80 for http and 443 for https. Keep All Unassigned to listen on every address of the server.")));
        Children.Add(Ui.Field("Host name:", _host, "bindings#host", "The name that visitors type, such as www.contoso.com or *.contoso.com. Leave it empty to answer to every name."));
        Children.Add(secure);
    }

    /// <summary>Makes the certificate first when a new one was chosen.</summary>
    public async Task<BindingConfig> ReadAsync()
    {
        var binding = new BindingConfig
        {
            Protocol = (string)_type.SelectedItem!,
            Address = _address.Text is null or "" or AllAddresses ? "*" : _address.Text.Trim(),
            Port = int.TryParse(_port.Text, out var port) && port is > 0 and < 65536 ? port : throw new ConfigException("The port must be a number between 1 and 65535."),
            Host = _host.Text?.Trim().ToLowerInvariant() ?? "",
        };
        if (binding.Protocol != "https") return binding;
        var choice = (Choice)_certificate.SelectedItem!;
        if (choice.New is not { } source) return binding with { Certificate = choice.Name };
        if (source == CertificateSource.LetsEncrypt)
        {
            if (binding.Host == "") throw new ConfigException("Enter the host name that Let's Encrypt should make a certificate for.");
            if (!await LetsEncryptDialog.EnsureAcceptedAsync((Window)TopLevel.GetTopLevel(this)!, _control, _letsEncrypt)) throw new ConfigException("Accept the terms of Let's Encrypt, or choose another certificate.");
        }
        // Without a host name the site answers to anything, which for a local site means the names of this machine.
        IReadOnlyList<string> hosts = binding.Host != "" ? [binding.Host] : ["localhost", _machine.ToLowerInvariant(), "127.0.0.1"];
        return binding with { Certificate = await _control.AddCertificateAsync(new(source, hosts)) };
    }
}

internal sealed class LetsEncryptDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly LetsEncryptConfig _settings;
    private readonly TextBox _email, _port;
    private readonly CheckBox _accept;

    public LetsEncryptDialog(ControlClient control, LetsEncryptConfig settings) : base("Let's Encrypt Settings", 480, help: "certificates#settings")
    {
        (_control, _settings) = (control, settings);
        _email = new() { Text = settings.Email };
        _port = new() { Text = settings.HttpPort.ToString(), Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        _accept = new() { IsChecked = settings.AcceptedTerms, Content = "I accept the Let's Encrypt Subscriber Agreement" };
        var terms = new Button { Classes = { "link" }, Content = Ui.Text("Read the agreement at letsencrypt.org/repository", color: "#003399") };
        terms.Click += (_, _) => _ = Launcher.LaunchUriAsync(new Uri("https://letsencrypt.org/repository/"));
        SetBody(Ui.Column(10,
            Ui.Text("Let's Encrypt gives free certificates for public domain names. It checks the domain by visiting it on port 80, so the domain must point to this machine and port 80 must be reachable from the internet. Certificates are renewed automatically."),
            Ui.Field("E-mail address (optional):", _email, "certificates#settings", "The contact address of your account at Let's Encrypt. Nobody else gets it."),
            Ui.Field("Port on this computer:", _port, "certificates#settings", "Where visits to port 80 arrive. Keep 80, unless your router sends its port 80 to another port of this computer."),
            terms, _accept));
    }

    public static async Task<bool> EnsureAcceptedAsync(Window owner, ControlClient control, LetsEncryptConfig settings) =>
        settings.AcceptedTerms || await new LetsEncryptDialog(control, settings).ShowDialog<bool?>(owner) == true;

    protected override Task SaveAsync()
    {
        if (_accept.IsChecked != true && !_settings.AcceptedTerms) throw new ConfigException("Accept the agreement to use Let's Encrypt.");
        if (!int.TryParse(_port.Text, out var port)) throw new ConfigException("The port must be a number between 1 and 65535.");
        return _control.UpdateLetsEncryptAsync(_settings with { Email = _email.Text?.Trim() ?? "", HttpPort = port, AcceptedTerms = _accept.IsChecked == true });
    }
}

internal sealed class NewCertificateDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly CertificateSource _source;
    private readonly TextBox _hosts = new() { AcceptsReturn = true, Height = 80 };

    public NewCertificateDialog(ControlClient control, CertificateSource source) : base(source == CertificateSource.Local ? "Create Local Certificate" : "Create Let's Encrypt Certificate", 440, help: "certificates#kinds")
    {
        (_control, _source) = (control, source);
        SetBody(Ui.Column(10,
            Ui.Text(source == CertificateSource.Local
                ? "A local certificate is for testing and private networks. Browsers only trust it after you choose Trust Local Certificates."
                : "A Let's Encrypt certificate is for public domain names that lead to this server. Every browser trusts it."),
            Ui.Field("Host names, one per line:", _hosts, "certificates#hosts", source == CertificateSource.Local
                ? "Every name that visitors use for the website, such as shop.local, *.example.com or 192.168.1.10."
                : "Every name that visitors use for the website, such as example.com and www.example.com.")));
        Opened += (_, _) => _hosts.Focus();
    }

    protected override Task SaveAsync() => _control.AddCertificateAsync(new(_source, (_hosts.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
}

internal sealed class PathField : Grid
{
    private readonly TextBox _path = new();

    /// <param name="remote">There the folder can only be typed.</param>
    public PathField(string path, RemoteServer? remote)
    {
        ColumnDefinitions = new("*,Auto");
        _path.Text = path;
        var browse = Ui.DialogButton("...", () => _ = BrowseAsync());
        browse.MinWidth = 28;
        browse.Margin = new Thickness(5, 0, 0, 0);
        browse.IsVisible = remote is null;
        Children.Add(_path);
        Children.Add(browse.At(0, 1));
    }

    public string Value => _path.Text?.Trim() ?? "";

    /// <summary>Every site of the installed service has its own account, which cannot open the folders of a user by itself.</summary>
    public async Task OfferAccessAsync(ControlClient control, string pool)
    {
        if (control.Remote is { } remote) { await OfferRemoteAccessAsync(control, remote, pool); return; }
        if (!Locations.UsesService || !Path.IsPathFullyQualified(Value) || Path.GetPathRoot(Value) == Value) return;
        try
        {
            if (!Directory.Exists(Value) || await control.GetAccountAsync(pool) is not { Length: > 0 } account) return;
            if (InstalledService.HasAccess(Value, account))
            {
                // Only possible in a folder of this user. A shared one, such as in /srv, already works and is the choice of its owner.
                try { InstalledService.KeepOtherSitesOut(Value, account); } catch (IOException) { }
                return;
            }
            var window = (Window)TopLevel.GetTopLevel(this)!;
            if (await MessageDialog.AskAsync(window, window.Title!, $"This site runs as its own user, which cannot use {Value} yet. Give it access to this folder?"))
                InstalledService.GiveAccess(Value, account);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.Principal.IdentityNotMappedException)
        { throw new ConfigException($"The site could not get access to {Value}: {e.Message}"); }
    }

    private async Task OfferRemoteAccessAsync(ControlClient control, RemoteServer remote, string pool)
    {
        if (!Value.StartsWith('/') || Value.Trim('/') == "" || await control.GetAccountAsync(pool) is not { Length: > 0 } account || await remote.HasAccessAsync(Value, account) is not false) return;
        var window = (Window)TopLevel.GetTopLevel(this)!;
        if (await MessageDialog.AskAsync(window, window.Title!, $"This site runs as its own user, which cannot use {Value} on {remote.Address.Title} yet. Give it access to this folder?")) await remote.GiveAccessAsync(Value, account);
    }

    private async Task BrowseAsync()
    {
        var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new() { Title = "Select the folder of the website" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) _path.Text = path;
    }
}

/// <summary>Where a site that is built from source code comes from.</summary>
internal sealed class RepositoryFields : StackPanel
{
    private readonly TextBox _repository, _branch, _project;
    private readonly CheckBox _automatic;
    private readonly DeploymentConfig _start;

    public RepositoryFields(DeploymentConfig start)
    {
        _start = start;
        _repository = new() { Text = start.Repository, PlaceholderText = "owner/name" };
        _branch = new() { Text = start.Branch, PlaceholderText = "default branch", Width = 170 };
        _project = new() { Text = start.Project, PlaceholderText = "found automatically", Width = 230 };
        _automatic = new() { Content = "Update automatically", IsChecked = start.AutoUpdate };
        Spacing = 6;
        Children.Add(Ui.Field("Repository:", _repository, "github#repository", "The owner and name on GitHub, such as contoso/shop. For another Git server, enter the full https address."));
        Children.Add(Ui.Column(3, Ui.Row(Ui.Field("Branch:", _branch, "github#branch"), Ui.Field("Project file or folder:", _project, "github#project")),
            Ui.Note("Leave both empty in most cases. Enter a project only when the repository holds more than one website.")));
        Children.Add(Ui.Option(_automatic, "github#automatic", "Looks every 5 minutes for a new version in this branch, and installs it."));
    }

    public DeploymentConfig Value => _start with { Repository = _repository.Text?.Trim() ?? "", Branch = _branch.Text?.Trim() ?? "", Project = _project.Text?.Trim() ?? "", AutoUpdate = _automatic.IsChecked == true };
}

/// <summary>The other server of a site that only forwards.</summary>
internal sealed class ForwardFields : StackPanel
{
    private readonly TextBox _target;
    private readonly TextBlock _authorityText = Ui.Text("");
    private string _authority;

    public ForwardFields(string target, string authority)
    {
        _target = new() { Text = target, PlaceholderText = "http://10.8.0.2:8080" };
        _authority = authority;
        Spacing = 6;
        var choose = Ui.DialogButton("Choose file...", () => _ = ChooseAsync());
        var clear = Ui.DialogButton("Clear", () => { _authority = ""; Update(); });
        Children.Add(Ui.Field("Address of the other server:", _target, "reverse-proxy#server", "Where the server of this website can reach the other one, with http or https and without a path, such as http://localhost:3000."));
        Children.Add(Ui.Field("Extra authority (optional):", Ui.Row(choose, clear, _authorityText), "reverse-proxy#authority", "Only needed when the other server uses https with a local certificate. Choose the file from Export Local Authority on that server."));
        Update();
    }

    public string Target => _target.Text?.Trim() ?? "";
    public string Authority => _authority;
    private void Update() => _authorityText.Text = _authority == "" ? "No extra authority" : "Extra authority is set";

    private async Task ChooseAsync()
    {
        var window = (Window)TopLevel.GetTopLevel(this)!;
        var files = await window.StorageProvider.OpenFilePickerAsync(new() { Title = "Select the exported authority" });
        if (files.Count == 0) return;
        try
        {
            using var reader = new StreamReader(await files[0].OpenReadAsync());
            var text = await reader.ReadToEndAsync();
            if (!text.Contains("-----BEGIN CERTIFICATE-----")) { await MessageDialog.ShowAsync(window, window.Title!, "This is not a file from Export Local Authority."); return; }
            _authority = text;
            Update();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await MessageDialog.ShowAsync(window, window.Title!, e.Message); }
    }
}

internal sealed class DeploymentSettingsDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly RepositoryFields _fields;

    public DeploymentSettingsDialog(ControlClient control, SiteConfig site) : base("Deployment Settings", 460, help: "github")
    {
        (_control, _site) = (control, site);
        SetBody(Ui.Column(10, _fields = new(site.Deployment!), Ui.Text("A change of branch or project is used at the next update.")));
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { Deployment = _fields.Value });
}

internal sealed class GitHubAccessDialog : Dialog
{
    private const string Page = "https://github.com/settings/personal-access-tokens/new";
    private readonly ControlClient _control;
    private readonly TextBox _token;

    public GitHubAccessDialog(ControlClient control, bool hasToken) : base("GitHub Access", 480, help: "github#token")
    {
        _control = control;
        _token = new() { PasswordChar = '*', PlaceholderText = "github_pat_..." };
        var link = new Button { Classes = { "link" }, Content = Ui.Text("Create a token on GitHub", color: "#003399") };
        link.Click += (_, _) => _ = Launcher.LaunchUriAsync(new Uri(Page));
        SetBody(Ui.Column(10,
            Ui.Text("Public repositories work without a token. For private ones, create a fine-grained token that can only read: choose your repositories, and under Repository permissions set Contents to Read-only."),
            link, Ui.Field(hasToken ? "New token:" : "Token:", _token, "github#token", (hasToken ? "A token is set. Enter a new one to replace it, or leave this empty and choose OK to remove it. " : "")
                + "The token is kept in a private file of the server. Websites and builds do not get it.")));
        Opened += (_, _) => _token.Focus();
    }

    protected override Task SaveAsync() => _control.SetGitHubTokenAsync(_token.Text ?? "");
}

internal sealed class TrustedProxiesDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly TextBox _addresses;

    public TrustedProxiesDialog(ControlClient control, IReadOnlyList<string> addresses) : base("Trusted Proxies", 480, help: "trusted-proxies")
    {
        _control = control;
        _addresses = new() { Text = string.Join('\n', addresses), AcceptsReturn = true, Height = 90 };
        SetBody(Ui.Column(8,
            Ui.Text("Only needed when another server receives the visitors and forwards them to this one. Your apps then see the real visitor, instead of the other server."),
            Ui.Field("IP addresses or ranges, one per line:", _addresses, "trusted-proxies#addresses", "The address that the other server uses to reach this one, such as 10.8.0.1 or 10.8.0.0/24. Only add servers that you control.")));
        Opened += (_, _) => _addresses.Focus();
    }

    protected override Task SaveAsync() => _control.UpdateTrustedProxiesAsync((_addresses.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}

internal sealed class AddWebsiteDialog : Dialog
{
    private readonly ComboBox _source = new() { ItemsSource = new[] { "Folder on the server", "GitHub repository", "Another web server (reverse proxy)" }, SelectedIndex = 0, Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly RepositoryFields _repository = new(new() { Repository = "" });
    private readonly ForwardFields _forward = new("", "");
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly TextBox _name = new() { Width = 220 };
    private readonly TextBox _pool = new() { Width = 220, IsEnabled = false };
    private readonly PathField _path;
    private readonly BindingFields _binding;
    private readonly ComboBox _type = new() { ItemsSource = new[] { "Detect automatically", ".NET app", "Static files", "Node.js app", "Python app" }, SelectedIndex = 0, Width = 220 };
    private readonly ComboBox _who = Who(false);
    /// <summary>Everybody, or only the home network.</summary>
    internal static ComboBox Who(bool homeOnly) => new() { ItemsSource = new[] { "Everybody", "Only my home network" }, SelectedIndex = homeOnly ? 1 : 0, Width = 220, HorizontalAlignment = HorizontalAlignment.Left };
    internal const string WhoNote = "With Only my home network, everybody from outside is refused, also when another server passes them on.";
    private readonly CheckBox _start = new() { Content = "Start Website immediately", IsChecked = true };
    private readonly CheckBox _safe = new() { Content = "Use safe settings (recommended)", IsChecked = true };

    public SaveResult? Result { get; private set; }

    /// <param name="folder">A folder that was dropped on the window.</param>
    public AddWebsiteDialog(ControlClient control, ServerState state, string folder = "") : base("Add Website", 500, help: "websites")
    {
        (_control, _state) = (control, state);
        _binding = new(control, state, new BindingConfig());
        _name.TextChanged += (_, _) => _pool.Text = _name.Text;
        _path = new(folder, control.Remote);
        if (folder != "") _name.Text = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        var content = Ui.Column(8,
            Ui.Field("Physical path:", _path, "websites#path", "The folder that holds the finished website: the result of dotnet publish or npm run build, or the folder with index.html."),
            Ui.Field("Content type:", _type, "websites#type", "Whether the server starts an app or only sends files. Detect automatically is nearly always right."));
        var safe = Ui.Note("");
        var pool = Ui.Field("Application pool:", _pool, "websites#pool");
        void Update()
        {
            (content.IsVisible, _repository.IsVisible, _forward.IsVisible, pool.IsVisible) = (_source.SelectedIndex == 0, _source.SelectedIndex == 1, _source.SelectedIndex == 2, _source.SelectedIndex != 2);
            safe.Text = "Shuts out attackers and limits what one visitor can ask. " + (_source.SelectedIndex == 2 ? "Adds safe headers that the other server does not send itself."
                : _source.SelectedIndex == 0 && _type.SelectedIndex == 2 ? "Adds safe headers, and accepts no uploads." : "Adds safe headers that the website does not send itself.") + " You can change it later in Limits and HTTP Headers.";
        }
        _source.SelectionChanged += (_, _) => Update();
        _type.SelectionChanged += (_, _) => Update();
        Update();
        SetBody(Ui.Column(12,
            Ui.Column(3, Ui.Row(Ui.Field("Site name:", _name, "websites#name"), pool), Ui.Note("The name in this manager. Visitors do not see it.")),
            Group("Content", Ui.Column(8, Ui.Field("Where the website comes from:", _source, "websites#content"), content, _repository, _forward)),
            Group("Binding", _binding),
            Ui.Field("Who can visit this website?", _who, "ip-restrictions#home", WhoNote),
            Ui.Column(2, Ui.Row(_safe, Help.Icon("security#new")), safe),
            Ui.Option(_start, "websites#start", "Turn this off when you want to finish the settings first.")));
        Opened += (_, _) => _name.Focus();
    }

    private static Border Group(string title, Control content) => new()
    {
        BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 10),
        Child = Ui.Column(6, Ui.Text(title, color: "#003399"), content),
    };

    protected override async Task SaveAsync()
    {
        var (name, start) = (_name.Text?.Trim() ?? "", _start.IsChecked == true);
        // Before the binding, which can make a certificate.
        if (_source.SelectedIndex == 1 && _repository.Value.Repository == "") throw new ConfigException("Enter the repository, for example owner/name.");
        if (_source.SelectedIndex == 2 && _forward.Target == "") throw new ConfigException("Enter the address of the other server, such as http://10.8.0.2:8080.");
        if (_source.SelectedIndex == 0) await _path.OfferAccessAsync(_control, PoolConfig.NameFor(name, _state.Pools.Select(p => p.Config.Name)));
        var binding = await _binding.ReadAsync();
        NewSite site = _source.SelectedIndex switch
        {
            1 => new(name, "", binding, start, Deployment: _repository.Value),
            2 => new(name, "", binding, start, SiteType.Proxy, ForwardTo: _forward.Target, ForwardAuthority: _forward.Authority),
            _ => new(name, _path.Value, binding, start, _type.SelectedIndex switch { 1 => SiteType.App, 2 => SiteType.Static, 3 => SiteType.Node, 4 => SiteType.Python, _ => (SiteType?)null }),
        };
        site = site with { SafeSettings = _safe.IsChecked == true, HomeOnly = _who.SelectedIndex == 1 };
        // A wrong name or a double binding is refused anyway; this is about what only shows when the site is visited.
        var title = Title;
        if (site.Deployment is not null) Title = "Add Website - looking into the repository..."; // takes a few seconds
        List<CheckItem> found;
        try { found = [.. (await _control.CheckNewAsync(site)).Where(i => i.Level != CheckLevel.Good)]; }
        finally { Title = title; }
        if (found.Count > 0 && !await MessageDialog.AskAsync(this, Title!, string.Join("\n\n", found.Select(i => $"{i.Title}: {i.Text}")) + "\n\nAdd the website anyway?")) throw new OperationCanceledException();
        Result = await _control.AddSiteAsync(site);
    }
}

internal sealed class BasicSettingsDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _name;
    private readonly PathField _path;
    private readonly ComboBox _type;
    private readonly CheckBox _singlePage, _redirect;
    private readonly ForwardFields? _forward;
    private static readonly SiteType[] Types = [SiteType.App, SiteType.Static, SiteType.Node, SiteType.Python];

    public SaveResult? Result { get; private set; }

    public BasicSettingsDialog(ControlClient control, SiteConfig site) : base("Edit Site", 460, help: "websites")
    {
        (_control, _site) = (control, site);
        _name = new() { Text = site.Name };
        _path = new(site.PhysicalPath, control.Remote);
        _type = new() { ItemsSource = new[] { ".NET app", "Static files", "Node.js app", "Python app" }, SelectedIndex = Math.Max(0, Array.IndexOf(Types, site.Type)), Width = 220 };
        _singlePage = new() { Content = "Single-page app", IsChecked = site.SinglePageApp };
        _redirect = new() { Content = "Redirect http visitors to https", IsChecked = site.RedirectToHttps, IsEnabled = site.RedirectToHttps || site.Bindings.Any(b => b.Protocol == "https") };
        var name = Ui.Field("Site name:", _name, "websites#name", "The name in this manager. Visitors do not see it.");
        var redirect = Ui.Option(_redirect, "websites#redirect", _redirect.IsEnabled ? "Everybody who uses an http address goes to the same page on https." : "Add an https binding first, with Bindings in the Actions pane.");
        var singlePage = Ui.Option(_singlePage, "websites#spa", "Shows index.html for unknown addresses. Turn this on for a Vue, React or Angular front end that has its own addresses.");
        singlePage.IsVisible = site.Type == SiteType.Static;
        _type.SelectionChanged += (_, _) => singlePage.IsVisible = _type.SelectedIndex == 1;
        if (site.Type == SiteType.Proxy)
        {
            _forward = new(site.ForwardTo, site.ForwardAuthority);
            SetBody(Ui.Column(10, name, _forward, redirect));
            return;
        }
        _path.IsEnabled = _type.IsEnabled = site.Deployment is null; // a build decides these
        var built = site.Deployment is not null;
        SetBody(Ui.Column(10, name,
            Ui.Field("Application pool:", new TextBox { Text = site.ApplicationPool, IsEnabled = false }, "websites#pool", "Every website has its own, which cannot be changed."),
            Ui.Field("Physical path:", _path, "websites#path", built ? "The server manages this folder, because the website is built from a repository." : "The folder that holds the finished website, such as the result of dotnet publish or npm run build."),
            Ui.Field("Content type:", _type, "websites#type", built ? "The build decides this." : "Whether the server starts an app or only sends files."),
            singlePage, redirect));
    }

    protected override async Task SaveAsync()
    {
        if (_forward is null && _site.Deployment is null) await _path.OfferAccessAsync(_control, _site.ApplicationPool);
        Result = await _control.UpdateSiteAsync(Changed());
    }

    private SiteConfig Changed() => _forward is not null
        ? _site with { Name = _name.Text?.Trim() ?? "", ForwardTo = _forward.Target, ForwardAuthority = _forward.Authority, RedirectToHttps = _redirect.IsChecked == true }
        : _site with
    {
        Name = _name.Text?.Trim() ?? "", PhysicalPath = _path.Value, Type = _site.Deployment is null ? Types[_type.SelectedIndex] : _site.Type, SinglePageApp = _type.SelectedIndex == 1 && _singlePage.IsChecked == true, RedirectToHttps = _redirect.IsChecked == true,
    };
}

internal sealed class EditBindingDialog : Dialog
{
    private readonly BindingFields _fields;
    private readonly Func<BindingConfig, Task> _save;

    public EditBindingDialog(string title, ControlClient control, ServerState state, BindingConfig binding, Func<BindingConfig, Task> save) : base(title, 430, help: "bindings")
    {
        _save = save;
        SetBody(_fields = new BindingFields(control, state, binding));
    }

    protected override async Task SaveAsync() => await _save(await _fields.ReadAsync());
}

/// <summary>The list of bindings. Every change is saved at once, as in the original.</summary>
internal sealed class SiteBindingsDialog : Dialog
{
    private sealed record Item(BindingConfig Binding)
    {
        public string Type => Binding.Protocol;
        public string Host => Binding.Host;
        public int Port => Binding.Port;
        public string Address => Binding.Address;
        public string Certificate => Binding.Certificate;
    }

    private readonly ControlClient _control;
    private readonly DataGrid _list = Ui.List(("Type", "Type", 60), ("Host Name", "Host", 150), ("Port", "Port", 50), ("IP Address", "Address", 90), ("Certificate", "Certificate", 0));
    private readonly ObservableCollection<Item> _items;
    private SiteConfig _site;

    public SiteBindingsDialog(ControlClient control, SiteConfig site) : base("Site Bindings", 680, canCancel: false, ok: "Close", help: "bindings")
    {
        (_control, _site) = (control, site);
        _items = [.. site.Bindings.Select(b => new Item(b))];
        _list.ItemsSource = _items;
        _list.Height = 220;
        _list.BorderThickness = new Thickness(1);
        var edit = Ui.DialogButton("Edit...", () => { if (_list.SelectedItem is Item i) Edit("Edit Site Binding", i.Binding, b => [.. _site.Bindings.Select(x => x == i.Binding ? b : x)]); });
        var remove = Ui.DialogButton("Remove", () => { if (_list.SelectedItem is Item i) _ = RemoveAsync(i); });
        var browse = Ui.DialogButton("Browse", () => { if (_list.SelectedItem is Item i) _ = Launcher.LaunchUriAsync(Ui.Address(i.Binding, control.Remote)); });
        var add = Ui.DialogButton("Add...", () => Edit("Add Site Binding", new(), b => [.. _site.Bindings, b]));
        void Update()
        {
            edit.IsEnabled = browse.IsEnabled = _list.SelectedItem is not null;
            remove.IsEnabled = _list.SelectedItem is not null && _items.Count > 1;
        }
        _list.SelectionChanged += (_, _) => Update();
        Update();
        var buttons = Ui.Column(6, add, edit, remove, browse);
        foreach (var button in buttons.Children) button.HorizontalAlignment = HorizontalAlignment.Stretch;
        buttons.Margin = new Thickness(10, 0, 0, 0);
        SetBody(Ui.Column(10, Ui.Text("The addresses where visitors find this website. Changes are saved at once."), new Grid { ColumnDefinitions = new("*,Auto"), Children = { _list, buttons.At(0, 1) } }));
    }

    private void Edit(string title, BindingConfig start, Func<BindingConfig, IReadOnlyList<BindingConfig>> change) => _ = EditAsync(title, start, change);

    private async Task EditAsync(string title, BindingConfig start, Func<BindingConfig, IReadOnlyList<BindingConfig>> change)
    {
        // Fresh state, because an earlier edit in this window can have added a certificate.
        try { await new EditBindingDialog(title, _control, await _control.GetStateAsync(), start, b => SaveAsync(change(b))).ShowDialog<bool?>(this); }
        catch (ControlException e) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
    }

    private async Task RemoveAsync(Item item)
    {
        if (!await MessageDialog.AskAsync(this, "Site Bindings", $"Are you sure you want to remove the binding {Ui.Describe(item.Binding)}?")) return;
        try { await SaveAsync([.. _site.Bindings.Where(b => b != item.Binding)]); }
        catch (ControlException e) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
    }

    private async Task SaveAsync(IReadOnlyList<BindingConfig> bindings)
    {
        var changed = _site with { Bindings = bindings };
        await _control.UpdateSiteAsync(changed);
        _site = changed;
        _items.Clear();
        foreach (var binding in bindings) _items.Add(new(binding));
    }
}

internal sealed class PoolSettingsDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly PoolConfig _pool;
    private const string Hidden = "••••••";
    private readonly TextBox _variables, _failures, _minutes, _startup, _shutdown, _hidden, _command, _user;

    /// <param name="type">Null for a pool whose site is not known.</param>
    /// <param name="built">A site from a repository always has its own user.</param>
    public PoolSettingsDialog(ControlClient control, PoolConfig pool, SiteType? type = null, bool built = false) : base("Advanced Settings - " + pool.Name, 520, help: "application-pools")
    {
        (_control, _pool) = (control, pool);
        _variables = new() { Text = string.Join('\n', pool.Environment.Select(e => $"{e.Key}={(pool.SecretVariables.Contains(e.Key, StringComparer.OrdinalIgnoreCase) ? Hidden : e.Value)}")), AcceptsReturn = true, Height = 110, FontFamily = Ui.Fixed };
        _failures = Number(pool.RapidFailMaxFailures);
        _minutes = Number(pool.RapidFailMinutes);
        _startup = Number(pool.StartupTimeLimitSeconds);
        _shutdown = Number(pool.ShutdownTimeLimitSeconds);
        _hidden = new() { Text = string.Join(", ", pool.SecretVariables), PlaceholderText = "API_KEY, SMTP_PASSWORD" };
        _command = new() { Text = pool.StartCommand, PlaceholderText = type == SiteType.Python ? "-m uvicorn main:app --port {port}" : "server.js", FontFamily = Ui.Fixed };
        _user = new() { Text = pool.RunAs, PlaceholderText = "its own user", Width = 220, IsEnabled = !built };
        var command = Ui.Field("Start command (optional):", _command, "application-pools#command", "What Node.js or Python has to start. Leave it empty to find it. The app must listen on the port in {port}, or in the variable PORT.");
        command.IsVisible = type is SiteType.Node or SiteType.Python;
        SetBody(Ui.Column(12, command,
            Ui.Field("Environment variables, one NAME=value per line:", _variables, "application-pools#variables", "Settings that the app reads when it starts, such as ASPNETCORE_ENVIRONMENT=Development. The app is recycled when you change them."),
            Ui.Field("Hide the values of:", _hidden, "application-pools#hidden", "Names of variables with a password or key, separated by commas. This window then shows dots instead of the value."),
            Limit("Rapid-fail protection: maximum failures", _failures, "application-pools#rapid-fail", "An app that crashes this often is not started again, until you do that yourself."),
            Limit("Rapid-fail protection: failure interval (minutes)", _minutes, "application-pools#rapid-fail", "The time in which the failures are counted."),
            Limit("Startup time limit (seconds)", _startup, "application-pools#startup", "How long the app may take to become ready. After that, it counts as failed."),
            Limit("Shutdown time limit (seconds)", _shutdown, "application-pools#shutdown", "How long the app may take to finish its work when it stops. After that, it is ended."),
            Ui.Field("Run as another user (optional):", _user, "application-pools#user", built ? "A website from a repository always runs as its own user." : OperatingSystem.IsWindows() ? "Keep this empty. Only NetworkService or LocalService can be used instead, for an app that needs one of these." : "Keep this empty, unless the app must use files of an existing user of this computer. Never root.")));
    }

    internal static Grid Limit(string label, TextBox box, string help, string note)
    {
        box.VerticalAlignment = VerticalAlignment.Top;
        return new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12, Children = { Ui.Column(1, Ui.Row(Ui.Text(label), Help.Icon(help)), Ui.Note(note)), box.At(0, 1) } }.WithF1(() => help);
    }

    private static TextBox Number(int value) => new() { Text = value.ToString(), Width = 80 };
    private static int Parse(TextBox box) => int.TryParse(box.Text, out var value) ? value : throw new ConfigException($"'{box.Text}' is not a whole number.");

    protected override async Task SaveAsync()
    {
        var variables = new Dictionary<string, string>();
        foreach (var line in (_variables.Text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            var split = line.IndexOf('=');
            if (split < 1) throw new ConfigException($"'{line}' is not in the form NAME=value.");
            var (name, value) = (line[..split].Trim(), line[(split + 1)..]);
            if (value == Hidden) value = _pool.Environment.GetValueOrDefault(name) ?? throw new ConfigException($"Enter the value of {name}.");
            if (!variables.TryAdd(name, value)) throw new ConfigException($"'{line[..split]}' is listed twice.");
        }
        await _control.UpdatePoolAsync(_pool with
        {
            Environment = variables, RapidFailMaxFailures = Parse(_failures), RapidFailMinutes = Parse(_minutes),
            StartupTimeLimitSeconds = Parse(_startup), ShutdownTimeLimitSeconds = Parse(_shutdown),
            SecretVariables = [.. (_hidden.Text ?? "").Split((char[])[',', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()], StartCommand = Read.Text(_command), RunAs = Read.Text(_user),
        });
    }
}
