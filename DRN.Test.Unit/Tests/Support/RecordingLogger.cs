using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace DRN.Test.Unit.Tests.Support;

internal sealed record RecordedLogEntry(
    LogLevel Level,
    EventId EventId,
    IReadOnlyList<KeyValuePair<string, object?>> Properties,
    string Message)
{
    public object? Property(string key) => Properties.Single(pair => pair.Key == key).Value;
}

internal class RecordingLogger(LogLevel minLevel = LogLevel.Trace, Action<RecordedLogEntry>? onLogged = null) : ILogger
{
    private readonly ConcurrentQueue<RecordedLogEntry> _entries = new();

    public IReadOnlyCollection<RecordedLogEntry> Entries => _entries;
    public IEnumerable<string> Messages => _entries.Select(entry => entry.Message);

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel >= minLevel;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel)) return;

        IReadOnlyList<KeyValuePair<string, object?>> properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
            ? pairs.ToArray()
            : [];
        var entry = new RecordedLogEntry(logLevel, eventId, properties, formatter(state, exception));
        _entries.Enqueue(entry);
        onLogged?.Invoke(entry);
    }

    public RecordedLogEntry[] ByEvent(EventId eventId) =>
        _entries.Where(entry => entry.EventId.Id == eventId.Id && entry.EventId.Name == eventId.Name).ToArray();
}

internal sealed class RecordingLogger<TCategory>(LogLevel minLevel = LogLevel.Trace, Action<RecordedLogEntry>? onLogged = null)
    : RecordingLogger(minLevel, onLogged), ILogger<TCategory>;
