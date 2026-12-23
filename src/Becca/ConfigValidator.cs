using System.Net;
using System.Text.RegularExpressions;

namespace ModernIIS.Becca;

public sealed class ConfigException(string message) : Exception(message);

public static partial class ConfigValidator
{
    private const string InvalidNameCharacters = "\\/?;:@&=+$,|\"<>*%";

    private static readonly string[] PrivateEndings = [".local", ".localhost", ".internal", ".lan", ".home.arpa", ".test", ".invalid"];

    [GeneratedRegex(@"^(\*\.)?([a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?\.)*[a-z0-9_]([a-z0-9_-]{0,61}[a-z0-9_])?$", RegexOptions.IgnoreCase)]
    private static partial Regex HostPattern();

    public static void ThrowIfInvalid(ServerConfig config)
    {
        var errors = Validate(config);
        if (errors.Count > 0) throw new ConfigException(string.Join(Environment.NewLine, errors));
    }

    public static IReadOnlyList<string> Validate(ServerConfig config)
    {
        var errors = new List<string>();
        var pools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pool in config.ApplicationPools)
        {
            CheckName("Application pool", pool.Name, errors);
            if (!pools.Add(pool.Name)) errors.Add($"There are two application pools named '{pool.Name}'.");
            if (pool.RapidFailMaxFailures < 1 || pool.RapidFailMinutes < 1 || pool.StartupTimeLimitSeconds < 1 || pool.ShutdownTimeLimitSeconds < 1)
                errors.Add($"The limits of application pool '{pool.Name}' must be 1 or higher.");
            foreach (var (name, value) in pool.Environment)
                if (name.Length == 0 || name.Contains('=') || name.Contains('\0') || value is null || value.Contains('\0'))
                    errors.Add($"Application pool '{pool.Name}' has an invalid environment variable '{name}'.");
            CheckPool(pool, errors);
        }

        var certificates = CheckCertificates(config, errors);
        foreach (var proxy in config.TrustedProxies)
            if (!IPAddress.TryParse(proxy, out _) && !IPNetwork.TryParse(proxy, out _)) errors.Add($"'{proxy}' is not an IP address or a range such as 10.8.0.0/24.");
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var protocols = new Dictionary<int, string>();
        var ids = new HashSet<int>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedPools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bindings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var site in config.Sites)
        {
            CheckName("Site", site.Name, errors);
            if (site.Id < 1 || !ids.Add(site.Id)) errors.Add($"Site '{site.Name}' needs a unique ID of 1 or higher.");
            if (!names.Add(site.Name)) errors.Add($"There are two sites named '{site.Name}'.");
            CheckTraffic(site, errors);
            CheckFeatures(site, config, errors);
            if (site.Type == SiteType.Proxy) CheckForwarding(site, errors);
            else if (!Path.IsPathFullyQualified(site.PhysicalPath)) errors.Add($"The physical path of site '{site.Name}' must be a full path.");
            else if (site.Forwarding.MoreServers.Count > 0) errors.Add($"Site '{site.Name}' has a folder, so it cannot forward to other servers. Use a path rule.");
            else if (site.ForwardTo != "" || site.ForwardAuthority != "") errors.Add($"Site '{site.Name}' has a folder, so it cannot forward to another server.");
            if (site.Deployment is { } deployment)
            {
                CheckDeployment(deployment, errors);
                CheckName("Deployment folder", deployment.Folder, errors);
                if (!folders.Add(deployment.Folder)) errors.Add($"Two sites use the deployment folder '{deployment.Folder}'.");
            }
            if (site.Type == SiteType.Proxy) { }
            else if (!pools.Contains(site.ApplicationPool)) errors.Add($"Site '{site.Name}' uses application pool '{site.ApplicationPool}', which does not exist.");
            else if (!usedPools.Add(site.ApplicationPool)) errors.Add($"Application pool '{site.ApplicationPool}' is used by more than one site.");
            // A site under a path of another one needs no address of its own.
            if (site.Bindings.Count == 0 && !config.Sites.Any(s => s.PathRules.Any(r => r.SiteId == site.Id))) errors.Add($"Site '{site.Name}' needs at least one binding.");
            foreach (var binding in site.Bindings)
            {
                CheckBinding(site, binding, certificates, errors);
                if (!protocols.TryAdd(binding.Port, binding.Protocol) && protocols[binding.Port] != binding.Protocol)
                    errors.Add($"Port {binding.Port} cannot be used for both http and https.");
                if (!bindings.TryAdd(binding.ToString(), site.Name))
                    errors.Add($"The binding '{binding}' of site '{site.Name}' is already used by site '{bindings[binding.ToString()]}'.");
            }
        }
        CheckServer(config, errors);
        return errors;
    }

    private static bool IsServer(string address) => Uri.TryCreate(address, UriKind.Absolute, out var target) && target.Scheme is "http" or "https" && target.Host != "" && target.UserInfo == "" && target.PathAndQuery == "/" && target.Fragment == "";

    [GeneratedRegex(@"^[!#$%&'*+.^_`|~0-9A-Za-z-]+$")]
    private static partial Regex HeaderPattern();

    // These belong to the connection or say who the visitor is. Changing them breaks the site or lies to the app.
    private static readonly string[] OwnHeaders = ["Host", "Connection", "Content-Length", "Transfer-Encoding", "Upgrade", "Via", "X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host"];

    private static void CheckTraffic(SiteConfig site, List<string> errors)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in site.PathRules)
        {
            if (rule.Path.Length < 2 || rule.Path[0] != '/' || rule.Path[^1] == '/' || rule.Path.Contains("//") || rule.Path.Any(c => c <= ' ' || c is '?' or '#' or '*' or '%')) errors.Add($"Site '{site.Name}': '{rule.Path}' is not a path. Use something like /api.");
            if (!paths.Add(rule.Path)) errors.Add($"Site '{site.Name}' has two rules for {rule.Path}.");
            if (rule.SiteId is not null ? rule.ForwardTo != "" : !IsServer(rule.ForwardTo)) errors.Add($"Site '{site.Name}': the rule for {rule.Path} needs the address of a server, such as http://localhost:3000, without a path.");
        }
        foreach (var (name, value) in site.ResponseHeaders.Concat(site.RequestHeaders))
            if (!HeaderPattern().IsMatch(name) || value is null || value.Any(c => c is < ' ' or > '~')) errors.Add($"Site '{site.Name}': the header '{name}' is not valid.");
            else if (OwnHeaders.Contains(name, StringComparer.OrdinalIgnoreCase)) errors.Add($"Site '{site.Name}': the header {name} is set by Modern IIS itself.");
        foreach (var address in site.AllowedAddresses)
            if (!IPAddress.TryParse(address, out _) && !IPNetwork.TryParse(address, out _)) errors.Add($"Site '{site.Name}': '{address}' is not an IP address or a range such as 192.168.1.0/24.");
    }

    private static void CheckForwarding(SiteConfig site, List<string> errors)
    {
        var servers = site.Forwarding.MoreServers.Prepend(site.ForwardTo).ToList();
        foreach (var server in servers.Where(s => !IsServer(s)))
            errors.Add($"Site '{site.Name}' needs the address of the other server, such as http://10.8.0.2:8080, without a path. '{server}' is not one.");
        if (servers.Distinct(StringComparer.OrdinalIgnoreCase).Count() < servers.Count) errors.Add($"Site '{site.Name}' lists the same server twice.");
        if (site.Forwarding.HealthPath is not "" and var health && (health[0] != '/' || health.StartsWith("//", StringComparison.Ordinal) || health.Any(c => c <= ' '))) errors.Add($"Site '{site.Name}': the health check needs an address such as /health.");
        if (site.Forwarding.TimeoutSeconds is < 1 or > 86400) errors.Add($"Site '{site.Name}': the time limit must be between 1 and 86400 seconds.");
        if (site.PhysicalPath != "" || site.ApplicationPool != "" || site.Deployment is not null) errors.Add($"Site '{site.Name}' forwards to another server, so it has no folder and no application pool.");
        if (site.ForwardAuthority == "") return;
        try
        {
            var found = new System.Security.Cryptography.X509Certificates.X509Certificate2Collection();
            found.ImportFromPem(site.ForwardAuthority);
            if (found.Count == 0) errors.Add($"Site '{site.Name}': the trusted authority is not a certificate file.");
        }
        catch (System.Security.Cryptography.CryptographicException) { errors.Add($"Site '{site.Name}': the trusted authority is not a certificate file."); }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_./+-]*$")]
    private static partial Regex BranchPattern();

    /// <summary>Whether Git can safely get these texts.</summary>
    public static void CheckDeployment(DeploymentConfig deployment, List<string> errors)
    {
        var repository = deployment.Repository;
        // An address with a password in it would end up in the configuration, the history and the logs.
        if (Uri.TryCreate(repository, UriKind.Absolute, out var address) && address.UserInfo != "") errors.Add("Leave the password or token out of the repository address. Set it with GitHub Access.");
        else if (repository.Any(char.IsControl) || !(Path.IsPathFullyQualified(repository) || address is { Scheme: "https", Host.Length: > 0 }))
            errors.Add($"'{repository}' is not a repository. Use owner/name for GitHub, or an https address.");
        if (deployment.Branch != "" && (!BranchPattern().IsMatch(deployment.Branch) || deployment.Branch.Contains(".."))) errors.Add($"'{deployment.Branch}' is not a valid branch name.");
        if (Path.IsPathRooted(deployment.Project) || deployment.Project.Split('/', '\\').Contains("..") || deployment.Project.StartsWith('-') || deployment.Project.Any(char.IsControl)) errors.Add("The project must be a path inside the repository.");
    }

    private static void CheckBinding(SiteConfig site, BindingConfig binding, Dictionary<string, CertificateConfig> certificates, List<string> errors)
    {
        if (binding.Protocol == "https")
        {
            if (binding.Certificate == "") errors.Add($"Site '{site.Name}': the https binding needs a certificate.");
            else if (!certificates.TryGetValue(binding.Certificate, out var certificate)) errors.Add($"Site '{site.Name}' uses certificate '{binding.Certificate}', which does not exist.");
            else if (!certificate.Covers(binding.Host)) errors.Add($"Site '{site.Name}': certificate '{certificate.Name}' is not valid for {binding.Host}.");
        }
        else if (binding.Protocol != "http") errors.Add($"Site '{site.Name}': the type of a binding is http or https.");
        else if (binding.Certificate != "") errors.Add($"Site '{site.Name}': an http binding cannot have a certificate.");
        if (binding.Port is < 1 or > 65535) errors.Add($"Site '{site.Name}': the port must be between 1 and 65535.");
        if (binding.Address != "*" && !IPAddress.TryParse(binding.Address, out _)) errors.Add($"Site '{site.Name}': '{binding.Address}' is not an IP address.");
        if (binding.Host != "" && (binding.Host.Length > 253 || !HostPattern().IsMatch(binding.Host))) errors.Add($"Site '{site.Name}': '{binding.Host}' is not a valid host name.");
    }

    private static Dictionary<string, CertificateConfig> CheckCertificates(ServerConfig config, List<string> errors)
    {
        var result = new Dictionary<string, CertificateConfig>(StringComparer.OrdinalIgnoreCase);
        foreach (var certificate in config.Certificates)
        {
            var name = certificate.Name;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 300 || name.Any(c => char.IsControl(c) || c is '/' or '\\')) errors.Add($"Certificate name '{name}' is not valid.");
            if (!result.TryAdd(name, certificate)) errors.Add($"There are two certificates named '{name}'.");
            if (certificate.Hosts.Count == 0) errors.Add($"Certificate '{name}' needs at least one host name.");
            foreach (var host in certificate.Hosts)
            {
                var isAddress = IPAddress.TryParse(host, out _);
                if (!isAddress && (host.Length > 253 || !HostPattern().IsMatch(host))) errors.Add($"Certificate '{name}': '{host}' is not a valid host name.");
                else if (certificate.Source == CertificateSource.LetsEncrypt)
                {
                    if (host.StartsWith("*.", StringComparison.Ordinal)) errors.Add($"Let's Encrypt certificates for wildcards such as {host} are not supported yet.");
                    else if (isAddress || !host.Contains('.') || PrivateEndings.Any(e => host.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
                        errors.Add($"Let's Encrypt only works for public domain names, not for '{host}'. Use a local certificate instead.");
                }
            }
        }
        var settings = config.LetsEncrypt;
        if (config.Certificates.Any(c => c.Source == CertificateSource.LetsEncrypt) && !settings.AcceptedTerms) errors.Add("Accept the terms of Let's Encrypt before using its certificates.");
        if (settings.HttpPort is < 1 or > 65535) errors.Add("The Let's Encrypt port must be between 1 and 65535.");
        if (!Uri.TryCreate(settings.Directory, UriKind.Absolute, out var directory) || directory.Scheme != "https") errors.Add("The Let's Encrypt directory must be an https address.");
        if (settings.Email != "" && (!System.Net.Mail.MailAddress.TryCreate(settings.Email, out var mail) || mail.Address != settings.Email)) errors.Add($"'{settings.Email}' is not an e-mail address.");
        return result;
    }

    private static void CheckName(string kind, string name, List<string> errors)
    {
        // Pool names are also used as folder names, so nothing that means something to a file system.
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name != name.Trim(' ', '.')
            || name.Any(c => char.IsControl(c) || InvalidNameCharacters.Contains(c)))
            errors.Add($"{kind} name '{name}' is not valid. Use at most 64 characters, none of {InvalidNameCharacters}, and no space or dot at the start or end.");
    }
}
