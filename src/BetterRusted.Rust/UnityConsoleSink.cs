using BetterRusted.Logging;

namespace BetterRusted.Rust
{
    /// <summary>Mirrors framework log entries to the server console through Unity's thread-safe logger.</summary>
    public sealed class UnityConsoleSink : IBRLogSink
    {
        /// <inheritdoc />
        public void Write(BRLogEntry entry)
        {
            var line = "[BetterRusted] [" + entry.Source + "] " + entry.Message;
            switch (entry.Level)
            {
                case BRLogLevel.Error:
                    UnityEngine.Debug.LogError(line);
                    break;
                case BRLogLevel.Warning:
                    UnityEngine.Debug.LogWarning(line);
                    break;
                default:
                    UnityEngine.Debug.Log(line);
                    break;
            }
        }
    }
}
