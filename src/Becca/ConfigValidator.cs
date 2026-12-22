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
        }

        var certificates = CheckCertificates(config, errors);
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
            if (!Path.IsPathFullyQualified(site.PhysicalPath)) errors.Add($"The physical path of site '{site.Name}' must be a full path.");
            if (!pools.Contains(site.ApplicationPool)) errors.Add($"Site '{site.Name}' uses application pool '{site.ApplicationPool}', which does not exist.");
            else if (!usedPools.Add(site.ApplicationPool)) errors.Add($"Application pool '{site.ApplicationPool}' is used by more than one site.");
            if (site.Bindings.Count == 0) errors.Add($"Site '{site.Name}' needs at least one binding.");
            foreach (var binding in site.Bindings)
            {
                CheckBinding(site, binding, certificates, errors);
                if (!protocols.TryAdd(binding.Port, binding.Protocol) && protocols[binding.Port] != binding.Protocol)
                    errors.Add($"Port {binding.Port} cannot be used for both http and https.");
                if (!bindings.TryAdd(binding.ToString(), site.Name))
                    errors.Add($"The binding '{binding}' of site '{site.Name}' is already used by site '{bindings[binding.ToString()]}'.");
            }
        }
        return errors;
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
