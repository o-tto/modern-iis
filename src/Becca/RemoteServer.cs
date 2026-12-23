using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ModernIIS.Becca;

/// <summary>Another server in the manager. The password is never saved.</summary>
/// <param name="Name">What the manager shows. Empty shows the host.</param>
public sealed partial record RemoteAddress(string Host, string User = "root", int Port = 22, string Name = "")
{
    [System.Text.Json.Serialization.JsonIgnore] public string Title => Name != "" ? Name : Host;

    // Neither may look like an option of ssh, such as -oProxyCommand.
    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*$")] private static partial Regex UserName();
    [GeneratedRegex(@"^[A-Za-z0-9:][A-Za-z0-9.:_-]*$")] private static partial Regex HostName();

    public void ThrowIfInvalid()
    {
        if (!HostName().IsMatch(Host)) throw new ConfigException("Enter the name or address of the server, such as server.example.com or 10.0.0.5.");
        if (!UserName().IsMatch(User)) throw new ConfigException("Enter the name of a user on that server, such as root.");
        if (Port is < 1 or > 65535) throw new ConfigException("The port must be a number between 1 and 65535. SSH normally uses 22.");
    }
}

/// <param name="IsConfirmation">A question for yes or no, instead of a password.</param>
public sealed record RemoteQuestion(string Text, bool IsConfirmation);

public enum RemoteState { Disconnected, Connected, NotInstalled, OtherVersion, Stopped }

/// <summary>
/// Modern IIS on another Linux server, reached with the ssh program of this computer. The other end starts a relay to the local socket of that server.
/// So nothing new listens on any network, and the rights are those of the user who signs in there.
/// </summary>
public sealed partial class RemoteServer : IDisposable
{
    private const string Greeting = "ModernIIS:";
    /// <summary>Where the setup puts it on Linux. Tests have another one.</summary>
    internal string Folder { get; init; } = "/opt/modern-iis";
    /// <summary>For tests, which must not use the keys and known servers of the user.</summary>
    internal IReadOnlyList<string> Options { get; init; } = [];
    private static readonly TimeSpan Silent = TimeSpan.FromSeconds(25);

    private readonly string _askProgram;
    private readonly Dictionary<string, string> _answers = []; // only in memory, for a connection that was lost
    private SshStream? _ready;
    private bool _disposed;

    /// <param name="askProgram">What ssh starts for a question. It has to call <see cref="SshQuestions.Answer"/>.</param>
    public RemoteServer(RemoteAddress address, string askProgram)
    {
        address.ThrowIfInvalid();
        (Address, _askProgram) = (address, askProgram);
        Control = new ControlClient(this);
    }

    public RemoteAddress Address { get; }
    public ControlClient Control { get; }
    public RemoteState State { get; private set; }
    /// <summary>Why there is no connection, for people.</summary>
    public string Problem { get; private set; } = "";
    /// <summary>What is installed there.</summary>
    public Version? Version { get; private set; }
    /// <summary>As Linux calls it, such as x86_64.</summary>
    public string Processor { get; private set; } = "";
    /// <summary>False after a refusal. Trying again by itself could get this computer blocked there.</summary>
    public bool MayRetry { get; private set; } = true;

    /// <summary>The file with Modern IIS for that server.</summary>
    public string FileName => Processor switch
    {
        "x86_64" => Release.FileNameFor(windows: false, Architecture.X64),
        "aarch64" => Release.FileNameFor(windows: false, Architecture.Arm64),
        _ => throw new ControlException($"There is no Modern IIS for the processor of {Address.Title} ({Processor})."),
    };

    /// <summary>Afterwards the state tells whether Modern IIS can be managed there. Throws when the server itself cannot be reached.</summary>
    /// <param name="ask">Null answers no questions, so then it only works with a key or with what was typed before.</param>
    public async Task ConnectAsync(Func<RemoteQuestion, Task<string?>>? ask)
    {
        Disconnect();
        var (stream, state) = await OpenAsync(ask);
        (_ready, State, MayRetry) = (stream, state, true);
        Problem = state switch
        {
            RemoteState.NotInstalled => $"Modern IIS is not installed on {Address.Title} yet.",
            RemoteState.OtherVersion when Version > Release.Own => $"{Address.Title} has version {Version}, and this manager is version {Release.Own}. Update this manager first.",
            RemoteState.OtherVersion => $"{Address.Title} has version {Version}, and this manager is version {Release.Own}. Update {Address.Title} to manage it.",
            RemoteState.Stopped => $"Modern IIS is not running on {Address.Title}.",
            _ => "",
        };
    }

    public void Disconnect(string problem = "")
    {
        (State, Problem) = (RemoteState.Disconnected, problem);
        Interlocked.Exchange(ref _ready, null)?.Dispose();
    }

    /// <summary>For the client: the connection that was just made, or another one next to it.</summary>
    internal async ValueTask<Stream> TakeAsync()
    {
        if (State != RemoteState.Connected) throw new IOException(Problem);
        if (Interlocked.Exchange(ref _ready, null) is { } first) return first;
        var (stream, state) = await OpenAsync(null);
        return stream ?? throw new IOException($"Modern IIS on {Address.Title} no longer answers ({state}).");
    }

    /// <param name="action">start, stop or restart.</param>
    public async Task ServiceAsync(string action)
    {
        if (action is not ("start" or "stop" or "restart")) throw new ArgumentException(action);
        Disconnect();
        // Stopping gives the sites their time, as in the unit file.
        await RunAsync($"{Sudo}$s systemctl {action} {InstalledService.LinuxName}", limit: TimeSpan.FromMinutes(5));
        await ConnectAsync(null);
    }

    /// <summary>Installs the file there, or updates what is there. The setup keeps the sites, and puts the old version back when the new one does not work.</summary>
    /// <param name="progress">The percentage that was sent, and after that what the setup says.</param>
    public async Task InstallAsync(string file, Action<string> progress)
    {
        await using var content = File.OpenRead(file);
        var size = content.Length;
        var script = $"{Sudo}umask 077; d=$(mktemp -d /var/tmp/modern-iis.XXXXXX) || exit 1; trap \"rm -rf $d\" EXIT; f=$d/ModernIIS; cat > $f; "
            + $"[ $(wc -c < $f) = {size} ] || {{ echo \"The file did not arrive completely. Is the disk full?\" >&2; exit 1; }}; chmod 700 $f; $s $f --install --yes";
        // Without the rights this would only become clear after sending everything.
        await RunAsync($"{Sudo}$s true");
        await RunAsync(script, async to =>
        {
            var buffer = new byte[1 << 16];
            var shown = -1;
            for (int count; (count = await content.ReadAsync(buffer)) > 0;)
            {
                await to.WriteAsync(buffer.AsMemory(0, count));
                var percent = (int)(content.Position * 100 / size);
                if (percent != shown) progress($"Sending to {Address.Title}: {shown = percent}%");
            }
        }, progress, TimeSpan.FromHours(1));
        await ConnectAsync(null);
    }

    /// <summary>Whether a site with this account can use the folder on that server. Null when the folder is not there.</summary>
    public async Task<bool?> HasAccessAsync(string folder, string account) => (await RunAsync($"{Folder}/server/ModernIIS.Karen --access {Quote(folder)} {Quote(account)}"))
        .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() switch // the profile of the user may print something first
        { "yes" => true, "no" => false, _ => null };
    public Task GiveAccessAsync(string folder, string account) => RunAsync($"{Folder}/server/ModernIIS.Karen --give-access {Quote(folder)} {Quote(account)}", limit: TimeSpan.FromMinutes(5));

    // ---- ssh ----

    /// <summary>Root needs no sudo. Others need one that asks nothing, because there is no terminal to answer.</summary>
    private const string Sudo = "s=; [ $(id -u) = 0 ] || s=\"sudo -n\"; ";

    internal static string Quote(string text) => "'" + text.Replace("'", "'\\''") + "'";

    private async Task<(SshStream?, RemoteState)> OpenAsync(Func<RemoteQuestion, Task<string?>>? ask)
    {
        // Says first what is there. The relay belongs to the server, so an older version may not know it.
        var script = $"v=$(head -n 1 {Folder}/version.txt 2>/dev/null); echo \"{Greeting}${{v:-none}}:$(uname -m)\"; [ \"$v\" = {Release.Own} ] && exec {Folder}/server/ModernIIS.Karen --relay";
        var ssh = await StartAsync(script, ask);
        try
        {
            string line;
            // The profile of the user may print something first.
            do line = await ssh.ReadLineAsync() ?? throw await ssh.FailedAsync(); while (!line.StartsWith(Greeting, StringComparison.Ordinal));
            ssh.HasSignedIn();
            var parts = line[Greeting.Length..].Split(':');
            (Version, Processor) = (Release.ParseVersion(parts[0]), parts.ElementAtOrDefault(1)?.Trim() ?? "");
            if (Version != Release.Own) { ssh.Dispose(); return (null, Version is null ? RemoteState.NotInstalled : RemoteState.OtherVersion); }
            switch (await ssh.ReadLineAsync())
            {
                case Relay.Ready: return (ssh, RemoteState.Connected);
                case Relay.Denied: throw new ControlException($"The user {Address.User} may not manage Modern IIS on {Address.Title}. Use root, or a user who may use sudo.");
                case Relay.Stopped: ssh.Dispose(); return (null, RemoteState.Stopped);
                default: throw await ssh.FailedAsync();
            }
        }
        catch (Exception e)
        {
            ssh.Dispose();
            if (e is ControlException) { MayRetry &= ssh.MayRetry; Problem = e.Message; }
            throw;
        }
    }

    /// <returns>What it printed.</returns>
    private async Task<string> RunAsync(string script, Func<Stream, Task>? send = null, Action<string>? show = null, TimeSpan? limit = null)
    {
        using var ssh = await StartAsync(script, null, limit ?? TimeSpan.FromSeconds(60));
        var output = new StringBuilder();
        async Task ReadAsync() { while (await ssh.ReadLineAsync() is { } line) { output.AppendLine(line); if (line.Trim() != "") show?.Invoke(line.Trim()); } }
        var reading = ReadAsync();
        try
        {
            if (send is not null) await send(ssh);
            ssh.EndInput();
        }
        catch (IOException) { } // it ended early, and says why below
        await reading;
        if (await ssh.ExitCodeAsync() != 0) throw await ssh.FailedAsync();
        return output.ToString();
    }

    private async Task<SshStream> StartAsync(string script, Func<RemoteQuestion, Task<string?>>? ask, TimeSpan? limit = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var start = new ProcessStartInfo(Program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        List<string> options = ["ConnectTimeout=10", "ServerAliveInterval=10", "ServerAliveCountMax=3", "NumberOfPasswordPrompts=1", "StrictHostKeyChecking=ask", "ClearAllForwardings=yes", "ForwardAgent=no", "ForwardX11=no", "PermitLocalCommand=no", "ControlMaster=no", "ControlPath=none", "EscapeChar=none", "LogLevel=ERROR", .. Options];
        SshQuestions? questions = null;
        if (ask is null && _answers.Count == 0) options.Add("BatchMode=yes"); // a question would be a refusal
        else
        {
            questions = new(_answers, ask);
            start.Environment["SSH_ASKPASS"] = _askProgram;
            start.Environment["SSH_ASKPASS_REQUIRE"] = "force"; // also when the manager was started in a terminal
            start.Environment[SshQuestions.Variable] = questions.Name;
            if (!OperatingSystem.IsWindows() && !start.Environment.ContainsKey("DISPLAY")) start.Environment["DISPLAY"] = ":0"; // older versions look at this
        }
        foreach (var argument in new[] { "-T", "-p", Address.Port.ToString(), "-l", Address.User }.Concat(options.SelectMany(o => new[] { "-o", o })).Concat(["--", Address.Host, $"sh -c {Quote(script)}"])) start.ArgumentList.Add(argument);
        try
        {
            var stream = new SshStream(Process.Start(start)!, questions, _answers, e => Explain(e, Address));
            if (ask is null) stream.StopAfter(limit ?? Silent, untilSignedIn: limit is null);
            return await Task.FromResult(stream);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            questions?.Dispose();
            throw new ControlException(OperatingSystem.IsWindows() ? "The SSH client of Windows is missing. Add OpenSSH Client under Settings > System > Optional features." : $"The program ssh is missing. Install it with: {LinuxPackages.Command("openssh-client", "openssh-clients")}", e);
        }
    }

    /// <summary>The one of Windows itself, because the one of Git looks for keys in the same place but starts other programs for questions.</summary>
    internal string Program { get; init; } = Environment.GetEnvironmentVariable("MODERNIIS_SSH") is { Length: > 0 } custom ? custom : OperatingSystem.IsWindows() && Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe") is var own && File.Exists(own) ? own : "ssh";

    /// <summary>What ssh means, and whether it makes sense to try again without a person.</summary>
    internal static (string Text, bool MayRetry) Explain(string error, RemoteAddress server)
    {
        var last = error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "";
        bool Has(string text) => error.Contains(text, StringComparison.OrdinalIgnoreCase);
        var key = server.Port == 22 ? server.Host : $"[{server.Host}]:{server.Port}";
        if (Has("IDENTIFICATION HAS CHANGED")) return ($"{server.Title} shows another key than before, so the connection was refused. This is normal after the server was installed again, but it can also be another computer that pretends to be {server.Title}. When you know why the key changed, remove the old one with this command, and connect again:\n\nssh-keygen -R \"{key}\"", false);
        if (Has("Host key verification failed")) return ($"This computer does not know {server.Title} yet. Choose Connect to check its key.", false);
        if (Has("Permission denied") || Has("Too many authentication failures")) return ($"{server.Title} wants a password, or did not accept the user name, password or key. Choose Connect to sign in.", false);
        if (Has("a password is required") || Has("sudo:")) return ($"The user {server.User} may not do this on {server.Title}. Connect as root, or as a user who may use sudo without a password.", false);
        return (last == "" ? $"{server.Title} ended the connection." : $"{server.Title} cannot be used: {last}", true);
    }

    public void Dispose()
    {
        _disposed = true;
        Disconnect();
        _answers.Clear();
        Control.Dispose();
    }
}

/// <summary>The input and output of one ssh program.</summary>
internal sealed class SshStream : Stream
{
    private readonly Process _process;
    private readonly Stream _input, _output;
    private readonly SshQuestions? _questions;
    private readonly Dictionary<string, string> _answers;
    private readonly Func<string, (string, bool)> _explain;
    private readonly Task<string> _error;
    private readonly CancellationTokenSource _limit = new();
    private readonly Lock _gate = new();
    private bool _signedIn, _closed, _timedOut, _untilSignedIn;

    public SshStream(Process process, SshQuestions? questions, Dictionary<string, string> answers, Func<string, (string, bool)> explain)
    {
        (_process, _questions, _answers, _explain) = (process, questions, answers, explain);
        (_input, _output) = (process.StandardInput.BaseStream, process.StandardOutput.BaseStream);
        _error = ReadErrorAsync(process.StandardError);
        if (questions is not null) questions.Canceled += Dispose;
    }

    public bool MayRetry { get; private set; } = true;

    public void StopAfter(TimeSpan limit, bool untilSignedIn)
    {
        _untilSignedIn = untilSignedIn;
        _limit.Token.Register(() => { _timedOut = true; Dispose(); });
        _limit.CancelAfter(limit);
    }

    public void HasSignedIn()
    {
        if (_untilSignedIn) _limit.CancelAfter(Timeout.InfiniteTimeSpan);
        _signedIn = true;
        _questions?.Remember(_answers);
        _questions?.Dispose();
    }

    /// <summary>Only the end, because this can go on for days.</summary>
    private static async Task<string> ReadErrorAsync(StreamReader from)
    {
        var text = new Queue<string>();
        try { while (await from.ReadLineAsync() is { } line) { text.Enqueue(line); if (text.Count > 40) text.Dequeue(); } }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        return string.Join('\n', text);
    }

    /// <summary>One byte at a time, because what comes after the line belongs to somebody else.</summary>
    public async Task<string?> ReadLineAsync()
    {
        var line = new List<byte>();
        var one = new byte[1];
        while (true)
        {
            int count;
            try { count = await _output.ReadAsync(one); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { count = 0; }
            if (count == 0) return line.Count == 0 ? null : Encoding.UTF8.GetString([.. line]);
            if (one[0] == '\n') return Encoding.UTF8.GetString([.. line]).TrimEnd('\r');
            line.Add(one[0]);
            if (line.Count > 1 << 16) throw new ControlException("The other server gave an answer that makes no sense.");
        }
    }

    public void EndInput() => _process.StandardInput.Close();

    public async Task<int> ExitCodeAsync()
    {
        if (_closed) return -1;
        await _process.WaitForExitAsync();
        return _process.ExitCode;
    }

    /// <summary>Why it ended.</summary>
    public async Task<ControlException> FailedAsync()
    {
        if (_questions is { WasCanceled: true }) { MayRetry = false; return new ControlException("You have not signed in yet. Choose Connect to try again."); }
        if (_timedOut) return new ControlException(_explain("It did not answer in time.").Item1, new TimeoutException());
        var (text, retry) = _explain(await _error.WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : "", TaskScheduler.Default));
        MayRetry = retry;
        if (!retry && !_signedIn) _answers.Clear(); // a password that was refused once is not tried again
        return new ControlException(text, new IOException(text));
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) => await _output.ReadAsync(buffer, token);
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
    {
        await _input.WriteAsync(buffer, token);
        await _input.FlushAsync(token);
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => ReadAsync(buffer.AsMemory(offset, count), token).AsTask();
    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken token) => WriteAsync(buffer.AsMemory(offset, count), token).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => _output.Read(buffer, offset, count);
    public override void Write(byte[] buffer, int offset, int count) { _input.Write(buffer, offset, count); _input.Flush(); }
    public override Task FlushAsync(CancellationToken token) => _input.FlushAsync(token);
    public override void Flush() => _input.Flush();
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        lock (_gate) { if (_closed) return; _closed = true; }
        _questions?.Dispose();
        // The end of its output wakes everybody who still reads.
        try { _process.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _ = Task.Run(async () => { try { await _process.WaitForExitAsync(); await _error; } catch (InvalidOperationException) { } _process.Dispose(); });
        base.Dispose(disposing);
    }
}

/// <summary>ssh starts a program for every question. That program passes it on to the manager, over a pipe that only this user can open.</summary>
public sealed class SshQuestions : IDisposable
{
    public const string Variable = "MODERNIIS_ASK";
    private readonly Dictionary<string, string> _known, _given = [];
    private readonly Func<RemoteQuestion, Task<string?>>? _ask;
    private readonly CancellationTokenSource _stop = new();

    internal SshQuestions(Dictionary<string, string> known, Func<RemoteQuestion, Task<string?>>? ask)
    {
        (_known, _ask) = (new(known), ask);
        _ = Task.Run(ListenAsync);
    }

    internal string Name { get; } = "modern-iis-ask-" + Guid.NewGuid().ToString("N");
    internal bool WasCanceled { get; private set; }
    internal event Action? Canceled;
    internal void Remember(Dictionary<string, string> answers) { foreach (var (question, answer) in _given) answers[question] = answer; }

    private async Task ListenAsync()
    {
        try
        {
            while (true)
            {
                await using var pipe = new NamedPipeServerStream(Name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                using var reader = new StreamReader(pipe, leaveOpen: true);
                var text = Encoding.UTF8.GetString(Convert.FromBase64String(await reader.ReadLineAsync(_stop.Token) ?? ""));
                var answer = await AnswerAsync(new(text.Trim(), text.Contains("(yes/no", StringComparison.Ordinal)));
                if (answer is null) { WasCanceled = true; Canceled?.Invoke(); return; }
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(answer)) + "\n"), _stop.Token);
                await pipe.FlushAsync(_stop.Token);
                try { await reader.ReadLineAsync(_stop.Token); } catch (IOException) { } // until it has read the answer
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or FormatException) { }
    }

    private async Task<string?> AnswerAsync(RemoteQuestion question)
    {
        if (!question.IsConfirmation && _known.Remove(question.Text, out var known)) return known; // once, or a wrong one would go on for ever
        if (_ask is null || await _ask(question) is not { } answer) return null;
        if (!question.IsConfirmation) _given[question.Text] = answer;
        return answer;
    }

    /// <summary>In the program that ssh starts. Null when this is a normal start.</summary>
    public static int? Answer(string[] args)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } name) return null;
        try
        {
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            pipe.Write(Encoding.UTF8.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(string.Join(' ', args))) + "\n"));
            pipe.Flush();
            using var reader = new StreamReader(pipe);
            if (reader.ReadLine() is not { Length: > 0 } answer) return 1;
            using var output = Console.OpenStandardOutput();
            output.Write([.. Convert.FromBase64String(answer), (byte)'\n']);
            return 0;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or FormatException) { return 1; }
    }

    public void Dispose() { try { _stop.Cancel(); } catch (ObjectDisposedException) { } }
}

/// <summary>The other end: connects the input and output of this program to the server on this machine.</summary>
public static class Relay
{
    internal const string Ready = "READY", Stopped = "STOPPED", Denied = "DENIED";

    public static async Task<int> RunAsync(string endpoint)
    {
        await using var input = Console.OpenStandardInput();
        await using var output = Console.OpenStandardOutput();
        Stream server;
        try { server = await ControlClient.OpenAsync(endpoint, CancellationToken.None); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or IOException or UnauthorizedAccessException or TimeoutException)
        {
            output.Write(Encoding.ASCII.GetBytes((e is UnauthorizedAccessException or System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AccessDenied } ? Denied : Stopped) + "\n"));
            return 1;
        }
        await using (server)
        {
            output.Write(Encoding.ASCII.GetBytes(Ready + "\n"));
            output.Flush();
            // When either side ends, so does this program.
            await Task.WhenAny(Task.Run(() => CopyAsync(input, server)), Task.Run(() => CopyAsync(server, output)));
        }
        return 0;
    }

    private static async Task CopyAsync(Stream from, Stream to)
    {
        var buffer = new byte[1 << 16];
        try { for (int count; (count = await from.ReadAsync(buffer)) > 0;) { await to.WriteAsync(buffer.AsMemory(0, count)); await to.FlushAsync(); } }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
    }
}
