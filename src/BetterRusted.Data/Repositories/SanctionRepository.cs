using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Moderation;
using MySqlConnector;

namespace BetterRusted.Data.Repositories
{
    /// <summary>Kind of sanction; selects the table from a fixed set.</summary>
    public enum BRSanctionKind
    {
        /// <summary>bans table.</summary>
        Ban,
        /// <summary>mutes table.</summary>
        Mute
    }

    /// <summary>bans and mutes, which share one structure.</summary>
    public sealed class SanctionRepository
    {
        private const string ActiveCondition = "revoked_at IS NULL AND (expires_at IS NULL OR expires_at > UTC_TIMESTAMP(3))";
        private readonly BRDatabase _db;
        private readonly string _table;

        /// <summary>Creates the repository for one kind.</summary>
        public SanctionRepository(BRDatabase db, BRSanctionKind kind)
        {
            _db = db;
            Kind = kind;
            _table = kind == BRSanctionKind.Ban ? "bans" : "mutes";
        }

        /// <summary>Kind handled.</summary>
        public BRSanctionKind Kind { get; }

        /// <summary>Loads every active sanction for the in-memory cache.</summary>
        public async Task<List<BRSanction>> ActiveAsync()
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand("SELECT id, steam_id, reason, expires_at FROM " + _table + " WHERE " + ActiveCondition + " ORDER BY id", conn);
            using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            var list = new List<BRSanction>();
            while (await r.ReadAsync().ConfigureAwait(false))
            {
                list.Add(new BRSanction(r.GetInt64(0), r.GetUInt64(1), r.GetString(2),
                    r.IsDBNull(3) ? (DateTime?)null : DateTime.SpecifyKind(r.GetDateTime(3), DateTimeKind.Utc)));
            }
            return list;
        }

        /// <summary>Lists sanctions with optional filters. <paramref name="status"/> is "active", "expired", "revoked" or "all".</summary>
        public async Task<(List<object?> Rows, long Total)> ListAsync(string status, ulong? steamId, string? search, int limit, int offset)
        {
            var where = new List<string>();
            var p = new Dictionary<string, object?>();
            switch (status)
            {
                case "active":
                    where.Add(ActiveCondition);
                    break;
                case "expired":
                    where.Add("revoked_at IS NULL AND expires_at IS NOT NULL AND expires_at <= UTC_TIMESTAMP(3)");
                    break;
                case "revoked":
                    where.Add("revoked_at IS NOT NULL");
                    break;
            }
            if (steamId != null)
            {
                where.Add("s.steam_id = @sid");
                p["sid"] = steamId.Value;
            }
            if (!string.IsNullOrWhiteSpace(search))
            {
                where.Add("(s.reason LIKE @q OR pl.name LIKE @q OR s.created_by LIKE @q)");
                p["q"] = "%" + Like(search!) + "%";
            }
            var whereSql = where.Count == 0 ? "" : " WHERE " + string.Join(" AND ", where);
            var from = " FROM " + _table + " s LEFT JOIN players pl ON pl.steam_id = s.steam_id";
            var total = Convert.ToInt64(await _db.ScalarAsync("SELECT COUNT(*)" + from + whereSql, p).ConfigureAwait(false));
            p["lim"] = limit;
            p["off"] = offset;
            var rows = await _db.QueryJsonAsync(
                "SELECT s.id, s.steam_id, pl.name AS player_name, s.reason, s.created_at, s.created_by, s.expires_at, s.revoked_at, s.revoked_by, " +
                "(" + ActiveCondition.Replace("revoked_at", "s.revoked_at").Replace("expires_at", "s.expires_at") + ") AS active" +
                from + whereSql + " ORDER BY s.id DESC LIMIT @lim OFFSET @off", p).ConfigureAwait(false);
            return (rows, total);
        }

        /// <summary>Gets one row.</summary>
        public async Task<BRSanction?> GetAsync(long id)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var cmd = new MySqlCommand("SELECT id, steam_id, reason, expires_at, revoked_at FROM " + _table + " WHERE id = @id", conn);
            cmd.Parameters.AddWithValue("@id", id);
            using var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false);
            if (!await r.ReadAsync().ConfigureAwait(false))
            {
                return null;
            }
            return new BRSanction(r.GetInt64(0), r.GetUInt64(1), r.GetString(2),
                r.IsDBNull(3) ? (DateTime?)null : DateTime.SpecifyKind(r.GetDateTime(3), DateTimeKind.Utc));
        }

        /// <summary>Creates a sanction and revokes earlier active ones of the same player. Returns the new id.</summary>
        public async Task<long> CreateAsync(ulong steamId, string reason, DateTime? expiresUtc, string createdBy, DateTime? createdAtUtc = null)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using var tx = await conn.BeginTransactionAsync().ConfigureAwait(false);
            using (var revoke = new MySqlCommand("UPDATE " + _table + " SET revoked_at = UTC_TIMESTAMP(3), revoked_by = @by WHERE steam_id = @s AND " + ActiveCondition, conn, tx))
            {
                revoke.Parameters.AddWithValue("@by", createdBy);
                revoke.Parameters.AddWithValue("@s", steamId);
                await revoke.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            using var cmd = new MySqlCommand(
                "INSERT INTO " + _table + " (steam_id, reason, created_at, created_by, expires_at) VALUES (@s, @r, COALESCE(@c, UTC_TIMESTAMP(3)), @by, @e)", conn, tx);
            cmd.Parameters.AddWithValue("@s", steamId);
            cmd.Parameters.AddWithValue("@r", reason);
            cmd.Parameters.AddWithValue("@c", (object?)createdAtUtc ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@by", createdBy);
            cmd.Parameters.AddWithValue("@e", (object?)expiresUtc ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            await tx.CommitAsync().ConfigureAwait(false);
            return cmd.LastInsertedId;
        }

        /// <summary>Edits reason and expiry.</summary>
        public Task<int> UpdateAsync(long id, string reason, DateTime? expiresUtc) =>
            _db.ExecuteAsync("UPDATE " + _table + " SET reason = @r, expires_at = @e WHERE id = @id",
                new Dictionary<string, object?> { ["r"] = reason, ["e"] = expiresUtc, ["id"] = id });

        /// <summary>Ends a sanction now by setting its expiry to the current time.</summary>
        public Task<int> ExpireAsync(long id) =>
            _db.ExecuteAsync("UPDATE " + _table + " SET expires_at = UTC_TIMESTAMP(3) WHERE id = @id AND revoked_at IS NULL",
                new Dictionary<string, object?> { ["id"] = id });

        /// <summary>Revokes every active sanction of a player (unban / unmute).</summary>
        public Task<int> RevokePlayerAsync(ulong steamId, string by) =>
            _db.ExecuteAsync("UPDATE " + _table + " SET revoked_at = UTC_TIMESTAMP(3), revoked_by = @by WHERE steam_id = @s AND " + ActiveCondition,
                new Dictionary<string, object?> { ["by"] = by, ["s"] = steamId });

        /// <summary>Every row for export.</summary>
        public Task<List<object?>> ExportAsync() => _db.QueryJsonAsync(
            "SELECT steam_id, reason, created_at, created_by, expires_at FROM " + _table + " WHERE " + ActiveCondition + " ORDER BY id");

        private static string Like(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
    }
}
