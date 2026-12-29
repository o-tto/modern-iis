using System.Net;
using System.Text;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Tells somebody when a site stops, an update fails or a certificate cannot be renewed.</summary>
internal sealed class Notifier(EventLog events, Func<NotificationConfig> settings, Secrets secrets, HttpClient http)
{
    // A site that keeps failing gives one message every ten minutes, and not hundreds.
    private static readonly TimeSpan Together = TimeSpan.FromSeconds(10), Quiet = TimeSpan.FromMinutes(10);
    /// <summary>The source of what <see cref="AddressWatch"/> sees. That something works again is worth a message too.</summary>
    public const string Watch = "Watch";
    private static readonly TimeSpan TooOld = TimeSpan.FromDays(1);
    private bool _failed;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, List<ServerEvent>> _waiting = [];
    private readonly Dictionary<string, DateTimeOffset> _sent = [];

    public void Hear(ServerEvent e)
    {
        if (!settings().IsOn || e.Level != "Error" && !(e.Level == "Warning" && e.Source == "Abby") && !e.Source.StartsWith(Watch, StringComparison.Ordinal)) return;
        lock (_lock)
        {
            if (!_waiting.TryGetValue(e.Source, out var list)) _waiting[e.Source] = list = [];
            if (list.Count < 20) list.Add(e);
        }
    }

    /// <summary>Does not wait for the quiet time. For the tests.</summary>
    internal void Retry() { lock (_lock) _sent.Clear(); }

    public async Task SendWaitingAsync()
    {
        List<ServerEvent> now = [];
        lock (_lock)
            foreach (var (source, list) in _waiting.ToList())
            {
                if (DateTimeOffset.Now - list[0].Time < Together || DateTimeOffset.Now - _sent.GetValueOrDefault(source) < Quiet) continue;
                now.AddRange(list);
                _waiting.Remove(source);
                _sent[source] = DateTimeOffset.Now;
            }
        if (now.Count == 0) return;
        var (sent, problems) = await TryAsync($"Modern IIS on {Environment.MachineName}: {now[0].Source}", string.Join("\n", now.OrderBy(e => e.Time).Select(e => $"{e.Time:HH:mm:ss} {e.Source}: {e.Message}")));
        if (problems.Count > 0 && !_failed) events.Warn("Notifications", string.Join(" ", problems) + (sent ? "" : " It is tried again every 10 minutes."));
        _failed = problems.Count > 0;
        if (sent) return;
        // The connection is probably gone, and then these messages are the ones that matter.
        lock (_lock)
            foreach (var group in now.Where(e => DateTimeOffset.Now - e.Time < TooOld).GroupBy(e => e.Source))
                _waiting[group.Key] = [.. group.Concat(_waiting.GetValueOrDefault(group.Key) ?? []).Take(20)];
    }

    public async Task SendAsync(string subject, string text)
    {
        if (!settings().IsOn) throw new ConfigException("Enter an e-mail address or an address for messages first.");
        var (_, problems) = await TryAsync(subject, text);
        if (problems.Count > 0) throw new ConfigException(string.Join(" ", problems));
    }

    /// <returns>Whether it arrived in at least one place, and what went wrong.</returns>
    private async Task<(bool Sent, List<string> Problems)> TryAsync(string subject, string text)
    {
        var to = settings();
        List<string> problems = [];
        if (to.MailTo != "")
            try
            {
                using var client = new System.Net.Mail.SmtpClient(to.MailServer, to.MailPort) { EnableSsl = to.MailPort != 25 };
                if (to.MailUser != "") client.Credentials = new NetworkCredential(to.MailUser, secrets[Secrets.Mail]);
                using var mail = new System.Net.Mail.MailMessage(to.MailFrom, to.MailTo, subject.ReplaceLineEndings(" "), text);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await client.SendMailAsync(mail, limit.Token);
            }
            catch (Exception e) when (e is System.Net.Mail.SmtpException or OperationCanceledException or FormatException or IOException or System.Security.Authentication.AuthenticationException)
            { problems.Add($"The e-mail was not sent: {(e is OperationCanceledException ? "the mail server does not answer" : e.InnerException?.Message ?? e.Message)}"); }
        if (to.PushAddress != "")
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, to.PushAddress) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };
                request.Headers.TryAddWithoutValidation("Title", new string([.. subject.Where(c => c is >= ' ' and <= '~')]));
                using var answer = await http.SendAsync(request);
                if (!answer.IsSuccessStatusCode) problems.Add($"The message was refused with status {(int)answer.StatusCode}.");
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { problems.Add("The message was not sent: " + e.Message); }
        return (problems.Count < (to.MailTo != "" ? 1 : 0) + (to.PushAddress != "" ? 1 : 0), problems);
    }
}

/// <summary>Keeps domain names pointed at this server.</summary>
internal sealed class DynamicDns(EventLog events, Func<DynamicDnsConfig> settings, Secrets secrets, HttpClient http)
{
    /// <summary>Only a server elsewhere can see the address of this network.</summary>
    private const string WhatIsMyAddress = "https://api.ipify.org";
    private static readonly string[] Refusals = ["KO", "badauth", "nohost", "notfqdn", "abuse", "badagent", "911", "!donator", "dnserr", "error"];
    private (DynamicDnsConfig Settings, string Address)? _done;
    private DateTimeOffset _next;

    public DnsState State { get; private set; } = new(null, null, null);
    public void Hurry() { _done = null; _next = default; }

    public async Task<string?> AddressAsync()
    {
        try { return IPAddress.TryParse((await http.GetStringAsync(WhatIsMyAddress)).Trim(), out var address) ? address.ToString() : null; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return null; }
    }

    public async Task CheckAsync()
    {
        var config = settings();
        if (!config.IsOn || DateTimeOffset.Now < _next) return;
        _next = DateTimeOffset.Now.AddMinutes(5);
        if (await AddressAsync() is not { } address) { Report(State with { Problem = "The internet address of this network could not be found." }); return; }
        if (_done is { } done && done.Address == address && done.Settings == config) return;
        foreach (var host in config.Hosts)
        {
            // DuckDNS wants only its own part of the name.
            var name = config.UpdateAddress.Contains("duckdns.org", StringComparison.OrdinalIgnoreCase) ? host.Replace(".duckdns.org", "", StringComparison.OrdinalIgnoreCase) : host;
            var target = config.UpdateAddress.Replace("{host}", Uri.EscapeDataString(name)).Replace("{ip}", address).Replace("{token}", Uri.EscapeDataString(secrets[Secrets.Dns]));
            // The address holds the token, so it never appears in a message.
            string? problem = null;
            try
            {
                using var answer = await http.GetAsync(target);
                var text = (await answer.Content.ReadAsStringAsync()).Trim();
                if (!answer.IsSuccessStatusCode) problem = $"status {(int)answer.StatusCode}";
                else if (Refusals.Any(r => text.StartsWith(r, StringComparison.OrdinalIgnoreCase))) problem = $"the answer '{(text.Length > 60 ? text[..60] : text)}'";
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or UriFormatException) { problem = "no answer"; }
            if (problem is not null) { Report(State with { Problem = $"The provider did not accept the new address of {host}: {problem}." }); return; }
        }
        _done = (config, address);
        State = new(address, DateTimeOffset.Now, null);
        events.Info("Dynamic DNS", $"{string.Join(", ", config.Hosts)} now leads to {address}.");
    }

    private void Report(DnsState state)
    {
        if (state.Problem != State.Problem) events.Warn("Dynamic DNS", state.Problem!);
        State = state;
    }
}

/// <summary>Runs requests and commands at their time.</summary>
internal sealed class TaskRunner(Supervisor supervisor, Func<ServerConfig> config, Func<string, Pool?> poolOf, Action<string> visited)
{
    private static readonly TimeSpan TimeLimit = TimeSpan.FromHours(1);
    private sealed class Run { public DateTimeOffset? Last; public DateTimeOffset Since = DateTimeOffset.Now; public string? Result; public bool Failed; public int Busy; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Run> _runs = new(StringComparer.OrdinalIgnoreCase);

    public TaskState Describe(TaskConfig task) { var run = Of(task); return new(task, run.Last, run.Result, run.Failed, run.Busy != 0); }
    private Run Of(TaskConfig task) => _runs.GetOrAdd(task.Name, _ => new());

    public void StartDue(TimeOnly before, TimeOnly now, CancellationToken stop)
    {
        var current = config();
        foreach (var task in current.Tasks.Where(t => t.Enabled && current.Sites.Any(s => s.Id == t.SiteId && s.AutoStart)))
        {
            var run = Of(task);
            var due = task.At != "" ? TimeOnly.ParseExact(task.At, "HH:mm").IsBetween(before, now) : DateTimeOffset.Now - (run.Last ?? run.Since) >= TimeSpan.FromMinutes(task.EveryMinutes);
            if (due) Start(task, stop);
        }
    }

    /// <summary>Does nothing when the same task is still busy.</summary>
    public bool Start(TaskConfig task, CancellationToken stop)
    {
        var run = Of(task);
        if (Interlocked.Exchange(ref run.Busy, 1) != 0) return false;
        run.Last = DateTimeOffset.Now;
        _ = Task.Run(async () =>
        {
            string? problem;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(TimeLimit);
            try { problem = await RunAsync(task, limit.Token); }
            catch (OperationCanceledException) { problem = "It was stopped, because it took too long or the server stops."; }
            catch (Exception e) { problem = e.Message; }
            (run.Failed, run.Result) = (problem is not null, problem ?? $"Finished in {(DateTimeOffset.Now - run.Last.Value).TotalSeconds:0.#} seconds.");
            Volatile.Write(ref run.Busy, 0);
            var source = $"Task ({task.Name})";
            if (problem is null) supervisor.Events.Info(source, run.Result); else supervisor.Events.Error(source, problem);
        }, CancellationToken.None);
        return true;
    }

    private async Task<string?> RunAsync(TaskConfig task, CancellationToken stop)
    {
        var site = config().Sites.FirstOrDefault(s => s.Id == task.SiteId) ?? throw new ConfigException("The site of this task no longer exists.");
        var pool = poolOf(site.ApplicationPool);
        if (task.Command != "") return pool is null ? "This site has no process of its own." : await pool.RunCommandAsync(task.Command, stop);

        var address = site.ForwardTo.TrimEnd('/');
        if (pool is not null)
        {
            visited(pool.Config.Name);
            if (pool.State == RunState.Sleeping) pool.Start();
            for (var i = 0; pool.State is RunState.Sleeping or RunState.Starting && i < 600; i++) await Task.Delay(200, stop);
            if (pool.State != RunState.Started) return "The site does not run.";
            address = $"http://127.0.0.1:{pool.Port}";
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, address + task.Path);
        if (site.Bindings.FirstOrDefault(b => b.Host != "" && b.Host[0] != '*') is { } named && pool is not null) request.Headers.Host = named.Host;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        using var answer = await client.SendAsync(request, stop);
        return (int)answer.StatusCode < 400 ? null : $"{task.Path} answered with status {(int)answer.StatusCode}.";
    }
}

/// <summary>Makes a site visible on the internet for an hour, through a service that needs no account and no open port here.</summary>
internal sealed partial class Sharing(EventLog events, Accounts accounts, Action publish)
{
    private static readonly TimeSpan Duration = TimeSpan.FromHours(1);
    private sealed class Share { public required int Site; public required int Port; public required DateTimeOffset Until; public string? Address, Problem; public ChildProcess? Process; public string Last = ""; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Share> _shares = [];

    [System.Text.RegularExpressions.GeneratedRegex(@"https://[a-z0-9-]+\.lhr\.[a-z]+")]
    private static partial System.Text.RegularExpressions.Regex Address();

    /// <summary>Port and site. Visitors who come in there are not on this computer, although it looks like it.</summary>
    public IReadOnlyDictionary<int, int> Ports => _shares.Values.Where(s => s.Problem is null).ToDictionary(s => s.Port, s => s.Site);
    public IReadOnlyList<ShareState> Describe() => [.. _shares.Values.Select(s => new ShareState(s.Site, s.Address, s.Until, s.Problem))];

    public void Start(SiteConfig site)
    {
        Stop(site.Id);
        var program = Environment.GetEnvironmentVariable("MODERNIIS_SSH") is { Length: > 0 } own ? own
            : OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe") : "/usr/bin/ssh";
        if (!File.Exists(program)) throw new ConfigException("Sharing needs the OpenSSH client, which is not installed on this machine. " + (OperatingSystem.IsWindows() ? "Add it in the Windows settings, under Optional features." : "Install it with: " + LinuxPackages.Command("openssh-client", "openssh-clients")));
        var share = new Share { Site = site.Id, Port = Pool.FreePort(), Until = DateTimeOffset.Now + Duration };
        _shares[site.Id] = share;
        publish();
        var nowhere = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        var command = new AppCommand(program, ["-T", "-F", nowhere, "-o", "StrictHostKeyChecking=no", "-o", "UserKnownHostsFile=" + nowhere, "-o", "BatchMode=yes", "-o", "ExitOnForwardFailure=yes", "-o", "ServerAliveInterval=30", "-o", "ConnectTimeout=20",
            "-R", $"80:127.0.0.1:{share.Port}", "nokey@localhost.run"], new Dictionary<string, string>(), "");
        var environment = new Dictionary<string, string>();
        if (OperatingSystem.IsWindows() && accounts.Build is null) foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables()) environment[(string)e.Key] = (string?)e.Value ?? "";
        share.Process = ChildProcess.StartApp(OperatingSystem.IsWindows() ? AppContext.BaseDirectory : "/", command, environment, accounts.Build);
        var reading = share.Process.Capture((_, line) =>
        {
            if (line.Trim() != "") share.Last = line.Trim();
            if (share.Address is not null || Address().Match(line) is not { Success: true } found) return;
            share.Address = found.Value;
            events.Info("Sharing", $"'{site.Name}' can be seen on {found.Value} until {share.Until:HH:mm}.");
        });
        _ = Task.Run(async () =>
        {
            var ended = await Task.WhenAny(share.Process.Exited, Task.Delay(Duration)) == share.Process.Exited;
            if (ended) await Task.WhenAny(reading, Task.Delay(2000));
            if (_shares.GetValueOrDefault(site.Id) != share) return;
            if (!ended) { Stop(site.Id); events.Info("Sharing", $"'{site.Name}' is no longer shared."); return; }
            share.Problem = "The service ended the connection. " + share.Last;
            share.Address = null;
            events.Warn("Sharing", $"'{site.Name}': {share.Problem}");
            publish();
        });
    }

    public void Stop(int site)
    {
        if (!_shares.TryRemove(site, out var share)) return;
        if (share.Process is { Exited.IsCompleted: false } process) process.Kill();
        publish();
    }

    public void StopAll() { foreach (var site in _shares.Keys) Stop(site); }
}
