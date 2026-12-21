using System;
using System.Collections.Generic;
using BetterRusted.Game;
using BetterRusted.Logging;

namespace BetterRusted.Data.Infrastructure
{
    /// <summary>Turns game activity into queued writes. Called on the main thread; never touches MySQL directly.</summary>
    internal sealed class BRActivityRecorder : IBRActivityRecorder, IBRLogSink
    {
        private readonly BRWriteQueue _queue;
        private readonly Dictionary<ulong, (string Uid, DateTime Start)> _sessions = new Dictionary<ulong, (string, DateTime)>();

        public BRActivityRecorder(BRWriteQueue queue)
        {
            _queue = queue;
        }

        public void PlayerConnected(BRPlayer player)
        {
            var now = DateTime.UtcNow;
            var uid = Guid.NewGuid().ToString("N");
            _sessions[player.SteamId] = (uid, now);
            _queue.Enqueue(WriteKind.PlayerSeen, player.SteamId, Cut(player.Name, 64), Cut(player.Address, 45), now);
            _queue.Enqueue(WriteKind.SessionStart, uid, player.SteamId, Cut(player.Address, 45), now);
        }

        public void PlayerDisconnected(BRPlayer player, string reason)
        {
            if (!_sessions.TryGetValue(player.SteamId, out var s))
            {
                return;
            }
            _sessions.Remove(player.SteamId);
            var now = DateTime.UtcNow;
            var seconds = (uint)Math.Max(0, Math.Min(uint.MaxValue, (now - s.Start).TotalSeconds));
            _queue.Enqueue(WriteKind.SessionEnd, s.Uid, player.SteamId, now, seconds, Cut(reason ?? string.Empty, 255));
        }

        public void Chat(BRPlayer player, string message, BRChatChannel channel, bool blocked) =>
            _queue.Enqueue(WriteKind.Chat, DateTime.UtcNow, player.SteamId, Cut(player.Name, 64), (byte)channel, Cut(message, 512), blocked);

        public void Console(string command, BRPlayer? caller) =>
            _queue.Enqueue(WriteKind.Console, DateTime.UtcNow, "CMD", caller == null ? "server" : Cut(caller.SteamId.ToString(), 64), Cut(command, 4000));

        /// <summary>Persists log entries at Info and above to console_log.</summary>
        public void Write(BRLogEntry entry)
        {
            if (entry.Level < BRLogLevel.Info || entry.Source == "WriteQueue" || entry.Source == "Database")
            {
                return;
            }
            _queue.Enqueue(WriteKind.Console, entry.TimestampUtc, LevelName(entry.Level), Cut(entry.Source, 64), Cut(entry.Message, 16000));
        }

        public void Metric(double fps, int entities, int players, long memoryBytes) =>
            _queue.Enqueue(WriteKind.Metric, DateTime.UtcNow, (float)fps, (uint)Math.Max(0, entities), (uint)Math.Max(0, players),
                (uint)Math.Max(0, memoryBytes / (1024 * 1024)));

        private static string LevelName(BRLogLevel l) => l switch
        {
            BRLogLevel.Error => "ERROR",
            BRLogLevel.Warning => "WARNING",
            BRLogLevel.Debug => "DEBUG",
            _ => "INFO"
        };

        private static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
    }
}
