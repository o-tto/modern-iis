using System.IO.Pipes;
using System.Net.Http.Json;
using System.Net.Sockets;

namespace ModernIIS.Becca;

public enum RunState { Stopped, Starting, Started, Stopping, Failed }

public sealed record ServerState(
    string Machine, string Version, string Account, RunState Proxy, int? ProxyPid,
    IReadOnlyList<SiteState> Sites, IReadOnlyList<PoolState> Pools, IReadOnlyList<CertificateState> Certificates, LetsEncryptConfig LetsEncrypt, IReadOnlyList<ServerEvent> Events);

/// <param name="Problem">Why visitors cannot reach the site although it is started, for example a port that is taken.</param>
public sealed record SiteState(SiteConfig Config, RunState State, string? Problem);

public sealed record PoolState(
    PoolConfig Config, string Site, RunState State, int? Pid, long MemoryBytes, DateTimeOffset? StartedAt, int RecentFailures, string? Problem);

/// <param name="Problem">Why there is no certificate yet, or why it could not be renewed.</param>
public sealed record CertificateState(CertificateConfig Config, string? IssuedBy, DateTimeOffset? Expires, string? Thumbprint, string? Problem);

public sealed record ServerEvent(DateTimeOffset Time, string Level, string Source, string Message);
public sealed record OutputLine(DateTimeOffset Time, bool IsError, string Text);
/// <param name="Type">Null looks at the folder to find out.</param>
public sealed record NewSite(string Name, string PhysicalPath, BindingConfig Binding, bool StartImmediately, SiteType? Type = null);
/// <param name="Warning">Set when the site was saved but its folder does not hold an app that can run.</param>
public sealed record SaveResult(int SiteId, string? Warning);
public sealed record NewCertificate(CertificateSource Source, IReadOnlyList<string> Hosts);
public sealed record HistoryItem(string Id, DateTimeOffset Time, string Description);
public sealed record ApiError(string Error);

public sealed class ControlException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Talks to Karen over a local socket or named pipe; nothing listens on the network.</summary>
public sealed class ControlClient : IDisposable
{
    private readonly HttpClient _http;

    public ControlClient(string endpoint)
    {
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, token) =>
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
            },
        })
        { BaseAddress = new Uri("http://karen/"), Timeout = TimeSpan.FromSeconds(15) };
    }

    public Task<ServerState> GetStateAsync() => Send<ServerState>(HttpMethod.Get, "state");
    public Task<SaveResult> AddSiteAsync(NewSite site) => Send<SaveResult>(HttpMethod.Post, "sites", site);
    public Task<SaveResult> UpdateSiteAsync(SiteConfig site) => Send<SaveResult>(HttpMethod.Put, $"sites/{site.Id}", site);
    public Task RemoveSiteAsync(int id) => Send<object>(HttpMethod.Delete, $"sites/{id}");
    public Task SiteActionAsync(int id, string action) => Send<object>(HttpMethod.Post, $"sites/{id}/{action}");
    public Task UpdatePoolAsync(PoolConfig pool) => Send<object>(HttpMethod.Put, $"pools/{Uri.EscapeDataString(pool.Name)}", pool);
    public Task PoolActionAsync(string pool, string action) => Send<object>(HttpMethod.Post, $"pools/{Uri.EscapeDataString(pool)}/{action}");
    public Task<OutputLine[]> GetOutputAsync(string pool) => Send<OutputLine[]>(HttpMethod.Get, $"pools/{Uri.EscapeDataString(pool)}/output");

    /// <summary>Returns the name. An existing certificate for the same names is used again.</summary>
    public Task<string> AddCertificateAsync(NewCertificate certificate) => Send<string>(HttpMethod.Post, "certificates", certificate);
    public Task RemoveCertificateAsync(string name) => Send<object>(HttpMethod.Delete, $"certificates/{Uri.EscapeDataString(name)}");
    public Task RenewCertificateAsync(string name) => Send<object>(HttpMethod.Post, $"certificates/{Uri.EscapeDataString(name)}/renew");
    public Task UpdateLetsEncryptAsync(LetsEncryptConfig settings) => Send<object>(HttpMethod.Put, "letsencrypt", settings);
    /// <summary>The public certificate of the local authority, as PEM.</summary>
    public Task<string> GetAuthorityAsync() => Send<string>(HttpMethod.Get, "authority");
    public Task<HistoryItem[]> GetHistoryAsync() => Send<HistoryItem[]>(HttpMethod.Get, "history");
    public Task RestoreAsync(string id) => Send<object>(HttpMethod.Post, $"history/{id}/restore");
    public Task ReloadAsync() => Send<object>(HttpMethod.Post, "reload");

    private async Task<T> Send<T>(HttpMethod method, string path, object? body = null)
    {
        try
        {
            using var request = new HttpRequestMessage(method, path);
            if (body is not null) request.Content = JsonContent.Create(body, body.GetType(), options: ConfigStore.Json);
            using var response = await _http.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync();
                string? message = null;
                try { message = System.Text.Json.JsonSerializer.Deserialize<ApiError>(text, ConfigStore.Json)?.Error; } catch (System.Text.Json.JsonException) { }
                throw new ControlException(message ?? $"The server answered with status {(int)response.StatusCode}.");
            }
            if (typeof(T) == typeof(object)) return default!;
            return await response.Content.ReadFromJsonAsync<T>(ConfigStore.Json) ?? throw new ControlException("The server sent an empty answer.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or TimeoutException or IOException)
        {
            throw new ControlException("Cannot connect to the Modern IIS server. Check that it is running and that you are allowed to manage it.", e);
        }
    }

    public void Dispose() => _http.Dispose();
}
