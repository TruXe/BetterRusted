using System;
using BetterRusted.Game;
using BetterRusted.Logging;

namespace BetterRusted
{
    /// <summary>A chat line as broadcast to live viewers.</summary>
    public sealed class BRChatLine
    {
        internal BRChatLine(DateTime timestampUtc, ulong steamId, string name, string message, BRChatChannel channel, bool blocked)
        {
            TimestampUtc = timestampUtc;
            SteamId = steamId;
            Name = name;
            Message = message;
            Channel = channel;
            Blocked = blocked;
        }

        /// <summary>UTC time.</summary>
        public DateTime TimestampUtc { get; }

        /// <summary>Sender SteamID.</summary>
        public ulong SteamId { get; }

        /// <summary>Sender name.</summary>
        public string Name { get; }

        /// <summary>Text.</summary>
        public string Message { get; }

        /// <summary>Channel.</summary>
        public BRChatChannel Channel { get; }

        /// <summary>True when the message was suppressed (mute or plugin).</summary>
        public bool Blocked { get; }
    }

    /// <summary>Thread-safe fan-out of live log and chat events to the admin panel's SSE streams.</summary>
    public sealed class BRLiveFeed : IBRLogSink
    {
        /// <summary>Shared instance.</summary>
        public static readonly BRLiveFeed Instance = new BRLiveFeed();

        private BRLiveFeed()
        {
        }

        /// <summary>Raised for every log entry, on the log writer thread.</summary>
        public event Action<BRLogEntry>? Log;

        /// <summary>Raised for every chat line, on the main thread. Handlers must not block.</summary>
        public event Action<BRChatLine>? Chat;

        /// <inheritdoc />
        public void Write(BRLogEntry entry) => Log?.Invoke(entry);

        internal void PublishChat(BRChatLine line)
        {
            var handlers = Chat;
            if (handlers == null)
            {
                return;
            }
            foreach (Action<BRChatLine> h in handlers.GetInvocationList())
            {
                try
                {
                    h(line);
                }
                catch (Exception ex)
                {
                    BRLog.Error("LiveFeed", "Chat subscriber threw", ex);
                }
            }
        }
    }
}
