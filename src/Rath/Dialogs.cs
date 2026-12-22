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

    protected Dialog(string title, double width, bool canCancel = true, string ok = "OK")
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
        Buttons.Margin = new Thickness(12, 4, 12, 12);
    }

    protected StackPanel Buttons { get; }

    protected void SetBody(Control body)
    {
        var margin = new Border { Child = body, Padding = new Thickness(12) };
        Content = Ui.Column(0, margin, Buttons);
    }

    protected virtual Task SaveAsync() => Task.CompletedTask;

    private async Task ConfirmAsync()
    {
        _ok.IsEnabled = false;
        try { await SaveAsync(); Close(true); }
        catch (Exception e) when (e is ControlException or ConfigException) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
        finally { _ok.IsEnabled = true; }
    }
}

internal sealed class MessageDialog : Dialog
{
    private MessageDialog(string title, string message, bool question) : base(title, 440, question, question ? "Yes" : "OK")
    {
        if (question && Buttons.Children[1] is Button no) no.Content = "No";
        var icon = Icons.Get("events", 32);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var text = Ui.Text(message);
        text.Width = 360;
        SetBody(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { icon, text } });
    }

    public static Task ShowAsync(Window owner, string title, string message) => new MessageDialog(title, message, false).ShowDialog<bool?>(owner);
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
    private const string AllAddresses = "All Unassigned";

    public BindingFields(ControlClient control, ServerState state, BindingConfig binding)
    {
        _control = control;
        _letsEncrypt = state.LetsEncrypt;
        Spacing = 8;
        List<string> addresses = [AllAddresses, "127.0.0.1"];
        try { addresses.AddRange(System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(i => i.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)).Select(a => a.ToString())); }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
        _address.ItemsSource = addresses;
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
        var secure = Ui.Labeled("SSL certificate:", _certificate);

        _type.SelectedItem = binding.Protocol;
        secure.IsVisible = binding.Protocol == "https";
        _type.SelectionChanged += (_, _) =>
        {
            var https = _type.SelectedItem is "https";
            secure.IsVisible = https;
            if (_port.Text == (https ? "80" : "443")) _port.Text = https ? "443" : "80";
        };
        Children.Add(Ui.Row(Ui.Labeled("Type:", _type), Ui.Labeled("IP address:", _address), Ui.Labeled("Port:", _port)));
        Children.Add(Ui.Labeled("Host name:", _host));
        Children.Add(Ui.Text("Example: www.contoso.com or *.contoso.com", color: "#555555"));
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
        IReadOnlyList<string> hosts = binding.Host != "" ? [binding.Host] : ["localhost", Environment.MachineName.ToLowerInvariant(), "127.0.0.1"];
        return binding with { Certificate = await _control.AddCertificateAsync(new(source, hosts)) };
    }
}

internal sealed class LetsEncryptDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly LetsEncryptConfig _settings;
    private readonly TextBox _email, _port;
    private readonly CheckBox _accept;

    public LetsEncryptDialog(ControlClient control, LetsEncryptConfig settings) : base("Let's Encrypt Settings", 480)
    {
        (_control, _settings) = (control, settings);
        _email = new() { Text = settings.Email };
        _port = new() { Text = settings.HttpPort.ToString(), Width = 70, HorizontalAlignment = HorizontalAlignment.Left };
        _accept = new() { IsChecked = settings.AcceptedTerms, Content = "I accept the Let's Encrypt Subscriber Agreement" };
        var terms = new Button { Classes = { "link" }, Content = Ui.Text("Read the agreement at letsencrypt.org/repository", color: "#003399") };
        terms.Click += (_, _) => _ = Launcher.LaunchUriAsync(new Uri("https://letsencrypt.org/repository/"));
        SetBody(Ui.Column(10,
            Ui.Text("Let's Encrypt gives free certificates for public domain names. It checks the domain by visiting it on port 80, so the domain must point to this machine and port 80 must be reachable from the internet. Certificates are renewed automatically."),
            Ui.Labeled("E-mail address (optional):", _email),
            Ui.Labeled("Port on this machine that receives port 80 (normally 80):", _port),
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

    public NewCertificateDialog(ControlClient control, CertificateSource source) : base(source == CertificateSource.Local ? "Create Local Certificate" : "Create Let's Encrypt Certificate", 440)
    {
        (_control, _source) = (control, source);
        SetBody(Ui.Column(8, Ui.Labeled("Host names, one per line:", _hosts), Ui.Text(source == CertificateSource.Local
            ? "For development and private networks. Browsers only trust it after you choose Trust Local Certificates."
            : "For public domain names that point to this machine.", color: "#555555")));
        Opened += (_, _) => _hosts.Focus();
    }

    protected override Task SaveAsync() => _control.AddCertificateAsync(new(_source, (_hosts.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
}

internal sealed class PathField : Grid
{
    private readonly TextBox _path = new();

    public PathField(string path)
    {
        ColumnDefinitions = new("*,Auto");
        _path.Text = path;
        var browse = Ui.DialogButton("...", () => _ = BrowseAsync());
        browse.MinWidth = 28;
        browse.Margin = new Thickness(5, 0, 0, 0);
        Children.Add(_path);
        Children.Add(browse.At(0, 1));
    }

    public string Value => _path.Text?.Trim() ?? "";

    /// <summary>Every site of the installed service has its own account, which cannot open the folders of a user by itself.</summary>
    public async Task OfferAccessAsync(ControlClient control, string pool)
    {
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

    private async Task BrowseAsync()
    {
        var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new() { Title = "Select the folder of the published app" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) _path.Text = path;
    }
}

/// <summary>Where a site that is built from source code comes from.</summary>
internal sealed class RepositoryFields : StackPanel
{
    private readonly TextBox _repository, _branch, _project;
    private readonly DeploymentConfig _start;

    public RepositoryFields(DeploymentConfig start)
    {
        _start = start;
        _repository = new() { Text = start.Repository, PlaceholderText = "owner/name" };
        _branch = new() { Text = start.Branch, PlaceholderText = "default branch", Width = 170 };
        _project = new() { Text = start.Project, PlaceholderText = "found automatically", Width = 230 };
        Spacing = 6;
        Children.Add(Ui.Labeled("Repository on GitHub, or the address of another one:", _repository));
        Children.Add(Ui.Row(Ui.Labeled("Branch:", _branch), Ui.Labeled("Project file or folder:", _project)));
    }

    public DeploymentConfig Value => _start with { Repository = _repository.Text?.Trim() ?? "", Branch = _branch.Text?.Trim() ?? "", Project = _project.Text?.Trim() ?? "" };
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
        Children.Add(Ui.Labeled("Address of the other server:", _target));
        Children.Add(Ui.Text("Only for https with a local certificate: the file from Export Local Authority on that server.", color: "#555555"));
        Children.Add(Ui.Row(choose, clear, _authorityText));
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

    public DeploymentSettingsDialog(ControlClient control, SiteConfig site) : base("Deployment Settings", 460)
    {
        (_control, _site) = (control, site);
        SetBody(Ui.Column(10, _fields = new(site.Deployment!), Ui.Text("Used from the next update on.", color: "#555555")));
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { Deployment = _fields.Value });
}

internal sealed class GitHubAccessDialog : Dialog
{
    private const string Page = "https://github.com/settings/personal-access-tokens/new";
    private readonly ControlClient _control;
    private readonly TextBox _token;

    public GitHubAccessDialog(ControlClient control, bool hasToken) : base("GitHub Access", 480)
    {
        _control = control;
        _token = new() { PasswordChar = '*', PlaceholderText = "github_pat_..." };
        var link = new Button { Classes = { "link" }, Content = Ui.Text("Create a token on GitHub", color: "#003399") };
        link.Click += (_, _) => _ = Launcher.LaunchUriAsync(new Uri(Page));
        SetBody(Ui.Column(10,
            Ui.Text("Public repositories work without a token. For private ones, create a fine-grained token that can only read: choose your repositories, and under Repository permissions set Contents to Read-only."),
            link, Ui.Labeled(hasToken ? "New token (one is set; leave empty and click OK to remove it):" : "Token:", _token),
            Ui.Text("The token is stored in a private file of the server, and is not shown to the builds.", color: "#555555")));
        Opened += (_, _) => _token.Focus();
    }

    protected override Task SaveAsync() => _control.SetGitHubTokenAsync(_token.Text ?? "");
}

internal sealed class TrustedProxiesDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly TextBox _addresses;

    public TrustedProxiesDialog(ControlClient control, IReadOnlyList<string> addresses) : base("Trusted Proxies", 480)
    {
        _control = control;
        _addresses = new() { Text = string.Join('\n', addresses), AcceptsReturn = true, Height = 90 };
        SetBody(Ui.Column(8,
            Ui.Text("When another server forwards its visitors to this one, enter the address that server uses here. Apps then see the real visitor and whether they use https. Everyone else is not believed about that."),
            Ui.Labeled("IP addresses or ranges, one per line:", _addresses), Ui.Text("Example: 10.8.0.1 or 10.8.0.0/24", color: "#555555")));
        Opened += (_, _) => _addresses.Focus();
    }

    protected override Task SaveAsync() => _control.UpdateTrustedProxiesAsync((_addresses.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}

internal sealed class AddWebsiteDialog : Dialog
{
    private readonly ComboBox _source = new() { ItemsSource = new[] { "Folder on this machine", "GitHub repository", "Another web server (reverse proxy)" }, SelectedIndex = 0, Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly RepositoryFields _repository = new(new() { Repository = "" });
    private readonly ForwardFields _forward = new("", "");
    private readonly ControlClient _control;
    private readonly ServerState _state;
    private readonly TextBox _name = new() { Width = 220 };
    private readonly TextBox _pool = new() { Width = 220, IsEnabled = false };
    private readonly PathField _path = new("");
    private readonly BindingFields _binding;
    private readonly ComboBox _type = new() { ItemsSource = new[] { "Detect automatically", ".NET app", "Static files" }, SelectedIndex = 0, Width = 220 };
    private readonly CheckBox _start = new() { Content = "Start Website immediately", IsChecked = true };

    public SaveResult? Result { get; private set; }

    public AddWebsiteDialog(ControlClient control, ServerState state) : base("Add Website", 480)
    {
        (_control, _state) = (control, state);
        _binding = new(control, state, new BindingConfig());
        _name.TextChanged += (_, _) => _pool.Text = _name.Text;
        var folder = Ui.Column(6, Ui.Labeled("Physical path:", _path), Ui.Labeled("Type:", _type));
        var pool = Ui.Labeled("Application pool:", _pool);
        void Update() => (folder.IsVisible, _repository.IsVisible, _forward.IsVisible, pool.IsVisible) = (_source.SelectedIndex == 0, _source.SelectedIndex == 1, _source.SelectedIndex == 2, _source.SelectedIndex != 2);
        _source.SelectionChanged += (_, _) => Update();
        Update();
        SetBody(Ui.Column(12,
            Ui.Row(Ui.Labeled("Site name:", _name), pool),
            Group("Content", Ui.Column(6, _source, folder, _repository, _forward)),
            Group("Binding", _binding), _start));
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
        Result = await _control.AddSiteAsync(_source.SelectedIndex switch
        {
            1 => new(name, "", binding, start, Deployment: _repository.Value),
            2 => new(name, "", binding, start, SiteType.Proxy, ForwardTo: _forward.Target, ForwardAuthority: _forward.Authority),
            _ => new(name, _path.Value, binding, start, _type.SelectedIndex switch { 1 => SiteType.App, 2 => SiteType.Static, _ => null }),
        });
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

    public SaveResult? Result { get; private set; }

    public BasicSettingsDialog(ControlClient control, SiteConfig site) : base("Edit Site", 460)
    {
        (_control, _site) = (control, site);
        _name = new() { Text = site.Name };
        _path = new(site.PhysicalPath);
        _type = new() { ItemsSource = new[] { ".NET app", "Static files" }, SelectedIndex = (int)site.Type, Width = 220 };
        _singlePage = new() { Content = "Single-page app: show index.html for unknown addresses", IsChecked = site.SinglePageApp, IsVisible = site.Type == SiteType.Static };
        _redirect = new() { Content = "Redirect http visitors to https", IsChecked = site.RedirectToHttps, IsEnabled = site.RedirectToHttps || site.Bindings.Any(b => b.Protocol == "https") };
        _type.SelectionChanged += (_, _) => _singlePage.IsVisible = _type.SelectedIndex == 1;
        if (site.Type == SiteType.Proxy)
        {
            _forward = new(site.ForwardTo, site.ForwardAuthority);
            SetBody(Ui.Column(10, Ui.Labeled("Site name:", _name), _forward, _redirect));
            return;
        }
        _path.IsEnabled = _type.IsEnabled = site.Deployment is null; // a build decides these
        SetBody(Ui.Column(10, Ui.Labeled("Site name:", _name), Ui.Labeled("Application pool:", new TextBox { Text = site.ApplicationPool, IsEnabled = false }), Ui.Labeled("Physical path:", _path), Ui.Labeled("Content:", _type), _singlePage, _redirect));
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
        Name = _name.Text?.Trim() ?? "", PhysicalPath = _path.Value, Type = (SiteType)_type.SelectedIndex, SinglePageApp = _type.SelectedIndex == 1 && _singlePage.IsChecked == true, RedirectToHttps = _redirect.IsChecked == true,
    };
}

internal sealed class EditBindingDialog : Dialog
{
    private readonly BindingFields _fields;
    private readonly Func<BindingConfig, Task> _save;

    public EditBindingDialog(string title, ControlClient control, ServerState state, BindingConfig binding, Func<BindingConfig, Task> save) : base(title, 410)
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

    public SiteBindingsDialog(ControlClient control, SiteConfig site) : base("Site Bindings", 680, canCancel: false, ok: "Close")
    {
        (_control, _site) = (control, site);
        _items = [.. site.Bindings.Select(b => new Item(b))];
        _list.ItemsSource = _items;
        _list.Height = 220;
        _list.BorderThickness = new Thickness(1);
        var edit = Ui.DialogButton("Edit...", () => { if (_list.SelectedItem is Item i) Edit("Edit Site Binding", i.Binding, b => [.. _site.Bindings.Select(x => x == i.Binding ? b : x)]); });
        var remove = Ui.DialogButton("Remove", () => { if (_list.SelectedItem is Item i) _ = RemoveAsync(i); });
        var browse = Ui.DialogButton("Browse", () => { if (_list.SelectedItem is Item i) _ = Launcher.LaunchUriAsync(Ui.Address(i.Binding)); });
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
        SetBody(new Grid { ColumnDefinitions = new("*,Auto"), Children = { _list, buttons.At(0, 1) } });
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
    private readonly TextBox _variables, _failures, _minutes, _startup, _shutdown;

    public PoolSettingsDialog(ControlClient control, PoolConfig pool) : base("Advanced Settings - " + pool.Name, 520)
    {
        (_control, _pool) = (control, pool);
        _variables = new() { Text = string.Join('\n', pool.Environment.Select(e => $"{e.Key}={e.Value}")), AcceptsReturn = true, Height = 130, FontFamily = new FontFamily("Consolas, Ubuntu Mono, DejaVu Sans Mono, monospace") };
        _failures = Number(pool.RapidFailMaxFailures);
        _minutes = Number(pool.RapidFailMinutes);
        _startup = Number(pool.StartupTimeLimitSeconds);
        _shutdown = Number(pool.ShutdownTimeLimitSeconds);
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), RowDefinitions = new("Auto,Auto,Auto,Auto"), RowSpacing = 5 };
        (string, TextBox)[] rows = [("Rapid-fail protection: maximum failures", _failures), ("Rapid-fail protection: failure interval (minutes)", _minutes), ("Startup time limit (seconds)", _startup), ("Shutdown time limit (seconds)", _shutdown)];
        for (var i = 0; i < rows.Length; i++) { grid.Children.Add(Ui.Text(rows[i].Item1).At(i, 0)); grid.Children.Add(rows[i].Item2.At(i, 1)); }
        SetBody(Ui.Column(12, Ui.Labeled("Environment variables, one NAME=value per line:", _variables), grid, Ui.Text("The app is recycled when its environment variables change.", color: "#555555")));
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
            if (!variables.TryAdd(line[..split].Trim(), line[(split + 1)..])) throw new ConfigException($"'{line[..split]}' is listed twice.");
        }
        await _control.UpdatePoolAsync(_pool with
        {
            Environment = variables, RapidFailMaxFailures = Parse(_failures), RapidFailMinutes = Parse(_minutes),
            StartupTimeLimitSeconds = Parse(_startup), ShutdownTimeLimitSeconds = Parse(_shutdown),
        });
    }
}
