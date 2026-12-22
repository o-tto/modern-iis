using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModernIIS.Becca;

/// <summary>One change. The configuration is the one from just before it.</summary>
public sealed record HistoryEntry(string Id, DateTimeOffset Time, string Description, ServerConfig Before);

/// <summary>Reads and writes the one readable configuration file, and remembers earlier versions.</summary>
public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a typo must not be ignored silently
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private const int MaxHistory = 100;
    private readonly string _path;
    private readonly string _history;
    private string? _lastContent;

    public ConfigStore(string path)
    {
        _path = path;
        _history = Path.Combine(Path.GetDirectoryName(path)!, "history");
        _lastContent = File.Exists(path) ? File.ReadAllText(path) : null;
        Current = _lastContent is null ? new ServerConfig() : Parse(_lastContent);
    }

    public ServerConfig Current { get; private set; }

    private ServerConfig Parse(string content)
    {
        try
        {
            var config = JsonSerializer.Deserialize<ServerConfig>(content, Json) ?? throw new ConfigException("The file is empty.");
            ConfigValidator.ThrowIfInvalid(config);
            return config;
        }
        catch (Exception e) when (e is JsonException or ConfigException)
        {
            throw new ConfigException($"{_path} is not valid: {e.Message}");
        }
    }

    /// <param name="description">What the user did, for the history. Null when it is not worth going back to.</param>
    public void Save(ServerConfig config, string? description = null)
    {
        ConfigValidator.ThrowIfInvalid(config);
        var onDisk = ReadFile();
        if (onDisk != _lastContent)
            throw new ConfigException($"{_path} was edited outside Modern IIS. Choose Reload File in Configuration History to use that version before making changes.");

        if (description is not null) Remember(description);
        var content = JsonSerializer.Serialize(config, Json);
        WriteSafely(_path, content);
        _lastContent = content;
        Current = config;
    }

    /// <summary>Reads the file after it was edited by hand. The caller applies it and calls <see cref="AcceptReload"/>.</summary>
    public ServerConfig Reload(out string? content)
    {
        content = ReadFile();
        return content is null ? throw new ConfigException($"{_path} does not exist.") : Parse(content);
    }

    public void AcceptReload(ServerConfig config, string? content)
    {
        if (content != _lastContent) Remember("Edited the file by hand");
        _lastContent = content;
        Current = config;
    }

    private string? ReadFile() => File.Exists(_path) ? File.ReadAllText(_path) : null;

    // ---- History ----

    /// <summary>Newest first. Entries that can no longer be read are left out.</summary>
    public IReadOnlyList<HistoryEntry> History() => [.. HistoryFiles().Reverse().Select(Read).OfType<HistoryEntry>()];

    public HistoryEntry FindHistory(string id) => History().FirstOrDefault(h => h.Id == id) ?? throw new ConfigException("This version is no longer available.");

    private string[] HistoryFiles() => Directory.Exists(_history) ? [.. Directory.GetFiles(_history, "*.json").Order(StringComparer.Ordinal)] : [];

    private static HistoryEntry? Read(string file)
    {
        try { return JsonSerializer.Deserialize<HistoryEntry>(File.ReadAllText(file), Json); }
        catch (Exception e) when (e is JsonException or IOException) { return null; }
    }

    private void Remember(string description)
    {
        // Old versions can hold passwords in environment variables, so they are as private as the file itself.
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_history);
        else Directory.CreateDirectory(_history, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var now = DateTimeOffset.Now;
        var id = now.UtcDateTime.ToString("yyyyMMdd-HHmmss-fffffff");
        WriteSafely(Path.Combine(_history, id + ".json"), JsonSerializer.Serialize(new HistoryEntry(id, now, description, Current), Json));
        foreach (var old in HistoryFiles().SkipLast(MaxHistory)) File.Delete(old);
    }

    /// <summary>Only readable by the owner, and never half-written.</summary>
    public static void WriteSafely(string path, string content)
    {
        var temporary = path + ".new";
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
