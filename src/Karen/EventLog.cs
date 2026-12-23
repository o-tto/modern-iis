using Microsoft.Extensions.Logging;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Recent events for the GUI. Everything also goes to the normal service log.</summary>
internal sealed class EventLog(ILogger<EventLog> logger, Locations locations)
{
    private const int KeptDays = 14;
    private string _file = "";

    private readonly Queue<ServerEvent> _events = new();
    public event Action<ServerEvent>? Added;

    public void Info(string source, string message) => Add("Information", LogLevel.Information, source, message);
    public void Warn(string source, string message) => Add("Warning", LogLevel.Warning, source, message);
    public void Error(string source, string message) => Add("Error", LogLevel.Error, source, message);

    private void Add(string name, LogLevel level, string source, string message)
    {
        logger.Log(level, "{Source}: {Message}", source, message);
        var added = new ServerEvent(DateTimeOffset.Now, name, source, message);
        Added?.Invoke(added);
        lock (_events)
        {
            _events.Enqueue(added);
            if (_events.Count > 500) _events.Dequeue();
            WriteToFile($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {name,-11} {source}: {message}{Environment.NewLine}");
        }
    }

    /// <summary>One file per day, for what happened before the last restart.</summary>
    private void WriteToFile(string line)
    {
        try
        {
            var file = Path.Combine(locations.Logs, $"events-{DateTime.Now:yyyy-MM-dd}.log");
            if (file != _file)
            {
                if (OperatingSystem.IsWindows()) Directory.CreateDirectory(locations.Logs);
                else Directory.CreateDirectory(locations.Logs, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                foreach (var old in Directory.GetFiles(locations.Logs, "events-*.log").OrderDescending().Skip(KeptDays)) File.Delete(old);
                _file = file;
            }
            File.AppendAllText(file, line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a full disk must not stop the server
    }

    public IReadOnlyList<ServerEvent> Recent() { lock (_events) return [.. _events]; }
}

/// <summary>The last console lines of an app.</summary>
internal sealed class OutputBuffer
{
    private readonly Queue<OutputLine> _lines = new();

    public void Add(bool isError, string text)
    {
        lock (_lines)
        {
            _lines.Enqueue(new(DateTimeOffset.Now, isError, text));
            if (_lines.Count > 1000) _lines.Dequeue();
        }
    }

    public OutputLine[] Recent() { lock (_lines) return [.. _lines]; }
    /// <summary>The lines of .NET that tell where it went wrong come after the error itself, and say little without it.</summary>
    public string? LastError(DateTimeOffset since) { lock (_lines) return _lines.LastOrDefault(l => l.IsError && l.Time >= since && l.Text.Trim() is { Length: > 0 } text && !text.StartsWith("at ", StringComparison.Ordinal) && !text.StartsWith("---", StringComparison.Ordinal))?.Text; }
}
