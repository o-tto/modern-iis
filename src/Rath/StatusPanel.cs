using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>What a website does now, at the top of its page: from the click on Start until its start page answers.</summary>
internal sealed class StatusPanel : UserControl
{
    private const int Lines = 6;
    private readonly ControlClient _control;
    private readonly int _site;
    private readonly Border _icon = new() { VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top };
    private readonly TextBlock _title = Ui.Text("", 15, bold: true);
    private readonly TextBlock _detail = Ui.Text(""), _answer = Ui.Text("");
    private readonly ProgressBar _busy = new() { IsIndeterminate = true, Height = 5, Width = 260, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
    private readonly TextBlock _output = Ui.Text("", 11.5, color: "#D8D8D8");
    private readonly Border _console;
    private string _shownIcon = "";
    /// <summary>The process that was asked for its start page, so that this happens once for each.</summary>
    private object? _asked;
    /// <summary>Since when the site is busy, to count the seconds and to leave out what an earlier process wrote.</summary>
    private DateTimeOffset? _since;
    private (string Text, DateTimeOffset Until)? _announced;

    public StatusPanel(ControlClient control, int site)
    {
        (_control, _site) = (control, site);
        _output.FontFamily = Ui.Fixed;
        _output.TextWrapping = TextWrapping.NoWrap;
        _console = new Border { Background = Brush.Parse("#1E1E1E"), Padding = new Thickness(8, 5), Child = _output, ClipToBounds = true, IsVisible = false, Margin = new Thickness(0, 3, 0, 0) };
        var text = Ui.Column(4, Ui.Row(_title, Help.Icon("websites#status")), _busy, _detail, _answer, _console);
        Content = new DockPanel { Margin = new Thickness(6, 8, 6, 12), Children = { _icon.DockTo(Dock.Left), new Border { Child = text, Margin = new Thickness(12, 0, 0, 0) } } };
    }

    /// <summary>Something is on its way, so the window should look more often.</summary>
    public bool IsBusy { get; private set; }
    public bool WantsOutput { get; private set; } = true;

    /// <summary>Shown at once after a click, until the server says more.</summary>
    /// <param name="limit">How long to wait for the server before showing what it says anyway.</param>
    public void Announce(string text, int limit)
    {
        _announced = (text, DateTimeOffset.Now.AddSeconds(limit));
        _since = DateTimeOffset.Now;
        _asked = null;
        Present("restart", text, "#1E395B", "", busy: true);
        _answer.IsVisible = _console.IsVisible = false;
    }

    public void Show(SiteState site, PoolState? pool, OutputLine[] output)
    {
        var isProxy = site.Config.Type == SiteType.Proxy;
        var state = site.State != RunState.Started && pool?.State != RunState.Stopping ? RunState.Stopped : isProxy ? RunState.Started : pool?.State ?? RunState.Stopped;
        var step = site.Deployment?.Step;
        var moving = step is not null || state is RunState.Starting or RunState.Stopping;
        if (_announced is { } announced)
        {
            // The old state is still there for a moment, and would look as if the click did nothing.
            if (!moving && DateTimeOffset.Now < announced.Until && !(state == RunState.Started && (pool?.StartedAt ?? DateTimeOffset.Now) >= _since) && !(state == RunState.Started && pool?.Problem is not null) && !(state == RunState.Failed && _since < DateTimeOffset.Now.AddSeconds(-1))) return;
            _announced = null;
        }
        if (moving) _since ??= DateTimeOffset.Now; else if (state != RunState.Failed) _since = null;
        var seconds = _since is { } since ? (int)(DateTimeOffset.Now - since).TotalSeconds : 0;
        var waiting = seconds < 2 ? "" : $" {seconds} seconds so far.";

        if (step is not null) Present("deploy", "Updating...", "#1E395B", $"{step}.{waiting}{(state == RunState.Started ? " Visitors still get the version before it." : "")}", busy: true);
        else switch (state)
        {
            case RunState.Starting: Present("restart", "Starting...", "#1E395B", (pool!.RecentFailures > 0 ? $"It stopped {pool.RecentFailures} time(s), and is started again." : "Visitors wait until it is ready.") + waiting, busy: true); break;
            case RunState.Stopping: Present("restart", "Stopping...", "#1E395B", "The app finishes the requests that it is working on." + waiting, busy: true); break;
            case RunState.Started when isProxy: Present("start", "Started", "#237023", $"Sends visitors to {site.Config.ForwardTo}."); break;
            case RunState.Started: Present("start", "Started", "#237023", Describe(pool!)); break;
            case RunState.Sleeping: Present("stop", "Sleeping", "#555555", "Nobody visited it for a while. The next visitor starts it."); break;
            case RunState.Failed: Present("errors", "Failed", "#A80000", "It stopped too often, so the server does not try again. Solve the problem, and choose Start."); break;
            default: Present("stop", "Stopped", "#555555", site.State == RunState.Started ? "Its application pool is stopped. Choose Start in the Actions pane." : "Visitors cannot open this website. Choose Start in the Actions pane."); break;
        }

        // What the app says matters while you wait for it, and when it does not work.
        WantsOutput = !isProxy && state is RunState.Starting or RunState.Failed;
        var lines = WantsOutput ? output.Where(l => state == RunState.Failed || l.Time >= _since?.AddSeconds(-1)).TakeLast(Lines).Select(l => l.Text.Trim()).Where(l => l != "").ToList() : [];
        _output.Text = string.Join('\n', lines);
        _console.IsVisible = lines.Count > 0;

        _answer.IsVisible = state == RunState.Started && _answer.Text != "";
        object process = isProxy ? site.Config.ForwardTo : pool?.Pid ?? 0;
        if (state != RunState.Started || step is not null) { _asked = null; _answer.Text = ""; }
        else if (!process.Equals(_asked)) { _asked = process; _ = AskAsync(process); }
    }

    private async Task AskAsync(object process)
    {
        _answer.Text = "Asking for the start page...";
        _answer.Foreground = Look.Brush("#555555");
        _answer.IsVisible = true;
        SiteAnswer answer;
        try { answer = await _control.GetAnswerAsync(_site); }
        catch (ControlException) { answer = new(CheckLevel.Good, ""); } // the window itself says that there is no connection
        if (!process.Equals(_asked)) return; // replaced in the meantime
        _answer.Text = (answer.Title == "" ? "" : $"\"{answer.Title}\"  ") + answer.Text;
        _answer.Foreground = Look.Brush(answer.Level switch { CheckLevel.Good => "#237023", CheckLevel.Warning => "#8A6A10", _ => "#A80000" });
        _answer.IsVisible = answer.Text != "";
    }

    private void Present(string icon, string title, string color, string detail, bool busy = false)
    {
        if (_shownIcon != icon) { _shownIcon = icon; _icon.Child = Icons.Get(icon, 34); }
        (_title.Text, _title.Foreground, _detail.Text) = (title, Look.Brush(color), detail);
        _detail.IsVisible = detail != "";
        IsBusy = _busy.IsVisible = busy;
    }

    private static string Describe(PoolState pool)
    {
        var name = pool.ProcessName == "" ? "" : $" ({pool.ProcessName})";
        return $"Runs {(pool.StartedAt is { } start ? For(DateTimeOffset.Now - start) + " " : "")}as process {pool.Pid}{name}, with {pool.MemoryBytes / 1024 / 1024:N0} MB of memory."
            + (pool.Others.Count == 0 ? "" : $" It started {string.Join("; ", pool.Others.Take(4).Select(Describe))}{(pool.Others.Count > 4 ? "; and more" : "")}. Together: {pool.TotalMemoryBytes / 1024 / 1024:N0} MB.")
            + (pool.Problem is null ? "" : " A new process did not start, so this older one keeps running.");
    }

    public static string Describe(ProgramUse use) => $"{use.Name}{(use.Count > 1 ? $" ({use.Count})" : "")}, {use.Cpu:N0}% CPU, {use.Memory / 1024 / 1024:N0} MB";

    private static string For(TimeSpan time) => time.TotalSeconds < 5 ? "since a moment ago" : time.TotalMinutes < 1 ? $"for {(int)time.TotalSeconds} seconds"
        : time.TotalHours < 1 ? Count((int)time.TotalMinutes, "minute") : time.TotalDays < 1 ? Count((int)time.TotalHours, "hour") : Count((int)time.TotalDays, "day");
    private static string Count(int number, string what) => $"for {number} {what}{(number == 1 ? "" : "s")}";
}
