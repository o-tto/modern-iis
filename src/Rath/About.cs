using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

internal sealed class AboutDialog : Dialog
{
    public AboutDialog() : base("About Modern IIS", 460, canCancel: false)
    {
        var picture = Logo.Get(56);
        picture.VerticalAlignment = VerticalAlignment.Top;
        var text = Ui.Column(8, Ui.Text($"Modern IIS {Release.Own}", 15, bold: true), Ui.Text("Modern Integrated Internet Services: web server management the way it used to be."),
            Ui.Text("Made by a fan of Internet Information Services. Not made, supported or approved by Microsoft.", color: "#555555"));
        text.Width = 350;
        SetBody(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { picture, text } });
        Buttons.Children.Insert(0, Ui.DialogButton("What's New", () => Help.Open("changelog")));
        Buttons.Children.Insert(1, Ui.DialogButton("Licenses", () => new LicensesWindow().Show()));
    }
}

/// <summary>The licenses of the parts that others made. They ask to be shown with every copy.</summary>
internal sealed class LicensesWindow : Window
{
    public LicensesWindow()
    {
        Title = "Licenses";
        Width = 760;
        Height = 560;
        using var reader = new StreamReader(typeof(LicensesWindow).Assembly.GetManifestResourceStream("licenses.txt")!);
        // A list only draws the lines that are in sight; as one text this would be slow.
        var lines = new ListBox
        {
            ItemsSource = reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n'), Background = Look.Brush("#FFFFFF"), BorderThickness = new Thickness(0), Padding = new Thickness(8),
            ItemTemplate = new FuncDataTemplate<string>((line, _) => new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, FontFamily = Ui.Fixed, FontSize = 12 }),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(lines, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled); // or long lines would not wrap
        Content = lines;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }
}
