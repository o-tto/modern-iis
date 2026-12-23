using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Threading;
using ModernIIS.Becca;

namespace ModernIIS.Rath;

/// <summary>A server in the Connections pane, with what is known about it now.</summary>
internal sealed class Connection(ControlClient control) : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);
    private DateTimeOffset _next;

    public ControlClient Control { get; } = control;
    public RemoteServer? Remote => Control.Remote;
    public ServerState? State { get; private set; }
    public string? Problem { get; private set; }
    /// <summary>Somebody waits for an answer, or this server is being started, stopped or updated.</summary>
    public bool IsBusy { get; set; }
    /// <summary>What is being done, for the page of this server.</summary>
    public string? Work { get; set; }
    public string Title => (Remote?.Address.Title ?? State?.Machine ?? Environment.MachineName).ToUpperInvariant();

    /// <summary>A connection that was lost comes back by itself, unless a person has to answer something.</summary>
    /// <returns>False when it is not time to look yet.</returns>
    public async Task<bool> LookAsync()
    {
        if (Remote is { State: not RemoteState.Connected } remote)
        {
            if (!remote.MayRetry || DateTimeOffset.Now < _next) return false;
            _next = DateTimeOffset.Now + Wait;
            try { await remote.ConnectAsync(null); }
            catch (ControlException) { }
            Problem = remote.Problem;
            if (remote.State != RemoteState.Connected) { State = null; return true; }
        }
        try { State = await Control.GetStateAsync(); Problem = null; }
        catch (ControlException e) { Lost(e); }
        return true;
    }

    public void Lost(ControlException e)
    {
        State = null;
        Problem = e.Message;
        if (Remote is null) return;
        Problem = $"The connection to {Remote.Address.Title} was lost.";
        Remote.Disconnect(Problem);
        _next = default;
    }

    /// <summary>After something that a person did, with the result that is there now.</summary>
    public async Task UpdateAsync()
    {
        Problem = Remote?.Problem;
        State = null;
        if (Remote is null or { State: RemoteState.Connected }) { _next = default; await LookAsync(); }
    }

    public void Dispose() { if (Remote is { } remote) remote.Dispose(); else Control.Dispose(); }
}

/// <summary>The other servers of this user. Passwords are not in it.</summary>
internal static class SavedConnections
{
    private static readonly string File = Path.Combine(Updates.Folder, "connections.json");

    public static IReadOnlyList<RemoteAddress> Load()
    {
        try { return [.. (JsonSerializer.Deserialize<RemoteAddress[]>(System.IO.File.ReadAllText(File)) ?? []).Where(IsValid)]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    private static bool IsValid(RemoteAddress? address)
    {
        try { address!.ThrowIfInvalid(); return true; }
        catch (Exception e) when (e is ConfigException or NullReferenceException or ArgumentNullException) { return false; }
    }

    public static void Save(IEnumerable<RemoteAddress> servers)
    {
        try
        {
            Directory.CreateDirectory(Updates.Folder);
            ConfigStore.WriteSafely(File, JsonSerializer.Serialize(servers, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ConfigException("The connection works, but it was not saved for the next time: " + e.Message); }
    }
}

/// <summary>Adds a server on another computer.</summary>
internal sealed class ConnectDialog : Dialog
{
    private readonly TextBox _host = new() { Width = 300, PlaceholderText = "server.example.com or 10.0.0.5" }, _user = new() { Width = 180, Text = "root" }, _port = new() { Width = 70, Text = "22", MaxLength = 5 }, _name = new() { Width = 180 };
    private readonly IReadOnlyList<RemoteAddress> _known;

    /// <summary>The new server, after OK.</summary>
    public RemoteServer? Result { get; private set; }

    public ConnectDialog(IReadOnlyList<RemoteAddress> known) : base("Connect to a Server", 480, ok: "Connect", help: "connections")
    {
        _known = known;
        SetBody(Ui.Column(12,
            Ui.Text("Manages Modern IIS on another Linux server. The connection uses SSH, with your key or your password."),
            Ui.Row(Ui.Field("Server:", _host, "connections#server"), Ui.Field("Port:", _port, "connections#server")),
            Ui.Field("User name:", _user, "connections#user", "Root, or a user who may use sudo on that server."),
            Ui.Field("Name in this manager (optional):", _name, "connections#name", "Such as Data center or Web server 2. Leave it empty to show the address.")));
        Opened += (_, _) => _host.Focus();
    }

    protected override async Task SaveAsync()
    {
        var address = new RemoteAddress(Read.Text(_host), Read.Text(_user), int.TryParse(_port.Text, out var port) ? port : 0, Read.Text(_name));
        if (_known.Any(k => k.Host.Equals(address.Host, StringComparison.OrdinalIgnoreCase) && k.Port == address.Port)) throw new ConfigException("This server is already in the list.");
        var server = new RemoteServer(address, Environment.ProcessPath!);
        try { await server.ConnectAsync(q => QuestionDialog.AskAsync(this, address, q)); }
        catch { server.Dispose(); throw; }
        Result = server;
    }
}

/// <summary>What ssh wants to know: whether the key of the server is right, or a password.</summary>
internal sealed partial class QuestionDialog : Dialog
{
    private readonly TextBox _answer = new() { PasswordChar = '●' };

    [GeneratedRegex(@"(\S+) key fingerprint is (\S+?)\.?\s")] private static partial Regex Fingerprint();

    private QuestionDialog(RemoteAddress server, string question) : base("Sign In to " + server.Title, 420, help: "connections#password")
    {
        SetBody(Ui.Column(6, Ui.Text(question), _answer, Ui.Note("The manager remembers this until you close it, and does not save it.")));
        Opened += (_, _) => _answer.Focus();
    }

    public static async Task<string?> AskAsync(Window owner, RemoteAddress server, RemoteQuestion question) => await Dispatcher.UIThread.InvokeAsync(async () =>
    {
        if (question.IsConfirmation)
        {
            var key = Fingerprint().Match(question.Text) is { Success: true } found ? $"{found.Groups[1].Value} {found.Groups[2].Value}" : question.Text;
            var yes = await MessageDialog.AskAsync(owner, "Connect to " + server.Title, $"This is the first time that this computer connects to {server.Host}. The server shows this key:\n\n{key}\n\nAt home or through your own VPN this is normally right. When in doubt, compare it with the output of this command on the server itself:\n\nssh-keygen -lf /etc/ssh/ssh_host_ed25519_key.pub\n\nDo you trust this server?");
            return yes ? "yes" : null;
        }
        var dialog = new QuestionDialog(server, question.Text);
        return await dialog.ShowDialog<bool?>(owner) == true ? dialog._answer.Text ?? "" : null;
    });
}
