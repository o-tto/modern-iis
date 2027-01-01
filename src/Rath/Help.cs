using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace ModernIIS.Rath;

/// <summary>The help articles, which are inside the program so that they work without internet. A topic is the name of an article, with # and a section if needed.</summary>
internal static partial class Help
{
    /// <param name="Kind">'#' for a section, '-' for a point in a list, '1' for a step, '`' for a command, and ' ' for normal text.</param>
    public sealed record Block(char Kind, string Text, string Anchor = "", string Number = "");
    public sealed record Article(string Id, string Title, IReadOnlyList<Block> Blocks, string Source);

    /// <summary>In the order of the contents.</summary>
    private static readonly string[] Ids =
    [
        "getting-started", "websites", "bindings", "certificates", "application-pools", "github", "reverse-proxy", "path-rules", "redirects", "http-headers", "sign-in", "ip-restrictions", "limits",
        "static-files", "error-pages", "tasks", "notifications", "watch", "status-page", "dynamic-dns", "backup",
        "connections", "trusted-proxies", "monitoring", "history", "components", "modules", "security", "troubleshooting", "changelog",
    ];

    private static HelpWindow? _window;
    public static IReadOnlyList<Article> Articles { get; } = [.. Ids.Select(Load)];

    /// <summary>What a page or feature is for. Shown under its title, and when the mouse points at its icon.</summary>
    public static (string Text, string Topic) Of(string page) => page switch
    {
        "server" => ("Use this page to manage the web server. Double-click a feature to open it, or choose a task in the Actions pane.", "getting-started"),
        "sites" => ("Use this page to view and manage the websites on this server. Double-click a website to open it.", "websites"),
        "site" => ("Use this page to manage this website. Double-click a feature to open it, or choose a task in the Actions pane.", "websites"),
        "pools" => ("Use this page to view and manage the application pools. An application pool runs one website in its own process, with its own user.", "application-pools"),
        "workers" => ("Use this feature to view the processes that run your websites now, with the memory and the user of each.", "application-pools#processes"),
        "certificates" => ("Use this feature to create and manage the certificates that your websites use for https.", "certificates"),
        "history" => ("Use this feature to undo changes to the settings of this server, or to go back to an earlier moment.", "history"),
        "events" => ("Use this feature to view what happened on the server, such as websites that started, stopped or failed. The newest event is at the top.", "monitoring#events"),
        "output" => ("Use this feature to view what the app writes to its console, such as errors and log messages. The newest line is at the top.", "monitoring#output"),
        "deployments" => ("Use this feature to view the versions of this website that were built from its repository, and to go back to an earlier one.", "github#versions"),
        "deploylog" => ("Every step of this build. When a build fails, the reason is near the end.", "github#problems"),
        "components" => ("Use this page to view what is installed on this computer, and to install, update or remove it.", "components"),
        "proxy" => ("Specify the servers that answer for this website, and how the work is divided between them.", "reverse-proxy"),
        "rules" => ("Send a part of this website, such as /api, to another server.", "path-rules"),
        "headers" => ("Add, change or remove the HTTP headers of requests and answers.", "http-headers"),
        "restrict" => ("Specify which IP addresses may visit this website.", "ip-restrictions"),
        "users" => ("Let only people with a password or a known account open this website.", "sign-in"),
        "redirects" => ("Send visitors to another address, for example after a page was renamed.", "redirects"),
        "limits" => ("Limit uploads, speed and the number of requests, and shut out attackers.", "limits"),
        "files" => ("Choose the start page, whether folders can be viewed, and extra file types.", "static-files"),
        "errorpages" => ("Show your own page when something goes wrong.", "error-pages"),
        "maintenance" => ("Show a message to visitors while you work on the website.", "error-pages#maintenance"),
        "recycling" => ("Recycle the app by itself, for example when it uses too much memory, or let it sleep when nobody visits.", "application-pools#recycling"),
        "requests" => ("Use this feature to view the last requests as they come in. Red has failed, yellow was refused or not found, and blue took more than a second.", "monitoring#requests"),
        "slowest" => ("Use this feature to view which pages take the most time, since the server started. The slowest page is at the top.", "monitoring#slowest"),
        "errors" => ("Use this feature to view the errors that the app wrote. The same error is shown once, with how often it happened.", "monitoring#errors"),
        "load" => ("Use this feature to view how much of the processor and memory this website uses.", "monitoring#load"),
        "tasks" => ("Use this feature to do something at a fixed time, such as visiting an address or running a command.", "tasks"),
        _ => ("", "getting-started"),
    };

    public static void Open(string topic)
    {
        if (_window is null)
        {
            _window = new HelpWindow();
            _window.Closed += (_, _) => _window = null;
            _window.Show(); // without an owner, so that it stays usable next to a dialog
        }
        else if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Go(topic);
        _window.Activate();
    }

    public static void Close() => _window?.Close();

    /// <summary>The title of an article or section.</summary>
    public static string TitleOf(string topic)
    {
        var (article, section) = Find(topic);
        return section is null ? article.Title : $"{article.Title} - {section.Text}";
    }

    public static (Article Article, Block? Section) Find(string topic)
    {
        var parts = topic.Split('#');
        var article = Articles.First(a => a.Id == parts[0]);
        return (article, parts.Length < 2 ? null : article.Blocks.First(b => b.Kind == '#' && b.Anchor == parts[1]));
    }

    /// <summary>The small blue question mark next to a field.</summary>
    public static Button Icon(string topic, double size = 14)
    {
        var button = new Button { Classes = { "help" }, Content = Icons.Get("help", size), IsTabStop = false, VerticalAlignment = VerticalAlignment.Center };
        var tip = "Help: " + TitleOf(topic);
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => Open(topic);
        return button;
    }

    /// <summary>F1 opens the help of the field that has the focus, or else that of the window around it.</summary>
    public static T WithF1<T>(this T control, Func<string> topic) where T : Control
    {
        control.KeyDown += (_, e) =>
        {
            if (e.Key != Key.F1 || e.Handled) return;
            e.Handled = true;
            Open(topic());
        };
        return control;
    }

    [GeneratedRegex(@"^## (.+?) \{#([a-z0-9-]+)\}$")] private static partial Regex Section();
    [GeneratedRegex(@"^(\d+)\. (.+)$")] private static partial Regex Step();

    private static Article Load(string id)
    {
        using var reader = new StreamReader(typeof(Help).Assembly.GetManifestResourceStream($"help/{id}.md") ?? throw new InvalidOperationException($"Help article '{id}' is missing."));
        var source = reader.ReadToEnd().ReplaceLineEndings("\n");
        var title = "";
        var blocks = new List<Block>();
        foreach (var line in source.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal)) title = line[2..];
            else if (Section().Match(line) is { Success: true } section) blocks.Add(new('#', section.Groups[1].Value, section.Groups[2].Value));
            else if (line.StartsWith("- ", StringComparison.Ordinal)) blocks.Add(new('-', line[2..]));
            else if (line.StartsWith("    ", StringComparison.Ordinal)) blocks.Add(new('`', line.Trim()));
            else if (Step().Match(line) is { Success: true } step) blocks.Add(new('1', step.Groups[2].Value, Number: step.Groups[1].Value));
            else blocks.Add(new(' ', line));
        }
        return new(id, title, blocks, source);
    }
}

/// <summary>Contents and search on the left, the article on the right.</summary>
internal sealed partial class HelpWindow : Window
{
    private readonly ListBox _contents = new() { BorderThickness = new Thickness(0), Background = Look.Brush("#FFFFFF"), ItemTemplate = new FuncDataTemplate<Help.Article>((a, _) => Ui.Text(a?.Title ?? "")) };
    private readonly TextBox _search = new() { PlaceholderText = "Search the help" };
    private readonly TextBlock _nothing = Ui.Text("Nothing was found. Try another word.", color: "#555555");
    private readonly StackPanel _article = new() { Spacing = 8, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(22, 16, 22, 24) };
    private readonly ScrollViewer _scroll;
    private readonly Stack<string> _past = new(), _future = new();
    private readonly Button _back, _forward;
    private readonly Dictionary<string, Border> _sections = [];
    private string _topic = "";
    private bool _selectingInCode;

    public HelpWindow()
    {
        Title = "Modern IIS Help";
        Width = 880;
        Height = 620;
        MinWidth = 560;
        MinHeight = 320;
        _back = Ui.Navigation("back", "Back", () => Travel(_past, _future));
        _forward = Ui.Navigation("forward", "Forward", () => Travel(_future, _past));
        _scroll = new() { Content = _article, Background = Look.Brush("#FFFFFF") };
        _contents.ItemsSource = Help.Articles;
        _contents.SelectionChanged += (_, _) => { if (!_selectingInCode && _contents.SelectedItem is Help.Article article) Go(article.Id); };
        _search.TextChanged += (_, _) => Search();
        _nothing.IsVisible = false;
        _nothing.Margin = new Thickness(8);
        var left = new DockPanel
        {
            Background = Look.Brush("#FFFFFF"),
            Children = { new Border { Child = _search, Padding = new Thickness(6) }.DockTo(Dock.Top), _nothing.DockTo(Dock.Top), _contents },
        };
        var bar = new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 4), Child = Ui.Row(_back, _forward) };
        Content = new DockPanel
        {
            Children =
            {
                bar.DockTo(Dock.Top),
                new Grid
                {
                    ColumnDefinitions = new("215,4,*"),
                    Children = { left, new GridSplitter { Background = Ui.Line, Width = 1 }.At(0, 1), _scroll.At(0, 2) },
                },
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    public void Go(string topic)
    {
        if (topic == _topic) { ScrollToTopic(); return; }
        if (_topic != "") _past.Push(_topic);
        _future.Clear();
        Show(topic);
    }

    private void Travel(Stack<string> from, Stack<string> to)
    {
        if (!from.TryPop(out var topic)) return;
        to.Push(_topic);
        Show(topic);
    }

    private void Show(string topic)
    {
        var (article, _) = Help.Find(topic);
        if (_topic.Split('#')[0] != article.Id || _article.Children.Count == 0) Fill(article);
        _topic = topic;
        (_back.IsEnabled, _forward.IsEnabled) = (_past.Count > 0, _future.Count > 0);
        _selectingInCode = true;
        _contents.SelectedItem = article;
        _selectingInCode = false;
        ScrollToTopic();
    }

    /// <summary>After the layout, because before that nobody knows where the section is.</summary>
    private void ScrollToTopic() => Dispatcher.UIThread.Post(() =>
    {
        var section = _topic.Split('#') is [_, var anchor] ? _sections.GetValueOrDefault(anchor) : null;
        // Near the end of an article it cannot be at the top, so it also gets a color.
        foreach (var each in _sections.Values) each.Background = each == section ? Look.Brush("#FFF4CC") : null;
        _scroll.Offset = new Vector(0, section?.TranslatePoint(new Point(0, 0), _article) is { } place ? Math.Max(0, place.Y + 6) : 0);
    }, DispatcherPriority.Background);

    private void Search()
    {
        var words = (_search.Text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = Help.Articles.Where(a => words.All(w => a.Source.Contains(w, StringComparison.CurrentCultureIgnoreCase))).ToList();
        _selectingInCode = true;
        _contents.ItemsSource = found;
        _contents.SelectedItem = found.FirstOrDefault(a => a.Id == _topic.Split('#')[0]);
        _selectingInCode = false;
        _nothing.IsVisible = found.Count == 0;
    }

    private void Fill(Help.Article article)
    {
        _sections.Clear();
        _article.Children.Clear();
        _article.Children.Add(Ui.Text(article.Title, 20, color: "#1E395B"));
        foreach (var block in article.Blocks)
        {
            Control control = block.Kind switch
            {
                '#' => new Border { Child = Ui.Text(block.Text, 14.5, bold: true, color: "#1E395B"), Margin = new Thickness(-6, 8, 0, 0), Padding = new Thickness(6, 2) },
                '-' => Point("•", block.Text),
                '1' => Point(block.Number + ".", block.Text),
                '`' => new Border
                {
                    Background = Look.Brush("#F3F3F3"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(8, 5),
                    Child = new SelectableTextBlock { Text = block.Text, TextWrapping = TextWrapping.Wrap, FontFamily = Ui.Fixed },
                },
                _ => Rich(block.Text),
            };
            if (block.Kind == '#') _sections[block.Anchor] = (Border)control;
            _article.Children.Add(control);
        }
    }

    private Grid Point(string mark, string text) => new() { ColumnDefinitions = new("22,*"), Children = { new TextBlock { Text = mark, FontSize = 13, Margin = new Thickness(6, 0, 0, 0) }, Rich(text).At(0, 1) } };

    [GeneratedRegex(@"\*\*(?<bold>.+?)\*\*|`(?<code>.+?)`|\[(?<link>.+?)\]\((?<topic>.+?)\)")] private static partial Regex Markup();

    private TextBlock Rich(string text)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 19, Inlines = [], Background = Brushes.Transparent };
        var links = new List<(int Start, int End, string Topic)>();
        var (at, length) = (0, 0);
        foreach (Match match in Markup().Matches(text))
        {
            Add(new Run(text[at..match.Index]));
            at = match.Index + match.Length;
            if (match.Groups["bold"].Success) Add(new Run(match.Groups["bold"].Value) { FontWeight = FontWeight.Bold });
            else if (match.Groups["code"].Success) Add(new Run(match.Groups["code"].Value) { FontFamily = Ui.Fixed, FontSize = 12 });
            else
            {
                links.Add((length, length + match.Groups["link"].Length, match.Groups["topic"].Value));
                Add(new Run(match.Groups["link"].Value) { Foreground = Look.Brush("#003399"), TextDecorations = TextDecorations.Underline });
            }
        }
        Add(new Run(text[at..]));
        if (links.Count == 0) return block;

        // The links are part of the text, because a control inside a line would not line up with it.
        block.PointerMoved += (_, e) => block.Cursor = LinkAt(e.GetPosition(block)) is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        block.Tapped += (_, e) => { if (LinkAt(e.GetPosition(block)) is { } topic) Go(topic); };
        return block;

        void Add(Run run) { block.Inlines.Add(run); length += run.Text!.Length; }
        string? LinkAt(Point point)
        {
            var hit = block.TextLayout.HitTestPoint(point);
            return hit.IsInside ? links.FirstOrDefault(l => hit.TextPosition >= l.Start && hit.TextPosition < l.End).Topic : null;
        }
    }
}
