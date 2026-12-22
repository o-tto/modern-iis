using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>Small building blocks shared by the window, pages and dialogs.</summary>
internal static class Ui
{
    public static readonly IBrush Line = Brush.Parse("#C5D0DE");

    public static TextBlock Text(string text, double size = 12, bool bold = false, string? color = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap,
        Foreground = color is null ? Brushes.Black : Brush.Parse(color), VerticalAlignment = VerticalAlignment.Center,
    };

    public static StackPanel Row(params Control[] children) => Stack(Orientation.Horizontal, 5, children);
    public static StackPanel Column(double spacing, params Control[] children) => Stack(Orientation.Vertical, spacing, children);

    private static StackPanel Stack(Orientation orientation, double spacing, Control[] children)
    {
        var panel = new StackPanel { Orientation = orientation, Spacing = spacing };
        panel.Children.AddRange(children);
        return panel;
    }

    public static Button DialogButton(string text, Action action)
    {
        var button = new Button { Content = text, Classes = { "dialog" } };
        button.Click += (_, _) => action();
        return button;
    }

    public static StackPanel Labeled(string label, Control control)
    {
        if (!double.IsNaN(control.Width)) control.HorizontalAlignment = HorizontalAlignment.Left;
        return Column(3, Text(label), control);
    }

    public static T At<T>(this T control, int row, int column, int columnSpan = 1) where T : Control
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        Grid.SetColumnSpan(control, columnSpan);
        return control;
    }

    public static T DockTo<T>(this T control, Dock dock) where T : Control { DockPanel.SetDock(control, dock); return control; }

    /// <summary>A sortable list. Columns are the public properties of the row type.</summary>
    public static DataGrid List(params (string Header, string Property, double Width)[] columns)
    {
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, CanUserResizeColumns = true, SelectionMode = DataGridSelectionMode.Single };
        foreach (var (header, property, width) in columns)
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = header, Binding = new ReflectionBinding(property),
                Width = width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width),
            });
        return grid;
    }

    public static string Describe(BindingConfig b) => $"{(b.Host == "" ? "" : b.Host + " on ")}{b.Address}:{b.Port} ({b.Protocol})";

    public static Uri Address(BindingConfig b)
    {
        var host = b.Host != "" ? b.Host.Replace("*.", "www.") : b.Address == "*" ? "localhost" : b.Address.Contains(':') ? $"[{b.Address}]" : b.Address;
        return new UriBuilder(b.Protocol, host, b.Port).Uri;
    }
}
