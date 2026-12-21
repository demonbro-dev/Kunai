using System.Collections.Concurrent;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Kunai.Infrastructure
{
    /// <summary>
    /// Writes log entries to one rolling text file per day under the configured directory.
    /// Deliberately dependency-free and non-throwing: a failure to write a log entry must
    /// never take the application down, and it is the only sink that survives a crash.
    /// </summary>
    public sealed class FileLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentDictionary<string, FileLogger> _loggers = new(StringComparer.Ordinal);
        private readonly object _sync = new();

        public FileLoggerProvider(string logDirectory, LogLevel minimumLevel = LogLevel.Information)
        {
            System.IO.Directory.CreateDirectory(logDirectory);
            LogDirectory = logDirectory;
            MinimumLevel = minimumLevel;
        }

        /// <summary>Directory the daily log files are written to.</summary>
        public string LogDirectory { get; }

        /// <summary>Entries below this level are dropped before any formatting happens.</summary>
        public LogLevel MinimumLevel { get; }

        public ILogger CreateLogger(string categoryName) =>
            _loggers.GetOrAdd(categoryName, static (name, provider) => new FileLogger(provider, name), this);

        public void Dispose() => _loggers.Clear();

        internal void Append(string categoryName, LogLevel level, EventId eventId, string message, Exception? exception)
        {
            var builder = new StringBuilder(192)
                .Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz"))
                .Append(" [").Append(ToShortName(level)).Append("] ")
                .Append(categoryName)
                .Append(" | ")
                .Append(message);

            if (eventId.Id != 0)
            {
                builder.Append(" {event:").Append(eventId.Id).Append('}');
            }

            if (exception is not null)
            {
                builder.AppendLine().Append("    ").Append(exception.ToString().Replace("\n", "\n    "));
            }

            builder.AppendLine();

            // Daily file; a separate write lock keeps interleaved entries from corrupting lines.
            var path = Path.Combine(LogDirectory, $"kunai-{DateTime.Now:yyyyMMdd}.log");
            lock (_sync)
            {
                try
                {
                    File.AppendAllText(path, DiagnosticRedaction.Clean(builder.ToString()), Encoding.UTF8);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort only - never surface logging failures to the app.
                }
            }
        }

        private static string ToShortName(LogLevel level) => level switch
        {
            LogLevel.Trace => "TRC",
            LogLevel.Debug => "DBG",
            LogLevel.Information => "INF",
            LogLevel.Warning => "WRN",
            LogLevel.Error => "ERR",
            LogLevel.Critical => "CRT",
            _ => "???",
        };

        private sealed class FileLogger : ILogger
        {
            private readonly FileLoggerProvider _provider;
            private readonly string _category;

            public FileLogger(FileLoggerProvider provider, string category)
            {
                _provider = provider;
                _category = category;
            }

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) =>
                logLevel != LogLevel.None && logLevel >= _provider.MinimumLevel;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                _provider.Append(_category, logLevel, eventId, formatter(state, exception), exception);
            }
        }
    }
}
