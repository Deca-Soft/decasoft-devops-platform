using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

// Receives what the host's configured filters let through, as a log sink in Azure would.
internal sealed class LogRecorder : ILoggerProvider
{
    private readonly ConcurrentQueue<LogLine> _lines = new();

    public IReadOnlyList<LogLine> Lines => [.. _lines];

    public IReadOnlyList<LogLine> WarningsFromTheApp =>
        [.. _lines.Where(line => line.Level >= LogLevel.Warning && line.Category.StartsWith("Decasoft.", StringComparison.Ordinal))];

    public ILogger CreateLogger(string categoryName) => new Writer(categoryName, _lines);

    public void Dispose()
    {
    }

    private sealed class Writer(string category, ConcurrentQueue<LogLine> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.Select(pair => $"{pair.Key}={pair.Value}").ToArray()
                : [];
            lines.Enqueue(new LogLine(category, logLevel, eventId.Name, formatter(state, exception), values, exception?.ToString()));
        }
    }
}

internal sealed record LogLine(string Category, LogLevel Level, string? EventName, string Message, IReadOnlyList<string> Values, string? Exception)
{
    /// <summary>Everything the line would carry to a sink: message, structured values and exception.</summary>
    public string Everything => string.Join('\n', [Message, .. Values, Exception ?? string.Empty]);
}
