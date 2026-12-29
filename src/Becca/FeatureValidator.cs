using System.Net;

namespace ModernIIS.Becca;

/// <summary>The checks for the optional settings.</summary>
public static partial class ConfigValidator
{
    public static readonly string[] Providers = ["google", "microsoft", "github"];

    private static bool IsPath(string path) => path.Length > 0 && path[0] == '/' && !path.StartsWith("//", StringComparison.Ordinal) && !path.Any(c => c <= ' ' || c is '\\' or '#');
    private static bool IsTime(string time) => TimeOnly.TryParseExact(time, "HH:mm", out _);
    private static bool IsRange(string address) => IPAddress.TryParse(address, out _) || IPNetwork.TryParse(address, out _);
    private static bool IsWeb(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host != "" && uri.UserInfo == "";

    private static bool IsInside(string folder, string other)
    {
        static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar;
        return other != "" && Full(folder).StartsWith(Full(other), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static void CheckPool(PoolConfig pool, List<string> errors)
    {
        var name = $"Application pool '{pool.Name}'";
        foreach (var own in pool.Environment.Keys.Where(k => k.Equals("URLS", StringComparison.OrdinalIgnoreCase) || k.Equals("ASPNETCORE_URLS", StringComparison.OrdinalIgnoreCase)))
            if (own.Equals("URLS", StringComparison.OrdinalIgnoreCase)) errors.Add($"{name}: the variable {own} is set by Modern IIS itself.");
        if (pool.HealthPath != "" && !IsPath(pool.HealthPath)) errors.Add($"{name}: the health check needs an address such as /health.");
        if (pool.MaxMemoryMegabytes is < 0 or (> 0 and < 32)) errors.Add($"{name}: the memory limit must be at least 32 MB, or 0 for no limit.");
        if (pool.RecycleAt != "" && !IsTime(pool.RecycleAt)) errors.Add($"{name}: the time to recycle must look like 03:00.");
        if (pool.IdleMinutes is < 0 or > 10080) errors.Add($"{name}: the idle time must be between 0 and 10080 minutes.");
        if (pool.StartCommand.Any(char.IsControl)) errors.Add($"{name}: the start command must be on one line.");
        if (pool.RunAs.Length > 256 || pool.RunAs.Any(c => char.IsControl(c) || c is '"' or ':' or '/')) errors.Add($"{name}: '{pool.RunAs}' is not the name of a user.");
        else if (pool.RunAs != "" && OperatingSystem.IsWindows() && pool.RunAs is not ("NetworkService" or "LocalService")) errors.Add($"{name}: on Windows, a site runs as its own user, as NetworkService or as LocalService.");
        else if (pool.RunAs == "root") errors.Add($"{name}: a site cannot run as root.");
    }

    private static void CheckFeatures(SiteConfig site, ServerConfig config, List<string> errors)
    {
        var name = $"Site '{site.Name}'";
        foreach (var rule in site.PathRules.Where(r => r.SiteId is not null))
        {
            if (rule.SiteId == site.Id) errors.Add($"{name}: the rule for {rule.Path} points to the site itself.");
            else if (config.Sites.FirstOrDefault(s => s.Id == rule.SiteId) is not { } other) errors.Add($"{name}: the site behind {rule.Path} does not exist.");
            else if (other.Type == SiteType.Proxy) errors.Add($"{name}: '{other.Name}' forwards to another server. Enter that server in the rule for {rule.Path}.");
        }
        foreach (var address in site.BlockedAddresses.Where(a => !IsRange(a))) errors.Add($"{name}: '{address}' is not an IP address or a range such as 192.168.1.0/24.");
        foreach (var redirect in site.Redirects)
        {
            if (redirect.Host != "" && !HostPattern().IsMatch(redirect.Host)) errors.Add($"{name}: '{redirect.Host}' is not a valid host name.");
            if (redirect.Path != "" && (!IsPath(redirect.Path) || redirect.Path.Length > 1 && redirect.Path[^1] == '/')) errors.Add($"{name}: '{redirect.Path}' is not a path. Use something like /old.");
            if (redirect.To.Any(c => c is < '!' or > '~') || !IsPath(redirect.To) && !IsWeb(redirect.To)) errors.Add($"{name}: a redirect needs a full address such as https://www.example.com, or a path such as /new.");
            else if (redirect.To[0] == '/' && redirect.Host == "" && (redirect.Path is "" or "/" || (redirect.To + "/").StartsWith(redirect.Path + "/", StringComparison.OrdinalIgnoreCase))) errors.Add($"{name}: the redirect to {redirect.To} would never end.");
        }
        var users = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var user in site.SignIn.Users)
        {
            if (user.Name.Trim() == "" || user.Name.Length > 100 || user.Name.Any(c => char.IsControl(c) || c == ':')) errors.Add($"{name}: '{user.Name}' is not a valid user name.");
            if (!users.Add(user.Name)) errors.Add($"{name}: there are two users named '{user.Name}'.");
            if (!Passwords.IsHash(user.PasswordHash)) errors.Add($"{name}: user '{user.Name}' has no password.");
        }
        foreach (var provider in site.SignIn.Providers)
            if (!Providers.Contains(provider)) errors.Add($"{name}: '{provider}' is not a way to sign in.");
            else if (config.SignInProviders.ClientIdOf(provider) == "") errors.Add($"{name}: first set up {provider} with Sign-in Providers on the server page.");
        // Without a list, everybody in the world with such an account could come in.
        if (site.SignIn.Providers.Count > 0 && site.SignIn.People.Count == 0) errors.Add($"{name}: enter who may sign in.");
        foreach (var path in site.SignIn.OpenPaths.Where(p => !IsPath(p) || p == "/")) errors.Add($"{name}: '{path}' is not a path such as /health.");
        var limits = site.Limits;
        if (limits.UploadMegabytes < 0 || limits.Connections < 0 || limits.KilobytesPerSecond < 0 || limits.RequestsPerMinute < 0 || limits.ConnectionsPerVisitor < 0) errors.Add($"{name}: a limit cannot be below 0.");
        if (site.Files.StartPage.Trim() == "" || site.Files.StartPage.Any(c => char.IsControl(c) || c is '/' or '\\' or ':')) errors.Add($"{name}: the start page must be the name of a file, such as index.html.");
        foreach (var (extension, type) in site.Files.Types)
            if (extension.Length < 2 || extension[0] != '.' || extension[1..].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) || !System.Net.Http.Headers.MediaTypeHeaderValue.TryParse(type, out _)) errors.Add($"{name}: '{extension} {type}' is not a file type. Use something like .glb model/gltf-binary.");
        foreach (var (status, file) in site.ErrorPages)
            if (status is not (403 or 404 or 429 or 502 or 503 or 504) || !Path.IsPathFullyQualified(file)) errors.Add($"{name}: an error page needs status 403, 404, 429, 502, 503 or 504 and the full path of a file.");
        if (site.Deployment is not null && config.ApplicationPools.FirstOrDefault(p => p.Name.Equals(site.ApplicationPool, StringComparison.OrdinalIgnoreCase)) is { RunAs: not "" }) errors.Add($"{name} is built from a repository, so it always runs as its own user.");
        if (site.TestOf is { } original && (original == site.Id || config.Sites.All(s => s.Id != original))) errors.Add($"{name} is a test version of a site that does not exist.");
    }

    private static void CheckServer(ServerConfig config, List<string> errors)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in config.Tasks)
        {
            CheckName("Task", task.Name, errors);
            if (!names.Add(task.Name)) errors.Add($"There are two tasks named '{task.Name}'.");
            if (config.Sites.FirstOrDefault(s => s.Id == task.SiteId) is not { } site) errors.Add($"Task '{task.Name}' belongs to a site that does not exist.");
            else if (task.Command != "" && site.Type == SiteType.Proxy) errors.Add($"Task '{task.Name}': site '{site.Name}' forwards to another server, so it cannot run a command.");
            if (task.Path == "" == (task.Command == "")) errors.Add($"Task '{task.Name}' needs an address or a command.");
            else if (task.Path != "" && !IsPath(task.Path)) errors.Add($"Task '{task.Name}': '{task.Path}' is not an address such as /jobs/clean.");
            if (task.Command.Any(char.IsControl)) errors.Add($"Task '{task.Name}': the command must be on one line.");
            if (task.At == "" == (task.EveryMinutes == 0) || task.At != "" && !IsTime(task.At) || task.EveryMinutes is < 0 or > 10080) errors.Add($"Task '{task.Name}' needs a time such as 03:00, or a number of minutes.");
        }
        var tenant = config.SignInProviders.MicrosoftTenant;
        if (tenant != "consumers" && !Guid.TryParse(tenant, out _)) errors.Add("The Microsoft organisation must be its tenant ID, or consumers for personal accounts.");
        var mail = config.Notifications;
        foreach (var address in new[] { mail.MailTo, mail.MailFrom }.Where(a => a != ""))
            if (!System.Net.Mail.MailAddress.TryCreate(address, out var parsed) || parsed.Address != address) errors.Add($"'{address}' is not an e-mail address.");
        if (mail.MailTo != "" && (mail.MailFrom == "" || Uri.CheckHostName(mail.MailServer) == UriHostNameType.Unknown || mail.MailPort is < 1 or > 65535)) errors.Add("To send e-mail, enter a sender, a mail server and a port.");
        if (mail.PushAddress != "" && !(IsWeb(mail.PushAddress) && mail.PushAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) errors.Add("The address for messages must begin with https://.");
        if (config.WatchedAddresses.Count > 50) errors.Add("At most 50 addresses can be watched.");
        foreach (var address in config.WatchedAddresses.Where(a => !IsWeb(a))) errors.Add($"'{address}' is not an address to watch. It must begin with http:// or https://.");
        var backup = config.Backups;
        if (!TimeOnly.TryParseExact(backup.At, "HH:mm", out _)) errors.Add("The time of the daily backup must look like 02:00.");
        if (backup.Keep is < 1 or > 365) errors.Add("Keep between 1 and 365 daily backups.");
        if (backup.Folder != "" && !Path.IsPathFullyQualified(backup.Folder)) errors.Add("Enter the full path of the folder for daily backups.");
        // Every backup would hold the ones before it.
        else if (backup is { On: true, WithSites: true, Folder: not "" } && config.Sites.FirstOrDefault(s => s.Type != SiteType.Proxy && IsInside(backup.Folder, s.PhysicalPath)) is { } around)
            errors.Add($"The folder for daily backups is inside the folder of '{around.Name}'. Choose another one.");
        var dns = config.DynamicDns;
        if (dns.UpdateAddress != "" && !(IsWeb(dns.UpdateAddress) && dns.UpdateAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase))) errors.Add("The address to update a domain name must begin with https://.");
        foreach (var host in dns.Hosts.Where(h => !HostPattern().IsMatch(h) || h[0] == '*')) errors.Add($"'{host}' is not a valid domain name.");
        if (config.StatusPage.Port is < 1 or > 65535) errors.Add("The port of the status page must be between 1 and 65535.");
        else if (config.StatusPage.On && config.Sites.Any(s => s.Bindings.Any(b => b.Port == config.StatusPage.Port))) errors.Add($"Port {config.StatusPage.Port} of the status page is already used by a site.");
    }
}
