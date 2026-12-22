using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterRusted.Json;

namespace BetterRusted.Plugins
{
    /// <summary>
    /// Optional plugin manifest, <c>&lt;Plugin&gt;.manifest.json</c> next to the plugin file:
    /// <c>{"capabilities": ["chat", "items"], "description": "..."}</c>. Native plugins are restricted to the host functions of
    /// their declared capabilities; for C# and Oxide plugins the list is informational (managed code can reach the game directly).
    /// </summary>
    public static class BRPluginManifest
    {
        /// <summary>Every capability and the native host functions it unlocks. Read-only functions need no capability.</summary>
        public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["chat"] = "send_chat (messages and broadcasts)",
            ["console"] = "run_console (server console commands)",
            ["commands"] = "register_command",
            ["permissions"] = "register_permission",
            ["storage"] = "kv_set, kv_delete",
            ["items"] = "give_item, container_set_amount, container_add, item_set_stack",
            ["ui"] = "cui_add, cui_destroy",
            ["entities"] = "spawn_entity, kill_entity",
            ["vending"] = "vending_setup, vending_add_orders",
            ["map"] = "map_marker_add, map_marker_update",
            ["teams"] = "team_share_configure, team_share_set_player"
        };

        /// <summary>Path of the manifest belonging to a plugin file.</summary>
        public static string PathFor(string pluginFile) =>
            Path.Combine(Path.GetDirectoryName(pluginFile) ?? ".", Path.GetFileNameWithoutExtension(pluginFile) + ".manifest.json");

        /// <summary>
        /// Reads the capabilities of a plugin file. Returns null when no manifest exists. Unknown capability names are reported in
        /// <paramref name="problems"/> and ignored.
        /// </summary>
        public static List<string>? ReadCapabilities(string pluginFile, List<string> problems)
        {
            var path = PathFor(pluginFile);
            if (!File.Exists(path))
            {
                return null;
            }
            JsonObject o;
            try
            {
                o = BRJson.ParseObject(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is JsonParseException || ex is IOException || ex is InvalidCastException)
            {
                problems.Add(Path.GetFileName(path) + " is invalid (" + ex.Message + "); the plugin gets no capabilities");
                return new List<string>();
            }
            var caps = new List<string>();
            foreach (var c in o.GetArray("capabilities") ?? new List<object?>())
            {
                if (c is string s && Known.ContainsKey(s))
                {
                    caps.Add(s);
                }
                else
                {
                    problems.Add(Path.GetFileName(path) + ": unknown capability '" + c + "' (known: " + string.Join(", ", Known.Keys) + ")");
                }
            }
            return caps.Distinct().ToList();
        }
    }
}
