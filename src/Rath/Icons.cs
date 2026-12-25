using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ModernIIS.Rath;

/// <summary>The logo of the program. It is made from Logo/logo.svg.</summary>
internal static class Logo
{
    public static Stream Open() => typeof(Logo).Assembly.GetManifestResourceStream("logo.png")!;
    public static Image Get(double size) { using var picture = Open(); return new() { Source = new Avalonia.Media.Imaging.Bitmap(picture), Width = size, Height = size }; }
}

/// <summary>Hand-drawn icons in the spirit of the original, on a 32 by 32 canvas.</summary>
internal static class Icons
{
    private static readonly Dictionary<string, (string Path, string Fill, string? Stroke)[]> Shapes = new()
    {
        ["server"] = [("M8,3 L22,3 L22,29 L8,29 Z", "#D6DEE8", "#5B6B80"), ("M22,3 L26,6 L26,29 L22,29 Z", "#A9B7C8", "#5B6B80"), ("M10,6 L20,6 L20,9 L10,9 Z M10,11 L20,11 L20,14 L10,14 Z", "#6D8099", null), ("M17,23 A1.7,1.7 0 1 0 20.4,23 A1.7,1.7 0 1 0 17,23 Z", "#3DBB3D", null)],
        ["globe"] = [("M3,16 A13,13 0 1 0 29,16 A13,13 0 1 0 3,16 Z", "#4F9BE0", "#1F5C9C"), ("M8,8 Q13,4 17,6 Q19,10 14,12 Q14,16 10,17 Q6,15 5,13 Z M18,14 Q24,11 27,15 Q26,22 20,26 Q17,22 18,19 Z", "#6CC04A", null), ("M8,8 A11,11 0 0 1 16,4.5 A14,10 0 0 0 7,12 Z", "#80FFFFFF", null)],
        ["pools"] = [("M4,9 L15,5 L26,9 L15,13 Z", "#BFD7F2", "#456B99"), ("M4,9 L4,20 L15,25 L15,13 Z", "#7FA9D9", "#456B99"), ("M26,9 L26,20 L15,25 L15,13 Z", "#5A8AC4", "#456B99"), ("M17,23 A6,6 0 1 0 29,23 A6,6 0 1 0 17,23 Z M21,23 A2,2 0 1 0 25,23 A2,2 0 1 0 21,23 Z", "#F0B63A", "#A6761A")],
        ["folder"] = [("M3,8 L12,8 L14,11 L28,11 L28,26 L3,26 Z", "#E9B949", "#A97F1E"), ("M3,14 L29,14 L28,26 L3,26 Z", "#FFDE86", "#A97F1E")],
        ["workers"] = [("M11,16 m-8,0 a8,8 0 1,0 16,0 a8,8 0 1,0 -16,0 Z M11,16 m-3,0 a3,3 0 1,0 6,0 a3,3 0 1,0 -6,0 Z", "#9FB4CC", "#4D6480"), ("M22,22 m-6,0 a6,6 0 1,0 12,0 a6,6 0 1,0 -12,0 Z M22,22 m-2,0 a2,2 0 1,0 4,0 a2,2 0 1,0 -4,0 Z", "#F0B63A", "#A6761A")],
        ["events"] = [("M6,3 L23,3 L27,7 L27,29 L6,29 Z", "#FFFFFF", "#6B7B8F"), ("M9,9 L23,9 M9,14 L23,14 M9,19 L18,19", "#00000000", "#8CA0B8"), ("M17,29 L23,17 L29,29 Z", "#FFD23E", "#A9821A"), ("M22.4,21 L23.6,21 L23.4,25.5 L22.6,25.5 Z M22.4,26.4 L23.6,26.4 L23.6,27.6 L22.4,27.6 Z", "#333333", null)],
        ["console"] = [("M3,5 L29,5 L29,27 L3,27 Z", "#1E1E1E", "#6B7B8F"), ("M3,5 L29,5 L29,9 L3,9 Z", "#5A8AC4", "#6B7B8F"), ("M7,13 L11,16.5 L7,20 M13,21 L20,21", "#00000000", "#FFFFFF")],
        ["bindings"] = [("M4,12 L13,12 L13,20 L4,20 Z", "#9FC3EA", "#3E6A9C"), ("M19,12 L28,12 L28,20 L19,20 Z", "#9FC3EA", "#3E6A9C"), ("M11,14.5 L21,14.5 L21,17.5 L11,17.5 Z", "#F0B63A", "#A6761A")],
        ["certificate"] = [("M3,5 L29,5 L29,23 L3,23 Z", "#FFFFFF", "#6B7B8F"), ("M7,10 L25,10 M7,14 L20,14 M7,18 L15,18", "#00000000", "#8CA0B8"), ("M19,22 L18,31 L22.5,28 L27,31 L26,22 Z", "#D13438", "#8E1E22"), ("M17,19 A5.5,5.5 0 1 0 28,19 A5.5,5.5 0 1 0 17,19 Z", "#F0B63A", "#A6761A")],
        ["history"] = [("M4,16 A12,12 0 1 0 28,16 A12,12 0 1 0 4,16 Z", "#FFFFFF", "#456B99"), ("M16,8 L16,16 L22,19", "#00000000", "#1E395B"), ("M1,12 L11,12 L6,19 Z", "#3FAE3F", "#237023")],
        ["deploy"] = [("M16,3 L27,8 L27,20 L16,26 L5,20 L5,8 Z", "#E3C08A", "#8A6534"), ("M5,8 L16,13 L27,8 M16,13 L16,26", "#00000000", "#8A6534"), ("M20,31 L20,24 L15,24 L22.5,15 L30,24 L25,24 L25,31 Z", "#3FAE3F", "#237023")],
        ["proxy"] = [("M3,12 L11,12 L11,20 L3,20 Z", "#9FC3EA", "#3E6A9C"), ("M21,4 L29,4 L29,12 L21,12 Z M21,20 L29,20 L29,28 L21,28 Z", "#6CC04A", "#237023"), ("M11,16 L16,16 L16,8 L21,8 M16,16 L16,24 L21,24", "#00000000", "#456B99")],
        ["rules"] = [("M4,4 L28,4 L28,28 L4,28 Z", "#FFFFFF", "#6B7B8F"), ("M8,22 L14,10 M13,22 L19,10", "#00000000", "#456B99"), ("M18,17 L23,17 L23,13 L30,19 L23,25 L23,21 L18,21 Z", "#3FAE3F", "#237023")],
        ["headers"] = [("M4,4 L28,4 L28,28 L4,28 Z", "#FFFFFF", "#6B7B8F"), ("M4,4 L28,4 L28,11 L4,11 Z", "#F0B63A", "#A6761A"), ("M8,16 L24,16 M8,20 L24,20 M8,24 L17,24", "#00000000", "#8CA0B8")],
        ["restrict"] = [("M16,2 L28,6 L28,15 Q27,25 16,30 Q5,25 4,15 L4,6 Z", "#9FC3EA", "#3E6A9C"), ("M10,14 L22,14 L22,18 L10,18 Z", "#D13438", "#8E1E22")],
        ["components"] = [("M4,4 L15,4 L15,15 L4,15 Z", "#9FC3EA", "#3E6A9C"), ("M17,4 L28,4 L28,15 L17,15 Z", "#F0B63A", "#A6761A"), ("M4,17 L15,17 L15,28 L4,28 Z", "#6CC04A", "#237023"), ("M17,17 L28,17 L28,28 L17,28 Z", "#D6DEE8", "#5B6B80")],
        ["settings"] = [("M4,4 L24,4 L24,28 L4,28 Z", "#FFFFFF", "#6B7B8F"), ("M7,8 L10,8 L10,11 L7,11 Z M7,14 L10,14 L10,17 L7,17 Z M7,20 L10,20 L10,23 L7,23 Z", "#5A8AC4", null), ("M12,9.5 L21,9.5 M12,15.5 L21,15.5 M12,21.5 L17,21.5", "#00000000", "#8CA0B8"), ("M17,24 L25,14 L29,17 L21,27 L16,28 Z", "#F0B63A", "#A6761A")],
        ["users"] = [("M4,28 Q4,17 13,17 Q22,17 22,28 Z", "#5A8AC4", "#2F5583"), ("M7.5,10 A5.5,5.5 0 1 0 18.5,10 A5.5,5.5 0 1 0 7.5,10 Z", "#F3CFA8", "#A97F4E"), ("M22,14 A4,4 0 1 1 27,18 L27,29 L24,29 L24,27 L22,27 L22,25 L24,25 L24,18 A4,4 0 0 1 22,14 Z", "#F0B63A", "#A6761A")],
        ["redirects"] = [("M3,5 L15,5 L15,27 L3,27 Z", "#FFFFFF", "#6B7B8F"), ("M6,10 L12,10 M6,14 L12,14", "#00000000", "#8CA0B8"), ("M10,18 L21,18 L21,13 L30,20.5 L21,28 L21,23 L10,23 Z", "#F0B63A", "#A6761A")],
        ["limits"] = [("M3,20 A13,13 0 0 1 29,20 L29,25 L3,25 Z", "#FFFFFF", "#6B7B8F"), ("M22,9 A13,13 0 0 1 29,20 L24,20 A8,8 0 0 0 19.5,13 Z", "#D13438", "#8E1E22"), ("M15,22 L20,10 M8,20 L6,20 M10,13 L9,12", "#00000000", "#1E395B")],
        ["files"] = [("M10,3 L22,3 L27,8 L27,23 L10,23 Z", "#FFFFFF", "#6B7B8F"), ("M5,9 L17,9 L22,14 L22,29 L5,29 Z", "#EAF1FA", "#6B7B8F"), ("M8,16 L18,16 M8,20 L18,20 M8,24 L14,24", "#00000000", "#5A8AC4")],
        ["errorpages"] = [("M6,3 L21,3 L27,9 L27,29 L6,29 Z", "#FFFFFF", "#6B7B8F"), ("M10,18 A6.5,6.5 0 1 0 23,18 A6.5,6.5 0 1 0 10,18 Z", "#D13438", "#8E1E22"), ("M14,15.5 L19,20.5 M19,15.5 L14,20.5", "#00000000", "#FFFFFF")],
        ["maintenance"] = [("M16,3 L30,28 L2,28 Z", "#FFD23E", "#A9821A"), ("M14.8,11 L17.2,11 L16.7,20 L15.3,20 Z M14.8,22 L17.2,22 L17.2,24.6 L14.8,24.6 Z", "#333333", null)],
        ["recycling"] = [("M16,4 A12,12 0 0 1 27.5,13 L30,12 L27,20 L20,15 L23,14 A7.5,7.5 0 0 0 16,8.5 Z", "#3FAE3F", "#237023"), ("M16,28 A12,12 0 0 1 4.5,19 L2,20 L5,12 L12,17 L9,18 A7.5,7.5 0 0 0 16,23.5 Z", "#6CC04A", "#237023")],
        ["requests"] = [("M3,5 L29,5 L29,27 L3,27 Z", "#FFFFFF", "#6B7B8F"), ("M3,5 L29,5 L29,10 L3,10 Z", "#5A8AC4", "#2F5583"), ("M6,12.5 L26,12.5 L26,15.5 L6,15.5 Z", "#BFE3B4", null), ("M6,17 L26,17 L26,20 L6,20 Z", "#FFE58A", null), ("M6,21.5 L26,21.5 L26,24.5 L6,24.5 Z", "#F2A3A3", null)],
        ["slowest"] = [("M4,17 A11,11 0 1 0 26,17 A11,11 0 1 0 4,17 Z", "#FFFFFF", "#456B99"), ("M12,3 L18,3 L18,6 L12,6 Z M24,6 L27,9 L25,11 L22,8 Z", "#5A8AC4", "#2F5583"), ("M15,10 L15,17 L20,20", "#00000000", "#D13438")],
        ["errors"] = [("M10,3 L22,3 L29,10 L29,22 L22,29 L10,29 L3,22 L3,10 Z", "#D13438", "#8E1E22"), ("M14.6,8 L17.4,8 L16.9,18 L15.1,18 Z M14.5,20.5 L17.5,20.5 L17.5,23.5 L14.5,23.5 Z", "#FFFFFF", null)],
        ["load"] = [("M3,5 L29,5 L29,27 L3,27 Z", "#FFFFFF", "#6B7B8F"), ("M4,26 L4,20 L9,16 L14,19 L20,9 L24,14 L28,11 L28,26 Z", "#D9C8EA", null), ("M4,20 L9,16 L14,19 L20,9 L24,14 L28,11", "#00000000", "#8A5AB8")],
        ["tasks"] = [("M4,6 L28,6 L28,28 L4,28 Z", "#FFFFFF", "#6B7B8F"), ("M4,6 L28,6 L28,11 L4,11 Z", "#D13438", "#8E1E22"), ("M8,3 L11,3 L11,8 L8,8 Z M21,3 L24,3 L24,8 L21,8 Z", "#D6DEE8", "#5B6B80"), ("M9,19 A7,7 0 1 0 23,19 A7,7 0 1 0 9,19 Z M16,14.5 L16,19 L19,21", "#00000000", "#456B99")],
        ["check"] = [("M3,13 A10,10 0 1 0 23,13 A10,10 0 1 0 3,13 Z", "#EAF4FF", "#456B99"), ("M20,21 L22.5,18.5 L30,26 L27,29 Z", "#F0B63A", "#A6761A"), ("M8,13 L12,17 L18,9", "#00000000", "#3FAE3F")],
        ["unlock"] = [("M9,15 L9,10 A6,6 0 0 1 21,8 L18,9 A3,3 0 0 0 12,10 L12,15 Z", "#D6DEE8", "#5B6B80"), ("M6,15 L26,15 L26,29 L6,29 Z", "#F0B63A", "#A6761A"), ("M14.5,20 L17.5,20 L17.5,25 L14.5,25 Z", "#5B4210", null)],
        ["share"] = [("M9,16 L23,7 M9,16 L23,25", "#00000000", "#456B99"), ("M4,16 A4.5,4.5 0 1 0 13,16 A4.5,4.5 0 1 0 4,16 Z", "#5A8AC4", "#2F5583"), ("M19,7 A4.5,4.5 0 1 0 28,7 A4.5,4.5 0 1 0 19,7 Z M19,25 A4.5,4.5 0 1 0 28,25 A4.5,4.5 0 1 0 19,25 Z", "#6CC04A", "#237023")],
        ["qr"] = [("M3,3 L29,3 L29,29 L3,29 Z", "#FFFFFF", "#6B7B8F"), ("M6,6 L13,6 L13,13 L6,13 Z M19,6 L26,6 L26,13 L19,13 Z M6,19 L13,19 L13,26 L6,26 Z M16,16 L19,16 L19,19 L16,19 Z M20,20 L23,20 L23,23 L20,23 Z M23,16 L26,16 L26,19 L23,19 Z M16,23 L19,23 L19,26 L16,26 Z M23,23 L26,23 L26,26 L23,26 Z", "#222222", null), ("M8.3,8.3 L10.7,8.3 L10.7,10.7 L8.3,10.7 Z M21.3,8.3 L23.7,8.3 L23.7,10.7 L21.3,10.7 Z M8.3,21.3 L10.7,21.3 L10.7,23.7 L8.3,23.7 Z", "#FFFFFF", null)],
        ["mail"] = [("M3,7 L29,7 L29,26 L3,26 Z", "#FFFFFF", "#6B7B8F"), ("M3,7 L16,18 L29,7", "#EAF1FA", "#6B7B8F"), ("M20,24 A4.5,4.5 0 1 0 29,24 A4.5,4.5 0 1 0 20,24 Z", "#D13438", "#8E1E22")],
        ["start"] = [("M9,5 L26,16 L9,27 Z", "#3FAE3F", "#237023")],
        ["stop"] = [("M7,7 L25,7 L25,25 L7,25 Z", "#33383F", "#111111")],
        ["restart"] = [("M16,5 A11,11 0 1 1 5,16 L9,16 A7,7 0 1 0 16,9 L16,13 L8,7 L16,1 Z", "#3FAE3F", "#237023")],
        ["add"] = [("M3,13 A10,10 0 1 0 23,13 A10,10 0 1 0 3,13 Z", "#4F9BE0", "#1F5C9C"), ("M20,17 L25,17 L25,21 L29,21 L29,26 L25,26 L25,30 L20,30 L20,26 L16,26 L16,21 L20,21 Z", "#3FAE3F", "#FFFFFF")],
        ["remove"] = [("M7,4 L16,13 L25,4 L28,7 L19,16 L28,25 L25,28 L16,19 L7,28 L4,25 L13,16 L4,7 Z", "#D13438", "#8E1E22")],
        ["back"] = [("M19,7 L10,16 L19,25 L19,19 L25,19 L25,13 L19,13 Z", "#FFFFFF", null)],
        ["forward"] = [("M13,7 L22,16 L13,25 L13,19 L7,19 L7,13 L13,13 Z", "#FFFFFF", null)],
        ["stopped-badge"] = [("M15,15 L31,15 L31,31 L15,31 Z", "#33383F", "#FFFFFF")],
        ["warning-badge"] = [("M22,12 L32,31 L12,31 Z", "#FFD23E", "#8A6A10"), ("M21.2,18 L22.8,18 L22.5,25 L21.5,25 Z M21.2,26.5 L22.8,26.5 L22.8,28.5 L21.2,28.5 Z", "#222222", null)],
    };

    public static Control Get(string name, double size = 16, string? badge = null)
    {
        if (name == "help") return Help(size);
        var canvas = new Canvas { Width = 32, Height = 32 };
        foreach (var (path, fill, stroke) in badge is null ? Shapes[name] : [.. Shapes[name], .. Shapes[badge]])
            canvas.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(path), Fill = fill == "#33383F" ? Look.Brush(fill) : Brush.Parse(fill),
                Stroke = stroke is null ? null : Brush.Parse(stroke), StrokeThickness = 1.4, StrokeJoin = PenLineJoin.Round,
            });
        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    private static Border Help(double size) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = Brush.Parse("#2F74C0"),
        Child = new TextBlock { Text = "?", FontSize = size * 0.76, FontWeight = FontWeight.Bold, Foreground = Brushes.White, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
    };
}
