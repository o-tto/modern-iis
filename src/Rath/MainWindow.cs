using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>Connections on the left, features in the middle, actions on the right. You know the place.</summary>
public sealed partial class MainWindow : Window
{
    /// <summary>What the middle pane shows, for example a site or one of its features.</summary>
    /// <param name="On">Filled in when it is opened: the server that is shown then.</param>
    private sealed record Location(string Page, int SiteId = 0, Connection? On = null);
    /// <param name="Edit">Opens a dialog instead of a page.</param>
    private sealed record Feature(string Name, string Icon, Location? Target, Func<SiteConfig, Dialog>? Edit = null);
    private sealed record ActionLink(string Text, string? Icon = null, Func<Task>? Run = null, bool Enabled = true, string? Tip = null)
    {
        public static ActionLink Header(string text) => new(text);
        public static readonly ActionLink Separator = new("-");
    }

    private sealed record SiteRow(int Id, string Name, string Status, string Binding, string Path);
    private sealed record OverviewRow(int Id, string Name, string Status, string Requests, string Typical, string Average, string Errors, string Cpu, string Memory, string Kind, string Address);
    private sealed record PoolRow(string Name, string Status, string Process, string ProcessName, string Memory, string Identity, string Site, int Failures);
    private sealed record CertificateRow(string Name, string Hosts, string IssuedBy, string Expires, string Status);
    private sealed record HistoryRow(string Id, string Time, string Description);
    private sealed record DeploymentRow(string Id, string Time, string Commit, string Message, string Status, bool CanRestore);
    private sealed record LogRow(int Line, string Text);
    private sealed record EventRow(string Time, string Level, string Source, string Message);
    private sealed record OutputRow(string Time, string Kind, string Text);

    /// <summary>The first one is this computer.</summary>
    private readonly List<Connection> _servers;
    private Connection _server;
    private Connection Local => _servers[0];
    private ControlClient _control => _server.Control;
    private ServerState? _state => _server.State;
    private readonly TreeView _tree = new() { BorderThickness = new Thickness(0), Background = Brushes.White };
    private readonly StackPanel _address = Ui.Row();
    private readonly StackPanel _title = Ui.Row();
    private readonly TextBlock _purpose = Ui.Text("", color: "#444444");
    private readonly TextBlock _problem = Ui.Text("", color: "#A80000");
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly StackPanel _actions = new();
    private readonly TextBlock _status = Ui.Text("Connecting...");
    private readonly Button _back, _forward;
    private readonly Stack<Location> _past = new(), _future = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private Location _location;
    private OutputLine[] _output = [];
    private HistoryItem[] _history = [];
    private DeploymentItem[] _deployments = [];
    private string[] _log = [];
    private Dashboard? _dashboard;
    private ComponentsPage? _components;
    private StatusPanel? _siteStatus;
    private Statistics? _statistics;
    private Overview? _overview;
    private TrafficDiagram? _diagram;
    private DataGrid? _table;
    private List<OverviewRow> _tableRows = [];
    private readonly bool _startServer;
    private string _logVersion = "latest";
    private bool _selectingInCode;
    /// <summary>While something runs, the window stays with its server, or the rest of it would be done on another one.</summary>
    private int _running;
    private DataGrid? _list;
    private System.Collections.IList _rows = Array.Empty<object>();
    private string _actionsKey = "", _treeKey = "", _titleKey = "";
    private List<ActionLink> _currentLinks = [];

    /// <param name="startServer">Start the server when it is not running yet.</param>
    public MainWindow(ControlClient control, bool startServer)
    {
        _startServer = startServer;
        _servers = [new(control), .. SavedConnections.Load().Select(a => new Connection(new RemoteServer(a, Environment.ProcessPath!).Control))];
        _server = Local;
        _location = new("server", 0, _server);
        Title = "Modern Integrated Internet Services (IIS) Manager";
        Width = 1240;
        Height = 760;
        MinWidth = 760;
        MinHeight = 420;
        _back = Ui.Navigation("back", "Back", () => Travel(_past, _future));
        _forward = Ui.Navigation("forward", "Forward", () => Travel(_future, _past));
        Content = BuildLayout();
        _tree.SelectionChanged += (_, _) => { if (!_selectingInCode && _tree.SelectedItem is TreeViewItem { Tag: Location target }) Go(target); };
        // A site stays selected while one of its features is open, so clicking it again must lead back.
        _tree.Tapped += (_, e) =>
        {
            if (_tree.SelectedItem is TreeViewItem { Tag: Location target } item && e.Source is Visual source && source.FindAncestorOfType<TreeViewItem>(includeSelf: true) == item && source.FindAncestorOfType<ToggleButton>(includeSelf: true) is null) Go(target);
        };
        _timer.Tick += (_, _) => { _ = RefreshAsync(); LookAtOthers(); };
        Opened += (_, _) => _ = OpenAsync();
        Closed += (_, _) => { _timer.Stop(); foreach (var server in _servers) server.Dispose(); Help.Close(); };
        KeyDown += (_, e) => { if (e.Key == Key.F5) _ = RefreshAsync(); };
        this.WithF1(() => Help.Of(_location.Page).Topic);
        AcceptFiles();
    }

    // ---- Layout ----

    private Control BuildLayout()
    {
        var file = new MenuItem { Header = "_File", Items = { MenuEntry("_Connect to a Server...", () => _ = RunAsync(ConnectAsync)), new Separator(), MenuEntry("E_xit", Close) } };
        if (Setup.CanRemove) file.Items.Insert(0, MenuEntry("_Remove Modern IIS...", () => new RemoveWindow().Show()));
        var view = new MenuItem { Header = "_View", Items = { MenuEntry("_Refresh", () => _ = RefreshAsync()) } };
        var help = new MenuItem { Header = "_Help", Items = { new Separator(), MenuEntry("_What's New", () => Help.Open("changelog")), MenuEntry("_Licenses", () => new LicensesWindow().Show()), MenuEntry("_About Modern IIS", () => _ = new AboutDialog().ShowDialog<bool?>(this)) } };

        if (Setup.IsPacked)
        {
            var automatic = new MenuItem { Header = "Look for Updates _Every Day", ToggleType = MenuItemToggleType.CheckBox, IsChecked = Updates.Automatic };
            automatic.Click += (_, _) => Updates.Automatic = automatic.IsChecked;
            help.Items.Insert(0, new Separator());
            help.Items.Insert(1, MenuEntry("_Check for Updates...", () => _ = CheckForUpdatesAsync()));
            help.Items.Insert(2, automatic);
        }
        var contents = MenuEntry("_Help on This Page", () => Help.Open(Help.Of(_location.Page).Topic));
        contents.InputGesture = new KeyGesture(Key.F1);
        help.Items.Insert(0, contents);
        help.Items.Insert(1, MenuEntry("_Getting Started", () => Help.Open("getting-started")));
        help.Items.Insert(2, MenuEntry("_Troubleshooting", () => Help.Open("troubleshooting")));

        var address = new Border
        {
            Background = Brushes.White, BorderBrush = Brush.Parse("#8E9DB0"), BorderThickness = new Thickness(1), Height = 23, Margin = new Thickness(8, 0, 6, 0),
            Child = new ScrollViewer { Content = _address, Padding = new Thickness(5, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled },
        };
        var bar = new Border
        {
            Background = Gradient("#F6F9FD", "#D5E1F0"), BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 4),
            Child = new DockPanel { Children = { Ui.Row(_back, _forward).DockTo(Dock.Left), address } },
        };

        var middle = new DockPanel
        {
            Background = Brushes.White,
            Children =
            {
                new Border { Child = Ui.Column(4, _title, _purpose, _problem), Padding = new Thickness(12, 10, 12, 8) }.DockTo(Dock.Top),
                new Border { Background = Brush.Parse("#F0F0F0"), Padding = new Thickness(4, 0), Child = Tab() }.DockTo(Dock.Bottom),
                new Border { Child = _body, Padding = new Thickness(12, 0, 12, 8) },
            },
        };
        var panes = new Grid
        {
            ColumnDefinitions = new("210,4,*,4,232"), Margin = new Thickness(4),
            Children =
            {
                Pane("Connections", _tree),
                new GridSplitter { Background = Brushes.Transparent }.At(0, 1),
                new Border { BorderBrush = Brush.Parse("#9DB2CC"), BorderThickness = new Thickness(1), Child = middle }.At(0, 2),
                new GridSplitter { Background = Brushes.Transparent }.At(0, 3),
                Pane("Actions", new ScrollViewer { Content = _actions }).At(0, 4),
            },
        };
        return new DockPanel
        {
            Children =
            {
                bar.DockTo(Dock.Top),
                new Menu { Items = { file, view, help }, Background = Brush.Parse("#F5F5F5") }.DockTo(Dock.Top),
                new Border { Child = _status, Padding = new Thickness(8, 3), BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0) }.DockTo(Dock.Bottom),
                panes,
            },
        };
    }

    private static MenuItem MenuEntry(string text, Action action)
    {
        var item = new MenuItem { Header = text };
        item.Click += (_, _) => action();
        return item;
    }

    private static Border Tab() => new()
    {
        Background = Brushes.White, BorderBrush = Brush.Parse("#9DB2CC"), BorderThickness = new Thickness(1, 0, 1, 1), Padding = new Thickness(8, 3),
        HorizontalAlignment = HorizontalAlignment.Left, Child = Ui.Row(Icons.Get("settings"), Ui.Text("Features View")),
    };

    private static Border Pane(string title, Control content) => new()
    {
        BorderBrush = Brush.Parse("#9DB2CC"), BorderThickness = new Thickness(1), Background = Brushes.White,
        Child = new DockPanel
        {
            Children =
            {
                new Border { Background = Gradient("#EAF1FA", "#C9D9EC"), BorderBrush = Brush.Parse("#9DB2CC"), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(7, 4), Child = Ui.Text(title, bold: true, color: "#1E395B") }.DockTo(Dock.Top),
                content,
            },
        },
    };

    private static LinearGradientBrush Gradient(string top, string bottom) => new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = { new(Color.Parse(top), 0), new(Color.Parse(bottom), 1) },
    };

    // ---- Moving around ----

    /// <summary>False when the window has to stay with the server that it shows.</summary>
    private bool MayGo(Location target)
    {
        if (target.On == _server || _running == 0) return true;
        _status.Text = $"Wait until the work on {_server.Title} is done.";
        return false;
    }

    private void Go(Location target)
    {
        if (target.On is null) target = target with { On = _server };
        if (target == _location) return;
        if (!MayGo(target)) { UpdateTree(); return; }
        _past.Push(_location);
        _future.Clear();
        Show(target);
    }

    private void Show(Location target)
    {
        (_location, _server) = (target, target.On!);
        ShowPage();
        _ = RefreshAsync();
    }

    private void Travel(Stack<Location> from, Stack<Location> to)
    {
        if (!from.TryPeek(out var target) || !MayGo(target)) return;
        from.Pop();
        to.Push(_location);
        Show(target);
    }

    private async Task OpenAsync()
    {
        // The window is there at once. What is missing can be installed from it.
        if (Setup.IsNeeded) _location = new("components", 0, Local);
        ShowPage();
        await RefreshAsync();
        if (_state is null && _startServer && !Setup.IsNeeded)
        {
            try { await StartServerAsync(); }
            catch (ControlException e) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
        }
        _timer.Start();
        LookAtOthers();
        await Updates.CheckDailyAsync();
        UpdateContent();
    }

    private async Task CheckForUpdatesAsync()
    {
        try
        {
            await Updates.CheckAsync();
            if (Updates.Available is null) await MessageDialog.ShowAsync(this, "Updates", $"Version {Release.Own} is the newest version.");
            else { Go(new("components", 0, Local)); UpdateContent(); }
        }
        catch (SetupException e) { await MessageDialog.ShowAsync(this, "Updates", e.Message); }
    }

    private async Task StartServerAsync()
    {
        if (_server.Remote is not null) { await ServiceAsync("start", "Starting the server..."); return; }
        var server = _server;
        _status.Text = "Starting the server...";
        server.IsBusy = true; // the timer would only report that there is no connection yet
        try { await LocalServer.StartAsync(server.Control); }
        finally { server.IsBusy = false; }
        await RefreshAsync();
    }

    private async Task StopServerAsync()
    {
        if (_server.Remote is not null) { await ServiceAsync("stop", "Stopping the server..."); return; }
        var server = _server;
        _status.Text = "Stopping the server...";
        server.IsBusy = true;
        try { await server.Control.ShutdownAsync(); }
        finally { server.IsBusy = false; }
    }

    private SiteState? CurrentSite => _state?.Sites.FirstOrDefault(s => s.Config.Id == _location.SiteId);
    private PoolState? PoolOf(SiteState? site) => _state?.Pools.FirstOrDefault(p => p.Config.Name == site?.Config.ApplicationPool);

    /// <summary>Setting the interval starts the wait again, so only when it changes.</summary>
    private void LookEvery(int milliseconds) { var interval = TimeSpan.FromMilliseconds(milliseconds); if (_timer.Interval != interval) _timer.Interval = interval; }

    private async Task RefreshAsync()
    {
        var (server, at) = (_server, _location);
        if (server.IsBusy) return;
        server.IsBusy = true;
        try { if (await server.LookAsync() && server.State is not null && at == _location) await LoadPageAsync(); }
        catch (ControlException e) { if (at == _location) server.Lost(e); } // otherwise it was about a page that is no longer open
        finally { server.IsBusy = false; }
        if (at != _location) { _ = RefreshAsync(); return; }

        if (_state is not null && _location.SiteId != 0 && CurrentSite is null)
        {
            // The site was removed. History that points to it is useless too.
            _past.Clear();
            _future.Clear();
            _location = new("sites", 0, _server);
            ShowPage();
        }
        UpdateContent();
    }

    private async Task LoadPageAsync()
    {
        _output = (_location.Page == "output" || _siteStatus is { WantsOutput: true }) && PoolOf(CurrentSite) is { } pool ? await _control.GetOutputAsync(pool.Config.Name) : [];
        _history = _location.Page == "history" ? await _control.GetHistoryAsync() : [];
        _deployments = _location.Page == "deployments" && CurrentSite?.Deployment is not null ? await _control.GetDeploymentsAsync(_location.SiteId) : [];
        _log = _location.Page == "deploylog" && CurrentSite?.Deployment is not null ? await _control.GetDeploymentLogAsync(_location.SiteId, _logVersion) : [];
        _statistics = _dashboard is not null ? await _control.GetStatisticsAsync(_location.SiteId, _dashboard.Period) : null;
        // A server that still has another version may not know this question.
        _overview = _table is not null && _state?.Version == Release.Own.ToString() ? await _control.GetOverviewAsync(_dashboard!.Period) : null;
        await LoadToolsAsync();
    }

    // ---- Content ----

    /// <summary>Builds the controls of a page. Called once per visit; UpdateContent fills them.</summary>
    private void ShowPage()
    {
        _back.IsEnabled = _past.Count > 0;
        _forward.IsEnabled = _future.Count > 0;
        _list = null;
        _components = null;
        _dashboard = null;
        _siteStatus = null;
        _statistics = null;
        (_overview, _diagram, _table, _tableRows) = (null, null, null, []);
        _rows = Array.Empty<object>();
        (_output, _history, _deployments, _log, _requests, _slowest, _errors) = ([], [], [], [], [], [], []); // of the page before
        _body.Content = ToolPage() ?? _location.Page switch
        {
            "server" => Features(("Modern IIS", [
                new("Application Pools", "pools", new("pools")), new("Sites", "globe", new("sites")),
                new("Server Certificates", "certificate", new("certificates")), new("Worker Processes", "workers", new("workers")),
                new("Configuration History", "history", new("history")), new("Scheduled Tasks", "tasks", new("tasks")), new("Event Log", "events", new("events")), .. _server.Remote is null ? [new Feature("Components", "components", new("components"))] : Array.Empty<Feature>()])),
            "components" => _components = new ComponentsPage(StartServerAsync, () => { Setup.OpenInstalled(); Close(); }),
            "site" => CurrentSite?.Config is { } shown ? Features(("Settings", [.. SiteFeatures(shown), .. MoreSiteFeatures(shown)]), ("Monitoring", [.. WatchFeatures(shown), .. PageFeatures(shown)])) : null,
            "deployments" => _list = List(row => ShowLog(((DeploymentRow)row).Id), ("Time", "Time", 130), ("Version", "Commit", 75), ("Description", "Message", 0), ("Status", "Status", 190)),
            "deploylog" => _list = List(null, ("Line", "Line", 50), ("Text", "Text", 0)),
            "sites" => _list = List(row => Go(new("site", ((SiteRow)row).Id)), ("Name", "Name", 150), ("ID", "Id", 40), ("Status", "Status", 120), ("Binding", "Binding", 190), ("Content", "Path", 0)),
            "pools" => _list = List(row => _ = RunAsync(() => EditPoolAsync(((PoolRow)row).Name)), ("Name", "Name", 140), ("Status", "Status", 80), ("Process ID", "Process", 75), ("Identity", "Identity", 130), ("Website", "Site", 0), ("Recent failures", "Failures", 100)),
            "workers" => _list = List(null, ("Application Pool", "Name", 120), ("Process Name", "ProcessName", 160), ("Process ID", "Process", 75), ("State", "Status", 90), ("Memory", "Memory", 100), ("Identity", "Identity", 0)),
            "certificates" => _list = List(null, ("Name", "Name", 190), ("Issued To", "Hosts", 150), ("Issued By", "IssuedBy", 130), ("Expiration Date", "Expires", 100), ("Status", "Status", 0)),
            "history" => _list = List(null, ("Time", "Time", 130), ("Change", "Description", 0)),
            "output" => _list = List(null, ("Time", "Time", 75), ("Stream", "Kind", 60), ("Text", "Text", 0)),
            _ => _list = List(row => _ = MessageDialog.ShowAsync(this, ((EventRow)row).Source, ((EventRow)row).Message), ("Time", "Time", 75), ("Level", "Level", 80), ("Source", "Source", 130), ("Message", "Message", 0)),
        };
        UpdateContent();
    }

    private IEnumerable<Feature> SiteFeatures(SiteConfig site)
    {
        if (site.Type == SiteType.Proxy) yield return new("Reverse Proxy", "proxy", null, s => new ReverseProxyDialog(_control, s));
        yield return new("Path Rules", "rules", null, s => new PathRulesDialog(_control, s, [.. _state!.Sites.Select(o => o.Config)]));
        yield return new("HTTP Headers", "headers", null, s => new HeadersDialog(_control, s));
        yield return new("IP Address Restrictions", "restrict", null, s => new AddressesDialog(_control, s));
    }

    private IEnumerable<Feature> PageFeatures(SiteConfig site)
    {
        if (site.Deployment is not null) yield return new("Deployments", "deploy", _location with { Page = "deployments" });
        if (site.Type != SiteType.Proxy) yield return new("Console Output", "console", _location with { Page = "output" });
        if (site.Type != SiteType.Proxy) yield return new("Worker Process", "workers", _location with { Page = "workers" });
        yield return new("Event Log", "events", _location with { Page = "events" });
    }

    private void ShowLog(string version)
    {
        _logVersion = version;
        Go(_location with { Page = "deploylog" });
    }

    private void UpdateContent()
    {
        UpdateTree();
        UpdateHeading();
        if (_list is not null) UpdateList();
        _dashboard?.Show(_statistics);
        _dashboard?.Show(_overview?.Machine);
        if (_table is not null) UpdateTable();
        if (CurrentSite is { } site) { _siteStatus?.Show(site, PoolOf(site), _output); _diagram?.Show(site, PoolOf(site), _state!, _statistics); }
        LookEvery(_siteStatus is { IsBusy: true } ? 300 : 1000);
        _components?.Show(_state);
        UpdateActions();
        _body.IsVisible = _state is not null || _components is not null;
        _status.Text = _server.Work ?? (_state is null ? (_server.Problem is null ? "Connecting..." : "Not connected")
            : _state.Proxy == RunState.Started ? Updates.Available is { } newer ? $"Ready. Version {newer} is available: see Components." : "Ready" : "The proxy is restarting...");
    }

    private DataGrid List(Action<object>? open, params (string, string, double)[] columns)
    {
        var list = Ui.List(columns);
        list.SelectionChanged += (_, _) => { if (!_selectingInCode) UpdateActions(); };
        list.DoubleTapped += (_, e) =>
        {
            if (open is not null && list.SelectedItem is { } row && e.Source is Visual source && source.FindAncestorOfType<DataGridRow>(includeSelf: true) is not null) open(row);
        };
        return list;
    }

    private Control Features(params (string Title, Feature[] Features)[] groups)
    {
        _dashboard = new Dashboard(() => _ = RefreshAsync());
        var page = Ui.Column(0, Group("Overview"), _dashboard);
        if (_location.Page == "site") page.Children.InsertRange(0, [Group("Status"), _siteStatus = new StatusPanel(_control, _location.SiteId), Group("How visitors reach it"), _diagram = new TrafficDiagram()]);
        else if (_location.Page == "server") page.Children.AddRange([Group("Websites"), Table()]);
        foreach (var (title, features) in groups) page.Children.AddRange([Group(title), FeatureList(features)]);
        return new ScrollViewer { Content = page };

        static Border Group(string title) => new() { Background = Gradient("#F4F8FD", "#DCE7F4"), BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1), Padding = new Thickness(6, 3), Child = Ui.Text(title, bold: true, color: "#1E395B") };
    }

    /// <summary>All websites with their numbers, for the page of the server.</summary>
    private DataGrid Table()
    {
        _table = Ui.List(("Name", "Name", 125), ("Status", "Status", 80), ("Requests", "Requests", 72), ("Typical", "Typical", 62), ("Average", "Average", 68), ("Failed", "Errors", 55), ("CPU", "Cpu", 50), ("Memory", "Memory", 66), ("Type", "Kind", 92), ("Address", "Address", 0));
        (_table.MaxHeight, _table.Margin) = (420, new Thickness(0, 6, 0, 12));
        _table.DoubleTapped += (_, e) => { if (_table?.SelectedItem is OverviewRow row && e.Source is Visual source && source.FindAncestorOfType<DataGridRow>(includeSelf: true) is not null) Go(new("site", row.Id)); };
        // The rows are used again for other data, so every one is set.
        _table.LoadingRow += (_, e) => e.Row.Background = e.Row.DataContext is not OverviewRow r ? Brushes.Transparent : r.Status is "Failed" or "Problem" ? Failed : r.Errors is not ("" or "0") || r.Status is "Maintenance" ? Wrong : Brushes.Transparent;
        return _table;
    }

    private void UpdateTable()
    {
        if (_state is null || _table is null) return;
        var rows = _state.Sites.OrderBy(s => s.Config.Name, StringComparer.OrdinalIgnoreCase).Select(s =>
        {
            var (pool, numbers) = (PoolOf(s), _overview?.Sites.FirstOrDefault(n => n.SiteId == s.Config.Id));
            var state = s.State == RunState.Started && pool is not null ? pool.State : s.State;
            var status = s.Deployment?.Step is not null ? "Updating" : state == RunState.Started && s.Problem is not null ? "Problem" : state == RunState.Started && s.Config.Maintenance.On ? "Maintenance" : state.ToString();
            return new OverviewRow(s.Config.Id, s.Config.Name, status, numbers?.Requests.ToString("N0") ?? "", numbers?.Typical is { } typical ? Duration(typical) : "", numbers?.Milliseconds is { } ms ? Duration(ms) : "", numbers?.Errors.ToString("N0") ?? "",
                numbers?.Cpu is { } cpu ? $"{cpu:N0}%" : "", pool?.Pid is null ? "" : $"{pool.MemoryBytes / 1024 / 1024:N0} MB", TrafficDiagram.KindOf(s.Config),
                string.Join(", ", s.Config.Bindings.Select(b => b.Host == "" ? $"{b.Protocol} on port {b.Port}" : Ui.Address(b).GetLeftPart(UriPartial.Authority)).Distinct()));
        }).ToList();
        if (_tableRows.SequenceEqual(rows)) return;
        var selected = (_table.SelectedItem as OverviewRow)?.Id;
        _table.ItemsSource = _tableRows = rows;
        _table.SelectedItem = rows.FirstOrDefault(r => r.Id == selected);
    }

    private ListBox FeatureList(Feature[] features)
    {
        var list = new ListBox
        {
            Classes = { "features" }, ItemsSource = features,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel()),
            ItemTemplate = new FuncDataTemplate<Feature>((feature, _) =>
            {
                var text = Ui.Text(feature?.Name ?? "", 11.5);
                text.TextAlignment = TextAlignment.Center;
                var item = Ui.Column(4, Icons.Get(feature?.Icon ?? "globe", 34), text);
                item.Width = 82;
                item.Height = 74;
                item.Background = Brushes.Transparent; // or the tip only shows on the drawing itself
                if (feature is not null) ToolTip.SetTip(item, Help.Of(feature.Target?.Page ?? feature.Icon).Text);
                return item;
            }),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.DoubleTapped += (_, _) => Open();
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Open(); };
        list.SelectionChanged += (_, _) => UpdateActions();
        void Open()
        {
            if (list.SelectedItem is not Feature feature) return;
            if (feature.Target is { } target) Go(target);
            else if (CurrentSite?.Config is { } site) _ = EditAsync(feature.Edit!(site));
        }
        Task EditAsync(Dialog dialog) => RunAsync(() => dialog.ShowDialog<bool?>(this));
        return list;
    }

    private void UpdateHeading()
    {
        var site = CurrentSite;
        var machine = _server.Title;
        var (icon, title) = _location.Page == "components" ? ("components", "Components") : _state is null ? ("server", $"{machine} Home") : _location.Page switch
        {
            "server" => ("server", $"{machine} Home"), "sites" => ("globe", "Sites"), "pools" => ("pools", "Application Pools"),
            "site" => ("globe", $"{site?.Config.Name} Home"), "workers" => ("workers", "Worker Processes"),
            "requests" => ("requests", "Requests"), "slowest" => ("slowest", "Slowest Pages"), "errors" => ("errors", "Errors"), "load" => ("load", "Performance"), "tasks" => ("tasks", "Scheduled Tasks"),
            "output" => ("console", "Console Output"), "deployments" => ("deploy", "Deployments"), "deploylog" => ("deploy", "Build Log"), "certificates" => ("certificate", "Server Certificates"), "history" => ("history", "Configuration History"), _ => ("events", "Event Log"),
        };
        // Only on a real change, so that the help icon never disappears under the mouse.
        if (_titleKey != (_titleKey = _location.Page + title))
        {
            _title.Children.Clear();
            _title.Children.AddRange([Icons.Get(icon, 34), Ui.Text(title, 19, color: "#1E395B"), Help.Icon(Help.Of(_location.Page).Topic, 16)]);
        }
        _purpose.Text = Help.Of(_location.Page).Text;

        var pool = PoolOf(site);
        var deployment = site?.Deployment;
        var busy = deployment?.Step is { } step ? $"Updating: {step}..." : null;
        _problem.Text = _server.Work ?? (_components is null ? _server.Problem : "") ?? busy ?? (site is null ? null : ShareText(site)) ?? (site is null ? null : pool?.Problem ?? site.Problem ?? (deployment?.Problem is { } failed ? "The last update failed. " + failed : null)) ?? "";
        _problem.Foreground = Brush.Parse(_server.Work is null && busy is null && (site is null || _problem.Text != ShareText(site) || _problem.Text.StartsWith("Sharing does", StringComparison.Ordinal)) ? "#A80000" : "#1E395B");
        _problem.IsVisible = _problem.Text != "";

        List<string> path = [machine];
        if (_location.Page == "pools") path.Add("Application Pools");
        if (_location.Page == "sites" || site is not null) path.Add("Sites");
        if (site is not null) path.Add(site.Config.Name);
        _address.Children.Clear();
        _address.Children.Add(Icons.Get(icon));
        foreach (var part in path) _address.Children.AddRange([Ui.Text("▸", color: "#555555"), Ui.Text(part)]);
    }

    private void UpdateTree()
    {
        var key = string.Join('\n', _servers.Select(c => $"{c.Title}/{c.State is null}/" + string.Join('|', SitesOf(c).Select(s => $"{s.Config.Id}/{s.Config.Name}/{BadgeOf(s)}"))));
        _selectingInCode = true;
        if (key != _treeKey)
        {
            _treeKey = key;
            var closed = Nodes(_tree.Items).Where(n => !n.IsExpanded).Select(n => n.Tag).ToHashSet(); // stays closed
            _tree.Items.Clear();
            foreach (var connection in _servers)
            {
                var server = Node(connection.Title, "server", new("server", 0, connection), connection.State is null ? "warning-badge" : null);
                _tree.Items.Add(server);
                if (connection.State is null) continue;
                server.Items.Add(Node("Application Pools", "pools", new("pools", 0, connection), null));
                var folder = Node("Sites", "folder", new("sites", 0, connection), null);
                foreach (var site in SitesOf(connection)) folder.Items.Add(Node(site.Config.Name, "globe", new("site", site.Config.Id, connection), BadgeOf(site)));
                server.Items.Add(folder);
            }
            foreach (var node in Nodes(_tree.Items).Where(n => closed.Contains(n.Tag)).ToList()) node.IsExpanded = false;
        }
        // Features of a site belong to that site in the tree.
        var wanted = _location.SiteId != 0 ? new Location("site", _location.SiteId, _server) : _location.Page is "sites" or "pools" ? _location : new("server", 0, _server);
        _tree.SelectedItem = Nodes(_tree.Items).FirstOrDefault(n => wanted.Equals(n.Tag));
        _selectingInCode = false;

        static IEnumerable<TreeViewItem> Nodes(ItemCollection items) => items.OfType<TreeViewItem>().SelectMany(i => Nodes(i.Items).Prepend(i));
        static List<SiteState> SitesOf(Connection c) => c.State?.Sites.OrderBy(s => s.Config.Name, StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        static string? BadgeOf(SiteState s) => s.State != RunState.Started ? "stopped-badge" : s.Problem is not null ? "warning-badge" : null;
        static TreeViewItem Node(string text, string icon, Location target, string? badge)
        {
            var label = Ui.Text(text);
            label.TextWrapping = TextWrapping.NoWrap;
            return new() { Header = Ui.Row(Icons.Get(icon, 16, badge), label), Tag = target, IsExpanded = true };
        }
    }

    private void UpdateList()
    {
        if (_state is null) return;
        var site = CurrentSite;
        var pools = site is null ? _state.Pools : _state.Pools.Where(p => p.Config.Name == site.Config.ApplicationPool);
        var rows = ToolRows() ?? _location.Page switch
        {
            "sites" => _state.Sites.Select(s => new SiteRow(s.Config.Id, s.Config.Name, StateOf(s) + (s.Deployment?.Step is not null ? " (updating)" : s.Problem is null ? "" : " (problem)"), string.Join(", ", s.Config.Bindings.Select(Ui.Describe)), s.Config.Deployment?.Repository ?? (s.Config.Type == SiteType.Proxy ? s.Config.ForwardTo : s.Config.PhysicalPath))).ToList(),
            "pools" => pools.Select(Row).Select(r => r with { Memory = "" }).ToList(), // not shown here, so it should not redraw the list
            "workers" => pools.Where(p => p.Pid is not null).Select(Row).ToList(),
            "certificates" => _state.Certificates.Select(c => new CertificateRow(c.Config.Name, string.Join(", ", c.Config.Hosts), c.IssuedBy ?? "", c.Expires?.ToLocalTime().ToString("yyyy-MM-dd") ?? "", c.Problem ?? "Ready")).ToList(),
            "history" => _history.Select(h => new HistoryRow(h.Id, h.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"), h.Description)).ToList(),
            "output" => _output.Reverse().Select(l => new OutputRow(l.Time.ToLocalTime().ToString("HH:mm:ss"), l.IsError ? "Error" : "Output", l.Text)).ToList(),
            "deployments" => _deployments.Select(d => new DeploymentRow(d.Id, d.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), d.Commit, d.Message, d.Problem is not null ? "Failed: " + d.Problem : d.Id == site?.Deployment?.Current?.Id ? "In use" : "", d.CanRestore)).ToList(),
            "deploylog" => _log.Select((text, i) => new LogRow(i + 1, text)).ToList(),
            _ => _state.Events.Reverse().Where(e => site is null || e.Source == $"Hank ({site.Config.ApplicationPool})" || e.Source == $"Ashby ({site.Config.Name})").Select(e => new EventRow(e.Time.ToLocalTime().ToString("HH:mm:ss"), e.Level, e.Source, e.Message)).ToList(),
        };
        if (_rows.Cast<object>().SequenceEqual(rows.Cast<object>())) return;

        _selectingInCode = true;
        var selected = KeyOf(_list!.SelectedItem);
        _rows = rows;
        _list.ItemsSource = rows;
        _list.SelectedItem = selected is null ? null : rows.Cast<object>().FirstOrDefault(r => selected.Equals(KeyOf(r)));
        if (_location.Page == "deploylog" && rows.Count > 0) _list.ScrollIntoView(rows[^1], null); // follow a build while it runs
        _selectingInCode = false;

        // A started site can still be on its way, or have failed.
        string StateOf(SiteState s) => (s.State == RunState.Started && PoolOf(s) is { } p ? p.State : s.State).ToString();
        PoolRow Row(PoolState p) => new(p.Config.Name, p.State.ToString(), p.Pid?.ToString() ?? "", p.ProcessName, $"{p.MemoryBytes / 1024 / 1024:N0} MB", p.Account, p.Site, p.RecentFailures);
        static object? KeyOf(object? row) => row switch { SiteRow s => s.Id, PoolRow p => p.Name, CertificateRow c => c.Name, TaskRow t => t.Name, HistoryRow h => h.Id, DeploymentRow d => d.Id, _ => row };
    }

    // ---- Actions ----

    private void UpdateActions()
    {
        List<ActionLink> links = [];
        if (_state is null && _server.Remote is { } remote) links.AddRange(RemoteLinks(remote));
        else if (_state is null)
        {
            links.Add(new("Try to connect again", "restart", RefreshAsync));
            links.Add(new("View Components", "components", () => Visit(new("components"))));
            if (LocalServer.CanStart && !Setup.IsNeeded) links.AddRange([ActionLink.Header("Manage Server"), new("Start", "start", StartServerAsync)]);
            links.AddRange(ConnectionLinks());
        }
        else
        {
            var site = _location.Page == "sites" ? _state.Sites.FirstOrDefault(s => s.Config.Id == (_list?.SelectedItem as SiteRow)?.Id) : CurrentSite;
            var pool = _location.Page is "pools" or "workers" && _list?.SelectedItem is PoolRow row ? _state.Pools.FirstOrDefault(p => p.Config.Name == row.Name) : null;
            if (_location.Page is "server" or "sites") links.Add(new("Add Website...", "add", AddSiteAsync));
            if (_location.Page == "server") links.AddRange([new("View Application Pools", "pools", () => Visit(new("pools"))), new("View Sites", "globe", () => Visit(new("sites")))]);
            if (_location.Page == "server") links.AddRange(ServerLinks());
            if (_location.Page is "deployments" or "deploylog" && site is not null) links.AddRange(DeploymentLinks(site, _list?.SelectedItem as DeploymentRow));
            if (_location.Page is "site" or "sites" && site is not null) links.AddRange(SiteLinks(site));
            if (_location.Page == "site" && site is not null) links.AddRange(ToolLinks(site));
            if (_location.Page == "tasks") links.AddRange(TaskLinks((_list?.SelectedItem as TaskRow)?.Name));
            if (site is not null && _location.Page is "output" or "load" or "errors") links.AddRange(PoolLinks(PoolOf(site)));
            if (_location.Page is "pools" or "workers") links.AddRange(PoolLinks(pool));
            if (_location.Page == "certificates") links.AddRange(CertificateLinks((_list?.SelectedItem as CertificateRow)?.Name));
            if (_location.Page == "history") links.AddRange(HistoryLinks(_list?.SelectedItem as HistoryRow));
        }
        if (links.Count > 0) links.Add(ActionLink.Separator);
        links.AddRange([new("Help", "help", () => { Help.Open(Help.Of(_location.Page).Topic); return Task.CompletedTask; })]);
        // Rebuild only on a real change, so that a link never disappears under the mouse.
        var key = _location + string.Join('|', links.Select(l => $"{l.Text}/{l.Enabled}"));
        if (key == _actionsKey) { _currentLinks = links; return; }
        _actionsKey = key;
        _currentLinks = links;
        _actions.Children.Clear();
        for (var i = 0; i < links.Count; i++) _actions.Children.Add(Render(links[i], i));
    }

    private Control Render(ActionLink link, int index)
    {
        if (link == ActionLink.Separator) return new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(6, 3) };
        if (link.Run is null) return new Border { Background = Gradient("#F4F8FD", "#DCE7F4"), Padding = new Thickness(8, 3), Margin = new Thickness(0, 4, 0, 2), Child = Ui.Text(link.Text, bold: true, color: "#1E395B") };
        var text = Ui.Text(link.Text, color: "#003399");
        var icon = link.Icon is null ? new Border { Width = 16 } : Icons.Get(link.Icon);
        var button = new Button { Classes = { "link" }, IsEnabled = link.Enabled, Content = Ui.Row(icon, text) };
        ToolTip.SetTip(button, link.Tip);
        ToolTip.SetShowOnDisabled(button, true);
        // The newest version of this link, which holds the current settings of the site.
        button.Click += async (_, _) => await RunAsync(_currentLinks[index].Run!);
        return button;
    }

    /// <summary>Everything that changes something goes through here.</summary>
    private async Task RunAsync(Func<Task> work)
    {
        _running++;
        try { await work(); }
        catch (Exception e) when (e is ControlException or ConfigException or SetupException) { await MessageDialog.ShowAsync(this, Title!, e.Message); }
        finally { _running--; }
        await RefreshAsync();
    }

    private IEnumerable<ActionLink> ServerLinks()
    {
        yield return ActionLink.Header("Manage Server");
        if (_server.Remote is not null || LocalServer.CanStart)
        {
            yield return new("Restart", "restart", async () =>
            {
                if (!await MessageDialog.AskAsync(this, "Restart Server", "All sites are unavailable for a moment. Continue?")) return;
                if (_server.Remote is not null) { await ServiceAsync("restart", "Restarting the server..."); return; }
                await StopServerAsync();
                await StartServerAsync();
            });
            yield return new("Start", "start", StartServerAsync, false);
        }
        yield return new("Stop", "stop", async () => { if (await MessageDialog.AskAsync(this, "Stop Server", "This stops all sites on this server. Continue?")) await StopServerAsync(); });
        yield return ActionLink.Header("Settings");
        yield return new("GitHub Access...", "deploy", () => new GitHubAccessDialog(_control, _state!.HasGitHubToken).ShowDialog<bool?>(this), Tip: "Lets this server read your private repositories.");
        yield return new("Trusted Proxies...", "settings", () => new TrustedProxiesDialog(_control, _state!.TrustedProxies).ShowDialog<bool?>(this), Tip: "For a server that receives visitors and forwards them to this one.");
        foreach (var link in ServerSettingLinks()) yield return link;
        foreach (var link in ConnectionLinks()) yield return link;
    }

    private IEnumerable<ActionLink> DeploymentLinks(SiteState site, DeploymentRow? selected)
    {
        var id = site.Config.Id;
        var idle = site.Deployment?.Step is null;
        yield return ActionLink.Header("Repository");
        yield return new("Update from Repository", "deploy", async () =>
        {
            await _control.DeployAsync(id);
            if (_location.Page != "deploylog") ShowLog("latest"); else _logVersion = "latest";
        }, idle, "Gets the newest version of the source code, builds it and starts it.");
        yield return new("Deployment Settings...", "settings", () => new DeploymentSettingsDialog(_control, site.Config).ShowDialog<bool?>(this));
        if (_location.Page == "deploylog") yield break;
        yield return new("View Last Build Log", "console", () => { ShowLog("latest"); return Task.CompletedTask; });
        if (selected is null) yield break;
        yield return ActionLink.Header("Version " + selected.Commit);
        yield return new("Go Back to This Version", "history", async () =>
        {
            if (await MessageDialog.AskAsync(this, "Deployments", $"Go back to version {selected.Commit}, \"{selected.Message}\"? Data that the app has saved stays as it is now.")) await _control.RestoreDeploymentAsync(id, selected.Id);
        }, idle && selected.CanRestore, "Puts this version back. Data that the app saved does not change.");
    }

    private IEnumerable<ActionLink> SiteLinks(SiteState site)
    {
        var config = site.Config;
        var running = site.State == RunState.Started;
        var pool = PoolOf(site);
        Task ActAsync(string action, string text)
        {
            // Says at once that the click was noticed. The server needs a moment.
            _siteStatus?.Announce(text, action == "restart" ? 30 : 3); // the old process keeps running until the new one is ready
            LookEvery(300);
            return _control.SiteActionAsync(config.Id, action);
        }
        yield return ActionLink.Header("Edit Site");
        yield return new("Bindings...", "bindings", () => new SiteBindingsDialog(_control, config).ShowDialog<bool?>(this), Tip: "The addresses where visitors find this website: type, port, host name and certificate.");
        yield return new("Basic Settings...", "settings", async () =>
        {
            var dialog = new BasicSettingsDialog(_control, config);
            if (await dialog.ShowDialog<bool?>(this) == true) await WarnAsync(dialog.Result);
        }, Tip: "The name, folder and content type, and the redirect to https.");
        if (config.Type != SiteType.Proxy)
        {
            yield return new("Advanced Settings...", null, () => EditPoolAsync(config.ApplicationPool), Tip: "Environment variables, time limits and rapid-fail protection.");
            yield return ActionLink.Separator;
            if (_server.Remote is null) yield return new("Explore", "folder", () => Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(config.PhysicalPath)), Tip: "Opens the folder of this website.");
        }
        yield return new("Remove", "remove", async () =>
        {
            var files = config.Type == SiteType.Proxy ? "" : config.Deployment is null ? " Its files will not be deleted." : $" Its files, including data that the app saved, stay in {config.PhysicalPath}.";
            if (await MessageDialog.AskAsync(this, "Confirm Remove", $"Are you sure you want to remove the site '{config.Name}'?{files}"))
                await _control.RemoveSiteAsync(config.Id);
        });
        if (config.Deployment is not null) foreach (var link in DeploymentLinks(site, null).Take(3)) yield return link;
        yield return ActionLink.Header("Manage Website");
        yield return new("Restart", "restart", () => ActAsync("restart", "Restarting..."), running);
        yield return new("Start", "start", () => ActAsync("start", "Starting..."), !running || pool?.State is RunState.Stopped or RunState.Failed or RunState.Sleeping);
        yield return new("Stop", "stop", () => ActAsync("stop", "Stopping..."), running);
        yield return ActionLink.Header("Browse Website");
        foreach (var binding in config.Bindings)
            yield return new($"Browse {(binding.Host == "" ? binding.Address : binding.Host)}:{binding.Port}", "globe", () => Launcher.LaunchUriAsync(Ui.Address(binding, _server.Remote)), running);
    }

    private IEnumerable<ActionLink> PoolLinks(PoolState? pool)
    {
        if (pool is null) yield break;
        var name = pool.Config.Name;
        var running = pool.State is RunState.Started or RunState.Starting or RunState.Sleeping;
        yield return ActionLink.Header("Application Pool Tasks");
        yield return new("Start", "start", () => _control.PoolActionAsync(name, "start"), pool.State is RunState.Stopped or RunState.Failed or RunState.Sleeping);
        yield return new("Stop", "stop", () => _control.PoolActionAsync(name, "stop"), running);
        yield return new("Recycle...", "restart", () => _control.PoolActionAsync(name, "recycle"), running && pool.State != RunState.Sleeping, "Starts a new process and then stops the old one. Visitors do not notice it.");
        yield return ActionLink.Header("Edit Application Pool");
        yield return new("Advanced Settings...", "settings", () => EditPoolAsync(name), Tip: "Environment variables, time limits and rapid-fail protection.");
        yield return new("Recycling...", "recycling", () => new RecyclingDialog(_control, pool.Config).ShowDialog<bool?>(this), Tip: "Memory limit, a daily restart, sleeping and the health check.");
    }

    private IEnumerable<ActionLink> CertificateLinks(string? selected)
    {
        var letsEncrypt = _state!.LetsEncrypt;
        yield return new("Create Local Certificate...", "add", () => new NewCertificateDialog(_control, CertificateSource.Local).ShowDialog<bool?>(this), Tip: "For testing and private networks.");
        yield return new("Create Let's Encrypt Certificate...", "add", async () =>
        {
            if (await LetsEncryptDialog.EnsureAcceptedAsync(this, _control, letsEncrypt)) await new NewCertificateDialog(_control, CertificateSource.LetsEncrypt).ShowDialog<bool?>(this);
        }, Tip: "Free, for public domain names that lead to this server.");
        yield return new("Import Certificate...", "certificate", () => new ImportCertificateDialog(_control).ShowDialog<bool?>(this), Tip: "For a certificate that you bought or got from your organisation.");
        if (selected is not null)
        {
            yield return ActionLink.Header("Certificate");
            yield return new("Renew", "restart", () => _control.RenewCertificateAsync(selected), _state.Certificates.Any(c => c.Config.Name == selected && c.Config.Source != CertificateSource.Imported), Tip: "Makes a new one now. Normally this happens by itself in time.");
            yield return new("Remove", "remove", async () =>
            {
                if (await MessageDialog.AskAsync(this, "Confirm Remove", $"Are you sure you want to remove the certificate '{selected}'?")) await _control.RemoveCertificateAsync(selected);
            });
        }
        yield return ActionLink.Header("Settings");
        yield return new("Let's Encrypt Settings...", "settings", () => new LetsEncryptDialog(_control, letsEncrypt).ShowDialog<bool?>(this));
        yield return new("Trust Local Certificates", "certificate", async () =>
        {
            if (!await MessageDialog.AskAsync(this, "Trust Local Certificates", "Browsers on your account will trust every certificate that this server makes. Do this only when this is your own server. Continue?")) return;
            await MessageDialog.ShowAsync(this, "Trust Local Certificates", await LocalTrust.InstallAsync(await _control.GetAuthorityAsync()));
        }, Tip: "Stops the warning of browsers on this computer about local certificates.");
        yield return new("Export Local Authority...", null, ExportAuthorityAsync, Tip: "Saves a file, to trust the local certificates on other computers and phones.");
    }

    /// <summary>For phones and other machines that should trust the local certificates too.</summary>
    private async Task ExportAuthorityAsync()
    {
        var pem = await _control.GetAuthorityAsync();
        using var file = await StorageProvider.SaveFilePickerAsync(new() { Title = "Export Local Authority", SuggestedFileName = "modern-iis-authority.crt" });
        if (file is null) return;
        try
        {
            await using var writer = new StreamWriter(await file.OpenWriteAsync());
            await writer.WriteAsync(pem);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await MessageDialog.ShowAsync(this, "Export Local Authority", e.Message); }
    }

    private IEnumerable<ActionLink> HistoryLinks(HistoryRow? selected)
    {
        yield return new("Undo Last Change", "history", () => RestoreAsync(_history.FirstOrDefault()), _history.Length > 0);
        if (selected is not null) yield return new("Go Back to Before This", null, () => RestoreAsync(_history.FirstOrDefault(h => h.Id == selected.Id)));
        yield return ActionLink.Header("Configuration File");
        yield return new("Reload File", "restart", _control.ReloadAsync, Tip: "Use this after you edited the settings file by hand.");
    }

    private async Task RestoreAsync(HistoryItem? item)
    {
        if (item is null) return;
        var newer = _history.TakeWhile(h => h.Id != item.Id).Count();
        var question = newer == 0 ? $"Undo \"{item.Description}\"?" : $"Go back to before \"{item.Description}\"? This also undoes the {newer} change(s) after it.";
        if (await MessageDialog.AskAsync(this, "Configuration History", question + " You can undo this step as well.")) await _control.RestoreAsync(item.Id);
    }

    private Task Visit(Location target) { Go(target); return Task.CompletedTask; }

    private Task AddSiteAsync() => AddSiteAsync("");

    private async Task AddSiteAsync(string folder)
    {
        var dialog = new AddWebsiteDialog(_control, _state!, folder);
        if (await dialog.ShowDialog<bool?>(this) != true) return;
        await RefreshAsync();
        Go(new("site", dialog.Result!.SiteId));
        await WarnAsync(dialog.Result);
    }

    private async Task EditPoolAsync(string name)
    {
        if (_state?.Pools.FirstOrDefault(p => p.Config.Name == name) is not { } pool) return;
        var site = _state.Sites.FirstOrDefault(s => s.Config.ApplicationPool == name)?.Config;
        await new PoolSettingsDialog(_control, pool.Config, site?.Type, site?.Deployment is not null).ShowDialog<bool?>(this);
    }

    private async Task WarnAsync(SaveResult? result)
    {
        if (result?.Warning is { } warning) await MessageDialog.ShowAsync(this, "The site was saved, but it does not work yet", warning);
    }
}
