using Microsoft.Extensions.Logging;

namespace StoreBilling.Entitlements.Tests.Fakes;

/// <summary>Creates loggers that keep every formatted message in one list.</summary>
internal sealed class ListLoggerFactory
{
    public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

    public ILogger CreateLogger(string categoryName) => new ListLogger(Entries);

    private sealed class ListLogger(List<(LogLevel Level, EventId EventId, string Message)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (entries)
            {
                entries.Add((logLevel, eventId, formatter(state, exception)));
            }
        }
    }
}
