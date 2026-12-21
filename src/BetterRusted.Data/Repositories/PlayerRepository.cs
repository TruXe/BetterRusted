using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Json;

namespace BetterRusted.Data.Repositories
{
    /// <summary>Player history queries. Writes go through the write queue.</summary>
    public sealed class PlayerRepository
    {
        private readonly BRDatabase _db;

        /// <summary>Creates the repository.</summary>
        public PlayerRepository(BRDatabase db)
        {
            _db = db;
        }

        /// <summary>Searches by name, SteamID or IP.</summary>
        public async Task<(List<object?> Rows, long Total)> SearchAsync(string? query, string sort, bool descending, int limit, int offset)
        {
            var p = new Dictionary<string, object?>();
            var where = "";
            if (!string.IsNullOrWhiteSpace(query))
            {
                var q = query!.Trim();
                if (ulong.TryParse(q, out var sid))
                {
                    where = " WHERE p.steam_id = @sid";
                    p["sid"] = sid;
                }
                else
                {
                    where = " WHERE p.name LIKE @q OR p.last_ip = @ip OR EXISTS (SELECT 1 FROM player_names n WHERE n.steam_id = p.steam_id AND n.name LIKE @q)";
                    p["q"] = "%" + q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
                    p["ip"] = q;
                }
            }
            var orderColumn = sort switch
            {
                "name" => "p.name",
                "first_seen_at" => "p.first_seen_at",
                "playtime_seconds" => "p.playtime_seconds",
                "session_count" => "p.session_count",
                "steam_id" => "p.steam_id",
                _ => "p.last_seen_at"
            };
            var total = Convert.ToInt64(await _db.ScalarAsync("SELECT COUNT(*) FROM players p" + where, p).ConfigureAwait(false));
            p["lim"] = limit;
            p["off"] = offset;
            var rows = await _db.QueryJsonAsync(
                "SELECT p.steam_id, p.name, p.first_seen_at, p.last_seen_at, p.last_ip, p.playtime_seconds, p.session_count, " +
                "EXISTS (SELECT 1 FROM bans b WHERE b.steam_id = p.steam_id AND b.revoked_at IS NULL AND (b.expires_at IS NULL OR b.expires_at > UTC_TIMESTAMP(3))) AS banned " +
                "FROM players p" + where + " ORDER BY " + orderColumn + (descending ? " DESC" : " ASC") + " LIMIT @lim OFFSET @off", p).ConfigureAwait(false);
            return (rows, total);
        }

        /// <summary>Profile with name history, IP history and recent sessions. Null when unknown.</summary>
        public async Task<JsonObject?> ProfileAsync(ulong steamId)
        {
            var p = new Dictionary<string, object?> { ["s"] = steamId };
            var player = await _db.QueryJsonAsync(
                "SELECT steam_id, name, first_seen_at, last_seen_at, last_ip, playtime_seconds, session_count FROM players WHERE steam_id = @s", p).ConfigureAwait(false);
            if (player.Count == 0)
            {
                return null;
            }
            var result = (JsonObject)player[0]!;
            result["names"] = await _db.QueryJsonAsync("SELECT name, first_seen_at, last_seen_at FROM player_names WHERE steam_id = @s ORDER BY last_seen_at DESC LIMIT 100", p).ConfigureAwait(false);
            result["ips"] = await _db.QueryJsonAsync("SELECT ip, first_seen_at, last_seen_at FROM player_ips WHERE steam_id = @s ORDER BY last_seen_at DESC LIMIT 100", p).ConfigureAwait(false);
            result["sessions"] = await _db.QueryJsonAsync(
                "SELECT ip, connected_at, disconnected_at, duration_seconds, disconnect_reason FROM player_sessions WHERE steam_id = @s ORDER BY connected_at DESC LIMIT 50", p).ConfigureAwait(false);
            result["bans"] = await _db.QueryJsonAsync("SELECT id, reason, created_at, created_by, expires_at, revoked_at FROM bans WHERE steam_id = @s ORDER BY id DESC LIMIT 50", p).ConfigureAwait(false);
            result["mutes"] = await _db.QueryJsonAsync("SELECT id, reason, created_at, created_by, expires_at, revoked_at FROM mutes WHERE steam_id = @s ORDER BY id DESC LIMIT 50", p).ConfigureAwait(false);
            return result;
        }
    }
}
