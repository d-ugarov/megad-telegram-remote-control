using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;

namespace SmartHome.Tests.Infrastructure;

/// <summary> Everything the server logs, from <c>Trace</c> up when the test sets <c>Logging:LogLevel:Default</c>. </summary>
public sealed class TestLog : ILoggerProvider
{
    private readonly ConcurrentQueue<(LogLevel Level, string Text)> records = new();

    public IReadOnlyList<(LogLevel Level, string Text)> Records => records.ToList();

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    public void Dispose()
    {
    }

    private sealed class Logger(TestLog log) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            log.records.Enqueue((logLevel, $"{formatter(state, exception)} {exception}"));
    }
}
