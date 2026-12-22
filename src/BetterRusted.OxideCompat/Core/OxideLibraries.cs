using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BetterRusted;
using BetterRusted.Compat.Oxide;
using BetterRusted.Logging;
using BetterRusted.Permissions;
using BetterRusted.Threading;
using BetterRusted.Timers;
using Newtonsoft.Json;
using Oxide.Core.Plugins;

namespace Oxide.Core.Libraries
{
    /// <summary>Base of Oxide libraries.</summary>
    public abstract class Library
    {
    }

    /// <summary>Oxide permissions on top of BetterRusted's permission service (shared with the admin panel).</summary>
    public sealed class Permission : Library
    {
        private static BRPermissionService Svc => BRServices.Permissions;

        private static string Norm(string perm) => (perm ?? string.Empty).ToLowerInvariant();

        private static bool TryId(string id, out ulong steamId) => ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out steamId);

        public bool IsLoaded => true;

        public void RegisterPermission(string name, Plugin owner)
        {
            var perm = Norm(name);
            try
            {
                Svc.Register(OxideRuntime.OwnerOf(owner), perm);
            }
            catch (ArgumentException ex)
            {
                BRLog.Warning(owner?.Name ?? "Oxide", ex.Message);
            }
        }

        public bool PermissionExists(string name, Plugin owner = null) => Svc.RegisteredPermissions().ContainsKey(Norm(name));

        public string[] GetPermissions() => Svc.RegisteredPermissions().Keys.ToArray();

        public bool UserIdValid(string id) => TryId(id, out _);

        public bool UserExists(string id) => TryId(id, out _);

        public bool UserHasPermission(string id, string perm) => TryId(id, out var s) && Svc.HasPermission(s, Norm(perm));

        public bool GroupHasPermission(string group, string perm) => Svc.GroupHasPermission(Norm(group), Norm(perm));

        public bool GroupsHavePermission(IEnumerable<string> groups, string perm) => groups != null && groups.Any(g => GroupHasPermission(g, perm));

        /// <summary>Permissions are saved immediately; kept for compatibility.</summary>
        public void SaveData()
        {
        }

        /// <summary>Names come from the game; kept for compatibility.</summary>
        public void UpdateNickname(string id, string nickname)
        {
        }

        public bool UserHasGroup(string id, string group) => TryId(id, out var s) && Svc.PlayerGroups(s).Contains(Norm(group));

        public bool GroupExists(string group) => Svc.Groups().Any(g => g.Name == Norm(group));

        public string[] GetGroups() => Svc.Groups().Select(g => g.Name).ToArray();

        public string[] GetUserGroups(string id) => TryId(id, out var s) ? Svc.PlayerGroups(s).ToArray() : Array.Empty<string>();

        public string[] GetUserPermissions(string id) => TryId(id, out var s) ? Svc.PlayerPermissions(s).ToArray() : Array.Empty<string>();

        public string[] GetGroupPermissions(string name, bool parents = false) =>
            (parents ? Svc.EffectiveGroupPermissions(Norm(name)) : Svc.GroupPermissions(Norm(name))).ToArray();

        public string[] GetUsersInGroup(string group) => Svc.GroupMembers(Norm(group)).Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray();

        public string[] GetPermissionUsers(string perm) => Array.Empty<string>();

        public string[] GetPermissionGroups(string perm) => GetGroups().Where(g => GroupHasPermission(g, perm)).ToArray();

        public string GetGroupTitle(string group) => Svc.Groups().FirstOrDefault(g => g.Name == Norm(group))?.Title ?? string.Empty;

        public int GetGroupRank(string group) => Svc.Groups().FirstOrDefault(g => g.Name == Norm(group))?.Rank ?? 0;

        public string GetGroupParent(string group) => Svc.Groups().FirstOrDefault(g => g.Name == Norm(group))?.Parent ?? string.Empty;

        public void GrantUserPermission(string id, string perm, Plugin owner)
        {
            if (TryId(id, out var s))
            {
                Svc.SetPlayerPermission(s, Norm(perm), true);
            }
        }

        public void RevokeUserPermission(string id, string perm)
        {
            if (TryId(id, out var s))
            {
                Svc.SetPlayerPermission(s, Norm(perm), false);
            }
        }

        public void GrantGroupPermission(string name, string perm, Plugin owner) => Svc.SetGroupPermission(Norm(name), Norm(perm), true);

        public void RevokeGroupPermission(string name, string perm) => Svc.SetGroupPermission(Norm(name), Norm(perm), false);

        public void AddUserGroup(string id, string name)
        {
            if (TryId(id, out var s))
            {
                Svc.SetPlayerGroup(s, Norm(name), true);
            }
        }

        public void RemoveUserGroup(string id, string name)
        {
            if (TryId(id, out var s))
            {
                Svc.SetPlayerGroup(s, Norm(name), false);
            }
        }

        public bool CreateGroup(string group, string title, int rank)
        {
            if (GroupExists(group))
            {
                return false;
            }
            Svc.SaveGroup(new BRGroup(Norm(group), title ?? group, rank, null));
            return true;
        }

        public void RemoveGroup(string group) => Svc.DeleteGroup(Norm(group));

        public bool SetGroupTitle(string group, string title)
        {
            var g = Svc.Groups().FirstOrDefault(x => x.Name == Norm(group));
            if (g == null)
            {
                return false;
            }
            Svc.SaveGroup(new BRGroup(g.Name, title, g.Rank, g.Parent, g.ChatPrefix, g.ChatColor));
            return true;
        }

        public bool SetGroupRank(string group, int rank)
        {
            var g = Svc.Groups().FirstOrDefault(x => x.Name == Norm(group));
            if (g == null)
            {
                return false;
            }
            Svc.SaveGroup(new BRGroup(g.Name, g.Title, rank, g.Parent, g.ChatPrefix, g.ChatColor));
            return true;
        }

        public bool SetGroupParent(string group, string parent)
        {
            var g = Svc.Groups().FirstOrDefault(x => x.Name == Norm(group));
            if (g == null)
            {
                return false;
            }
            Svc.SaveGroup(new BRGroup(g.Name, g.Title, g.Rank, string.IsNullOrEmpty(parent) ? null : Norm(parent), g.ChatPrefix, g.ChatColor));
            return true;
        }
    }

    /// <summary>Localized messages in betterrusted/oxide/lang/&lt;lang&gt;/&lt;Plugin&gt;.json.</summary>
    public sealed class Lang : Library
    {
        private readonly Dictionary<string, Dictionary<string, string>> _cache = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _userLanguages;

        private string DataFile => Path.Combine(OxidePaths.Data, "oxide.lang.json");

        private Dictionary<string, string> UserLanguages
        {
            get
            {
                if (_userLanguages != null)
                {
                    return _userLanguages;
                }
                try
                {
                    _userLanguages = File.Exists(DataFile)
                        ? JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(DataFile)) ?? new Dictionary<string, string>()
                        : new Dictionary<string, string>();
                }
                catch (Exception)
                {
                    _userLanguages = new Dictionary<string, string>();
                }
                return _userLanguages;
            }
        }

        /// <summary>Server default language.</summary>
        public string ServerLanguage { get; set; } = "en";

        private static string FileOf(string lang, string plugin) => Path.Combine(OxidePaths.Lang, lang, plugin + ".json");

        /// <summary>Writes the messages for a language; keys already in the file keep their (possibly translated) text.</summary>
        public void RegisterMessages(Dictionary<string, string> messages, Plugin plugin, string lang = "en")
        {
            if (messages == null || plugin == null)
            {
                return;
            }
            lang = string.IsNullOrEmpty(lang) ? "en" : lang;
            var file = FileOf(lang, plugin.Name);
            Dictionary<string, string> existing;
            try
            {
                existing = File.Exists(file) ? JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(file)) ?? new Dictionary<string, string>() : new Dictionary<string, string>();
            }
            catch (Exception)
            {
                existing = new Dictionary<string, string>();
            }
            var changed = !File.Exists(file);
            foreach (var kv in messages)
            {
                if (!existing.ContainsKey(kv.Key))
                {
                    existing[kv.Key] = kv.Value;
                    changed = true;
                }
            }
            if (changed)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, JsonConvert.SerializeObject(existing, Formatting.Indented));
            }
            lock (_cache)
            {
                _cache[lang + "/" + plugin.Name] = existing;
            }
        }

        public string GetMessage(string key, Plugin plugin, string userId = null)
        {
            if (key == null || plugin == null)
            {
                return key;
            }
            var lang = GetLanguage(userId);
            return Lookup(lang, plugin.Name, key) ?? Lookup(ServerLanguage, plugin.Name, key) ?? Lookup("en", plugin.Name, key) ?? key;
        }

        public Dictionary<string, string> GetMessages(string lang, Plugin plugin) => Load(lang, plugin.Name) ?? new Dictionary<string, string>();

        public string GetLanguage(string userId = null)
        {
            if (!string.IsNullOrEmpty(userId) && UserLanguages.TryGetValue(userId, out var l))
            {
                return l;
            }
            return ServerLanguage;
        }

        public string[] GetLanguages(Plugin plugin = null) =>
            Directory.Exists(OxidePaths.Lang) ? Directory.GetDirectories(OxidePaths.Lang).Select(Path.GetFileName).ToArray() : new[] { "en" };

        public void SetLanguage(string lang, string userId)
        {
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(lang))
            {
                return;
            }
            UserLanguages[userId] = lang;
            Directory.CreateDirectory(OxidePaths.Data);
            File.WriteAllText(DataFile, JsonConvert.SerializeObject(UserLanguages, Formatting.Indented));
        }

        public void SetServerLanguage(string lang) => ServerLanguage = lang;

        public string GetServerLanguage() => ServerLanguage;

        private string Lookup(string lang, string plugin, string key)
        {
            var d = Load(lang, plugin);
            return d != null && d.TryGetValue(key, out var v) ? v : null;
        }

        private Dictionary<string, string> Load(string lang, string plugin)
        {
            var k = lang + "/" + plugin;
            lock (_cache)
            {
                if (_cache.TryGetValue(k, out var d))
                {
                    return d;
                }
            }
            var file = FileOf(lang, plugin);
            Dictionary<string, string> loaded = null;
            if (File.Exists(file))
            {
                try
                {
                    loaded = JsonConvert.DeserializeObject<Dictionary<string, string>>(File.ReadAllText(file));
                }
                catch (Exception ex)
                {
                    BRLog.Warning("Oxide", "Language file " + file + " is invalid: " + ex.Message);
                }
            }
            lock (_cache)
            {
                _cache[k] = loaded;
            }
            return loaded;
        }

        internal void Forget(string plugin)
        {
            lock (_cache)
            {
                foreach (var k in _cache.Keys.Where(k => k.EndsWith("/" + plugin, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    _cache.Remove(k);
                }
            }
        }
    }

    /// <summary>HTTP methods for <see cref="WebRequests"/>.</summary>
    public enum RequestMethod
    {
        DELETE,
        GET,
        PATCH,
        POST,
        PUT
    }

    /// <summary>Asynchronous HTTP requests; callbacks run on the main thread while the owner is loaded.</summary>
    public sealed class WebRequests : Library
    {
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        public void Enqueue(string url, string body, Action<int, string> callback, Plugin owner, RequestMethod method = RequestMethod.GET,
            Dictionary<string, string> headers = null, float timeout = 0f)
        {
            Send(url, body, callback, owner, method, headers, timeout);
        }

        public void EnqueueGet(string url, Action<int, string> callback, Plugin owner, Dictionary<string, string> headers = null, float timeout = 0f) =>
            Send(url, null, callback, owner, RequestMethod.GET, headers, timeout);

        public void EnqueuePost(string url, string body, Action<int, string> callback, Plugin owner, Dictionary<string, string> headers = null, float timeout = 0f) =>
            Send(url, body, callback, owner, RequestMethod.POST, headers, timeout);

        public void EnqueuePut(string url, string body, Action<int, string> callback, Plugin owner, Dictionary<string, string> headers = null, float timeout = 0f) =>
            Send(url, body, callback, owner, RequestMethod.PUT, headers, timeout);

        private static void Send(string url, string body, Action<int, string> callback, Plugin owner, RequestMethod method, Dictionary<string, string> headers, float timeout)
        {
            var host = owner?.Host;
            Task.Run(async () =>
            {
                int code;
                string text;
                try
                {
                    using var req = new HttpRequestMessage(new HttpMethod(method.ToString()), url);
                    string contentType = null;
                    if (headers != null)
                    {
                        foreach (var h in headers)
                        {
                            if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                            {
                                contentType = h.Value;
                            }
                            else
                            {
                                req.Headers.TryAddWithoutValidation(h.Key, h.Value);
                            }
                        }
                    }
                    if (body != null && method != RequestMethod.GET)
                    {
                        req.Content = new StringContent(body, Encoding.UTF8);
                        req.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType ?? "application/x-www-form-urlencoded");
                    }
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout > 0 ? timeout : 30));
                    using var resp = await Client.SendAsync(req, cts.Token).ConfigureAwait(false);
                    code = (int)resp.StatusCode;
                    text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    code = 0;
                    text = ex.Message;
                }
                MainThread.Post(() =>
                {
                    if (host != null && !host.IsActive)
                    {
                        return;
                    }
                    try
                    {
                        callback?.Invoke(code, text);
                    }
                    catch (Exception ex)
                    {
                        BRLog.Error(owner?.Name ?? "Oxide", "Web request callback threw", ex);
                    }
                });
            });
        }
    }
}

namespace Oxide.Plugins
{
    using Oxide.Core.Plugins;

    /// <summary>An Oxide timer.</summary>
    public sealed class Timer
    {
        private readonly PluginTimers _owner;
        private BRTimer _inner;

        internal Timer(PluginTimers owner, float delay, int repetitions, Action callback)
        {
            _owner = owner;
            Delay = delay;
            Repetitions = repetitions;
            Callback = callback;
            Start();
        }

        public float Delay { get; private set; }

        /// <summary>Remaining repetitions; 0 repeats forever.</summary>
        public int Repetitions { get; private set; }

        public Action Callback { get; }

        public bool Destroyed { get; private set; }

        public Plugin Owner => _owner.Plugin;

        private void Start()
        {
            var ctx = OxideRuntime.OwnerOf(_owner.Plugin);
            var repeat = Repetitions != 1;
            Action run = () =>
            {
                if (Destroyed)
                {
                    return;
                }
                if (Repetitions > 0)
                {
                    Repetitions--;
                    if (Repetitions == 0)
                    {
                        Destroyed = true;
                    }
                }
                try
                {
                    Callback();
                }
                catch (Exception ex)
                {
                    BRLog.Error(_owner.Plugin?.Name ?? "Oxide", "Timer callback threw", ex);
                }
            };
            _inner = repeat ? BRServices.Timers.Every(ctx, Math.Max(0.001, Delay), run, Math.Max(0, Repetitions)) : BRServices.Timers.Once(ctx, Math.Max(0, Delay), run);
        }

        public void Destroy()
        {
            Destroyed = true;
            _inner?.Destroy();
        }

        public void DestroyToPool() => Destroy();

        /// <summary>Restarts the timer, optionally with a new delay and repetition count.</summary>
        public void Reset(float delay = -1f, int repetitions = 1)
        {
            _inner?.Destroy();
            if (delay >= 0)
            {
                Delay = delay;
            }
            Repetitions = repetitions;
            Destroyed = false;
            Start();
        }
    }

    /// <summary>The <c>timer</c> field of a plugin.</summary>
    public sealed class PluginTimers
    {
        internal PluginTimers(Plugin plugin)
        {
            Plugin = plugin;
        }

        internal Plugin Plugin { get; }

        public Timer Once(float seconds, Action callback) => new Timer(this, seconds, 1, callback);

        public Timer In(float seconds, Action callback) => Once(seconds, callback);

        public Timer Repeat(float interval, int repeats, Action callback) => new Timer(this, interval, repeats, callback);

        public Timer Every(float interval, Action callback) => new Timer(this, interval, 0, callback);

        public Timer NextFrame(Action callback) => new Timer(this, 0f, 1, callback);

        public void Destroy(ref Timer timer)
        {
            timer?.Destroy();
            timer = null;
        }
    }
}
