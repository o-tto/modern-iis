using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

public sealed class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Look.Apply();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = desktop.Args is ["--uninstall"] && Setup.CanRemove ? new RemoveWindow() : new MainWindow(new ControlClient(Locations.ForClient().ControlEndpoint), LocalServer.CanStart);
        base.OnFrameworkInitializationCompleted();
    }
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (SshQuestions.Answer(args) is { } answered) return answered; // started by ssh for a password
        switch (args)
        {
            case ["--setup", ..]: return Setup.RunAsync(args[1..]).GetAwaiter().GetResult();
            case ["--install"] or ["--install", "--yes"]: return Setup.InstallFromTerminalAsync(yes: args.Length > 1).GetAwaiter().GetResult();
            case ["--uninstall", "--yes"]: return Setup.RemoveFromTerminalAsync(yes: true).GetAwaiter().GetResult();
            case ["--uninstall"] when !OperatingSystem.IsWindows() && !new[] { "DISPLAY", "WAYLAND_DISPLAY" }.Any(v => Environment.GetEnvironmentVariable(v) is { Length: > 0 }):
                return Setup.RemoveFromTerminalAsync(yes: false).GetAwaiter().GetResult();
            // An old download that is opened again. The installed manager knows more than this one.
            case [] when Setup.IsOutdated: Setup.OpenInstalled(); return 0;
            default: return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
