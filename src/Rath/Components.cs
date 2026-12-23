using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>What this computer needs, whether it is there, and a button for what is missing.</summary>
internal sealed class ComponentsPage : ScrollViewer
{
    /// <param name="Package">The name for winget on Windows and for apt or dnf on Linux.</param>
    private sealed record Tool(string Name, string Purpose, string Package, Func<bool> IsInstalled);

    private static readonly bool Windows = OperatingSystem.IsWindows();
    private static readonly Tool[] Tools =
    [
        new("Git", "Gets sites from GitHub.", Windows ? "Git.Git" : "git", () => Find("git", "Git", "cmd")),
        new(".NET 10 SDK", "Builds .NET sites from GitHub. Sites that are already published do not need it.", Windows ? "Microsoft.DotNet.SDK.10" : "dotnet-sdk-10.0", HasSdk),
        new("Node.js", "Builds front ends such as Vue, React and Angular from GitHub.", Windows ? "OpenJS.NodeJS.LTS" : "npm", () => Find("npm", "nodejs")),
        .. Windows ? Array.Empty<Tool>() : [new("Access lists", "Lets sites run from your home folder.", "acl", () => Find("setfacl"))],
    ];

    private readonly StackPanel _rows = new() { Spacing = 0 };
    private readonly Func<Task> _start;
    private readonly Action _installed;
    private ServerState? _state;
    private string? _busy;
    private string _problem = "", _key = "", _busyText = "";

    /// <param name="start">Starts a server that is installed but not running.</param>
    /// <param name="installed">Called after this program installed itself.</param>
    public ComponentsPage(Func<Task> start, Action installed)
    {
        (_start, _installed) = (start, installed);
        Content = _rows;
    }

    public bool IsBusy => _busy is not null;

    public void Show(ServerState? state)
    {
        _state = state;
        var (status, button, run) = Server();
        var tools = Tools.Select(t => (Tool: t, Installed: t.IsInstalled())).ToList();
        var key = $"{status}|{button}|{_busy}|{_busyText}|{_problem}|{string.Join(',', tools.Select(t => t.Installed))}";
        if (key == _key) return; // a button must not disappear under the mouse
        _key = key;
        _rows.Children.Clear();
        if (_problem != "") _rows.Children.Add(new Border { Padding = new Thickness(6, 4, 6, 10), Child = Ui.Text(_problem, color: "#A80000") });
        _rows.Children.Add(Row("server", "Modern IIS server", "Runs your sites in the background, and starts together with this computer.", status, button, run));
        foreach (var (tool, installed) in tools)
            _rows.Children.Add(Row("settings", tool.Name, tool.Purpose, installed ? "Installed" : "Not installed (optional)", installed ? null : "Install", () => InstallAsync(tool)));
        if (!Setup.CanRemove) return;
        var remove = Ui.DialogButton("Remove Modern IIS...", () => new RemoveWindow().Show());
        (remove.HorizontalAlignment, remove.Margin, remove.IsEnabled) = (HorizontalAlignment.Left, new Thickness(6, 16), _busy is null);
        _rows.Children.Add(remove);
    }

    private (string Status, string? Button, Func<Task> Run) Server()
    {
        if (Setup.IsNeeded) return Setup.IsUpdate ? ("This file holds another version", "Update", InstallServerAsync) : ("Not installed", "Install", InstallServerAsync);
        if (Updates.Available is { } newer) return ($"Version {newer} is available", "Update", UpdateServerAsync);
        if (_state is null) return ("Not running", LocalServer.CanStart ? "Start" : null, _start);
        return (Locations.UsesService ? "Running" : "Running until you sign out", null, () => Task.CompletedTask);
    }

    private Border Row(string icon, string name, string purpose, string status, string? button, Func<Task> run)
    {
        var action = Ui.DialogButton(button ?? "", () => _ = RunAsync(name, run));
        (action.IsVisible, action.IsEnabled) = (button is not null, _busy is null);
        var state = Ui.Text(_busy == name ? _busyText : status, color: button is null ? "#237023" : "#555555");
        var text = Ui.Column(2, Ui.Text(name, bold: true), Ui.Text(purpose, color: "#555555"));
        text.Margin = new Thickness(10, 0);
        return new()
        {
            BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 10),
            Child = new Grid { ColumnDefinitions = new("Auto,*,170,90"), Children = { Icons.Get(icon, 32), text.At(0, 1), state.At(0, 2), action.At(0, 3) } },
        };
    }

    private async Task RunAsync(string name, Func<Task> work)
    {
        (_busy, _busyText, _problem) = (name, "Please wait...", "");
        Show(_state);
        try { await work(); }
        catch (Exception e) when (e is SetupException or ControlException or IOException or Win32Exception) { _problem = e.Message; }
        _busy = null;
        Show(_state);
    }

    private async Task InstallServerAsync()
    {
        if (await AgreesAsync(Release.Own) && await Setup.InstallAsync()) _installed();
    }

    private async Task UpdateServerAsync()
    {
        if (!await AgreesAsync(Updates.Available!)) return;
        var file = await Updates.DownloadAsync(percent => { if (_busyText != (_busyText = $"Downloading: {percent}%")) Show(_state); });
        try
        {
            _busyText = "Please wait...";
            Show(_state);
            if (await Setup.InstallAsync(file)) _installed();
        }
        finally { Updates.Remove(file); }
    }

    /// <summary>On Windows the setup asks this itself, in its own window.</summary>
    private async Task<bool> AgreesAsync(Version version) => Windows || await MessageDialog.AskAsync((Window)TopLevel.GetTopLevel(this)!, "Modern IIS " + version, Setup.Plan(version, Locations.ForServer().Data) + "\n\nContinue?");

    /// <summary>With the package manager of the system, which also keeps it up to date.</summary>
    private async Task InstallAsync(Tool tool)
    {
        var window = (Window)TopLevel.GetTopLevel(this)!;
        var source = Windows ? "winget, which accepts the license of the maker for you" : LinuxPackages.Tool;
        if (!await MessageDialog.AskAsync(window, "Install " + tool.Name, $"This installs {tool.Name} with {source}. It can take a few minutes. Continue?")) return;
        var start = Windows
            ? new ProcessStartInfo("winget", ["install", "--id", tool.Package, "--exact", "--source", "winget", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"])
            : LinuxPackages.UsesDnf ? new ProcessStartInfo("pkexec", ["dnf", "install", "--assumeyes", tool.Package])
            : new ProcessStartInfo("pkexec", ["env", "DEBIAN_FRONTEND=noninteractive", "apt-get", "install", "--yes", tool.Package]);
        (start.UseShellExecute, start.CreateNoWindow, start.RedirectStandardOutput, start.RedirectStandardError) = (false, true, true, true);
        try
        {
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0 && !tool.IsInstalled()) throw new SetupException($"{tool.Name} was not installed. {LastLine(await error) ?? LastLine(output)}");
        }
        catch (Win32Exception) { throw new SetupException($"{start.FileName} was not found on this computer. Install {tool.Name} yourself, and this page will notice it."); }
        static string? LastLine(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
    }

    /// <summary>Also looks where the Windows installers put it, because this process still has the search path from before.</summary>
    private static bool Find(string program, params string[] windowsFolder)
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).ToList();
        if (Windows) folders.Add(Path.Combine([Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), .. windowsFolder]));
        string[] names = Windows ? [program + ".exe", program + ".cmd"] : [program];
        return folders.Any(f => names.Any(n => File.Exists(Path.Combine(f, n))));
    }

    private static bool HasSdk()
    {
        string[] roots = Windows ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet")] : ["/usr/lib/dotnet", "/usr/lib64/dotnet", "/usr/share/dotnet", "/usr/local/share/dotnet", "/opt/dotnet"];
        return roots.Select(r => Path.Combine(r, "sdk")).Where(Directory.Exists).SelectMany(Directory.GetDirectories).Any(d => Path.GetFileName(d).StartsWith("10.", StringComparison.Ordinal));
    }
}
