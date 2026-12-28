using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>The way of a request through a website, with what happens at every step. It is also a summary of how the website is set up.</summary>
internal sealed class TrafficDiagram : UserControl
{
    private const string Good = "#237023", Bad = "#A80000", Off = "#777777", Dark = "#1E395B";
    private enum Mark { Yes, No, Wrong, Plain }
    private sealed record Line(Mark Mark, string Text);
    private sealed record Box(string Icon, string Title, string Color, IReadOnlyList<Line> Lines, string Path = "")
    {
        public string Key => $"{Icon}|{Title}|{Color}|{Path}|{string.Join('|', Lines)}";
    }
    private string _key = "";

    public TrafficDiagram() => Margin = new Thickness(0, 8, 0, 12);

    public void Show(SiteState site, PoolState? pool, ServerState server, Statistics? statistics)
    {
        var config = site.Config;
        var open = site.State == RunState.Started && !config.Maintenance.On;
        List<Box> boxes = [Visitors(config, server), Proxy(config, server), .. Targets(site, pool, server)];
        var numbers = statistics is null ? "" : $"{statistics.Requests:N0} request{(statistics.Requests == 1 ? "" : "s")}";
        var time = (statistics?.Typical ?? statistics?.Milliseconds) is { } ms ? ms >= 1000 ? $"{ms / 1000:N1} s" : $"{ms:N0} ms" : "";
        // Made again only when it says something else, or a tip would disappear under the mouse.
        if (_key == (_key = $"{open}|{numbers}|{time}|{string.Join('\n', boxes.Select(b => b.Key))}")) return;

        var targets = Ui.Column(8);
        foreach (var target in boxes.Skip(2))
        {
            var row = new Grid { ColumnDefinitions = new("78,*"), Children = { Arrow(target.Path != "" ? target.Path : time, open && target.Color != Bad && target.Color != Off, target.Color == Bad), Draw(target).At(0, 1) } };
            targets.Children.Add(row);
        }
        Content = new Grid { ColumnDefinitions = new("3*,84,4*,5*"), Children = { Draw(boxes[0]), Arrow(numbers, open, false).At(0, 1), Draw(boxes[1]).At(0, 2), targets.At(0, 3) } };
    }

    private static Box Visitors(SiteConfig site, ServerState server) => new("users", "Visitors", Dark,
        [.. site.Bindings.Select(b => new Line(Mark.Plain, Ui.Address(b).GetLeftPart(UriPartial.Authority) is var address && b.Host == "" ? $"{b.Protocol}, port {b.Port}{(b.Address == "*" ? "" : " on " + b.Address)}" : address)),
         .. server.TrustedProxies.Count == 0 || site.HomeOnly ? [] : new[] { new Line(Mark.Plain, $"Directly, or through {string.Join(", ", server.TrustedProxies)}") }]);

    private static Box Proxy(SiteConfig site, ServerState server)
    {
        List<Line> lines = [];
        if (site.Maintenance.On) lines.Add(new(Mark.Wrong, "Shows the maintenance page"));
        var names = site.Bindings.Where(b => b.Protocol == "https").Select(b => b.Certificate).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var name in names)
        {
            var certificate = server.Certificates.FirstOrDefault(c => c.Config.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            lines.Add(certificate?.Problem is not null ? new(Mark.Wrong, $"The certificate {name} has a problem") : new(Mark.Yes, $"https{(certificate?.Expires is { } end ? $", certificate until {end.ToLocalTime():yyyy-MM-dd}" : "")}"));
        }
        if (names.Count == 0) lines.Add(new(Mark.No, "No https"));
        else if (site.Bindings.Any(b => b.Protocol == "http")) lines.Add(site.RedirectToHttps ? new(Mark.Yes, "Sends http visitors to https") : new(Mark.No, "Visitors can still use http"));
        if (site.HomeOnly) lines.Add(new(Mark.Yes, "Only for the home network"));
        if (site.AllowedAddresses.Count > 0) lines.Add(new(Mark.Yes, $"Only for {Count(site.AllowedAddresses.Count, "address", "addresses")}"));
        if (site.BlockedAddresses.Count > 0) lines.Add(new(Mark.Yes, $"Refuses {Count(site.BlockedAddresses.Count, "address", "addresses")}"));
        if (site.SignIn.IsOn) lines.Add(new(Mark.Yes, "Asks visitors to sign in"));
        var l = site.Limits;
        lines.Add(l.BlockAttackers ? new(Mark.Yes, "Shuts out attackers") : new(Mark.No, "Attackers are not shut out"));
        lines.Add(l.RequestsPerMinute > 0 ? new(Mark.Yes, $"At most {l.RequestsPerMinute:N0} requests a minute per visitor") : new(Mark.No, "No limit for one visitor"));
        lines.Add(site.SafeHeaders ? new(Mark.Yes, "Adds safe headers") : new(Mark.No, "Adds no safe headers"));
        if (site.Redirects.Count > 0) lines.Add(new(Mark.Plain, Count(site.Redirects.Count, "redirect", "redirects")));
        return new("server", "Modern IIS", Dark, lines);
    }

    private static IEnumerable<Box> Targets(SiteState site, PoolState? pool, ServerState server)
    {
        var config = site.Config;
        if (config.Type == SiteType.Proxy)
            foreach (var address in config.Forwarding.MoreServers.Prepend(config.ForwardTo)) yield return Other(address, "");
        else
        {
            var state = site.State != RunState.Started ? RunState.Stopped : pool?.State ?? RunState.Stopped;
            List<Line> lines = [new(Mark.Plain, config.Deployment?.Repository ?? config.PhysicalPath)];
            if (pool?.Pid is { } pid) lines.Add(new(Mark.Plain, $"Process {pid}{(pool.ProcessName == "" ? "" : $" ({pool.ProcessName})")}, {pool.MemoryBytes / 1024 / 1024:N0} MB"));
            foreach (var other in pool?.Others.Take(3) ?? []) lines.Add(new(Mark.Plain, "Started " + StatusPanel.Describe(other)));
            if (pool is not null) lines.Add(new(Mark.Plain, $"Runs as {pool.Account}"));
            if (pool is { RecentFailures: > 0 }) lines.Add(new(Mark.Wrong, $"Stopped unexpectedly {Count(pool.RecentFailures, "time", "times")}"));
            if (state != RunState.Started) lines.Insert(0, new(state == RunState.Failed ? Mark.Wrong : Mark.No, state.ToString()));
            yield return new(config.Type == SiteType.Static ? "files" : "workers", KindOf(config), state switch { RunState.Started or RunState.Starting or RunState.Sleeping => Good, RunState.Failed => Bad, _ => Off }, lines);
        }
        foreach (var rule in config.PathRules)
            if (rule.SiteId is { } id) yield return new("globe", server.Sites.FirstOrDefault(s => s.Config.Id == id)?.Config.Name ?? "A removed website", Good, [new(Mark.Plain, "Another website on this server")], rule.Path);
            else yield return Other(rule.ForwardTo, rule.Path);

        Box Other(string address, string path)
        {
            var down = site.Problem?.Contains(address.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) == true;
            return new("proxy", "Another web server", down ? Bad : site.State == RunState.Started ? Good : Off, [new(Mark.Plain, address), .. down ? new[] { new Line(Mark.Wrong, "Does not answer") } : []], path);
        }
    }

    public static string KindOf(SiteConfig site) => site.Type switch { SiteType.App => ".NET app", SiteType.Static => "Static files", SiteType.Node => "Node.js app", SiteType.Python => "Python app", _ => "Reverse proxy" };

    private static string Count(int number, string one, string more) => $"{number} {(number == 1 ? one : more)}";

    private static Border Draw(Box box)
    {
        var lines = Ui.Column(2, Ui.Row(Icons.Get(box.Icon, 18), Ui.Text(box.Title, bold: true, color: box.Color)));
        foreach (var (mark, text) in box.Lines)
        {
            var (sign, color) = mark switch { Mark.Yes => ("✓", Good), Mark.No => ("–", Off), Mark.Wrong => ("!", Bad), _ => ("", "#222222") };
            var words = Ui.Text(text, 11.5, color: color == Good ? "#222222" : color);
            lines.Children.Add(sign == "" ? words : new DockPanel { Children = { new Border { Width = 14, Child = Ui.Text(sign, 11.5, bold: true, color: color) }.DockTo(Dock.Left), words } });
        }
        return new() { BorderBrush = Look.Brush(box.Color == Bad ? Bad : "#9DB2CC"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Background = Look.Brush("#F8FBFF"), Padding = new Thickness(8, 6), VerticalAlignment = VerticalAlignment.Top, Child = lines };
    }

    private static StackPanel Arrow(string text, bool open, bool broken)
    {
        var color = Look.Brush(broken ? Bad : open ? "#2E8B2E" : "#AAAAAA");
        var words = Ui.Text(text, 11, color: "#444444");
        (words.TextAlignment, words.MinHeight) = (TextAlignment.Center, 15);
        var line = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M0,5 L60,5 M53,0 L61,5 L53,10"), Stroke = color, StrokeThickness = 2, Width = 63, Height = 11, HorizontalAlignment = HorizontalAlignment.Center };
        if (!open) line.StrokeDashArray = [3, 2];
        return new() { Spacing = 1, Margin = new Thickness(4, 8, 4, 0), Children = { words, line } };
    }
}
