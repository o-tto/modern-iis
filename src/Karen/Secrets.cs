using System.Security.Cryptography;
using System.Text.Json;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Passwords and keys that the server needs itself. Apart from the configuration, so that they are never shown, and never end up in its history.</summary>
internal sealed class Secrets
{
    public const string Mail = "mail", Dns = "dns", Google = "google", Microsoft = "microsoft", GitHub = "github", Backup = "backup";
    private const string Cookies = "cookies", Status = "status";
    private static readonly string[] Changeable = [Mail, Dns, Google, Microsoft, GitHub, Backup];
    private readonly Lock _lock = new();
    private readonly string _file;
    private Dictionary<string, string> _all;

    public Secrets(string file)
    {
        _file = file;
        _all = Read();
    }

    /// <summary>After a backup was restored.</summary>
    public void Reload() { lock (_lock) _all = Read(); }
    private Dictionary<string, string> Read() => File.Exists(_file) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_file)) ?? [] : [];

    public string this[string name] { get { lock (_lock) return _all.GetValueOrDefault(name, ""); } }
    public string CookieKey => Own(Cookies, 32);
    public string StatusKey => Convert.ToHexString(Convert.FromBase64String(Own(Status, 16))).ToLowerInvariant();
    public IReadOnlyList<string> Known { get { lock (_lock) return [.. Changeable.Where(_all.ContainsKey)]; } }
    public IReadOnlyDictionary<string, string> Providers => new[] { Google, Microsoft, GitHub }.ToDictionary(p => p, p => this[p]);

    /// <summary>An empty value removes it.</summary>
    public void Set(string name, string value)
    {
        if (!Changeable.Contains(name)) throw new ConfigException($"'{name}' is not a known secret.");
        if (value.Length > 2000 || value.Any(char.IsControl)) throw new ConfigException("This is not a valid password or key.");
        if (name == Backup && value.Length is > 0 and < 8) throw new ConfigException("Choose a password of at least 8 characters.");
        lock (_lock) { if (value == "") _all.Remove(name); else _all[name] = value; Save(); }
    }

    private string Own(string name, int size)
    {
        lock (_lock)
        {
            if (_all.TryGetValue(name, out var known)) return known;
            _all[name] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(size));
            Save();
            return _all[name];
        }
    }

    private void Save() => ConfigStore.WriteSafely(_file, JsonSerializer.Serialize(_all));
}
