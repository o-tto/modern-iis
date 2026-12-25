using System.Collections;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>Small building blocks shared by the window, pages and dialogs.</summary>
internal static class Ui
{
    public static readonly IBrush Line = Look.Brush("#C5D0DE");
    public static readonly FontFamily Fixed = new("Consolas, Ubuntu Mono, DejaVu Sans Mono, monospace");

    public static TextBlock Text(string text, double size = 12, bool bold = false, string? color = null) => new()
    {
        Text = text, FontSize = size, FontWeight = bold ? FontWeight.Bold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap,
        Foreground = color is null ? Look.Brush("#000000") : Look.Brush(color), VerticalAlignment = VerticalAlignment.Center,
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

    /// <summary>The quiet text under a field that says what it is for.</summary>
    public static TextBlock Note(string text) => Text(text, 11.5, color: "#555555");

    /// <summary>A label with a help icon, the control, and what it is for.</summary>
    /// <param name="note">Leave it out when one text covers several fields.</param>
    public static StackPanel Field(string label, Control control, string help, string? note = null)
    {
        var field = Labeled(label, control);
        var name = field.Children[0];
        field.Children.RemoveAt(0);
        field.Children.Insert(0, Row(name, Help.Icon(help)));
        if (note is not null) field.Children.Add(Note(note));
        return field.WithF1(() => help);
    }

    /// <summary>A check box with a help icon, and what it does.</summary>
    public static StackPanel Option(CheckBox box, string help, string note)
    {
        var text = Note(note);
        text.Margin = new Thickness(20, 0, 0, 0);
        return Column(2, Row(box, Help.Icon(help)), text).WithF1(() => help);
    }

    public static Button Navigation(string icon, string tip, Action action)
    {
        var button = new Button { Content = Icons.Get(icon), Classes = { "nav" }, IsEnabled = false };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => action();
        return button;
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
                Header = header, Binding = new ReflectionBinding(property), CustomSortComparer = new ByColumn(property),
                Width = width == 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : new DataGridLength(width),
            });
        return grid;
    }

    /// <summary>Shows other rows in a list. The order that the user chose stays, which a list forgets by itself.</summary>
    public static void Fill(DataGrid list, IEnumerable rows)
    {
        var view = new DataGridCollectionView(rows);
        if (list.ItemsSource is DataGridCollectionView old) view.SortDescriptions.AddRange(old.SortDescriptions);
        list.ItemsSource = view;
    }

    private sealed class ByColumn(string property) : IComparer
    {
        public int Compare(object? a, object? b) => ByValue.Order.Compare(Value(a), Value(b));
        private string? Value(object? row) => row?.GetType().GetProperty(property)?.GetValue(row)?.ToString();
    }

    public static string Describe(BindingConfig b) => $"{(b.Host == "" ? "" : b.Host + " on ")}{b.Address}:{b.Port} ({b.Protocol})";

    /// <param name="server">The server of this website, or null for this computer.</param>
    public static Uri Address(BindingConfig b, RemoteServer? server = null)
    {
        var host = b.Host != "" ? b.Host.Replace("*.", "www.") : b.Address == "*" || server is not null && b.Address == "127.0.0.1" ? server?.Address.Host ?? "localhost" : b.Address;
        return new UriBuilder(b.Protocol, host.Contains(':') ? $"[{host}]" : host, b.Port).Uri;
    }
}
