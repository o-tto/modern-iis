using System.Net;
using System.Text.RegularExpressions;

namespace ModernIIS.Becca;

public sealed class ConfigException(string message) : Exception(message);

public static partial class ConfigValidator
{
    private const string InvalidNameCharacters = "\\/?;:@&=+$,|\"<>*%";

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
                CheckBinding(site, binding, errors);
                if (!bindings.TryAdd(binding.ToString(), site.Name))
                    errors.Add($"The binding '{binding}' of site '{site.Name}' is already used by site '{bindings[binding.ToString()]}'.");
            }
        }
        return errors;
    }

    private static void CheckBinding(SiteConfig site, BindingConfig binding, List<string> errors)
    {
        if (binding.Protocol != "http") errors.Add($"Site '{site.Name}': only http bindings are supported in this version.");
        if (binding.Port is < 1 or > 65535) errors.Add($"Site '{site.Name}': the port must be between 1 and 65535.");
        if (binding.Address != "*" && !IPAddress.TryParse(binding.Address, out _)) errors.Add($"Site '{site.Name}': '{binding.Address}' is not an IP address.");
        if (binding.Host != "" && (binding.Host.Length > 253 || !HostPattern().IsMatch(binding.Host))) errors.Add($"Site '{site.Name}': '{binding.Host}' is not a valid host name.");
    }

    private static void CheckName(string kind, string name, List<string> errors)
    {
        // Pool names are also used as folder names, so nothing that means something to a file system.
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name != name.Trim(' ', '.')
            || name.Any(c => char.IsControl(c) || InvalidNameCharacters.Contains(c)))
            errors.Add($"{kind} name '{name}' is not valid. Use at most 64 characters, none of {InvalidNameCharacters}, and no space or dot at the start or end.");
    }
}
