using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>Removes Modern IIS, when that is asked for in the settings of Windows or in the File menu.</summary>
internal sealed class RemoveWindow : Window
{
    private bool _busy;

    public RemoveWindow()
    {
        Title = "Modern IIS";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var text = Ui.Text("The web server stops and is removed from this computer. Your sites and settings stay in " + Locations.ForService().Data + ", so you can install it again later.");
        var progress = new ProgressBar { IsIndeterminate = true, IsVisible = false, Height = 6 };
        var cancel = Ui.DialogButton("Cancel", Close);
        cancel.IsCancel = true;
        Button remove = null!;
        remove = Ui.DialogButton("Remove", async () =>
        {
            (_busy, remove.IsEnabled, cancel.IsEnabled, progress.IsVisible) = (true, false, false, true);
            try { await Setup.RemoveAsync(); _busy = false; Close(); }
            catch (Exception e) when (e is SetupException or IOException) { text.Text = e.Message; }
            (_busy, remove.IsEnabled, cancel.IsEnabled, progress.IsVisible) = (false, true, true, false);
        });
        var buttons = Ui.Row(remove, cancel);
        buttons.HorizontalAlignment = HorizontalAlignment.Right;
        Content = new Border { Padding = new Thickness(18), Child = Ui.Column(14, Ui.Row(Icons.Get("server", 40), Ui.Text("Remove Modern IIS", 19, color: "#1E395B")), text, progress, buttons) };
        Closing += (_, e) => e.Cancel = _busy;
    }
}
