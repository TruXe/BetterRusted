using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Json;

namespace BetterRusted.Storage
{
    /// <summary>Key-value storage for plugin data, persisted in the plugin_data table.</summary>
    public interface IBRPluginDataStore
    {
        /// <summary>Reads a value, or null when missing.</summary>
        Task<string?> GetAsync(string plugin, string key);

        /// <summary>Writes a value (max 16 MiB).</summary>
        Task SetAsync(string plugin, string key, string value);

        /// <summary>Deletes a value.</summary>
        Task<bool> DeleteAsync(string plugin, string key);

        /// <summary>Lists keys of a plugin.</summary>
        Task<List<string>> KeysAsync(string plugin);
    }

    /// <summary>A row returned by <see cref="IBRDatabase.QueryAsync"/>: column name to value.</summary>
    public sealed class BRRow : Dictionary<string, object?>
    {
        /// <summary>Creates an empty row.</summary>
        public BRRow() : base(StringComparer.OrdinalIgnoreCase)
        {
        }
    }

    /// <summary>Parameterized SQL access for plugins. Never call from the main thread with .Result; await it.</summary>
    public interface IBRDatabase
    {
        /// <summary>True while MySQL is reachable and migrated.</summary>
        bool IsOnline { get; }

        /// <summary>Runs a query. Parameters are referenced as @name in SQL.</summary>
        Task<List<BRRow>> QueryAsync(string sql, IDictionary<string, object?>? parameters = null);

        /// <summary>Runs a statement and returns affected rows.</summary>
        Task<int> ExecuteAsync(string sql, IDictionary<string, object?>? parameters = null);
    }

    /// <summary>Per-plugin JSON config file in betterrusted/config/plugins/&lt;Name&gt;.json.</summary>
    public sealed class BRPluginConfig
    {
        private readonly string _path;

        internal BRPluginConfig(string directory, string pluginName)
        {
            if (pluginName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || pluginName.Contains(".."))
            {
                throw new ArgumentException("Invalid plugin name for config file");
            }
            _path = Path.Combine(directory, pluginName + ".json");
        }

        /// <summary>Absolute path of the file.</summary>
        public string FilePath => _path;

        /// <summary>True when the file exists.</summary>
        public bool Exists => File.Exists(_path);

        /// <summary>
        /// Loads the config. Missing keys are filled from <paramref name="defaults"/> and the file is rewritten when it changed.
        /// A malformed file is left untouched and <see cref="BetterRusted.Json.JsonParseException"/> is thrown.
        /// </summary>
        public JsonObject Load(JsonObject defaults)
        {
            if (!File.Exists(_path))
            {
                Save(defaults);
                return defaults;
            }
            var current = BRJson.ParseObject(File.ReadAllText(_path, Encoding.UTF8));
            if (Merge(current, defaults))
            {
                Save(current);
            }
            return current;
        }

        /// <summary>Writes the config atomically.</summary>
        public void Save(JsonObject value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, BRJson.Serialize(value, true), new UTF8Encoding(false));
            if (File.Exists(_path))
            {
                File.Replace(tmp, _path, null);
            }
            else
            {
                File.Move(tmp, _path);
            }
        }

        private static bool Merge(JsonObject target, JsonObject defaults)
        {
            var changed = false;
            foreach (var kv in defaults)
            {
                if (!target.ContainsKey(kv.Key))
                {
                    target[kv.Key] = kv.Value;
                    changed = true;
                }
                else if (kv.Value is JsonObject d && target[kv.Key] is JsonObject t)
                {
                    changed |= Merge(t, d);
                }
            }
            return changed;
        }
    }
}
