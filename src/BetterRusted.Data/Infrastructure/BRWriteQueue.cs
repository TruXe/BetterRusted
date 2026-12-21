using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted.Logging;
using MySqlConnector;

namespace BetterRusted.Data.Infrastructure
{
    /// <summary>Kinds of queued writes. Consecutive items of a batchable kind are written with one multi-row INSERT.</summary>
    internal enum WriteKind
    {
        Chat,
        Console,
        Metric,
        PlayerSeen,
        SessionStart,
        SessionEnd
    }

    /// <summary>One queued row.</summary>
    internal sealed class WriteItem
    {
        public WriteItem(WriteKind kind, object?[] values)
        {
            Kind = kind;
            Values = values;
        }

        public WriteKind Kind { get; }

        public object?[] Values { get; }
    }

    /// <summary>
    /// Bounded, non-blocking queue for high-volume writes (chat_log, console_log, server_metrics, player_sessions and player
    /// tracking). Producers never block: when the queue is full the item is dropped and counted. A single background loop
    /// flushes every second or when 500 items are waiting; while MySQL is offline items stay queued up to capacity.
    /// </summary>
    internal sealed class BRWriteQueue : IDisposable
    {
        public const int DefaultCapacity = 50000;
        public const int BatchSize = 500;

        private static readonly Dictionary<WriteKind, (string Prefix, string Row)> Inserts = new Dictionary<WriteKind, (string, string)>
        {
            [WriteKind.Chat] = ("INSERT INTO chat_log (created_at, steam_id, name, channel, message, blocked) VALUES ", "(@a{0}, @b{0}, @c{0}, @d{0}, @e{0}, @f{0})"),
            [WriteKind.Console] = ("INSERT INTO console_log (created_at, level, source, message) VALUES ", "(@a{0}, @b{0}, @c{0}, @d{0})"),
            [WriteKind.Metric] = ("INSERT INTO server_metrics (created_at, fps, entities, players, memory_mb) VALUES ", "(@a{0}, @b{0}, @c{0}, @d{0}, @e{0})"),
            [WriteKind.SessionStart] = ("INSERT IGNORE INTO player_sessions (session_uid, steam_id, ip, connected_at) VALUES ", "(@a{0}, @b{0}, @c{0}, @d{0})")
        };

        private readonly BRDatabase _db;
        private readonly int _capacity;
        private readonly ConcurrentQueue<WriteItem> _queue = new ConcurrentQueue<WriteItem>();
        private readonly List<WriteItem> _inFlight = new List<WriteItem>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Task _loop;
        private int _count;
        private long _dropped;
        private long _written;
        private bool _failing;

        public BRWriteQueue(BRDatabase db, int capacity = DefaultCapacity)
        {
            _db = db;
            _capacity = capacity;
            _loop = Task.Run(LoopAsync);
        }

        public int Pending => Volatile.Read(ref _count);

        public long Dropped => Interlocked.Read(ref _dropped);

        public long Written => Interlocked.Read(ref _written);

        /// <summary>Queues an item. Never blocks; returns false when dropped.</summary>
        public bool Enqueue(WriteKind kind, params object?[] values)
        {
            if (Interlocked.Increment(ref _count) > _capacity)
            {
                Interlocked.Decrement(ref _count);
                Interlocked.Increment(ref _dropped);
                return false;
            }
            _queue.Enqueue(new WriteItem(kind, values));
            if (Volatile.Read(ref _count) >= BatchSize)
            {
                _signal.Release();
            }
            return true;
        }

        /// <summary>Flushes what is queued now. Used at shutdown and by tests.</summary>
        public async Task FlushAsync()
        {
            while (true)
            {
                var before = Pending;
                await FlushOnceAsync().ConfigureAwait(false);
                if (Pending == 0 || Pending >= before || !_db.IsOnline)
                {
                    return;
                }
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            try
            {
                _loop.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }
        }

        /// <summary>Groups consecutive items of the same kind, preserving order. Exposed for tests.</summary>
        internal static List<List<WriteItem>> Runs(IReadOnlyList<WriteItem> items)
        {
            var runs = new List<List<WriteItem>>();
            foreach (var item in items)
            {
                if (runs.Count == 0 || runs[runs.Count - 1][0].Kind != item.Kind)
                {
                    runs.Add(new List<WriteItem>());
                }
                runs[runs.Count - 1].Add(item);
            }
            return runs;
        }

        /// <summary>Builds a multi-row INSERT for a run of one batchable kind. Values are always parameters.</summary>
        internal static MySqlCommand BuildInsert(MySqlConnection? conn, List<WriteItem> run)
        {
            var (prefix, rowTemplate) = Inserts[run[0].Kind];
            var sb = new StringBuilder(prefix);
            var cmd = new MySqlCommand { Connection = conn };
            for (var i = 0; i < run.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }
                sb.Append(string.Format(rowTemplate, i));
                var values = run[i].Values;
                for (var c = 0; c < values.Length; c++)
                {
                    cmd.Parameters.AddWithValue("@" + (char)('a' + c) + i, values[c] ?? DBNull.Value);
                }
            }
            cmd.CommandText = sb.ToString();
            return cmd;
        }

        private async Task LoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await _signal.WaitAsync(TimeSpan.FromSeconds(1), _stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                await FlushOnceAsync().ConfigureAwait(false);
            }
            await FlushOnceAsync().ConfigureAwait(false);
        }

        private async Task FlushOnceAsync()
        {
            if (!_db.IsOnline)
            {
                return;
            }
            while (_inFlight.Count < BatchSize && _queue.TryDequeue(out var item))
            {
                _inFlight.Add(item);
            }
            if (_inFlight.Count == 0)
            {
                return;
            }
            try
            {
                using var conn = await _db.OpenAsync().ConfigureAwait(false);
                foreach (var run in Runs(_inFlight))
                {
                    await WriteRunAsync(conn, run).ConfigureAwait(false);
                }
                Interlocked.Add(ref _written, _inFlight.Count);
                Interlocked.Add(ref _count, -_inFlight.Count);
                _inFlight.Clear();
                _failing = false;
            }
            catch (Exception ex) when (ex is MySqlException || ex is BRDataUnavailableException || ex is InvalidOperationException)
            {
                if (ex is MySqlException mex && !IsTransient(mex))
                {
                    Interlocked.Add(ref _count, -_inFlight.Count);
                    Interlocked.Add(ref _dropped, _inFlight.Count);
                    _inFlight.Clear();
                    BRLog.Error("WriteQueue", "Dropped a batch rejected by MySQL: " + mex.Message);
                    return;
                }
                if (!_failing)
                {
                    _failing = true;
                    BRLog.Warning("WriteQueue", "Batch write failed; will retry: " + ex.Message);
                }
            }
        }

        private static bool IsTransient(MySqlException ex) =>
            ex.ErrorCode == MySqlErrorCode.UnableToConnectToHost || ex.IsTransient ||
            ex.ErrorCode == MySqlErrorCode.LockDeadlock || ex.ErrorCode == MySqlErrorCode.LockWaitTimeout;

        private static async Task WriteRunAsync(MySqlConnection conn, List<WriteItem> run)
        {
            switch (run[0].Kind)
            {
                case WriteKind.Chat:
                case WriteKind.Console:
                case WriteKind.Metric:
                case WriteKind.SessionStart:
                    using (var cmd = BuildInsert(conn, run))
                    {
                        await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                    }
                    break;
                case WriteKind.PlayerSeen:
                    foreach (var item in run)
                    {
                        await PlayerSeenAsync(conn, item.Values).ConfigureAwait(false);
                    }
                    break;
                case WriteKind.SessionEnd:
                    foreach (var item in run)
                    {
                        await SessionEndAsync(conn, item.Values).ConfigureAwait(false);
                    }
                    break;
            }
        }

        private static async Task PlayerSeenAsync(MySqlConnection conn, object?[] v)
        {
            using var cmd = new MySqlCommand(
                "INSERT INTO players (steam_id, name, first_seen_at, last_seen_at, last_ip, session_count) VALUES (@s, @n, @t, @t, @ip, 1) " +
                "ON DUPLICATE KEY UPDATE name = @n, last_seen_at = @t, last_ip = @ip, session_count = session_count + 1; " +
                "INSERT INTO player_names (steam_id, name, first_seen_at, last_seen_at) VALUES (@s, @n, @t, @t) ON DUPLICATE KEY UPDATE last_seen_at = @t; " +
                "INSERT INTO player_ips (steam_id, ip, first_seen_at, last_seen_at) VALUES (@s, @ip, @t, @t) ON DUPLICATE KEY UPDATE last_seen_at = @t", conn);
            cmd.Parameters.AddWithValue("@s", v[0]);
            cmd.Parameters.AddWithValue("@n", v[1]);
            cmd.Parameters.AddWithValue("@ip", v[2]);
            cmd.Parameters.AddWithValue("@t", v[3]);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        private static async Task SessionEndAsync(MySqlConnection conn, object?[] v)
        {
            using var cmd = new MySqlCommand(
                "UPDATE player_sessions SET disconnected_at = @t, duration_seconds = @d, disconnect_reason = @r WHERE session_uid = @u; " +
                "UPDATE players SET playtime_seconds = playtime_seconds + @d, last_seen_at = @t WHERE steam_id = @s", conn);
            cmd.Parameters.AddWithValue("@u", v[0]);
            cmd.Parameters.AddWithValue("@s", v[1]);
            cmd.Parameters.AddWithValue("@t", v[2]);
            cmd.Parameters.AddWithValue("@d", v[3]);
            cmd.Parameters.AddWithValue("@r", v[4]);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
    }
}
