using System.Diagnostics;
using System.Text.RegularExpressions;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Lets visitors on other computers in: everybody, or only those in the home network.</summary>
internal static partial class Firewall
{
    private const string Rule = "Modern IIS", HomeRule = "Modern IIS (home network)", Everybody = "";
    private const string Title = "Firewall", Closed = "The firewall of this computer may keep other computers out. Choose Open the Firewall.", Help = "troubleshooting#unreachable";
    private static string Netsh => Path.Combine(Environment.SystemDirectory, "netsh.exe");
    private static readonly string[] Ufw = ["/usr/sbin/ufw", "/sbin/ufw"];
    /// <summary>The firewall of Fedora.</summary>
    private static readonly string[] Firewalld = ["/usr/bin/firewall-cmd", "/bin/firewall-cmd"];

    public static async Task<CheckItem> CheckAsync(SiteConfig site)
    {
        if (OperatingSystem.IsWindows())
        {
            if (await HasRuleAsync(Rule)) return new(CheckLevel.Good, Title, "It lets visitors of Modern IIS in.");
            return await HasRuleAsync(HomeRule) ? Judge(site, new Dictionary<int, IReadOnlyList<string>> { [site.Bindings[0].Port] = ["the home network"] }) : new(CheckLevel.Warning, Title, Closed, Help);
        }
        var ports = PortsOf(site);
        var opened = new Dictionary<int, IReadOnlyList<string>>();
        if (await FirewalldAsync() is { } firewalld)
        {
            if (!Environment.IsPrivilegedProcess) return new(CheckLevel.Warning, Title, "Only an installed Modern IIS can look at the firewall.", Help);
            var rules = (await RunAsync(firewalld, "--list-rich-rules")).Text;
            foreach (var port in ports)
            {
                var all = (await RunAsync(firewalld, $"--query-port={port}/tcp")).Code == 0 || port is 80 or 443 && (await RunAsync(firewalld, $"--query-service={(port == 80 ? "http" : "https")}")).Code == 0;
                opened[port] = all ? [Everybody] : SourcesInRichRules(rules, port);
            }
            return Judge(site, opened);
        }
        if (Ufw.FirstOrDefault(File.Exists) is not { } ufw) return new(CheckLevel.Good, Title, "No firewall was found on this computer.");
        if (!Environment.IsPrivilegedProcess) return new(CheckLevel.Warning, Title, "Only an installed Modern IIS can look at the firewall.", Help);
        var (_, text) = await RunAsync(ufw, "status");
        if (!text.Contains("Status: active", StringComparison.Ordinal)) return new(CheckLevel.Good, Title, "It is off.");
        foreach (var port in ports) opened[port] = SourcesInUfw(text, port);
        return Judge(site, opened);
    }

    /// <param name="opened">Every port with the addresses that may use it: nothing, an empty text for everybody, or the ranges.</param>
    internal static CheckItem Judge(SiteConfig site, IReadOnlyDictionary<int, IReadOnlyList<string>> opened)
    {
        if (opened.Any(o => o.Value.Count == 0)) return new(CheckLevel.Warning, Title, Closed, Help);
        var limited = opened.Where(o => !o.Value.Contains(Everybody)).SelectMany(o => o.Value).Distinct().ToList();
        if (limited.Count == 0) return new(CheckLevel.Good, Title, site.HomeOnly ? "The ports of this site are open. Modern IIS itself refuses visitors from outside the home network." : "The ports of this site are open.");
        var who = string.Join(", ", limited);
        // On purpose for a site that is not for everybody.
        return site.HomeOnly || site.AllowedAddresses.Count > 0 ? new(CheckLevel.Good, Title, $"The ports of this site are open for {who}.")
            : new(CheckLevel.Warning, Title, $"It only lets visitors in from {who}. Choose Open the Firewall to let everybody in.", Help);
    }

    /// <summary>Lines such as: rule family="ipv4" source address="192.168.1.0/24" port port="80" protocol="tcp" accept</summary>
    internal static IReadOnlyList<string> SourcesInRichRules(string rules, int port) => [.. rules.Split('\n').Where(r => Accepts().IsMatch(r))
        .Where(r => RulePort().Match(r) is { Success: true } p ? Covers(p.Groups[1].Value, port) : port is 80 or 443 && r.Contains($"service name=\"{(port == 80 ? "http" : "https")}\"", StringComparison.Ordinal))
        .Where(r => !r.Contains("source NOT", StringComparison.Ordinal) && !r.Contains("source ipset", StringComparison.Ordinal) && !r.Contains("source mac", StringComparison.Ordinal) && !r.Contains("destination", StringComparison.Ordinal))
        .Select(r => RuleSource().Match(r) is { Success: true } s ? s.Groups[1].Value : Everybody).Distinct()];

    /// <summary>Lines such as: 80/tcp    ALLOW    192.168.1.0/24</summary>
    internal static IReadOnlyList<string> SourcesInUfw(string status, int port) => [.. status.Split('\n').Select(l => UfwLine().Match(l)).Where(m => m.Success && m.Groups[1].Value.Split(',').Any(p => Covers(p, port)))
        .Select(m => m.Groups[2].Value.StartsWith("Anywhere", StringComparison.Ordinal) ? Everybody : m.Groups[2].Value).Distinct()];

    /// <summary>80, 8000-8100 or 8000:8100.</summary>
    private static bool Covers(string ports, int port) => ports.Split('-', ':') is var ends && int.TryParse(ends[0], out var first) && int.TryParse(ends[^1], out var last) && port >= first && port <= last;

    [GeneratedRegex(@"^\s*rule\b.*\saccept\b")]
    private static partial Regex Accepts();
    [GeneratedRegex(@"\bport port=""([\d-]+)"" protocol=""tcp""")]
    private static partial Regex RulePort();
    [GeneratedRegex(@"\bsource address=""([^""]+)""")]
    private static partial Regex RuleSource();
    [GeneratedRegex(@"^([\d,:]+)(?:/tcp)?(?: \(v6\))?\s+ALLOW(?: IN)?\s+(\S+)")]
    private static partial Regex UfwLine();

    private static int[] PortsOf(SiteConfig site) => [.. site.Bindings.Select(b => b.Port).Distinct()];

    public static async Task OpenAsync(SiteConfig site)
    {
        if (!Environment.IsPrivilegedProcess) throw new ConfigException("Only an installed Modern IIS can change the firewall. Install it, or use the command in the help.");
        if (OperatingSystem.IsWindows())
        {
            // For the program and not for a port, so that later sites work as well.
            if (await HasRuleAsync(Rule) || site.HomeOnly && await HasRuleAsync(HomeRule)) return;
            await ChangeAsync(Netsh, ["advfirewall", "firewall", "add", "rule", $"name={(site.HomeOnly ? HomeRule : Rule)}", "dir=in", "action=allow", "protocol=TCP", $"program={ChildProcess.Sibling("Runkle")}",
                .. site.HomeOnly ? [$"remoteip={string.Join(',', HomeNetwork.Ranges)}"] : Array.Empty<string>()]);
            return;
        }
        if (await FirewalldAsync() is { } firewalld)
        {
            foreach (var option in PortsOf(site).SelectMany(p => FirewalldOptions(p, site.HomeOnly)))
            {
                // Once for now, and once for after a restart.
                await ChangeAsync(firewalld, option);
                await ChangeAsync(firewalld, "--permanent", option);
            }
            return;
        }
        var ufw = Ufw.FirstOrDefault(File.Exists) ?? throw new ConfigException("No firewall was found on this computer, so there is nothing to open.");
        foreach (var rule in PortsOf(site).SelectMany(p => UfwRules(p, site.HomeOnly))) await ChangeAsync(ufw, rule);
    }

    internal static IEnumerable<string> FirewalldOptions(int port, bool homeOnly) => !homeOnly ? [$"--add-port={port}/tcp"]
        : HomeNetwork.Ranges.Select(r => $"--add-rich-rule=rule family=\"{(r.Contains(':') ? "ipv6" : "ipv4")}\" source address=\"{r}\" port port=\"{port}\" protocol=\"tcp\" accept");

    internal static IEnumerable<string[]> UfwRules(int port, bool homeOnly) => !homeOnly ? [["allow", $"{port}/tcp"]]
        : HomeNetwork.Ranges.Select(r => new[] { "allow", "from", r, "to", "any", "port", port.ToString(), "proto", "tcp" });

    private static async Task ChangeAsync(string program, params string[] arguments)
    {
        var (code, text) = await RunAsync(program, arguments);
        // A computer without IPv6 refuses its ranges, and does not need them.
        if (code != 0 && !arguments.Any(a => HomeNetwork.Ranges.Any(r => r.Contains(':') && a.Contains(r, StringComparison.Ordinal)) && !a.StartsWith("remoteip", StringComparison.Ordinal))) throw new ConfigException("The firewall was not changed: " + text.Trim());
    }

    private static async Task<bool> HasRuleAsync(string name) => (await RunAsync(Netsh, "advfirewall", "firewall", "show", "rule", $"name={name}")).Code == 0;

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
