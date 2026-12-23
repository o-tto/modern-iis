using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>Requests and response times above the features, in the style of Activity Monitor and Resource Monitor.</summary>
internal sealed class Dashboard : UserControl
{
    private static StatisticsPeriod _period = StatisticsPeriod.Hour; // the same on every page

    private readonly Chart _requests = new("Requests", "#2E8B2E", n => n.ToString("N0", CultureInfo.CurrentCulture), 5);
    private readonly Chart _times = new("Typical Response Time", "#2A6FBB", Duration, 10);
    private readonly TextBlock _empty = Ui.Text("", color: "#555555");

    public StatisticsPeriod Period => _period;

    private readonly TextBlock _machine = Ui.Text("");

    /// <summary>How the computer is doing, only on the page of the server.</summary>
    public void Show(MachineState? machine)
    {
        if (machine is not { MemoryTotal: > 0 } m) { _machine.Text = ""; return; }
        List<string> parts = [$"Processor {m.Cpu:N0}%", $"Memory {Size(m.MemoryUsed)} of {Size(m.MemoryTotal)}", $"Proxy {m.ProxyMemory / 1024 / 1024:N0} MB"];
        if (m.DiskTotal > 0) parts.Insert(2, $"Disk {Size(m.DiskFree)} free of {Size(m.DiskTotal)}");
        _machine.Text = string.Join("     ", parts);
        // Almost full: a server without room cannot save or log anything.
        _machine.Foreground = Brush.Parse(m.MemoryUsed > m.MemoryTotal * 0.95 || m.DiskTotal > 0 && m.DiskFree < Math.Min(m.DiskTotal * 0.05, 5e9) ? "#A80000" : "#222222");

        static string Size(long bytes) => bytes >= 1e12 ? $"{bytes / 1024.0 / 1024 / 1024 / 1024:N1} TB" : bytes >= 1e10 ? $"{bytes / 1024.0 / 1024 / 1024:N0} GB" : $"{bytes / 1024.0 / 1024 / 1024:N1} GB";
    }

    public Dashboard(Action changed)
    {
        var choice = new ComboBox { ItemsSource = new[] { "Last minute", "Last hour", "Last day", "Last week" }, SelectedIndex = (int)_period, Width = 120 };
        choice.SelectionChanged += (_, _) => { _period = (StatisticsPeriod)choice.SelectedIndex; changed(); };
        var charts = new Grid { ColumnDefinitions = new("*,12,*"), Children = { _requests, _times.At(0, 2) } };
        Content = Ui.Column(6, Ui.Row(Ui.Text("Show:"), choice, _empty, _machine), charts);
        _machine.Margin = new Thickness(14, 0, 0, 0);
        Margin = new Thickness(0, 6, 0, 12);
    }

    public void Show(Statistics? statistics)
    {
        if (statistics is not null)
        {
            _requests.Show([.. statistics.Points.Select(p => (double?)p.Requests)], statistics.Start, statistics.StepSeconds, statistics.Requests);
            // Older numbers only have an average.
            _times.Show([.. statistics.Points.Select(p => p.Typical ?? p.Milliseconds)], statistics.Start, statistics.StepSeconds, statistics.Typical, statistics.Milliseconds is { } average ? $"average {Duration(average)}" : "");
        }
        _empty.Text = statistics is { Requests: 0 } ? "No requests in this period." : statistics is { Errors: > 0 } ? $"{statistics.Errors:N0} failed." : "";
        _empty.Foreground = Brush.Parse(statistics is { Errors: > 0 } ? "#A80000" : "#555555");
    }

    private static string Duration(double ms) => ms >= 10_000 ? (ms / 1000).ToString("N0") + " s" : ms >= 1000 ? (ms / 1000).ToString("N1") + " s" : ms.ToString(ms >= 10 || ms == 0 ? "N0" : "N1") + " ms";
}

/// <summary>One measure over time. Point at it to read a value.</summary>
internal sealed class Chart : Control
{
    private const double Top = 19, Bottom = 17, Side = 1;
    private static readonly IPen Grid = new Pen(Brush.Parse("#DCE8DC")), Frame = new Pen(Brush.Parse("#9DB2CC")), Cross = new Pen(Brush.Parse("#6B7B8F"));
    private static readonly IBrush Ink = Brush.Parse("#1E1E1E"), Quiet = Brush.Parse("#555555");
    private readonly string _title;
    private readonly IPen _line;
    private readonly IBrush _color, _area;
    private readonly Func<double, string> _format;
    private readonly double _smallestScale;
    private double?[]? _data;
    private DateTimeOffset _start;
    private double _step;
    private double? _headline, _pointer;
    private string _note = "";

    public Chart(string title, string color, Func<double, string> format, double smallestScale)
    {
        (_title, _format, _smallestScale) = (title, format, smallestScale);
        _color = Brush.Parse(color);
        _area = new SolidColorBrush(Color.Parse(color), 0.18);
        _line = new Pen(_color, 2, lineJoin: PenLineJoin.Round, lineCap: PenLineCap.Round);
        Height = 118;
        ClipToBounds = true;
    }

    /// <param name="data">Null for a moment without a measurement.</param>
    public void Show(double?[] data, DateTimeOffset start, double stepSeconds, double? headline, string note = "") { (_data, _start, _step, _headline, _note) = (data, start, stepSeconds, headline, note); InvalidateVisual(); }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); _pointer = e.GetPosition(this).X; InvalidateVisual(); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); _pointer = null; InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size)); // or the pointer would only be noticed on a line
        var plot = new Rect(Side, Top, Math.Max(1, Bounds.Width - 2 * Side), Math.Max(1, Bounds.Height - Top - Bottom));
        context.FillRectangle(Brushes.White, plot);
        for (var i = 1; i < 10; i++) { var x = Math.Round(plot.X + plot.Width * i / 10) + 0.5; context.DrawLine(Grid, new(x, plot.Top), new(x, plot.Bottom)); }
        for (var i = 1; i < 4; i++) { var y = Math.Round(plot.Y + plot.Height * i / 4) + 0.5; context.DrawLine(Grid, new(plot.Left, y), new(plot.Right, y)); }

        var values = _data ?? [];
        var scale = Scale(Math.Max(_smallestScale, values.Max() ?? 0));
        Point At(int i, double value) => new(plot.X + plot.Width * (values.Length < 2 ? 0 : (double)i / (values.Length - 1)), plot.Bottom - plot.Height * value / scale);

        // A moment without measurements is a gap, not zero.
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] is null) continue;
            var start = i;
            while (i + 1 < values.Length && values[i + 1] is not null) i++;
            if (start == i) { context.DrawEllipse(_color, null, At(i, values[i]!.Value), 2.5, 2.5); continue; }
            var points = Enumerable.Range(start, i - start + 1).Select(n => At(n, values[n]!.Value)).ToList();
            context.DrawGeometry(_area, null, new PolylineGeometry([new(points[0].X, plot.Bottom), .. points, new(points[^1].X, plot.Bottom)], isFilled: true));
            context.DrawGeometry(null, _line, new PolylineGeometry(points, isFilled: false));
        }
        context.DrawRectangle(null, Frame, plot.Deflate(0.5));

        Write(context, _title + (_headline is { } h ? $": {_format(h)}" : "") + (_note == "" ? "" : $" ({_note})"), new(plot.X, 1), Ink, bold: true);
        Write(context, _format(scale), new(plot.Right, 1), Quiet, right: true);
        if (_data is null) return;
        Write(context, Moment(0), new(plot.X, plot.Bottom + 2), Quiet);
        Write(context, "now", new(plot.Right, plot.Bottom + 2), Quiet, right: true);

        if (_pointer is not { } pointer || values.Length < 2) return;
        var index = Math.Clamp((int)Math.Round((pointer - plot.X) / plot.Width * (values.Length - 1)), 0, values.Length - 1);
        var position = At(index, values[index] ?? 0);
        context.DrawLine(Cross, new(position.X, plot.Top), new(position.X, plot.Bottom));
        if (values[index] is not null) context.DrawEllipse(_color, new Pen(Brushes.White, 2), position, 4.5, 4.5);
        var text = Layout($"{Moment(index)}   {(values[index] is { } v ? _format(v) : "nothing")}", Ink, false);
        var box = new Rect(Math.Clamp(position.X + 8, plot.Left, Math.Max(plot.Left, plot.Right - text.Width - 12)), plot.Top + 5, text.Width + 10, text.Height + 6);
        context.DrawRectangle(Brush.Parse("#FFFFE1"), Cross, box);
        context.DrawText(text, new(box.X + 5, box.Y + 3));
    }

    private string Moment(int index)
    {
        var time = _start.AddSeconds(index * _step).ToLocalTime();
        return time.ToString(_step < 60 ? "HH:mm:ss" : _step < 3600 ? "HH:mm" : "ddd HH:mm", CultureInfo.CurrentCulture);
    }

    /// <summary>The next round number, so that the scale does not jump with every request.</summary>
    private static double Scale(double highest)
    {
        var power = Math.Pow(10, Math.Floor(Math.Log10(highest)));
        return new[] { 1, 2, 5, 10 }.Select(m => m * power).First(s => s >= highest * 0.999);
    }

    private static FormattedText Layout(string text, IBrush color, bool bold) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.Bold : FontWeight.Normal), 11, color);

    private static void Write(DrawingContext context, string text, Point at, IBrush color, bool bold = false, bool right = false)
    {
        var layout = Layout(text, color, bold);
        context.DrawText(layout, right ? at.WithX(at.X - layout.Width) : at);
    }
}
