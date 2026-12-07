using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Decasoft.DevOpsPlatform.WebTests;

// Receives what the host's configured filters let through, as a log sink in Azure would.
internal sealed class LogRecorder : ILoggerProvider, ISupportExternalScope
{
    private readonly ConcurrentQueue<LogLine> _lines = new();
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public IReadOnlyList<LogLine> Lines => [.. _lines];

    public IReadOnlyList<LogLine> WarningsFromTheApp =>
        [.. _lines.Where(line => line.Level >= LogLevel.Warning && line.Category.StartsWith("Decasoft.", StringComparison.Ordinal))];

    public ILogger CreateLogger(string categoryName) => new Writer(categoryName, _lines, this);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    private sealed class Writer(string category, ConcurrentQueue<LogLine> lines, LogRecorder recorder) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => recorder._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            var values = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.Select(pair => $"{pair.Key}={pair.Value}").ToArray()
                : [];
            var scopes = new List<string>();
            recorder._scopes.ForEachScope(
                (scope, found) =>
                {
                    found.Add(scope?.ToString() ?? string.Empty);
                    if (scope is IEnumerable<KeyValuePair<string, object?>> scopePairs)
                    {
                        found.AddRange(scopePairs.Select(pair => $"{pair.Key}={pair.Value}"));
                    }
                },
                scopes);
            lines.Enqueue(new LogLine(category, logLevel, eventId.Name, formatter(state, exception), values, exception?.ToString(), scopes));
        }
    }
}

internal sealed record LogLine(string Category, LogLevel Level, string? EventName, string Message, IReadOnlyList<string> Values, string? Exception, IReadOnlyList<string> Scopes)
{
    /// <summary>Everything the line would carry to a sink: message, structured values, exception and scopes.</summary>
    public string Everything => string.Join('\n', [Message, .. Values, Exception ?? string.Empty, .. Scopes]);
}
