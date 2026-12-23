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

    public ReverseProxyDialog(ControlClient control, SiteConfig site) : base("Reverse Proxy", 500, help: "reverse-proxy")
    {
        (_control, _site) = (control, site);
        var options = site.Forwarding;
        _servers = new() { Text = string.Join('\n', options.MoreServers.Prepend(site.ForwardTo)), AcceptsReturn = true, Height = 80, PlaceholderText = "http://10.8.0.2:8080" };
        _balancing = new() { ItemsSource = Choices, SelectedIndex = (int)options.Balancing, Width = 260 };
        _sticky = new() { Content = "Keep a visitor on the same server", IsChecked = options.Sticky };
        _health = new() { Text = options.HealthPath, PlaceholderText = "/health", Width = 260 };
        _timeout = new() { Text = options.TimeoutSeconds.ToString(), Width = 80 };
        _name = new() { Content = "Use the name of the server itself", IsChecked = options.UseServerName };
        var several = Ui.Column(8,
            Ui.Field("With several servers, use:", _balancing, "reverse-proxy#balancing", "How the visitors are divided. Only used when there is more than one server."),
            Ui.Option(_sticky, "reverse-proxy#sticky", "For apps that remember a visitor in their own memory, such as a login or a shopping basket. Uses a cookie."));
        void Update() => _balancing.IsEnabled = _sticky.IsEnabled = Lines(_servers).Length > 1; // not the help next to them
        _servers.TextChanged += (_, _) => Update();
        Update();
        SetBody(Ui.Column(12,
            Ui.Field("Servers, one address per line:", _servers, "reverse-proxy#servers", "Several servers must have the same content. When one does not answer, the next one is used."), several,
            Ui.Field("Health check (optional):", _health, "reverse-proxy#health", "A path such as /health that is asked every 10 seconds. A server that gives an error gets no visitors until it works again."),
            Ui.Field("Time limit (seconds):", _timeout, "reverse-proxy#timeout", "How long the other server may be silent before the visitor gets an error."),
            Ui.Option(_name, "reverse-proxy#name", "Normally the other server sees the name that the visitor typed. Turn this on when it only answers to its own name.")));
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
        public string Server { get; init; } = Rule.ForwardTo;
        public string Remove => Rule.RemovePath ? "Yes" : "No";
    }

    private readonly ControlClient _control;
    private readonly DataGrid _list = Ui.List(("Path", "Path", 140), ("Server", "Server", 0), ("Path removed", "Remove", 95));
    private readonly ObservableCollection<Item> _items = [];
    private SiteConfig _site;
    private readonly IReadOnlyList<SiteConfig> _others;

    public PathRulesDialog(ControlClient control, SiteConfig site, IReadOnlyList<SiteConfig> all) : base("Path Rules", 600, canCancel: false, ok: "Close", help: "path-rules")
    {
        (_control, _site) = (control, site);
        _others = [.. all.Where(s => s.Id != site.Id && s.Type != SiteType.Proxy)];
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
        SetBody(Ui.Column(10, Ui.Text("Lets another website or server answer a part of this website, for example /api. Changes are saved at once."),
            new Grid { ColumnDefinitions = new("*,Auto"), Children = { _list, buttons.At(0, 1) } }));
    }

    private void Fill()
    {
        _items.Clear();
        foreach (var rule in _site.PathRules) _items.Add(rule.SiteId is { } id ? new Item(rule) { Server = "Website: " + _others.FirstOrDefault(s => s.Id == id)?.Name } : new(rule));
    }

    private Task EditAsync(PathRule? old) => new PathRuleDialog(old, _others, rule => SaveAsync([.. _site.PathRules.Where(r => r != old), rule])).ShowDialog<bool?>(this);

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
    private sealed record Choice(int? Id, string Name) { public override string ToString() => Name; }
    private readonly TextBox _path, _server;
    private readonly ComboBox _target;
    private readonly CheckBox _remove;
    private readonly Func<PathRule, Task> _save;

    public PathRuleDialog(PathRule? rule, IReadOnlyList<SiteConfig> others, Func<PathRule, Task> save) : base(rule is null ? "Add Path Rule" : "Edit Path Rule", 440, help: "path-rules")
    {
        _save = save;
        _path = new() { Text = rule?.Path, PlaceholderText = "/api" };
        _server = new() { Text = rule?.ForwardTo, PlaceholderText = "http://localhost:3000" };
        Choice[] choices = [new(null, "Another server"), .. others.Select(s => new Choice(s.Id, "Website: " + s.Name))];
        _target = new() { ItemsSource = choices, SelectedItem = choices.FirstOrDefault(c => c.Id == rule?.SiteId) ?? choices[0], Width = 260 };
        var server = Ui.Field("Server:", _server, "path-rules#server", "The server that answers, with http or https and without a path, such as http://localhost:3000.");
        void Update() => server.IsVisible = _target.SelectedItem is Choice { Id: null };
        _target.SelectionChanged += (_, _) => Update();
        Update();
        _remove = new() { Content = "Remove the path", IsChecked = rule?.RemovePath == true };
        SetBody(Ui.Column(10,
            Ui.Field("Path:", _path, "path-rules#path", "The part of the website to send on, such as /api. It includes everything below it, such as /api/users."),
            Ui.Field("Answered by:", _target, "path-rules#website", "A website of this server, or a server somewhere else."), server,
            Ui.Option(_remove, "path-rules#remove", "On: /api/users arrives at the server as /users. Off: it arrives as /api/users.")));
        Opened += (_, _) => _path.Focus();
    }

    protected override Task SaveAsync() => _save(new() { Path = "/" + (_path.Text ?? "").Trim().Trim('/'), SiteId = ((Choice)_target.SelectedItem!).Id, ForwardTo = _target.SelectedItem is Choice { Id: null } ? _server.Text?.Trim() ?? "" : "", RemovePath = _remove.IsChecked == true });
}

internal sealed class HeadersDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _response, _request;
    private readonly CheckBox _safe;

    public HeadersDialog(ControlClient control, SiteConfig site) : base("HTTP Headers", 520, help: "http-headers")
    {
        (_control, _site) = (control, site);
        _response = Box(site.ResponseHeaders, "X-Frame-Options: SAMEORIGIN");
        _request = Box(site.RequestHeaders, "X-Environment: production");
        _safe = new() { Content = "Add safe headers", IsChecked = site.SafeHeaders };
        SetBody(Ui.Column(12,
            Ui.Option(_safe, "http-headers#safe", $"Only when the website does not send them itself: {string.Join(", ", SafeSettings.HeadersFor(site.Type).Keys)}."),
            Ui.Text("Enter one header per line, in the form Name: value. Leave the value empty to remove a header, for example \"Server:\"."),
            Ui.Field("Sent to visitors:", _response, "http-headers#response", "Added to every answer. Browsers use these, for example to protect visitors."),
            Ui.Field("Sent to the app or the other server:", _request, "http-headers#request", "Added to every request, before the app gets it.")));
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

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { SafeHeaders = _safe.IsChecked == true, ResponseHeaders = Read(_response), RequestHeaders = Read(_request) });
}

internal sealed class AddressesDialog : Dialog
{
    private readonly ControlClient _control;
    private readonly SiteConfig _site;
    private readonly TextBox _addresses, _blocked;
    private readonly ComboBox _who;

    public AddressesDialog(ControlClient control, SiteConfig site) : base("IP Address Restrictions", 460, help: "ip-restrictions")
    {
        (_control, _site) = (control, site);
        _addresses = new() { Text = string.Join('\n', site.AllowedAddresses), AcceptsReturn = true, Height = 110, PlaceholderText = "192.168.1.0/24" };
        _blocked = new() { Text = string.Join('\n', site.BlockedAddresses), AcceptsReturn = true, Height = 70, PlaceholderText = "203.0.113.0/24" };
        _who = AddWebsiteDialog.Who(site.HomeOnly);
        SetBody(Ui.Column(10, Ui.Field("Who can visit this website?", _who, "ip-restrictions#home", AddWebsiteDialog.WhoNote),
            Ui.Field("Only let these addresses in, one per line:", _addresses, "ip-restrictions#addresses", "Leave it empty for no other limit. Such as 192.168.1.20, or 192.168.1.0/24 for a whole network. Add 127.0.0.1 and ::1 for this computer itself."),
            Ui.Field("Refuse these addresses, one per line:", _blocked, "ip-restrictions#blocked", "These can never visit the website, also when they are in the list above.")));
    }

    protected override Task SaveAsync() => _control.UpdateSiteAsync(_site with { HomeOnly = _who.SelectedIndex == 1, AllowedAddresses = [.. ReverseProxyDialog.Lines(_addresses).Distinct()], BlockedAddresses = [.. ReverseProxyDialog.Lines(_blocked).Distinct()] });
}
