using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Permissions;
using MySqlConnector;

namespace BetterRusted.Data.Repositories
{
    /// <summary>MySQL persistence for groups and grants.</summary>
    public sealed class PermissionRepository : IBRPermissionStore
    {
        private readonly BRDatabase _db;

        /// <summary>Creates the repository.</summary>
        public PermissionRepository(BRDatabase db)
        {
            _db = db;
        }

        /// <inheritdoc />
        public async Task<BRPermissionData> LoadAsync()
        {
            var data = new BRPermissionData();
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            using (var cmd = new MySqlCommand("SELECT name, title, rank_order, parent, chat_prefix, chat_color FROM `groups`", conn))
            using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
            {
                while (await r.ReadAsync().ConfigureAwait(false))
                {
                    var g = new BRGroup(r.GetString(0), r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetString(4), r.GetString(5));
                    data.Groups[g.Name] = g;
                }
            }
            using (var cmd = new MySqlCommand("SELECT group_name, permission FROM group_permissions", conn))
            using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
            {
                while (await r.ReadAsync().ConfigureAwait(false))
                {
                    Add(data.GroupPermissions, r.GetString(0), r.GetString(1));
                }
            }
            using (var cmd = new MySqlCommand("SELECT steam_id, group_name FROM player_groups", conn))
            using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
            {
                while (await r.ReadAsync().ConfigureAwait(false))
                {
                    Add(data.PlayerGroups, r.GetUInt64(0), r.GetString(1));
                }
            }
            using (var cmd = new MySqlCommand("SELECT steam_id, permission FROM player_permissions", conn))
            using (var r = await cmd.ExecuteReaderAsync().ConfigureAwait(false))
            {
                while (await r.ReadAsync().ConfigureAwait(false))
                {
                    Add(data.PlayerPermissions, r.GetUInt64(0), r.GetString(1));
                }
            }
            return data;
        }

        /// <inheritdoc />
        public Task SaveGroupAsync(BRGroup group) => _db.ExecuteAsync(
            "INSERT INTO `groups` (name, title, rank_order, parent, chat_prefix, chat_color, created_at, updated_at) " +
            "VALUES (@n, @t, @r, @p, @cp, @cc, UTC_TIMESTAMP(3), UTC_TIMESTAMP(3)) " +
            "ON DUPLICATE KEY UPDATE title = @t, rank_order = @r, parent = @p, chat_prefix = @cp, chat_color = @cc, updated_at = UTC_TIMESTAMP(3)",
            new Dictionary<string, object?>
            {
                ["n"] = group.Name, ["t"] = group.Title, ["r"] = group.Rank, ["p"] = group.Parent,
                ["cp"] = group.ChatPrefix, ["cc"] = group.ChatColor
            });

        /// <inheritdoc />
        public Task DeleteGroupAsync(string group) =>
            _db.ExecuteAsync("DELETE FROM `groups` WHERE name = @n", new Dictionary<string, object?> { ["n"] = group });

        /// <inheritdoc />
        public Task SetGroupPermissionAsync(string group, string permission, bool granted) => granted
            ? _db.ExecuteAsync("INSERT IGNORE INTO group_permissions (group_name, permission, granted_at) VALUES (@g, @p, UTC_TIMESTAMP(3))",
                new Dictionary<string, object?> { ["g"] = group, ["p"] = permission })
            : _db.ExecuteAsync("DELETE FROM group_permissions WHERE group_name = @g AND permission = @p",
                new Dictionary<string, object?> { ["g"] = group, ["p"] = permission });

        /// <inheritdoc />
        public Task SetPlayerPermissionAsync(ulong steamId, string permission, bool granted) => granted
            ? _db.ExecuteAsync("INSERT IGNORE INTO player_permissions (steam_id, permission, granted_at) VALUES (@s, @p, UTC_TIMESTAMP(3))",
                new Dictionary<string, object?> { ["s"] = steamId, ["p"] = permission })
            : _db.ExecuteAsync("DELETE FROM player_permissions WHERE steam_id = @s AND permission = @p",
                new Dictionary<string, object?> { ["s"] = steamId, ["p"] = permission });

        /// <inheritdoc />
        public Task SetPlayerGroupAsync(ulong steamId, string group, bool member) => member
            ? _db.ExecuteAsync("INSERT IGNORE INTO player_groups (steam_id, group_name, added_at) VALUES (@s, @g, UTC_TIMESTAMP(3))",
                new Dictionary<string, object?> { ["s"] = steamId, ["g"] = group })
            : _db.ExecuteAsync("DELETE FROM player_groups WHERE steam_id = @s AND group_name = @g",
                new Dictionary<string, object?> { ["s"] = steamId, ["g"] = group });

        /// <summary>Upserts the catalog of declared permission names.</summary>
        public async Task SyncCatalogAsync(IDictionary<string, string> registered)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            foreach (var kv in registered)
            {
                using var cmd = new MySqlCommand(
                    "INSERT INTO permissions (name, plugin, registered_at) VALUES (@n, @p, UTC_TIMESTAMP(3)) ON DUPLICATE KEY UPDATE plugin = @p", conn);
                cmd.Parameters.AddWithValue("@n", kv.Key);
                cmd.Parameters.AddWithValue("@p", kv.Value);
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }

        /// <summary>All catalog entries.</summary>
        public Task<List<object?>> CatalogAsync() => _db.QueryJsonAsync("SELECT name, plugin, registered_at FROM permissions ORDER BY name");

        private static void Add<TKey>(Dictionary<TKey, HashSet<string>> map, TKey key, string value) where TKey : notnull
        {
            if (!map.TryGetValue(key, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                map[key] = set;
            }
            set.Add(value);
        }
    }
}
