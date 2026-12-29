using System.IO.Pipes;
using System.Net.Http.Json;
using System.Net.Sockets;

namespace ModernIIS.Becca;

/// <summary>Sleeping has no process, but the next visitor starts it.</summary>
public enum RunState { Stopped, Starting, Started, Stopping, Failed, Sleeping }

public sealed record ServerState(
    string Machine, string Version, RunState Proxy, int? ProxyPid,
    IReadOnlyList<SiteState> Sites, IReadOnlyList<PoolState> Pools, IReadOnlyList<CertificateState> Certificates, LetsEncryptConfig LetsEncrypt, IReadOnlyList<string> TrustedProxies, bool HasGitHubToken, IReadOnlyList<ServerEvent> Events)
{
    public IReadOnlyList<string> Secrets { get; init; } = [];
    public IReadOnlyList<TaskState> Tasks { get; init; } = [];
    public ServerSettings Settings { get; init; } = new(new(), new(), new(), new());
    public DnsState Dns { get; init; } = new(null, null, null);
    public BackupState Backup { get; init; } = new(null, 0, null, false);
    public IReadOnlyList<WatchState> Watched { get; init; } = [];
    public IReadOnlyList<ShareState> Shares { get; init; } = [];
    /// <summary>Hard to guess. Empty when the status page is off.</summary>
    public string StatusPath { get; init; } = "";
    /// <summary>Whether the server has the rights of the machine, and not those of a user.</summary>
    public bool IsInstalled { get; init; }
    /// <summary>Of the network cards of the server.</summary>
    public IReadOnlyList<string> Addresses { get; init; } = [];
}

/// <param name="Problem">Why visitors cannot reach the site although it is started, for example a port that is taken.</param>
/// <param name="Deployment">Only for sites that are built from a repository.</param>
public sealed record SiteState(SiteConfig Config, RunState State, string? Problem, DeploymentState? Deployment = null);

/// <param name="Step">What is being done now, or null when nothing is.</param>
/// <param name="Current">The version that is in use.</param>
/// <param name="Problem">Why the last update failed.</param>
public sealed record DeploymentState(string? Step, DeploymentItem? Current, string? Problem);
/// <param name="CanRestore">Only the last few versions are kept.</param>
public sealed record DeploymentItem(string Id, DateTimeOffset Time, string Commit, string Message, string? Problem, bool CanRestore);

public enum StatisticsPeriod { Minute, Hour, Day, Week }
/// <param name="Milliseconds">The average, or null when nothing was measured.</param>
/// <param name="Typical">What half of the visitors stayed under, or null when that was not measured.</param>
public sealed record StatisticsPoint(long Requests, double? Milliseconds, double? Typical = null);
/// <param name="Start">When the first point begins; every next one is a step later.</param>
public sealed record Statistics(DateTimeOffset Start, double StepSeconds, long Requests, double? Milliseconds, IReadOnlyList<StatisticsPoint> Points, long Errors = 0, double? Typical = null);

/// <summary>How every website and the computer are doing, for one look.</summary>
public sealed record Overview(IReadOnlyList<SiteNumbers> Sites, MachineState Machine);
/// <param name="Cpu">Of its process, in percent of the whole computer. Null when it has none.</param>
public sealed record SiteNumbers(int SiteId, long Requests, double? Milliseconds, long Errors, double? Cpu, double? Typical = null);
/// <param name="Cpu">In percent. The rest is in bytes, and 0 when it is not known.</param>
public sealed record MachineState(double Cpu, long MemoryUsed, long MemoryTotal, long DiskFree, long DiskTotal, long ProxyMemory)
{
    /// <summary>Less than 5% free, or less than 5 GB on a large disk.</summary>
    public static bool IsAlmostFull(long free, long total) => total > 0 && free < Math.Min(total * 0.05, 5e9);
}

/// <param name="Account">The user that the app runs as.</param>
public sealed record PoolState(
    PoolConfig Config, string Site, string Account, RunState State, int? Pid, long MemoryBytes, DateTimeOffset? StartedAt, int RecentFailures, string? Problem)
{
    /// <summary>What Task Manager and similar programs show.</summary>
    public string ProcessName { get; init; } = "";
    /// <summary>Programs that the app started and that run now.</summary>
    public IReadOnlyList<ProgramUse> Others { get; init; } = [];
    /// <summary>Of the app and everything it started.</summary>
    public long TotalMemoryBytes => MemoryBytes + Others.Sum(o => o.Memory);
}

/// <summary>Programs with the same name, taken together.</summary>
/// <param name="Cpu">Of the whole computer, in percent.</param>
public sealed record ProgramUse(string Name, int Count, double Cpu, long Memory);

/// <param name="Problem">Why there is no certificate yet, or why it could not be renewed.</param>
public sealed record CertificateState(CertificateConfig Config, string? IssuedBy, DateTimeOffset? Expires, string? Thumbprint, string? Problem);

public sealed record ServerEvent(DateTimeOffset Time, string Level, string Source, string Message);
/// <param name="Average">In milliseconds, like Slowest.</param>
public sealed record PageStatistics(string Path, long Requests, long Errors, double Average, double Slowest);
/// <summary>An error of an app, and how often it came back since the server started.</summary>
public sealed record ErrorGroup(string Text, long Count, DateTimeOffset First, DateTimeOffset Last);
/// <param name="Cpu">Of the whole computer, in percent.</param>
public sealed record LoadPoint(DateTimeOffset Time, double Cpu, long Memory);
public enum CheckLevel { Good, Warning, Problem }
/// <param name="Help">An article that explains it, or empty.</param>
public sealed record CheckItem(CheckLevel Level, string Title, string Text, string Help = "");
/// <param name="Text">What the start page did, or why it did not answer.</param>
/// <param name="Title">Of that page, or empty.</param>
public sealed record SiteAnswer(CheckLevel Level, string Text, string Title = "");
public sealed record TaskState(TaskConfig Config, DateTimeOffset? LastRun, string? Result, bool Failed, bool IsBusy);
public sealed record DnsState(string? Address, DateTimeOffset? Updated, string? Problem);
/// <param name="Address">Null until the service has given one.</param>
public sealed record ShareState(int SiteId, string? Address, DateTimeOffset Until, string? Problem);
public sealed record ServerSettings(NotificationConfig Notifications, DynamicDnsConfig DynamicDns, StatusPageConfig StatusPage, ProviderConfig SignInProviders)
{
    public BackupConfig Backups { get; init; } = new();
    public IReadOnlyList<string> WatchedAddresses { get; init; } = [];
}
/// <param name="Last">The newest daily backup that is there.</param>
public sealed record BackupState(DateTimeOffset? Last, long Bytes, string? Problem, bool IsBusy);
/// <param name="Checked">Null when it was not visited yet.</param>
public sealed record WatchState(string Address, DateTimeOffset? Checked, string? Problem);
/// <param name="Folder">For a site that is not built from a repository. The caller copies the files.</param>
/// <param name="IsTest">Belongs to the original, and can be put in its place.</param>
public sealed record SiteCopy(string Name, BindingConfig Binding, string Folder = "", string Branch = "", bool IsTest = false);
public sealed record SecretValue(string Value);
public sealed record OutputLine(DateTimeOffset Time, bool IsError, string Text);
/// <param name="Type">Null looks at the folder to find out.</param>
public sealed record NewSite(string Name, string PhysicalPath, BindingConfig Binding, bool StartImmediately, SiteType? Type = null,
    DeploymentConfig? Deployment = null, string ForwardTo = "", string ForwardAuthority = "", bool SafeSettings = false, bool HomeOnly = false);
/// <param name="Warning">Set when the site was saved but its folder does not hold an app that can run.</param>
public sealed record SaveResult(int SiteId, string? Warning);
/// <param name="File">A .pfx or .p12 file, or a PEM file with the key in it.</param>
public sealed record ImportedFile(byte[] File, string Password);
public sealed record NewCertificate(CertificateSource Source, IReadOnlyList<string> Hosts);
public sealed record GitHubToken(string Token);
public sealed record HistoryItem(string Id, DateTimeOffset Time, string Description);
public sealed record ApiError(string Error);

public sealed class ControlException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Talks to Karen over a local socket or named pipe, or over SSH to the socket of another server. Nothing listens on the network.</summary>
public sealed class ControlClient : IDisposable
{
    /// <summary>An older manager does not know every setting, and would remove what it does not know. So the server only takes changes from its own version.</summary>
    public const string VersionHeader = "ModernIIS-Version";
    private readonly HttpClient _http;

    /// <summary>Null for the server on this machine.</summary>
    public RemoteServer? Remote { get; }

    public ControlClient(string endpoint) : this(token => OpenAsync(endpoint, token)) { }

    /// <summary>Every connection is a sign-in on the other server, so only a few.</summary>
    internal ControlClient(RemoteServer remote) : this(_ => remote.TakeAsync(), connections: 3) => Remote = remote;

    internal static async ValueTask<Stream> OpenAsync(string endpoint, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous);
            try { await pipe.ConnectAsync(2000, token); return pipe; }
            catch { await pipe.DisposeAsync(); throw; }
        }
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), token); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }

    private ControlClient(Func<CancellationToken, ValueTask<Stream>> connect, int connections = int.MaxValue)
    {
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, MaxConnectionsPerServer = connections, ConnectCallback = (_, token) => connect(token) })
        { BaseAddress = new Uri("http://karen/"), Timeout = System.Threading.Timeout.InfiniteTimeSpan }; // every call has its own
        _http.DefaultRequestHeaders.Add(VersionHeader, Release.Own.ToString());
    }

    public Task<ServerState> GetStateAsync() => Send<ServerState>(HttpMethod.Get, "state");
    public Task<SaveResult> AddSiteAsync(NewSite site) => Send<SaveResult>(HttpMethod.Post, "sites", site);
    public Task<SaveResult> UpdateSiteAsync(SiteConfig site) => Send<SaveResult>(HttpMethod.Put, $"sites/{site.Id}", site);
    public Task RemoveSiteAsync(int id) => Send<object>(HttpMethod.Delete, $"sites/{id}");
    public Task SiteActionAsync(int id, string action) => Send<object>(HttpMethod.Post, $"sites/{id}/{action}");
    public Task UpdatePoolAsync(PoolConfig pool) => Send<object>(HttpMethod.Put, $"pools/{Uri.EscapeDataString(pool.Name)}", pool);
    /// <summary>The account that a site with this pool runs as, for permissions on its folder. Makes it when needed. Empty when sites have no own account.</summary>
    public Task<string> GetAccountAsync(string pool) => Send<string>(HttpMethod.Post, "accounts", pool);
    public Task PoolActionAsync(string pool, string action) => Send<object>(HttpMethod.Post, $"pools/{Uri.EscapeDataString(pool)}/{action}");
    public Task<OutputLine[]> GetOutputAsync(string pool) => Send<OutputLine[]>(HttpMethod.Get, $"pools/{Uri.EscapeDataString(pool)}/output");

    /// <summary>Returns the name. An existing certificate for the same names is used again.</summary>
    public Task<string> AddCertificateAsync(NewCertificate certificate) => Send<string>(HttpMethod.Post, "certificates", certificate);
    /// <summary>Returns the name. A certificate for the same names that was imported before is replaced.</summary>
    public Task<string> ImportCertificateAsync(ImportedFile file) => Send<string>(HttpMethod.Post, "certificates/import", file);
    public Task RemoveCertificateAsync(string name) => Send<object>(HttpMethod.Delete, $"certificates/{Uri.EscapeDataString(name)}");
    public Task RenewCertificateAsync(string name) => Send<object>(HttpMethod.Post, $"certificates/{Uri.EscapeDataString(name)}/renew");
    public Task UpdateLetsEncryptAsync(LetsEncryptConfig settings) => Send<object>(HttpMethod.Put, "letsencrypt", settings);
    /// <summary>The public certificate of the local authority, as PEM.</summary>
    public Task<string> GetAuthorityAsync() => Send<string>(HttpMethod.Get, "authority");
    public Task<HistoryItem[]> GetHistoryAsync() => Send<HistoryItem[]>(HttpMethod.Get, "history");
    public Task RestoreAsync(string id) => Send<object>(HttpMethod.Post, $"history/{id}/restore");
    public Task ReloadAsync() => Send<object>(HttpMethod.Post, "reload");

    /// <summary>Gets the newest version from the repository, builds it and puts it in use. Returns at once; the state tells how it goes.</summary>
    public Task DeployAsync(int site) => Send<object>(HttpMethod.Post, $"sites/{site}/deploy");
    public Task RestoreDeploymentAsync(int site, string id) => Send<object>(HttpMethod.Post, $"sites/{site}/deployments/{id}/restore");
    public Task<DeploymentItem[]> GetDeploymentsAsync(int site) => Send<DeploymentItem[]>(HttpMethod.Get, $"sites/{site}/deployments");
    public Task<string[]> GetDeploymentLogAsync(int site, string id) => Send<string[]>(HttpMethod.Get, $"sites/{site}/deployments/{id}/log");
    /// <summary>For private repositories. An empty token removes it.</summary>
    public Task SetGitHubTokenAsync(string token) => Send<object>(HttpMethod.Put, "github-token", new GitHubToken(token));

    public Task<RequestEntry[]> GetRequestsAsync(int site) => Send<RequestEntry[]>(HttpMethod.Get, $"sites/{site}/requests");
    public Task<PageStatistics[]> GetPagesAsync(int site) => Send<PageStatistics[]>(HttpMethod.Get, $"sites/{site}/pages");
    public Task<ErrorGroup[]> GetErrorsAsync(string pool) => Send<ErrorGroup[]>(HttpMethod.Get, $"pools/{Uri.EscapeDataString(pool)}/errors");
    /// <summary>An empty value removes the secret. It can never be read back.</summary>
    public Task SetSecretAsync(string name, string value) => Send<object>(HttpMethod.Put, $"secrets/{name}", new SecretValue(value));

    public Task<LoadPoint[]> GetLoadAsync(string pool) => Send<LoadPoint[]>(HttpMethod.Get, $"pools/{Uri.EscapeDataString(pool)}/load");
    public Task<SaveResult> CopySiteAsync(int site, SiteCopy copy) => Send<SaveResult>(HttpMethod.Post, $"sites/{site}/copy", copy);
    /// <param name="site">The test version.</param>
    public Task SwapTestAsync(int site) => Send<object>(HttpMethod.Post, $"sites/{site}/swap");
    public Task<CheckItem[]> CheckSiteAsync(int site) => Send<CheckItem[]>(HttpMethod.Get, $"sites/{site}/check", limit: Slow);
    /// <summary>Asks the site itself for its start page. This does not count as a visitor.</summary>
    public Task<SiteAnswer> GetAnswerAsync(int site) => Send<SiteAnswer>(HttpMethod.Get, $"sites/{site}/answer", limit: Slow);
    public Task<CheckItem[]> CheckSecurityAsync(int site) => Send<CheckItem[]>(HttpMethod.Get, $"sites/{site}/security", limit: Slow);
    public Task<CheckItem[]> CheckNewAsync(NewSite site) => Send<CheckItem[]>(HttpMethod.Post, "check", site, Slow);
    public Task OpenFirewallAsync(int site) => Send<object>(HttpMethod.Post, $"sites/{site}/firewall", limit: Slow);
    public Task ShareAsync(int site) => Send<object>(HttpMethod.Post, $"sites/{site}/share");
    public Task StopSharingAsync(int site) => Send<object>(HttpMethod.Delete, $"sites/{site}/share");
    public Task UpdateSettingsAsync(ServerSettings settings) => Send<object>(HttpMethod.Put, "settings", settings);
    public Task UpdateTasksAsync(IReadOnlyList<TaskConfig> tasks) => Send<object>(HttpMethod.Put, "tasks", tasks);
    public Task RunTaskAsync(string task) => Send<object>(HttpMethod.Post, $"tasks/{Uri.EscapeDataString(task)}/run");
    public Task TestNotificationAsync() => Send<object>(HttpMethod.Post, "notifications/test", limit: TimeSpan.FromSeconds(60));

    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(45), Copying = TimeSpan.FromHours(3);
    private const string PasswordHeader = "ModernIIS-Password";

    /// <summary>Writes everything of the server to one encrypted file.</summary>
    public async Task BackupAsync(string password, Stream to)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "backup") { Content = JsonContent.Create(new SecretValue(password), options: ConfigStore.Json) };
        await TransferAsync(request, async (answer, stop) => { await using var from = await answer.Content.ReadAsStreamAsync(stop); await from.CopyToAsync(to, stop); });
    }

    public Task RestoreBackupAsync(string password, Stream from)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "backup/restore") { Content = new StreamContent(from) };
        request.Headers.Add(PasswordHeader, Uri.EscapeDataString(password));
        return TransferAsync(request, (_, _) => Task.CompletedTask);
    }

    private async Task TransferAsync(HttpRequestMessage request, Func<HttpResponseMessage, CancellationToken, Task> use)
    {
        using var limit = new CancellationTokenSource(Copying);
        try
        {
            using var answer = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (!answer.IsSuccessStatusCode) throw await ProblemAsync(answer);
            await use(answer, limit.Token);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException) { throw new ControlException("The copy was not completed: " + e.Message, e); }
    }

    /// <param name="site">0 for the whole server.</param>
    public Task<Statistics> GetStatisticsAsync(int site, StatisticsPeriod period) => Send<Statistics>(HttpMethod.Get, $"statistics/{site}/{period}");
    public Task<Overview> GetOverviewAsync(StatisticsPeriod period) => Send<Overview>(HttpMethod.Get, $"overview/{period}");
    public Task UpdateTrustedProxiesAsync(IReadOnlyList<string> addresses) => Send<object>(HttpMethod.Put, "trusted-proxies", addresses);

    /// <summary>Asks the server to stop, and waits until its process has ended. Sites get time to finish their requests.</summary>
    public async Task ShutdownAsync()
    {
        if (Remote is not null) { await Remote.ServiceAsync("stop"); return; }
        var pid = await Send<int>(HttpMethod.Post, "shutdown");
        try { using var process = System.Diagnostics.Process.GetProcessById(pid); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(2)); }
        catch (ArgumentException) { } // already gone
        catch (System.ComponentModel.Win32Exception) { await Task.Delay(3000); } // a process of another account
        catch (TimeoutException e) { throw new ControlException("The server is still busy stopping its sites.", e); }
    }

    private async Task<T> Send<T>(HttpMethod method, string path, object? body = null, TimeSpan? limit = null)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: ConfigStore.Json);
            using var stop = new CancellationTokenSource(limit ?? TimeSpan.FromSeconds(15));
            using var response = await _http.SendAsync(request, stop.Token);
            if (!response.IsSuccessStatusCode) throw await ProblemAsync(response);
            if (typeof(T) == typeof(object)) return default!;
            return await response.Content.ReadFromJsonAsync<T>(ConfigStore.Json) ?? throw new ControlException("The server sent an empty answer.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or TimeoutException or IOException)
        {
            throw new ControlException("Cannot connect to the Modern IIS server. Check that it is running and that you are allowed to manage it.", e);
        }
    }

    private static async Task<ControlException> ProblemAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        string? message = null;
        try { message = System.Text.Json.JsonSerializer.Deserialize<ApiError>(text, ConfigStore.Json)?.Error; } catch (System.Text.Json.JsonException) { }
        return new(message ?? $"The server answered with status {(int)response.StatusCode}.");
    }

    public void Dispose() => _http.Dispose();
}
