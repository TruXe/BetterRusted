using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Data.Infrastructure;
using BetterRusted.Plugins;
using BetterRusted.Storage;
using MySqlConnector;

namespace BetterRusted.Data.Repositories
{
    /// <summary>plugins status mirror and plugin_data key-value storage.</summary>
    public sealed class PluginRepository : IBRPluginDataStore
    {
        /// <summary>Largest stored value in characters.</summary>
        public const int MaxValueLength = 16 * 1024 * 1024;

        private readonly BRDatabase _db;

        /// <summary>Creates the repository.</summary>
        public PluginRepository(BRDatabase db)
        {
            _db = db;
        }

        /// <inheritdoc />
        public async Task<string?> GetAsync(string plugin, string key)
        {
            var v = await _db.ScalarAsync("SELECT value FROM plugin_data WHERE plugin = @p AND data_key = @k",
                new Dictionary<string, object?> { ["p"] = plugin, ["k"] = key }).ConfigureAwait(false);
            return v as string;
        }

        /// <inheritdoc />
        public Task SetAsync(string plugin, string key, string value)
        {
            Validate(plugin, key);
            if (value == null || value.Length > MaxValueLength)
            {
                throw new ArgumentException("Value must be at most " + MaxValueLength + " characters");
            }
            return _db.ExecuteAsync(
                "INSERT INTO plugin_data (plugin, data_key, value, updated_at) VALUES (@p, @k, @v, UTC_TIMESTAMP(3)) ON DUPLICATE KEY UPDATE value = @v, updated_at = UTC_TIMESTAMP(3)",
                new Dictionary<string, object?> { ["p"] = plugin, ["k"] = key, ["v"] = value });
        }

        /// <inheritdoc />
        public async Task<bool> DeleteAsync(string plugin, string key) =>
            await _db.ExecuteAsync("DELETE FROM plugin_data WHERE plugin = @p AND data_key = @k",
                new Dictionary<string, object?> { ["p"] = plugin, ["k"] = key }).ConfigureAwait(false) > 0;

        /// <inheritdoc />
        public async Task<List<string>> KeysAsync(string plugin)
        {
            var rows = await _db.QueryAsync("SELECT data_key FROM plugin_data WHERE plugin = @p ORDER BY data_key",
                new Dictionary<string, object?> { ["p"] = plugin }).ConfigureAwait(false);
            var keys = new List<string>(rows.Count);
            foreach (var r in rows)
            {
                keys.Add((string)r["data_key"]!);
            }
            return keys;
        }

        /// <summary>Mirrors the in-memory plugin status into the plugins table.</summary>
        public async Task SyncAsync(IReadOnlyList<BRPluginInfo> plugins)
        {
            using var conn = await _db.OpenAsync().ConfigureAwait(false);
            foreach (var p in plugins)
            {
                using var cmd = new MySqlCommand(
                    "INSERT INTO plugins (name, kind, version, author, description, state, last_error, loaded_at, updated_at) " +
                    "VALUES (@n, @k, @v, @a, @d, @s, @e, @l, UTC_TIMESTAMP(3)) ON DUPLICATE KEY UPDATE " +
                    "kind = @k, version = @v, author = @a, description = @d, state = @s, last_error = @e, loaded_at = @l, updated_at = UTC_TIMESTAMP(3)", conn);
                cmd.Parameters.AddWithValue("@n", p.Name);
                cmd.Parameters.AddWithValue("@k", p.Kind == BRPluginKind.CSharp ? "csharp" : "native");
                cmd.Parameters.AddWithValue("@v", Cut(p.Version, 64));
                cmd.Parameters.AddWithValue("@a", Cut(p.Author, 128));
                cmd.Parameters.AddWithValue("@d", Cut(p.Description, 512));
                cmd.Parameters.AddWithValue("@s", p.State.ToString());
                cmd.Parameters.AddWithValue("@e", (object?)p.LastError ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@l", (object?)p.LoadedAtUtc ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }

        private static void Validate(string plugin, string key)
        {
            if (string.IsNullOrEmpty(plugin) || plugin.Length > 64 || string.IsNullOrEmpty(key) || key.Length > 190)
            {
                throw new ArgumentException("Plugin name must be 1-64 and key 1-190 characters");
            }
        }

        private static string Cut(string s, int max) => s.Length <= max ? s : s.Substring(0, max);
    }
}
