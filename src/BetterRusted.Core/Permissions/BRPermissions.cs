using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Permissions
{
    /// <summary>A permission group.</summary>
    public sealed class BRGroup
    {
        /// <summary>Creates a group description.</summary>
        public BRGroup(string name, string title, int rank, string? parent)
            : this(name, title, rank, parent, string.Empty, string.Empty)
        {
        }

        /// <summary>Creates a group description with chat display settings.</summary>
        public BRGroup(string name, string title, int rank, string? parent, string chatPrefix, string chatColor)
        {
            Name = name;
            Title = title;
            Rank = rank;
            Parent = parent;
            ChatPrefix = chatPrefix ?? string.Empty;
            ChatColor = chatColor ?? string.Empty;
        }

        /// <summary>Lower-case identifier.</summary>
        public string Name { get; }

        /// <summary>Display title.</summary>
        public string Title { get; }

        /// <summary>Sort rank; higher is more privileged.</summary>
        public int Rank { get; }

        /// <summary>Parent group whose permissions are inherited, or null.</summary>
        public string? Parent { get; }

        /// <summary>Chat prefix shown before member names by chat plugins (plain text, e.g. "[Admin]"), or empty.</summary>
        public string ChatPrefix { get; }

        /// <summary>Color of <see cref="ChatPrefix"/> as #RGB or #RRGGBB, or empty for the plugin default.</summary>
        public string ChatColor { get; }

        /// <summary>True when <paramref name="color"/> is empty, #RGB or #RRGGBB.</summary>
        public static bool IsValidColor(string? color) =>
            string.IsNullOrEmpty(color) || System.Text.RegularExpressions.Regex.IsMatch(color, "^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})$");
    }

    /// <summary>Complete permission state as stored.</summary>
    public sealed class BRPermissionData
    {
        /// <summary>Groups by name.</summary>
        public Dictionary<string, BRGroup> Groups { get; } = new Dictionary<string, BRGroup>(StringComparer.Ordinal);

        /// <summary>Permissions granted directly to each group.</summary>
        public Dictionary<string, HashSet<string>> GroupPermissions { get; } = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        /// <summary>Explicit group memberships per player.</summary>
        public Dictionary<ulong, HashSet<string>> PlayerGroups { get; } = new Dictionary<ulong, HashSet<string>>();

        /// <summary>Permissions granted directly to each player.</summary>
        public Dictionary<ulong, HashSet<string>> PlayerPermissions { get; } = new Dictionary<ulong, HashSet<string>>();

        internal BRPermissionData Clone()
        {
            var c = new BRPermissionData();
            foreach (var kv in Groups)
            {
                c.Groups[kv.Key] = kv.Value;
            }
            foreach (var kv in GroupPermissions)
            {
                c.GroupPermissions[kv.Key] = new HashSet<string>(kv.Value, StringComparer.Ordinal);
            }
            foreach (var kv in PlayerGroups)
            {
                c.PlayerGroups[kv.Key] = new HashSet<string>(kv.Value, StringComparer.Ordinal);
            }
            foreach (var kv in PlayerPermissions)
            {
                c.PlayerPermissions[kv.Key] = new HashSet<string>(kv.Value, StringComparer.Ordinal);
            }
            return c;
        }
    }

    /// <summary>Persistence for permissions. Implemented by the MySQL data layer; Core cannot reference it directly.</summary>
    public interface IBRPermissionStore
    {
        /// <summary>Loads everything.</summary>
        Task<BRPermissionData> LoadAsync();

        /// <summary>Inserts or updates a group.</summary>
        Task SaveGroupAsync(BRGroup group);

        /// <summary>Deletes a group with its grants and memberships.</summary>
        Task DeleteGroupAsync(string group);

        /// <summary>Grants or revokes a group permission.</summary>
        Task SetGroupPermissionAsync(string group, string permission, bool granted);

        /// <summary>Grants or revokes a player permission.</summary>
        Task SetPlayerPermissionAsync(ulong steamId, string permission, bool granted);

        /// <summary>Adds or removes a group membership.</summary>
        Task SetPlayerGroupAsync(ulong steamId, string group, bool member);
    }

    /// <summary>
    /// Permission resolution with groups and inheritance. Reads use an immutable in-memory snapshot (safe on the main thread);
    /// writes update the snapshot immediately and persist asynchronously.
    /// </summary>
    public sealed class BRPermissionService
    {
        /// <summary>Group every player belongs to implicitly.</summary>
        public const string DefaultGroup = "default";

        /// <summary>Built-in administrator group.</summary>
        public const string AdminGroup = "admin";

        private static readonly Regex GroupName = new Regex("^[a-z0-9_\\-]{1,32}$", RegexOptions.Compiled);
        private static readonly Regex PermissionName = new Regex("^(\\*|[a-z0-9_\\-]+(\\.[a-z0-9_\\-]+)*(\\.\\*)?)$", RegexOptions.Compiled);

        private readonly object _gate = new object();
        private readonly Dictionary<string, string> _registered = new Dictionary<string, string>(StringComparer.Ordinal);
        private IBRPermissionStore? _store;
        private BRPermissionData _data = new BRPermissionData();
        private Snapshot _snapshot;

        /// <summary>Creates the service with built-in groups.</summary>
        public BRPermissionService()
        {
            EnsureBuiltIns(_data);
            _snapshot = new Snapshot(_data);
        }

        /// <summary>Attaches persistence. Mutations are written through it from now on.</summary>
        public void AttachStore(IBRPermissionStore? store) => _store = store;

        /// <summary>Reloads all data from the store and swaps the snapshot.</summary>
        public async Task ReloadAsync()
        {
            var store = _store;
            if (store == null)
            {
                return;
            }
            var data = await store.LoadAsync().ConfigureAwait(false);
            var missing = EnsureBuiltIns(data);
            lock (_gate)
            {
                _data = data;
                _snapshot = new Snapshot(data);
            }
            foreach (var g in missing)
            {
                Persist(s => s.SaveGroupAsync(g));
            }
        }

        /// <summary>Declares a permission name so it appears in the admin panel.</summary>
        public void Register(IBRPluginOwner owner, string permission)
        {
            ValidatePermission(permission);
            lock (_gate)
            {
                _registered[permission] = owner.Name;
            }
        }

        /// <summary>Removes declarations made by an owner.</summary>
        public void UnregisterAll(IBRPluginOwner owner)
        {
            lock (_gate)
            {
                foreach (var key in _registered.Where(kv => kv.Value == owner.Name).Select(kv => kv.Key).ToList())
                {
                    _registered.Remove(key);
                }
            }
        }

        /// <summary>Declared permissions and the plugin that declared each.</summary>
        public Dictionary<string, string> RegisteredPermissions()
        {
            lock (_gate)
            {
                return new Dictionary<string, string>(_registered, StringComparer.Ordinal);
            }
        }

        /// <summary>True when the player holds <paramref name="permission"/> directly, through a group, or through inheritance.</summary>
        public bool HasPermission(ulong steamId, string permission) => _snapshot.Check(steamId, permission);

        /// <summary>True when the group holds the permission including inheritance.</summary>
        public bool GroupHasPermission(string group, string permission) => _snapshot.GroupCheck(group, permission);

        /// <summary>All groups.</summary>
        public List<BRGroup> Groups() => _snapshot.Data.Groups.Values.OrderByDescending(g => g.Rank).ThenBy(g => g.Name).ToList();

        /// <summary>Permissions granted directly to a group.</summary>
        public List<string> GroupPermissions(string group) =>
            _snapshot.Data.GroupPermissions.TryGetValue(group, out var s) ? s.OrderBy(x => x).ToList() : new List<string>();

        /// <summary>Permissions of a group including inherited ones.</summary>
        public List<string> EffectiveGroupPermissions(string group) =>
            _snapshot.Effective.TryGetValue(group, out var s) ? s.OrderBy(x => x).ToList() : new List<string>();

        /// <summary>Explicit group memberships of a player (the default group is implicit and not listed).</summary>
        public List<string> PlayerGroups(ulong steamId) =>
            _snapshot.Data.PlayerGroups.TryGetValue(steamId, out var s) ? s.OrderBy(x => x).ToList() : new List<string>();

        /// <summary>Permissions granted directly to a player.</summary>
        public List<string> PlayerPermissions(ulong steamId) =>
            _snapshot.Data.PlayerPermissions.TryGetValue(steamId, out var s) ? s.OrderBy(x => x).ToList() : new List<string>();

        /// <summary>Players that are explicit members of a group.</summary>
        public List<ulong> GroupMembers(string group) =>
            _snapshot.Data.PlayerGroups.Where(kv => kv.Value.Contains(group)).Select(kv => kv.Key).OrderBy(x => x).ToList();

        /// <summary>Creates or updates a group. Throws when the parent is unknown or would create a cycle.</summary>
        public void SaveGroup(BRGroup group)
        {
            ValidateGroup(group.Name);
            if (group.Parent != null)
            {
                ValidateGroup(group.Parent);
            }
            Mutate(d =>
            {
                if (group.Parent != null)
                {
                    if (!d.Groups.ContainsKey(group.Parent))
                    {
                        throw new ArgumentException("Parent group '" + group.Parent + "' does not exist");
                    }
                    var cursor = group.Parent;
                    var guard = 0;
                    while (cursor != null)
                    {
                        if (cursor == group.Name || ++guard > 64)
                        {
                            throw new ArgumentException("Parent '" + group.Parent + "' would create an inheritance cycle");
                        }
                        cursor = d.Groups.TryGetValue(cursor, out var p) ? p.Parent : null;
                    }
                }
                d.Groups[group.Name] = group;
            }, s => s.SaveGroupAsync(group));
        }

        /// <summary>Deletes a group. Built-in groups cannot be deleted; child groups lose their parent.</summary>
        public void DeleteGroup(string group)
        {
            if (group == DefaultGroup || group == AdminGroup)
            {
                throw new ArgumentException("Built-in group '" + group + "' cannot be deleted");
            }
            var orphaned = new List<BRGroup>();
            Mutate(d =>
            {
                if (!d.Groups.Remove(group))
                {
                    throw new ArgumentException("Group '" + group + "' does not exist");
                }
                d.GroupPermissions.Remove(group);
                foreach (var members in d.PlayerGroups.Values)
                {
                    members.Remove(group);
                }
                foreach (var child in d.Groups.Values.Where(g => g.Parent == group).ToList())
                {
                    var updated = new BRGroup(child.Name, child.Title, child.Rank, null, child.ChatPrefix, child.ChatColor);
                    d.Groups[child.Name] = updated;
                    orphaned.Add(updated);
                }
            }, async s =>
            {
                await s.DeleteGroupAsync(group).ConfigureAwait(false);
                foreach (var g in orphaned)
                {
                    await s.SaveGroupAsync(g).ConfigureAwait(false);
                }
            });
        }

        /// <summary>Grants or revokes a group permission.</summary>
        public void SetGroupPermission(string group, string permission, bool granted)
        {
            ValidatePermission(permission);
            Mutate(d =>
            {
                if (!d.Groups.ContainsKey(group))
                {
                    throw new ArgumentException("Group '" + group + "' does not exist");
                }
                Toggle(d.GroupPermissions, group, permission, granted);
            }, s => s.SetGroupPermissionAsync(group, permission, granted));
        }

        /// <summary>Grants or revokes a player permission.</summary>
        public void SetPlayerPermission(ulong steamId, string permission, bool granted)
        {
            ValidatePermission(permission);
            Mutate(d => Toggle(d.PlayerPermissions, steamId, permission, granted), s => s.SetPlayerPermissionAsync(steamId, permission, granted));
        }

        /// <summary>Adds or removes a player's group membership.</summary>
        public void SetPlayerGroup(ulong steamId, string group, bool member)
        {
            if (group == DefaultGroup)
            {
                throw new ArgumentException("Every player is implicitly in the default group");
            }
            Mutate(d =>
            {
                if (!d.Groups.ContainsKey(group))
                {
                    throw new ArgumentException("Group '" + group + "' does not exist");
                }
                Toggle(d.PlayerGroups, steamId, group, member);
            }, s => s.SetPlayerGroupAsync(steamId, group, member));
        }

        /// <summary>Validates a permission name; throws <see cref="ArgumentException"/> when invalid.</summary>
        public static void ValidatePermission(string permission)
        {
            if (permission == null || permission.Length > 96 || !PermissionName.IsMatch(permission))
            {
                throw new ArgumentException("Invalid permission '" + permission + "'. Use lower-case dotted names, e.g. myplugin.use or myplugin.*");
            }
        }

        /// <summary>Validates a group name; throws <see cref="ArgumentException"/> when invalid.</summary>
        public static void ValidateGroup(string group)
        {
            if (group == null || !GroupName.IsMatch(group))
            {
                throw new ArgumentException("Invalid group name '" + group + "'. Use 1-32 of a-z 0-9 _ -");
            }
        }

        private void Mutate(Action<BRPermissionData> change, Func<IBRPermissionStore, Task> persist)
        {
            lock (_gate)
            {
                var next = _data.Clone();
                change(next);
                _data = next;
                _snapshot = new Snapshot(next);
            }
            Persist(persist);
        }

        private void Persist(Func<IBRPermissionStore, Task> persist)
        {
            var store = _store;
            if (store == null)
            {
                return;
            }
            Task.Run(async () =>
            {
                try
                {
                    await persist(store).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    BRLog.Error("Permissions", "Failed to persist permission change; it stays active in memory until restart", ex);
                }
            });
        }

        private static void Toggle<TKey>(Dictionary<TKey, HashSet<string>> map, TKey key, string value, bool add)
        {
            if (!map.TryGetValue(key, out var set))
            {
                if (!add)
                {
                    return;
                }
                set = new HashSet<string>(StringComparer.Ordinal);
                map[key] = set;
            }
            if (add)
            {
                set.Add(value);
            }
            else
            {
                set.Remove(value);
                if (set.Count == 0)
                {
                    map.Remove(key);
                }
            }
        }

        private static List<BRGroup> EnsureBuiltIns(BRPermissionData data)
        {
            var added = new List<BRGroup>();
            if (!data.Groups.ContainsKey(DefaultGroup))
            {
                var g = new BRGroup(DefaultGroup, "Default", 0, null);
                data.Groups[DefaultGroup] = g;
                added.Add(g);
            }
            if (!data.Groups.ContainsKey(AdminGroup))
            {
                var g = new BRGroup(AdminGroup, "Administrators", 100, DefaultGroup);
                data.Groups[AdminGroup] = g;
                added.Add(g);
            }
            return added;
        }

        private sealed class Snapshot
        {
            public Snapshot(BRPermissionData data)
            {
                Data = data;
                Effective = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                foreach (var g in data.Groups.Keys)
                {
                    var set = new HashSet<string>(StringComparer.Ordinal);
                    var cursor = g;
                    var guard = 0;
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    while (cursor != null && seen.Add(cursor) && ++guard <= 64)
                    {
                        if (data.GroupPermissions.TryGetValue(cursor, out var own))
                        {
                            set.UnionWith(own);
                        }
                        cursor = data.Groups.TryGetValue(cursor, out var grp) ? grp.Parent : null;
                    }
                    Effective[g] = set;
                }
            }

            public BRPermissionData Data { get; }

            public Dictionary<string, HashSet<string>> Effective { get; }

            public bool Check(ulong steamId, string permission)
            {
                if (Data.PlayerPermissions.TryGetValue(steamId, out var direct) && Matches(direct, permission))
                {
                    return true;
                }
                if (Data.PlayerGroups.TryGetValue(steamId, out var groups))
                {
                    foreach (var g in groups)
                    {
                        if (GroupCheck(g, permission))
                        {
                            return true;
                        }
                    }
                }
                return GroupCheck(DefaultGroup, permission);
            }

            public bool GroupCheck(string group, string permission) =>
                Effective.TryGetValue(group, out var set) && Matches(set, permission);

            private static bool Matches(HashSet<string> set, string permission)
            {
                if (set.Count == 0)
                {
                    return false;
                }
                if (set.Contains(permission) || set.Contains("*"))
                {
                    return true;
                }
                var dot = permission.LastIndexOf('.');
                while (dot > 0)
                {
                    if (set.Contains(permission.Substring(0, dot) + ".*"))
                    {
                        return true;
                    }
                    dot = permission.LastIndexOf('.', dot - 1);
                }
                return false;
            }
        }
    }
}
