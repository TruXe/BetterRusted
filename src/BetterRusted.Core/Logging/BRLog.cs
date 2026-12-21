using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading;

namespace BetterRusted.Logging
{
    /// <summary>Severity of a log entry.</summary>
    public enum BRLogLevel
    {
        /// <summary>Verbose diagnostics.</summary>
        Debug = 0,
        /// <summary>Normal operational messages.</summary>
        Info = 1,
        /// <summary>Recoverable problems.</summary>
        Warning = 2,
        /// <summary>Failures.</summary>
        Error = 3
    }

    /// <summary>One log line as delivered to sinks.</summary>
    public sealed class BRLogEntry
    {
        internal BRLogEntry(DateTime timestampUtc, BRLogLevel level, string source, string message)
        {
            TimestampUtc = timestampUtc;
            Level = level;
            Source = source;
            Message = message;
        }

        /// <summary>UTC time the entry was written.</summary>
        public DateTime TimestampUtc { get; }

        /// <summary>Severity.</summary>
        public BRLogLevel Level { get; }

        /// <summary>Component or plugin name that wrote the entry.</summary>
        public string Source { get; }

        /// <summary>Message text, already redacted.</summary>
        public string Message { get; }

        /// <summary>Formats the entry as a single line.</summary>
        public override string ToString() =>
            TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + Level.ToString().ToUpperInvariant() + "] [" + Source + "] " + Message;
    }

    /// <summary>Destination for log entries. Implementations must be thread-safe and must not throw.</summary>
    public interface IBRLogSink
    {
        /// <summary>Receives one entry. Called on the log writer thread.</summary>
        void Write(BRLogEntry entry);
    }

    /// <summary>Framework logger. Thread-safe; entries are delivered to sinks on a dedicated background thread.</summary>
    public static class BRLog
    {
        private static readonly BlockingCollection<BRLogEntry> Queue = new BlockingCollection<BRLogEntry>(new ConcurrentQueue<BRLogEntry>(), 20000);
        private static IBRLogSink[] _sinks = Array.Empty<IBRLogSink>();
        private static readonly object SinkLock = new object();
        private static Thread? _writer;
        private static long _dropped;

        private static readonly Regex SecretPattern = new Regex(
            "(\"?(?:password|passwd|token|session|cookie|authorization|secret)\"?\\s*[:=]\\s*)((?:(?:bearer|basic|token)\\s+)?(?:\"[^\"]*\"|[^\\s,;&}]+))",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Minimum level that is written.</summary>
        public static BRLogLevel MinimumLevel { get; set; } = BRLogLevel.Info;

        /// <summary>Number of entries dropped because the queue was full.</summary>
        public static long DroppedCount => Interlocked.Read(ref _dropped);

        /// <summary>Adds a sink.</summary>
        public static void AddSink(IBRLogSink sink)
        {
            lock (SinkLock)
            {
                var next = new IBRLogSink[_sinks.Length + 1];
                Array.Copy(_sinks, next, _sinks.Length);
                next[_sinks.Length] = sink;
                _sinks = next;
            }
            EnsureWriter();
        }

        /// <summary>Removes a sink previously added.</summary>
        public static void RemoveSink(IBRLogSink sink)
        {
            lock (SinkLock)
            {
                _sinks = Array.FindAll(_sinks, s => !ReferenceEquals(s, sink));
            }
        }

        /// <summary>Writes a debug entry.</summary>
        public static void Debug(string source, string message) => Write(BRLogLevel.Debug, source, message);

        /// <summary>Writes an info entry.</summary>
        public static void Info(string source, string message) => Write(BRLogLevel.Info, source, message);

        /// <summary>Writes a warning entry.</summary>
        public static void Warning(string source, string message) => Write(BRLogLevel.Warning, source, message);

        /// <summary>Writes an error entry.</summary>
        public static void Error(string source, string message) => Write(BRLogLevel.Error, source, message);

        /// <summary>Writes an error entry with exception details.</summary>
        public static void Error(string source, string message, Exception ex) =>
            Write(BRLogLevel.Error, source, message + ": " + ex);

        /// <summary>Writes an entry at the given level.</summary>
        public static void Write(BRLogLevel level, string source, string message)
        {
            if (level < MinimumLevel)
            {
                return;
            }
            var entry = new BRLogEntry(DateTime.UtcNow, level, source ?? "?", Redact(message ?? string.Empty));
            if (!Queue.TryAdd(entry))
            {
                Interlocked.Increment(ref _dropped);
            }
        }

        /// <summary>Masks values of secret-looking keys (password, token, cookie, ...).</summary>
        public static string Redact(string message) => SecretPattern.Replace(message, "$1***");

        /// <summary>Blocks up to <paramref name="timeout"/> until queued entries are written.</summary>
        public static void Flush(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (Queue.Count > 0 && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(10);
            }
        }

        private static void EnsureWriter()
        {
            if (_writer != null)
            {
                return;
            }
            lock (SinkLock)
            {
                if (_writer != null)
                {
                    return;
                }
                _writer = new Thread(WriterLoop) { IsBackground = true, Name = "BetterRusted.Log" };
                _writer.Start();
            }
        }

        private static void WriterLoop()
        {
            foreach (var entry in Queue.GetConsumingEnumerable())
            {
                var sinks = _sinks;
                for (var i = 0; i < sinks.Length; i++)
                {
                    try
                    {
                        sinks[i].Write(entry);
                    }
                    catch
                    {
                        // A failing sink must never stop logging for the others.
                    }
                }
            }
        }
    }
}
