using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModernIIS.Becca;

/// <summary>Reads and writes the one readable configuration file.</summary>
public sealed class ConfigStore
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a typo must not be ignored silently
        RespectNullableAnnotations = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _path;
    private string? _lastContent;

    public ConfigStore(string path)
    {
        _path = path;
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

    public void Save(ServerConfig config)
    {
        ConfigValidator.ThrowIfInvalid(config);
        var onDisk = File.Exists(_path) ? File.ReadAllText(_path) : null;
        if (onDisk != _lastContent)
            throw new ConfigException($"{_path} was edited outside Modern IIS. Restart the server to load that version before making changes.");

        var content = JsonSerializer.Serialize(config, Json);
        var temporary = _path + ".new";
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(content));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, _path, overwrite: true); // never leaves a half-written file behind
        _lastContent = content;
        Current = config;
    }
}
