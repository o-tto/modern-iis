using System.Text.Json;
using Avalonia;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;

namespace ModernIIS.Rath;

/// <summary>
/// The colors of the manager: the classic light ones, and what they become in dark mode.
/// Everything that is drawn shares these brushes, so that a switch is visible at once in every open window.
/// </summary>
internal static class Look
{
    /// <summary>The light color is the name of a color in the code.</summary>
    private static readonly Dictionary<string, string> Dark = new()
    {
        // Text
        ["#000000"] = "#E2E2E2", ["#1E1E1E"] = "#E2E2E2", ["#222222"] = "#D8D8D8", ["#444444"] = "#B8B8B8", ["#555555"] = "#ABABAB", ["#777777"] = "#959595",
        ["#1E395B"] = "#A9CBF0", ["#1F3F6F"] = "#A9CBF0", ["#003399"] = "#82B6FF",
        ["#237023"] = "#7FCC7F", ["#8A6A10"] = "#E3B94A", ["#9A6700"] = "#E3B94A", ["#A80000"] = "#FF8F86", ["#C42B1C"] = "#FF8F86",
        ["#D8D8D8"] = "#D8D8D8", // the output of an app, which is always light on dark
        ["#33383F"] = "#C3C7CD", // the square of Stop, the only icon that is black
        // Backgrounds
        ["#FFFFFF"] = "#1E1F22", ["#F0F0F0"] = "#2B2D30", ["#F5F5F5"] = "#2B2D30", ["#F3F3F3"] = "#292B2F", ["#F8FBFF"] = "#272A2F", ["#E1E1E1"] = "#3C3F44",
        ["#FFFFE1"] = "#3A3A2E", ["#FFF4CC"] = "#4A4022", ["#FBD5D5"] = "#5A2C2C", ["#FFF3C4"] = "#4D4420", ["#DCEBFA"] = "#24394F",
        // Pointed at, or selected
        ["#E5F1FB"] = "#454D57", ["#E8F2FC"] = "#2B3440", ["#CCE4F9"] = "#2F4A66", ["#CCE8FF"] = "#2F4A66", ["#BCDFFA"] = "#375675",
        // Lines
        ["#C5D0DE"] = "#40454C", ["#C8C8C8"] = "#40454C", ["#E0E0E0"] = "#40454C", ["#9DB2CC"] = "#4B5664", ["#8E9DB0"] = "#5A6573", ["#ADADAD"] = "#5F646B", ["#AAAAAA"] = "#6E7278",
        ["#7DA2CE"] = "#5B86B5", ["#0078D7"] = "#4C9BE0", ["#DCE8DC"] = "#2D352D", ["#6B7B8F"] = "#8796A9",
        // Bars
        ["#F6F9FD"] = "#33373D", ["#D5E1F0"] = "#2A2D32", ["#EAF1FA"] = "#363C45", ["#C9D9EC"] = "#2D323A", ["#F4F8FD"] = "#30353C", ["#DCE7F4"] = "#2A2E34",
        // Charts
        ["#2E8B2E"] = "#5DBB5D", ["#2A6FBB"] = "#5F9FE3", ["#8A5AB8"] = "#B48EE0", ["#C2701E"] = "#E09A55",
    };

    private static readonly string File = Path.Combine(Updates.Folder, "look.json");
    private static readonly Dictionary<(string Color, double Opacity), SolidColorBrush> Brushes = [];
    private static readonly Dictionary<(string Top, string Bottom), LinearGradientBrush> Gradients = [];

    private sealed record Choice(bool Dark);

    public static bool IsDark { get; private set; } = Load();

    /// <summary>Changes every window, and remembers it for this user.</summary>
    public static void Use(bool dark)
    {
        IsDark = dark;
        Apply();
        try
        {
            Directory.CreateDirectory(Updates.Folder);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(new Choice(dark)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // then it is only for now
    }

    /// <summary>Text boxes, menus and the other parts of the theme have colors of their own.</summary>
    public static void Apply()
    {
        foreach (var (key, brush) in Brushes) brush.Color = Now(key.Color);
        foreach (var (key, brush) in Gradients) brush.GradientStops = Stops(key.Top, key.Bottom);
        if (Application.Current is { } app) app.RequestedThemeVariant = IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    /// <param name="color">The light color.</param>
    public static IBrush Brush(string color, double opacity = 1)
    {
        if (!Brushes.TryGetValue((color, opacity), out var brush)) Brushes[(color, opacity)] = brush = new SolidColorBrush(Now(color), opacity);
        return brush;
    }

    public static IBrush Gradient(string top, string bottom)
    {
        if (!Gradients.TryGetValue((top, bottom), out var brush))
            Gradients[(top, bottom)] = brush = new LinearGradientBrush { StartPoint = new(0, 0, RelativeUnit.Relative), EndPoint = new(0, 1, RelativeUnit.Relative), GradientStops = Stops(top, bottom) };
        return brush;
    }

    private static GradientStops Stops(string top, string bottom) => [new(Now(top), 0), new(Now(bottom), 1)];

    private static Color Now(string color) => Color.Parse(IsDark ? Dark[color] : color);

    private static bool Load()
    {
        try { return JsonSerializer.Deserialize<Choice>(System.IO.File.ReadAllText(File))?.Dark ?? false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; } // the classic look
    }
}

/// <summary>A color of <see cref="Look"/> in XAML.</summary>
public sealed class ShadeExtension(string color) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Look.Brush(color);
}
