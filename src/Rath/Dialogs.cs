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

/// <summary>Type, IP address, port and host name.</summary>
internal sealed class BindingFields : StackPanel
{
    private readonly ComboBox _type = new() { ItemsSource = new[] { "http" }, SelectedIndex = 0, Width = 80 };
    private readonly ComboBox _address = new() { Width = 200, IsEditable = true };
    private readonly TextBox _port = new() { Width = 70, MaxLength = 5 };
    private readonly TextBox _host = new() { Width = 370, HorizontalAlignment = HorizontalAlignment.Left };
    private const string AllAddresses = "All Unassigned";

    public BindingFields(BindingConfig binding)
    {
        Spacing = 8;
        List<string> addresses = [AllAddresses, "127.0.0.1"];
        try { addresses.AddRange(System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().SelectMany(i => i.GetIPProperties().UnicastAddresses).Select(a => a.Address)
            .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a)).Select(a => a.ToString())); }
        catch (System.Net.NetworkInformation.NetworkInformationException) { }
        _address.ItemsSource = addresses;
        _address.Text = binding.Address == "*" ? AllAddresses : binding.Address;
        _port.Text = binding.Port.ToString();
        _host.Text = binding.Host;
        Children.Add(Ui.Row(Ui.Labeled("Type:", _type), Ui.Labeled("IP address:", _address), Ui.Labeled("Port:", _port)));
        Children.Add(Ui.Labeled("Host name:", _host));
        Children.Add(Ui.Text("Example: www.contoso.com or *.contoso.com", color: "#555555"));
    }

    public BindingConfig Read() => new()
    {
        Address = _address.Text is null or "" or AllAddresses ? "*" : _address.Text.Trim(),
        Port = int.TryParse(_port.Text, out var port) ? port : throw new ConfigException("The port must be a number between 1 and 65535."),
        Host = _host.Text?.Trim().ToLowerInvariant() ?? "",
    };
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

    private async Task BrowseAsync()
    {
        var folders = await TopLevel.GetTopLevel(this)!.StorageProvider.OpenFolderPickerAsync(new() { Title = "Select the folder of the published app" });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) _path.Text = path;
    }
}

internal sealed class AddWebsiteDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly TextBox _name = new() { Width = 220 };
    private readonly TextBox _pool = new() { Width = 220, IsEnabled = false };
    private readonly PathField _path = new("");
    private readonly BindingFields _binding = new(new BindingConfig());
    private readonly CheckBox _start = new() { Content = "Start Website immediately", IsChecked = true };

    public SaveResult? Result { get; private set; }

    public AddWebsiteDialog(ControlClient control) : base("Add Website", 480)
    {
        _control = control;
        _name.TextChanged += (_, _) => _pool.Text = _name.Text;
        SetBody(Ui.Column(12,
            Ui.Row(Ui.Labeled("Site name:", _name), Ui.Labeled("Application pool:", _pool)),
            Group("Content Directory", Ui.Labeled("Physical path:", _path)),
            Group("Binding", _binding), _start));
        Opened += (_, _) => _name.Focus();
    }

    private static Border Group(string title, Control content) => new()
    {
        BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(10, 6, 10, 10),
        Child = Ui.Column(6, Ui.Text(title, color: "#003399"), content),
    };

    protected override async Task SaveAsync() =>
        Result = await _control.AddSiteAsync(new(_name.Text?.Trim() ?? "", _path.Value, _binding.Read(), _start.IsChecked == true));
}

internal sealed class BasicSettingsDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _name;
    private readonly PathField _path;

    public SaveResult? Result { get; private set; }

    public BasicSettingsDialog(ControlClient control, SiteConfig site) : base("Edit Site", 460)
    {
        (_control, _site) = (control, site);
        _name = new() { Text = site.Name };
        _path = new(site.PhysicalPath);
        SetBody(Ui.Column(10, Ui.Labeled("Site name:", _name), Ui.Labeled("Application pool:", new TextBox { Text = site.ApplicationPool, IsEnabled = false }), Ui.Labeled("Physical path:", _path)));
    }

    protected override async Task SaveAsync() => Result = await _control.UpdateSiteAsync(_site with { Name = _name.Text?.Trim() ?? "", PhysicalPath = _path.Value });
}

internal sealed class EditBindingDialog : Dialog
{
    private readonly BindingFields _fields;
    private readonly Func<BindingConfig, Task> _save;

    public EditBindingDialog(string title, BindingConfig binding, Func<BindingConfig, Task> save) : base(title, 410)
    {
        _save = save;
        SetBody(_fields = new BindingFields(binding));
    }

    protected override Task SaveAsync() => _save(_fields.Read());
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
    }

    private readonly ControlClient _control;
    private readonly DataGrid _list = Ui.List(("Type", "Type", 60), ("Host Name", "Host", 200), ("Port", "Port", 60), ("IP Address", "Address", 0));
    private readonly ObservableCollection<Item> _items;
    private SiteConfig _site;

    public SiteBindingsDialog(ControlClient control, SiteConfig site) : base("Site Bindings", 600, canCancel: false, ok: "Close")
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

    private void Edit(string title, BindingConfig start, Func<BindingConfig, IReadOnlyList<BindingConfig>> change) =>
        _ = new EditBindingDialog(title, start, b => SaveAsync(change(b))).ShowDialog<bool?>(this);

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
        SetBody(Ui.Column(12, Ui.Labeled("Environment variables, one NAME=value per line:", _variables), grid, Ui.Text("The app is recycled when you click OK.", color: "#555555")));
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
