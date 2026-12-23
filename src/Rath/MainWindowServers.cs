using Avalonia.Controls;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>The servers on other computers.</summary>
public sealed partial class MainWindow
{
    /// <summary>The current one is looked at every second. The others only need the right icons in the tree.</summary>
    private static readonly TimeSpan OthersEvery = TimeSpan.FromSeconds(10);
    private DateTimeOffset _nextLook;

    private void LookAtOthers()
    {
        if (DateTimeOffset.Now < _nextLook) return;
        _nextLook = DateTimeOffset.Now + OthersEvery;
        // At the same time, so that one that does not answer keeps nobody waiting.
        foreach (var server in _servers.Where(s => s != _server && !s.IsBusy)) _ = LookAsync(server);

        async Task LookAsync(Connection server)
        {
            server.IsBusy = true;
            try { await server.LookAsync(); }
            finally { server.IsBusy = false; }
            UpdateTree();
        }
    }

    private async Task ConnectAsync()
    {
        // Afterwards the window shows the new server, and work that is not done yet would go on there.
        if (_running > 1) { _status.Text = $"Wait until the work on {_server.Title} is done."; return; }
        var dialog = new ConnectDialog([.. _servers.Select(s => s.Remote?.Address).OfType<RemoteAddress>()]);
        if (await dialog.ShowDialog<bool?>(this) != true) return;
        var server = new Connection(dialog.Result!.Control);
        _servers.Add(server);
        await server.UpdateAsync();
        // This changes nothing on the server that the window shows now, so it may go to the new one.
        _past.Push(_location);
        _future.Clear();
        Show(new("server", 0, server));
        Save();
    }

    private void Save() => SavedConnections.Save(_servers.Select(s => s.Remote?.Address).OfType<RemoteAddress>());

    /// <summary>For a server that cannot be managed at this moment.</summary>
    private IEnumerable<ActionLink> RemoteLinks(RemoteServer remote)
    {
        var idle = _server.Work is null;
        yield return new("Connect", "restart", () => WorkAsync("Connecting...", _ => remote.ConnectAsync(q => QuestionDialog.AskAsync(this, remote.Address, q))), idle);
        if (remote.State == RemoteState.Stopped) yield return new("Start", "start", StartServerAsync, idle);
        if (remote.State == RemoteState.NotInstalled) yield return new("Install Modern IIS...", "add", () => InstallAsync(remote), idle, "Puts the server on that computer, over this connection.");
        if (remote.State == RemoteState.OtherVersion && remote.Version < Release.Own) yield return new($"Update to {Release.Own}...", "deploy", () => InstallAsync(remote), idle, "Its websites and settings stay as they are.");
        foreach (var link in ConnectionLinks()) yield return link;
    }

    private IEnumerable<ActionLink> ConnectionLinks()
    {
        yield return ActionLink.Header("Connections");
        yield return new("Connect to a Server...", "add", ConnectAsync, Tip: "Manages Modern IIS on another Linux server, over SSH.");
        if (_server.Remote is not { } remote) yield break;
        yield return new("Remove Connection", "remove", async () =>
        {
            if (!await MessageDialog.AskAsync(this, "Remove Connection", $"Remove {remote.Address.Title} from this list? Nothing changes on that server, and its websites keep running.")) return;
            var gone = _server;
            _servers.Remove(gone);
            _past.Clear();
            _future.Clear();
            Show(new("server", 0, Local));
            gone.Dispose();
            Save();
        }, _server.Work is null, "The server itself keeps running.");
    }

    private async Task InstallAsync(RemoteServer remote)
    {
        var file = remote.FileName; // or there is none for that processor
        var question = remote.State == RemoteState.NotInstalled
            ? $"This installs Modern IIS {Release.Own} on {remote.Address.Title}, in /opt/modern-iis. It runs in the background there and starts together with that server. Other programs, such as another web server, are not changed."
            : $"This updates Modern IIS on {remote.Address.Title} from {remote.Version} to {Release.Own}. Its websites and settings stay as they are, and are offline for a moment. If the new version does not work, the old one is put back.";
        if (!await MessageDialog.AskAsync(this, "Modern IIS on " + remote.Address.Title, question + " Continue?")) return;
        await WorkAsync("Please wait...", async tell =>
        {
            var (path, temporary) = await Updates.GetOwnVersionAsync(file, percent => tell($"Downloading: {percent}%"));
            try { await remote.InstallAsync(path, tell); }
            finally { if (temporary) Updates.Remove(path); }
        });
    }

    private Task ServiceAsync(string action, string text) => WorkAsync(text, _ => _server.Remote!.ServiceAsync(action));

    /// <summary>Something that takes the connection for itself, and tells on the page how it goes.</summary>
    private async Task WorkAsync(string text, Func<Action<string>, Task> work)
    {
        var server = _server;
        while (server.IsBusy && server.Work is null) await Task.Delay(50); // the look of this second
        if (server.IsBusy) return;
        server.IsBusy = true;
        Tell(text);
        try { await work(line => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (server.Work is not null) Tell(line); })); }
        finally
        {
            server.Work = null;
            await server.UpdateAsync();
            server.IsBusy = false;
            UpdateContent();
        }

        void Tell(string line) { server.Work = line; UpdateContent(); }
    }
}
