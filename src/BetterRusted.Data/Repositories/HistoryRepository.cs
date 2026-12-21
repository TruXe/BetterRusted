using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Json;
using MySqlConnector;

namespace BetterRusted.Data.Repositories
{
    /// <summary>Chat, console, metrics and audit history.</summary>
    public sealed class HistoryRepository
    {
        private readonly BRDatabase _db;

        /// <summary>Creates the repository.</summary>
        public HistoryRepository(BRDatabase db)
        {
            _db = db;
        }

        /// <summary>Searches chat history, newest first.</summary>
        public async Task<(List<object?> Rows, long Total)> ChatAsync(string? text, ulong? steamId, DateTime? fromUtc, DateTime? toUtc, int limit, int offset)
        {
            var where = new List<string>();
            var p = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(text))
            {
                where.Add("(message LIKE @q OR name LIKE @q)");
                p["q"] = "%" + Like(text!) + "%";
            }
            if (steamId != null)
            {
                where.Add("steam_id = @s");
                p["s"] = steamId.Value;
            }
            AddRange(where, p, fromUtc, toUtc);
            return await PageAsync("chat_log", "id, created_at, steam_id, name, channel, message, blocked", where, p, limit, offset).ConfigureAwait(false);
        }

        /// <summary>Searches the console log, newest first.</summary>
        public async Task<(List<object?> Rows, long Total)> ConsoleAsync(string? text, string? level, DateTime? fromUtc, DateTime? toUtc, int limit, int offset)
        {
            var where = new List<string>();
            var p = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(text))
            {
                where.Add("(message LIKE @q OR source LIKE @q)");
                p["q"] = "%" + Like(text!) + "%";
            }
            if (!string.IsNullOrWhiteSpace(level))
            {
                where.Add("level = @l");
                p["l"] = level!.ToUpperInvariant();
            }
            AddRange(where, p, fromUtc, toUtc);
            return await PageAsync("console_log", "id, created_at, level, source, message", where, p, limit, offset).ConfigureAwait(false);
        }

        /// <summary>Most recent errors for the dashboard.</summary>
        public Task<List<object?>> RecentErrorsAsync(int limit) => _db.QueryJsonAsync(
            "SELECT created_at, source, message FROM console_log WHERE level = 'ERROR' ORDER BY id DESC LIMIT @lim",
            new Dictionary<string, object?> { ["lim"] = limit });

        /// <summary>Metric samples since <paramref name="fromUtc"/>, oldest first, down-sampled to at most <paramref name="points"/> buckets.</summary>
        public Task<List<object?>> MetricsAsync(DateTime fromUtc, int points)
        {
            var seconds = Math.Max(1, (int)((DateTime.UtcNow - fromUtc).TotalSeconds / Math.Max(1, points)));
            return _db.QueryJsonAsync(
                "SELECT FROM_UNIXTIME(FLOOR(UNIX_TIMESTAMP(created_at) / @b) * @b) AS t, AVG(fps) AS fps, MAX(entities) AS entities, MAX(players) AS players, MAX(memory_mb) AS memory_mb " +
                "FROM server_metrics WHERE created_at >= @from GROUP BY t ORDER BY t",
                new Dictionary<string, object?> { ["b"] = seconds, ["from"] = fromUtc });
        }

        /// <summary>Writes an audit entry immediately (not queued: the action is not reported done until it is recorded).</summary>
        public async Task AuditAsync(ulong? adminUserId, string adminUsername, string ip, string action, string target, JsonObject? payload)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand(
                "INSERT INTO audit_log (created_at, admin_user_id, admin_username, ip, action, target, payload) VALUES (UTC_TIMESTAMP(3), @u, @n, @ip, @a, @t, @p)", conn);
            cmd.Parameters.AddWithValue("@u", (object?)adminUserId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@n", adminUsername);
            cmd.Parameters.AddWithValue("@ip", ip);
            cmd.Parameters.AddWithValue("@a", action);
            cmd.Parameters.AddWithValue("@t", target.Length > 190 ? target.Substring(0, 190) : target);
            cmd.Parameters.AddWithValue("@p", payload == null ? DBNull.Value : (object)BRJson.Serialize(payload));
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        /// <summary>Searches the audit log, newest first.</summary>
        public async Task<(List<object?> Rows, long Total)> AuditListAsync(string? user, string? action, string? text, DateTime? fromUtc, DateTime? toUtc, int limit, int offset)
        {
            var where = new List<string>();
            var p = new Dictionary<string, object?>();
            if (!string.IsNullOrWhiteSpace(user))
            {
                where.Add("admin_username = @u");
                p["u"] = user;
            }
            if (!string.IsNullOrWhiteSpace(action))
            {
                where.Add("action = @a");
                p["a"] = action;
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                where.Add("(target LIKE @q OR payload LIKE @q)");
                p["q"] = "%" + Like(text!) + "%";
            }
            AddRange(where, p, fromUtc, toUtc);
            return await PageAsync("audit_log", "id, created_at, admin_username, ip, action, target, payload", where, p, limit, offset).ConfigureAwait(false);
        }

        /// <summary>Deletes history older than <paramref name="days"/> in bounded chunks.</summary>
        public async Task<long> PurgeAsync(int days)
        {
            if (days <= 0)
            {
                return 0;
            }
            long total = 0;
            var cutoff = DateTime.UtcNow.AddDays(-days);
            foreach (var table in new[] { "chat_log", "console_log", "server_metrics" })
            {
                while (true)
                {
                    var n = await _db.ExecuteAsync("DELETE FROM " + table + " WHERE created_at < @c LIMIT 5000",
                        new Dictionary<string, object?> { ["c"] = cutoff }).ConfigureAwait(false);
                    total += n;
                    if (n < 5000)
                    {
                        break;
                    }
                }
            }
            return total;
        }

        private async Task<(List<object?> Rows, long Total)> PageAsync(string table, string columns, List<string> where, Dictionary<string, object?> p, int limit, int offset)
        {
            var whereSql = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
            var total = Convert.ToInt64(await _db.ScalarAsync("SELECT COUNT(*) FROM " + table + whereSql, p).ConfigureAwait(false));
            p["lim"] = limit;
            p["off"] = offset;
            var rows = await _db.QueryJsonAsync("SELECT " + columns + " FROM " + table + whereSql + " ORDER BY id DESC LIMIT @lim OFFSET @off", p).ConfigureAwait(false);
            return (rows, total);
        }

        private static void AddRange(List<string> where, Dictionary<string, object?> p, DateTime? fromUtc, DateTime? toUtc)
        {
            if (fromUtc != null)
            {
                where.Add("created_at >= @from");
                p["from"] = fromUtc.Value;
            }
            if (toUtc != null)
            {
                where.Add("created_at < @to");
                p["to"] = toUtc.Value;
            }
        }

        private static string Like(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
    }
}
