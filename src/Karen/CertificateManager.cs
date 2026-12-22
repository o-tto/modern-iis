using System.Collections.Concurrent;
using System.Security.Cryptography;
using ModernIIS.Abby;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Makes sure every configured certificate exists and is renewed in time.</summary>
internal sealed class CertificateManager(CertificateFiles files, EventLog events, Func<Task> publish, Func<string?> challengePortProblem)
{
    private const string Source = "Abby";

    private sealed class Entry(string id, CertificateConfig config, LetsEncryptConfig settings)
    {
        public string Id => id;
        public CertificateConfig Config => config;
        public LetsEncryptConfig Settings { get; set; } = settings;
        public string? Pfx, IssuedBy, Thumbprint, Problem;
        public DateTimeOffset? Issued, Expires;
        public DateTimeOffset NextTry;
        public int Failures;
        /// <summary>With a third of its life left. Follows Let's Encrypt when it makes certificates shorter.</summary>
        public bool IsDue => Expires is not { } end || DateTimeOffset.Now > end - (end - Issued!.Value) / 3;
    }

    private readonly LocalAuthority _authority = new(files);
    private readonly LetsEncrypt _letsEncrypt = new(files);
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;

    public IReadOnlyDictionary<string, string> Challenges { get; private set; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> Loaded => _entries.Where(e => e.Value.Pfx is not null).ToDictionary(e => e.Key, e => e.Value.Pfx!);
    public string AuthorityPem => _authority.CertificatePem();

    public void Start() => _running = Task.Run(RunAsync);
    public Task StopAsync() { _stop.Cancel(); return _running; }

    public CertificateState Describe(CertificateConfig config)
    {
        var entry = _entries.GetValueOrDefault(config.Name);
        return new(config, entry?.IssuedBy, entry?.Expires, entry?.Thumbprint, entry?.Problem);
    }

    /// <summary>Follows the configuration. Local certificates are ready at once, those of Let's Encrypt arrive later.</summary>
    public void Apply(ServerConfig config)
    {
        foreach (var name in _entries.Keys.Where(n => config.Certificates.All(c => !c.Name.Equals(n, StringComparison.OrdinalIgnoreCase)))) _entries.TryRemove(name, out _);
        foreach (var certificate in config.Certificates)
        {
            var id = CertificateFiles.IdOf(certificate, config.LetsEncrypt);
            if (_entries.TryGetValue(certificate.Name, out var known) && known.Id == id) { known.Settings = config.LetsEncrypt; continue; }
            var entry = new Entry(id, certificate, config.LetsEncrypt);
            if (files.Load(id) is { } saved) Use(entry, saved);
            if (certificate.Source == CertificateSource.LetsEncrypt)
            {
                if (entry.Pfx is null) entry.Problem = "Waiting for Let's Encrypt.";
                // A restart must not start the count again, because Let's Encrypt blocks those who keep trying.
                if (files.ReadText(id + ".retry")?.Split(' ') is [var failures, var next] && int.TryParse(failures, out entry.Failures) && long.TryParse(next, out var seconds)) entry.NextTry = DateTimeOffset.FromUnixTimeSeconds(seconds);
            }
            else if (certificate.Source == CertificateSource.Imported) Look(entry);
            else if (entry.IsDue) IssueLocal(entry);
            _entries[certificate.Name] = entry;
        }
        _wake.Release();
    }

    public void Renew(string name)
    {
        var entry = _entries.GetValueOrDefault(name) ?? throw new ConfigException($"Certificate '{name}' does not exist.");
        if (entry.Config.Source == CertificateSource.Imported) throw new ConfigException("This certificate came from a file. Import the new file to renew it.");
        if (entry.Config.Source == CertificateSource.Local) { IssueLocal(entry); _ = publish(); return; }
        entry.NextTry = default;
        entry.Issued = entry.Expires = null; // due now; the old one stays in use until the new one is here
        entry.Problem = "Waiting for Let's Encrypt.";
        _wake.Release();
    }

    /// <summary>Keeps the file, before the configuration mentions it.</summary>
    public void Import(CertificateConfig config, IssuedCertificate certificate)
    {
        files.Save(CertificateFiles.IdOf(config, new()), certificate);
        if (_entries.GetValueOrDefault(config.Name) is { } known) { Use(known, certificate); Look(known); }
    }

    private void Look(Entry entry)
    {
        var problem = entry.Expires is not { } end ? "The file of this certificate is gone. Import it again."
            : DateTimeOffset.Now > end ? "This certificate has expired. Import a new one."
            : DateTimeOffset.Now > end.AddDays(-21) ? $"This certificate expires on {end:yyyy-MM-dd}. Import a new one before that day." : null;
        if (problem is not null && problem != entry.Problem) events.Warn(Source, $"'{entry.Config.Name}': {problem}");
        entry.Problem = problem;
    }

    private static void Use(Entry entry, IssuedCertificate certificate)
    {
        using var read = certificate.Read();
        entry.Pfx = certificate.ToPfx();
        entry.IssuedBy = read.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, forIssuer: true);
        entry.Thumbprint = read.Thumbprint;
        entry.Issued = read.NotBefore;
        entry.Expires = read.NotAfter;
        entry.Problem = null;
    }

    private void IssueLocal(Entry entry)
    {
        try
        {
            var certificate = _authority.Issue(entry.Config.Hosts);
            files.Save(entry.Id, certificate);
            Use(entry, certificate);
            events.Info(Source, $"Issued the local certificate '{entry.Config.Name}'.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            entry.Problem = "The certificate could not be made: " + e.Message;
            events.Error(Source, entry.Problem);
        }
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            foreach (var entry in _entries.Values.Where(e => e.Config.Source == CertificateSource.Imported)) Look(entry);
            foreach (var entry in _entries.Values.Where(e => e.Config.Source != CertificateSource.Imported && e.IsDue && e.NextTry <= DateTimeOffset.Now).ToList())
            {
                if (_stop.IsCancellationRequested) return;
                if (entry.Config.Source == CertificateSource.Local) { IssueLocal(entry); entry.NextTry = DateTimeOffset.Now.AddHours(1); await publish(); }
                else await RequestAsync(entry);
            }
            try { await _wake.WaitAsync(TimeSpan.FromMinutes(10), _stop.Token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task RequestAsync(Entry entry)
    {
        var name = entry.Config.Name;
        events.Info(Source, $"Requesting '{name}' from Let's Encrypt.");
        try
        {
            var certificate = await _letsEncrypt.RequestAsync(entry.Settings, entry.Config.Hosts, async answers =>
            {
                Challenges = answers;
                await publish();
                if (challengePortProblem() is { } problem) throw new CertificateException($"Let's Encrypt cannot check the domain. {problem}");
            }, _stop.Token);
            files.Save(entry.Id, certificate);
            Use(entry, certificate);
            entry.Failures = 0;
            entry.NextTry = default;
            files.SaveText(entry.Id + ".retry", "0 0");
            events.Info(Source, $"Received '{name}' from Let's Encrypt, valid until {entry.Expires:yyyy-MM-dd}.");
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception e) // whatever goes wrong here must not end the loop that renews all others
        {
            entry.Failures++;
            var delay = TimeSpan.FromHours(Math.Min(12, Math.Pow(2, entry.Failures - 1)));
            entry.NextTry = DateTimeOffset.Now + delay;
            entry.Problem = $"{e.Message} The next try is at {entry.NextTry:HH:mm}.";
            events.Error(Source, $"'{name}': {entry.Problem}");
            try { files.SaveText(entry.Id + ".retry", $"{entry.Failures} {entry.NextTry.ToUnixTimeSeconds()}"); }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException) { events.Error(Source, io.Message); }
        }
        finally
        {
            Challenges = new Dictionary<string, string>();
            await publish();
        }
    }
}
