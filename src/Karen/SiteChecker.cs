using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Looks at everything between a visitor and a site, and says in plain words what is wrong.</summary>
internal sealed class SiteChecker(Supervisor supervisor, Func<Task<string?>> publicAddress)
{
    private static CheckItem Good(string title, string text, string help = "") => new(CheckLevel.Good, title, text, help);
    private static CheckItem Warn(string title, string text, string help = "") => new(CheckLevel.Warning, title, text, help);
    private static CheckItem Bad(string title, string text, string help = "") => new(CheckLevel.Problem, title, text, help);

    // Microsoft publishes these dates years ahead.
    private static readonly Dictionary<int, DateOnly> DotnetEnds = new() { [5] = new(2022, 5, 10), [6] = new(2024, 11, 12), [7] = new(2024, 5, 14), [8] = new(2026, 11, 10), [9] = new(2026, 11, 10), [10] = new(2028, 11, 14) };

    private static bool OnlyHere(BindingConfig b) => IPAddress.TryParse(b.Address, out var a) && IPAddress.IsLoopback(a) || IsLocalName(b.Host);
    private static bool IsLocalName(string host) => host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);

    /// <summary>Why does my site not work?</summary>
    public async Task<CheckItem[]> CheckAsync(SiteConfig site, PoolState? pool, int port, IReadOnlyDictionary<int, string> failedPorts, IReadOnlyList<CertificateState> certificates, string? problem, string? lastError)
    {
        List<CheckItem> items = [site.AutoStart ? Good("Website", "It is started.") : Bad("Website", "It is stopped. Choose Start.")];
        if (site.Bindings.Count == 0) items.Add(Warn("Bindings", "This site has no address of its own. It is only visible as part of another site."));
        foreach (var b in site.Bindings)
            items.Add(failedPorts.TryGetValue(b.Port, out var reason) ? Bad($"Port {b.Port}", reason, "troubleshooting#port") : Good($"Port {b.Port}", site.AutoStart ? $"Open for {b.Protocol}." : "Free."));

        if (site.Type != SiteType.Proxy)
        {
            if (!Directory.Exists(site.PhysicalPath)) items.Add(Bad("Folder", site.Deployment is null ? $"{site.PhysicalPath} does not exist." : "Nothing is installed yet. Choose Update from Repository."));
            else
            {
                string? noAccess = null;
                try { if (supervisor.AccountFor(site.ApplicationPool) is { Length: > 0 } account && site.Deployment is null && !InstalledService.HasAccess(site.PhysicalPath, account)) noAccess = $"The user of this site cannot open {site.PhysicalPath}. Open Basic Settings and choose OK, and the manager offers to give it access."; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { noAccess = e.Message; }
                items.Add(noAccess is null ? Good("Folder", $"{site.PhysicalPath} can be opened.") : Bad("Folder", noAccess, "troubleshooting#access"));
            }
            items.Add(pool?.State switch
            {
                RunState.Started => Good("App", $"It runs as process {pool.Pid}."),
                RunState.Sleeping => Good("App", "It sleeps until the next visitor."),
                RunState.Starting => Warn("App", "It is starting. " + pool.Problem),
                _ => Bad("App", "It does not run. " + (pool?.Problem ?? "Start its application pool.")),
            });
            if (pool?.State == RunState.Started) items.Add(await AnswerAsync($"http://127.0.0.1:{port}", site));
            if (lastError is not null) items.Add(Warn("Last error of the app", lastError, "troubleshooting#output"));
        }
        else items.Add(problem is null ? await AnswerAsync(site.ForwardTo.TrimEnd('/'), site) : Bad("Other server", problem));

        if (site.Maintenance.On) items.Add(Warn("Maintenance page", "It is on, so visitors on other computers do not see the site."));
        if (site.AllowedAddresses.Count > 0) items.Add(Warn("Allowed addresses", "Only visitors from the listed addresses can see this site."));
        foreach (var name in site.Bindings.Select(b => b.Certificate).Where(c => c != "").Distinct())
        {
            var certificate = certificates.FirstOrDefault(c => c.Config.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            items.Add(certificate switch
            {
                null => Bad("Certificate", $"'{name}' does not exist."),
                { Expires: null } => Bad("Certificate", $"'{name}' is not there yet. {certificate.Problem}"),
                { Expires: var end } when end < DateTimeOffset.Now => Bad("Certificate", $"'{name}' has expired."),
                { Problem: { } p } => Warn("Certificate", $"'{name}': {p}"),
                { Config.Source: CertificateSource.Local } => Warn("Certificate", $"'{name}' is only trusted on computers where you installed the local authority."),
                _ => Good("Certificate", $"'{name}' is valid until {certificate.Expires:yyyy-MM-dd}."),
            });
        }
        foreach (var b in site.Bindings.Where(b => b.Certificate != "" && b.Host != ""))
            if (certificates.FirstOrDefault(c => c.Config.Name.Equals(b.Certificate, StringComparison.OrdinalIgnoreCase)) is { } used && !used.Config.Covers(b.Host)) items.Add(Bad("Certificate", $"'{b.Certificate}' is not for {b.Host}."));

        foreach (var host in site.Bindings.Select(b => b.Host).Where(h => h != "" && h[0] != '*').Distinct(StringComparer.OrdinalIgnoreCase)) items.Add(await NameAsync(host));
        if (site.Bindings.Any(b => !OnlyHere(b))) items.Add(await Firewall.CheckAsync([.. site.Bindings.Select(b => b.Port).Distinct()]));
        return [.. items];
    }

    private static HttpClient Client() => new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, SslOptions = new() { RemoteCertificateValidationCallback = (_, _, _, _) => true } }) { Timeout = TimeSpan.FromSeconds(10) };

    private static async Task<CheckItem> AnswerAsync(string address, SiteConfig site)
    {
        var answer = await AskAsync(address, site);
        return new(answer.Level, "Start page", answer.Text, answer.Level == CheckLevel.Problem && site.Type != SiteType.Proxy ? "troubleshooting#output" : "");
    }

    /// <summary>Gets the start page as a visitor would, but without the proxy, so that it does not count as a visit.</summary>
    public static async Task<SiteAnswer> AskAsync(string address, SiteConfig site)
    {
        try
        {
            using var http = Client();
            using var request = new HttpRequestMessage(HttpMethod.Get, address + "/");
            if (site.Type != SiteType.Proxy && site.Bindings.FirstOrDefault(b => b.Host != "" && b.Host[0] != '*') is { } named) request.Headers.Host = named.Host;
            var clock = Stopwatch.StartNew();
            using var answer = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            var text = $"The start page answers with status {(int)answer.StatusCode} after {clock.ElapsedMilliseconds} ms.";
            return (int)answer.StatusCode switch
            {
                >= 500 => new(CheckLevel.Problem, text + (site.Type == SiteType.Proxy ? "" : " Look at the console output of the app.")),
                404 => new(CheckLevel.Warning, text + (site.Type == SiteType.Static ? $" There is no {site.Files.StartPage} in the folder." : " The app has no page at this address.")),
                >= 300 and < 400 when answer.Headers.Location is { } to => new(CheckLevel.Good, $"{text} It sends visitors to {to}."),
                _ => new(CheckLevel.Good, text, await TitleAsync(answer)),
            };
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { return new(CheckLevel.Problem, e is OperationCanceledException ? "There is no answer within 10 seconds." : e.Message); }
    }

    /// <summary>From the first part of the page. Only for people to look at, so without it nothing is wrong.</summary>
    private static async Task<string> TitleAsync(HttpResponseMessage answer)
    {
        if (answer.Content.Headers.ContentType?.MediaType != "text/html") return "";
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var body = await answer.Content.ReadAsStreamAsync(limit.Token);
            var start = new byte[32 * 1024];
            var text = System.Text.Encoding.UTF8.GetString(start, 0, await body.ReadAtLeastAsync(start, start.Length, throwOnEndOfStream: false, limit.Token));
            var title = System.Text.RegularExpressions.Regex.Match(text, "<title[^>]*>([^<]{1,300})</title>", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Groups[1].Value;
            return string.Join(' ', WebUtility.HtmlDecode(title).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException) { return ""; }
    }

    private async Task<CheckItem> NameAsync(string host)
    {
        if (IsLocalName(host)) return Good(host, "This name only works on this computer.");
        IPAddress[] found;
        try { found = await Dns.GetHostAddressesAsync(host).WaitAsync(TimeSpan.FromSeconds(8)); }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or TimeoutException or ArgumentException) { return Bad(host, "This name does not exist in DNS. Make an A record at the provider of the domain name.", "troubleshooting#dns"); }
        var own = NetworkInterface.GetAllNetworkInterfaces().SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address.ToString()).ToHashSet();
        if (found.Any(IPAddress.IsLoopback)) return Warn(host, "This name leads to this computer itself, probably through the hosts file. Other computers may see something else.");
        if (found.FirstOrDefault(f => own.Contains(f.ToString())) is { } here) return Good(host, $"This name leads to this computer ({here}).");
        var outside = await publicAddress();
        if (outside is not null && found.Any(f => f.ToString() == outside)) return Good(host, $"This name leads to your internet address ({outside}). The router must forward the port to this computer.");
        return Warn(host, $"This name leads to {string.Join(", ", found.Take(3).Select(f => f.ToString()))}, which is not this computer{(outside is null ? "" : $" and not your internet address ({outside})")}. That is right when a proxy such as Cloudflare is in front.", "troubleshooting#dns");
    }

    /// <summary>What makes a site less safe than it can be.</summary>
    public static async Task<CheckItem[]> SecurityAsync(SiteConfig site, PoolState? pool, int port, IReadOnlyList<CertificateState> certificates, bool ownAccounts)
    {
        List<CheckItem> items = [];
        var secure = site.Bindings.Any(b => b.Protocol == "https");
        items.Add(!secure ? site.Bindings.All(OnlyHere) ? Good("https", "Not needed: this site is only visible on this computer.") : Warn("https", "This site has no https binding, so others on the way can read and change everything.", "certificates#kinds")
            : !site.RedirectToHttps && site.Bindings.Any(b => b.Protocol == "http") ? Warn("https", "Visitors can still use http. Turn on \"Redirect http visitors to https\" in Basic Settings.", "websites#redirect") : Good("https", "Visitors use https."));
        foreach (var c in certificates.Where(c => site.Bindings.Any(b => b.Certificate.Equals(c.Config.Name, StringComparison.OrdinalIgnoreCase)) && c.Expires < DateTimeOffset.Now.AddDays(14))) items.Add(Warn("Certificate", $"'{c.Config.Name}' expires on {c.Expires:yyyy-MM-dd}."));

        var headers = new Dictionary<string, string>(site.ResponseHeaders, StringComparer.OrdinalIgnoreCase);
        var seen = false;
        var address = site.Type == SiteType.Proxy ? site.ForwardTo.TrimEnd('/') : pool?.State == RunState.Started ? $"http://127.0.0.1:{port}" : null;
        if (address is not null)
            try
            {
                using var http = Client();
                using var answer = await http.GetAsync(address + "/", HttpCompletionOption.ResponseHeadersRead);
                foreach (var h in answer.Headers.Concat(answer.Content.Headers)) headers.TryAdd(h.Key, string.Join(", ", h.Value));
                seen = true;
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        if (site.SafeHeaders) foreach (var (name, value) in SafeSettings.HeadersFor(site.Type)) headers.TryAdd(name, value);
        if (!seen) items.Add(Warn("Headers", "The site does not answer now, so only the headers of the settings are checked."));
        foreach (var (name, why) in new[]
        {
            ("Strict-Transport-Security", "makes browsers always use https"), ("X-Content-Type-Options", "keeps browsers from guessing file types"),
            ("Content-Security-Policy", "limits what a page may load, which stops most injected scripts"), ("Referrer-Policy", "keeps addresses of your pages from other sites"),
        })
        {
            if (name == "Strict-Transport-Security" && !secure) continue;
            items.Add(headers.ContainsKey(name) ? Good(name, "Is sent.") : Warn(name, $"Is missing. It {why}.", "security#headers"));
        }
        if (!headers.ContainsKey("X-Frame-Options") && !(headers.GetValueOrDefault("Content-Security-Policy")?.Contains("frame-ancestors", StringComparison.OrdinalIgnoreCase) ?? false)) items.Add(Warn("X-Frame-Options", "Is missing. It keeps other sites from showing yours inside theirs.", "security#headers"));
        if (headers.TryGetValue("X-Powered-By", out var by)) items.Add(Warn("X-Powered-By", $"The app tells everybody what it is made with: {by}."));

        if (site.Type == SiteType.App) items.AddRange(Dotnet(site.PhysicalPath));
        if (site.Type != SiteType.Proxy) items.Add(ownAccounts ? Good("User", $"The site runs as {pool?.Account}.") : Warn("User", "The site runs as you, with all your rights. Install Modern IIS to give every site its own user.", "security#users"));
        if (site.SignIn.IsOn && !secure && !site.Bindings.All(OnlyHere)) items.Add(Bad("Sign-in", "Passwords travel over http, where others on the way can read them. Add an https binding.", "sign-in#https"));
        if (!site.Limits.BlockAttackers) items.Add(Warn("Attackers", "Addresses that look for weak spots are not shut out. Switch this on in Limits.", "limits#attackers"));
        if (site.Limits.RequestsPerMinute == 0 || site.Limits.ConnectionsPerVisitor == 0) items.Add(Warn("Limits", "One visitor can ask as much as they want, and so keep others out. Set the limits for one visitor in Limits.", "limits#requests"));
        return [.. items];
    }

    private static IEnumerable<CheckItem> Dotnet(string folder)
    {
        string[] files;
        try { files = Directory.GetFiles(folder, "*.runtimeconfig.json"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
        foreach (var file in files.Take(1))
        {
            int major;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                var name = json.RootElement.GetProperty("runtimeOptions").TryGetProperty("tfm", out var tfm) ? tfm.GetString() ?? "" : "";
                if (!int.TryParse(name.Replace("netcoreapp", "").Replace("net", "").Split('.')[0], out major)) yield break;
            }
            catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException) { yield break; }
            yield return !DotnetEnds.TryGetValue(major, out var end) ? major < 5 ? Bad(".NET", $".NET Core {major} gets no security updates any more.") : Good(".NET", $"The app is made for .NET {major}.")
                : end < DateOnly.FromDateTime(DateTime.Now) ? Bad(".NET", $"The app is made for .NET {major}, which gets no security updates since {end:yyyy-MM-dd}. Build it for a newer version.", "security#dotnet")
                : end < DateOnly.FromDateTime(DateTime.Now.AddMonths(6)) ? Warn(".NET", $".NET {major} gets security updates until {end:yyyy-MM-dd}.", "security#dotnet") : Good(".NET", $".NET {major} gets security updates until {end:yyyy-MM-dd}.");
        }
    }

    /// <summary>What would go wrong with a site that is about to be added.</summary>
    public async Task<CheckItem[]> BeforeAsync(NewSite site, ServerConfig config, IReadOnlyDictionary<int, string> failedPorts)
    {
        List<CheckItem> items = [];
        var port = site.Binding.Port;
        var ours = config.Sites.Any(s => s.AutoStart && s.Bindings.Any(b => b.Port == port)) || port == config.LetsEncrypt.HttpPort && config.Certificates.Any(c => c.Source == CertificateSource.LetsEncrypt);
        if (failedPorts.TryGetValue(port, out var reason)) items.Add(Bad($"Port {port}", reason, "troubleshooting#port"));
        else if (!ours && IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port)) items.Add(Bad($"Port {port}", "Another program already uses this port.", "troubleshooting#port"));
        if (site.Binding.Host is { Length: > 0 } host && host[0] != '*' && await NameAsync(host) is { Level: not CheckLevel.Good } name) items.Add(name);
        if (site.Deployment is not null)
        {
            if (AppLocator.Search("git", [@"C:\Program Files\Git\cmd"]) is null) items.Add(Bad("Git", "Git is needed to get the files, but it is not installed. Install it with Components.", "github#needs"));
        }
        else if (site.Type != SiteType.Proxy)
            try { if (AppLocator.Find(new SiteConfig { Name = site.Name, PhysicalPath = site.PhysicalPath, ApplicationPool = "", Type = site.Type ?? AppLocator.Guess(site.PhysicalPath) }, null).Warning is { } warning) items.Add(Warn("Folder", warning)); }
            catch (AppNotFoundException e) { items.Add(Bad("Folder", e.Message)); }
        return [.. items];
    }
}

/// <summary>Lets visitors on other computers in.</summary>
internal static class Firewall
{
    private const string Rule = "Modern IIS";
    private static string Netsh => Path.Combine(Environment.SystemDirectory, "netsh.exe");
    private static readonly string[] Ufw = ["/usr/sbin/ufw", "/sbin/ufw"];
    /// <summary>The firewall of Fedora.</summary>
    private static readonly string[] Firewalld = ["/usr/bin/firewall-cmd", "/bin/firewall-cmd"];

    public static async Task<CheckItem> CheckAsync(IReadOnlyList<int> ports)
    {
        const string title = "Firewall", closed = "The firewall of this computer may keep other computers out. Choose Open the Firewall.", help = "troubleshooting#unreachable";
        if (OperatingSystem.IsWindows())
            return (await RunAsync(Netsh, "advfirewall", "firewall", "show", "rule", $"name={Rule}")).Code == 0 ? new(CheckLevel.Good, title, "It lets visitors of Modern IIS in.") : new(CheckLevel.Warning, title, closed, help);
        if (await FirewalldAsync() is { } firewalld)
        {
            if (!Environment.IsPrivilegedProcess) return new(CheckLevel.Warning, title, "Only an installed Modern IIS can look at the firewall.", help);
            foreach (var port in ports) if ((await RunAsync(firewalld, $"--query-port={port}/tcp")).Code != 0) return new(CheckLevel.Warning, title, closed, help);
            return new(CheckLevel.Good, title, "The ports of this site are open.");
        }
        if (Ufw.FirstOrDefault(File.Exists) is not { } ufw) return new(CheckLevel.Good, title, "No firewall was found on this computer.");
        if (!Environment.IsPrivilegedProcess) return new(CheckLevel.Warning, title, "Only an installed Modern IIS can look at the firewall.", help);
        var (_, text) = await RunAsync(ufw, "status");
        if (!text.Contains("Status: active", StringComparison.Ordinal)) return new(CheckLevel.Good, title, "It is off.");
        var missing = ports.Where(p => !text.Split('\n').Any(l => l.Contains("ALLOW", StringComparison.Ordinal) && l.TrimStart().Split(' ', '/')[0].Split(',').Contains(p.ToString()))).ToList();
        return missing.Count == 0 ? new(CheckLevel.Good, title, "The ports of this site are open.") : new(CheckLevel.Warning, title, closed, help);
    }

    public static async Task OpenAsync(IReadOnlyList<int> ports)
    {
        if (!Environment.IsPrivilegedProcess) throw new ConfigException("Only an installed Modern IIS can change the firewall. Install it, or use the command in the help.");
        if (OperatingSystem.IsWindows())
        {
            // For the program and not for a port, so that later sites work as well.
            if ((await RunAsync(Netsh, "advfirewall", "firewall", "show", "rule", $"name={Rule}")).Code == 0) return;
            var (code, text) = await RunAsync(Netsh, "advfirewall", "firewall", "add", "rule", $"name={Rule}", "dir=in", "action=allow", "protocol=TCP", $"program={ChildProcess.Sibling("Runkle")}");
            if (code != 0) throw new ConfigException("The firewall was not changed: " + text.Trim());
            return;
        }
        if (await FirewalldAsync() is { } firewalld)
        {
            // Once for now, and once for after a restart.
            foreach (var port in ports)
                foreach (string[] when in new string[][] { [], ["--permanent"] })
                    if (await RunAsync(firewalld, [.. when, $"--add-port={port}/tcp"]) is { Code: not 0 } refused) throw new ConfigException("The firewall was not changed: " + refused.Text.Trim());
            return;
        }
        var ufw = Ufw.FirstOrDefault(File.Exists) ?? throw new ConfigException("No firewall was found on this computer, so there is nothing to open.");
        foreach (var port in ports) if (await RunAsync(ufw, "allow", $"{port}/tcp") is { Code: not 0 } failed) throw new ConfigException("The firewall was not changed: " + failed.Text.Trim());
    }

    /// <summary>Null when it is not there or switched off.</summary>
    private static async Task<string?> FirewalldAsync() => Firewalld.FirstOrDefault(File.Exists) is { } program && (await RunAsync(program, "--state")).Code == 0 ? program : null;

    private static async Task<(int Code, string Text)> RunAsync(string program, params string[] arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true })!;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var (output, error) = (process.StandardOutput.ReadToEndAsync(limit.Token), process.StandardError.ReadToEndAsync(limit.Token));
            await process.WaitForExitAsync(limit.Token);
            return (process.ExitCode, await output + await error);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or OperationCanceledException) { return (-1, e.Message); }
    }
}
