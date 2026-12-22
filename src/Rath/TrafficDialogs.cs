using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>The other servers of a proxy site, and how to choose between them.</summary>
internal sealed class ReverseProxyDialog : Dialog
{
    private static readonly string[] Choices = ["Take turns (round robin)", "The least busy server", "The first one that works (failover)"];
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _servers, _health, _timeout;
    private readonly ComboBox _balancing;
    private readonly CheckBox _sticky, _name;

    public ReverseProxyDialog(ControlClient control, SiteConfig site) : base("Reverse Proxy", 480)
    {
        (_control, _site) = (control, site);
        var options = site.Forwarding;
        _servers = new() { Text = string.Join('\n', options.MoreServers.Prepend(site.ForwardTo)), AcceptsReturn = true, Height = 80, PlaceholderText = "http://10.8.0.2:8080" };
        _balancing = new() { ItemsSource = Choices, SelectedIndex = (int)options.Balancing, Width = 260 };
        _sticky = new() { Content = "Keep a visitor on the same server", IsChecked = options.Sticky };
        _health = new() { Text = options.HealthPath, PlaceholderText = "/health", Width = 260 };
        _timeout = new() { Text = options.TimeoutSeconds.ToString(), Width = 80 };
        _name = new() { Content = "Send the name of the server instead of the name that the visitor typed", IsChecked = options.UseServerName };
        var several = Ui.Column(8, Ui.Labeled("With several servers, use:", _balancing), _sticky);
        void Update() => several.IsEnabled = Lines(_servers).Length > 1;
        _servers.TextChanged += (_, _) => Update();
        Update();
        SetBody(Ui.Column(12,
            Ui.Labeled("Servers, one address per line:", _servers), several,
            Ui.Labeled("Health check (optional), asked every 10 seconds:", _health),
            Ui.Labeled("Time limit for an answer (seconds):", _timeout), _name));
    }

    internal static string[] Lines(TextBox box) => (box.Text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    protected override Task SaveAsync()
    {
        var servers = Lines(_servers);
        if (servers.Length == 0) throw new ConfigException("Enter at least one server, such as http://10.8.0.2:8080.");
        if (!int.TryParse(_timeout.Text, out var timeout)) throw new ConfigException($"'{_timeout.Text}' is not a whole number.");
        return _control.UpdateSiteAsync(_site with
        {
            ForwardTo = servers[0],
            Forwarding = new() { MoreServers = servers[1..], Balancing = (Balancing)_balancing.SelectedIndex, Sticky = _sticky.IsChecked == true, HealthPath = _health.Text?.Trim() ?? "", TimeoutSeconds = timeout, UseServerName = _name.IsChecked == true },
        });
    }
}

/// <summary>Parts of a site that another server answers. Every change is saved at once, as with the bindings.</summary>
internal sealed class PathRulesDialog : Dialog
{
    private sealed record Item(PathRule Rule)
    {
        public string Path => Rule.Path;
        public string Server => Rule.ForwardTo;
        public string Remove => Rule.RemovePath ? "Yes" : "No";
    }

    private readonly ControlClient _control;
    private readonly DataGrid _list = Ui.List(("Path", "Path", 140), ("Server", "Server", 0), ("Path removed", "Remove", 95));
    private readonly ObservableCollection<Item> _items = [];
    private SiteConfig _site;

    public PathRulesDialog(ControlClient control, SiteConfig site) : base("Path Rules", 600, canCancel: false, ok: "Close")
    {
        (_control, _site) = (control, site);
        Fill();
        _list.ItemsSource = _items;
        _list.Height = 200;
        _list.BorderThickness = new Thickness(1);
        var add = Ui.DialogButton("Add...", () => _ = EditAsync(null));
        var edit = Ui.DialogButton("Edit...", () => { if (_list.SelectedItem is Item i) _ = EditAsync(i.Rule); });
        var remove = Ui.DialogButton("Remove", () => { if (_list.SelectedItem is Item i) _ = RemoveAsync(i.Rule); });
        void Update() => edit.IsEnabled = remove.IsEnabled = _list.SelectedItem is not null;
        _list.SelectionChanged += (_, _) => Update();
        Update();
        var buttons = Ui.Column(6, add, edit, remove);
        foreach (var button in buttons.Children) button.HorizontalAlignment = HorizontalAlignment.Stretch;
        buttons.Margin = new Thickness(10, 0, 0, 0);
        SetBody(Ui.Column(10, Ui.Text("Sends a part of this website to another server. For example /api to http://localhost:3000, next to a Vue front end."),
            new Grid { ColumnDefinitions = new("*,Auto"), Children = { _list, buttons.At(0, 1) } }));
    }

    private void Fill()
    {
        _items.Clear();
        foreach (var rule in _site.PathRules) _items.Add(new(rule));
    }

    private Task EditAsync(PathRule? old) => new PathRuleDialog(old, rule => SaveAsync([.. _site.PathRules.Where(r => r != old), rule])).ShowDialog<bool?>(this);

    private async Task RemoveAsync(PathRule rule)
    {
        try { await SaveAsync([.. _site.PathRules.Where(r => r != rule)]); }
        catch (ControlException e) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
    }

    private async Task SaveAsync(IReadOnlyList<PathRule> rules)
    {
        var changed = _site with { PathRules = rules };
        await _control.UpdateSiteAsync(changed);
        _site = changed;
        Fill();
    }
}

internal sealed class PathRuleDialog : Dialog
{
    private readonly TextBox _path, _server;
    private readonly CheckBox _remove;
    private readonly Func<PathRule, Task> _save;

    public PathRuleDialog(PathRule? rule, Func<PathRule, Task> save) : base(rule is null ? "Add Path Rule" : "Edit Path Rule", 420)
    {
        _save = save;
        _path = new() { Text = rule?.Path, PlaceholderText = "/api" };
        _server = new() { Text = rule?.ForwardTo, PlaceholderText = "http://localhost:3000" };
        _remove = new() { Content = "Remove the path: /api/users arrives as /users", IsChecked = rule?.RemovePath == true };
        SetBody(Ui.Column(10, Ui.Labeled("Path, including everything below it:", _path), Ui.Labeled("Server:", _server), _remove));
        Opened += (_, _) => _path.Focus();
    }

    protected override Task SaveAsync() => _save(new() { Path = "/" + (_path.Text ?? "").Trim().Trim('/'), ForwardTo = _server.Text?.Trim() ?? "", RemovePath = _remove.IsChecked == true });
}

internal sealed class HeadersDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _response, _request;

    public HeadersDialog(ControlClient control, SiteConfig site) : base("HTTP Headers", 520)
    {
        (_control, _site) = (control, site);
        _response = Box(site.ResponseHeaders, "X-Frame-Options: SAMEORIGIN");
        _request = Box(site.RequestHeaders, "X-Environment: production");
        SetBody(Ui.Column(12, Ui.Labeled("Sent to visitors, one per line:", _response), Ui.Labeled("Sent to the app or the other server, one per line:", _request),
            Ui.Text("Leave the value empty to remove a header, for example \"Server:\".", color: "#555555")));
    }

    private static TextBox Box(IReadOnlyDictionary<string, string> headers, string example) => new() { Text = string.Join('\n', headers.Select(h => $"{h.Key}: {h.Value}")), AcceptsReturn = true, Height = 90, PlaceholderText = example };

    private static Dictionary<string, string> Read(TextBox box)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ReverseProxyDialog.Lines(box))
        {
            var split = line.IndexOf(':');
            if (split < 1) throw new ConfigException($"'{line}' is not in the form Name: value.");
            if (!headers.TryAdd(line[..split].Trim(), line[(split + 1)..].Trim())) throw new ConfigException($"'{line[..split]}' is listed twice.");
        }
        return headers;
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { ResponseHeaders = Read(_response), RequestHeaders = Read(_request) });
}

internal sealed class AddressesDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _addresses;

    public AddressesDialog(ControlClient control, SiteConfig site) : base("IP Address Restrictions", 440)
    {
        (_control, _site) = (control, site);
        _addresses = new() { Text = string.Join('\n', site.AllowedAddresses), AcceptsReturn = true, Height = 110, PlaceholderText = "192.168.1.0/24" };
        SetBody(Ui.Column(10, Ui.Labeled("Only these addresses or ranges may visit the site, one per line:", _addresses),
            Ui.Text("Leave it empty to let everybody in. Add 127.0.0.1 and ::1 for this computer itself.", color: "#555555")));
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { AllowedAddresses = [.. ReverseProxyDialog.Lines(_addresses).Distinct()] });
}
