using Microsoft.Extensions.Logging;
using ModernIIS.Becca;

namespace ModernIIS.Karen;

/// <summary>Recent events for the GUI. Everything also goes to the normal service log.</summary>
internal sealed class EventLog(ILogger<EventLog> logger)
{
    private readonly Queue<ServerEvent> _events = new();

    public void Info(string source, string message) => Add("Information", LogLevel.Information, source, message);
    public void Warn(string source, string message) => Add("Warning", LogLevel.Warning, source, message);
    public void Error(string source, string message) => Add("Error", LogLevel.Error, source, message);

    private void Add(string name, LogLevel level, string source, string message)
    {
        logger.Log(level, "{Source}: {Message}", source, message);
        lock (_events)
        {
            _events.Enqueue(new(DateTimeOffset.Now, name, source, message));
            if (_events.Count > 500) _events.Dequeue();
        }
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
    public string? LastError(DateTimeOffset since) { lock (_lines) return _lines.LastOrDefault(l => l.IsError && l.Time >= since && !string.IsNullOrWhiteSpace(l.Text))?.Text; }
}
