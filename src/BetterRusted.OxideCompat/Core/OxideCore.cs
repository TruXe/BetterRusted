using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BetterRusted.Compat.Oxide;
using BetterRusted.Logging;
using BetterRusted.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Oxide.Core.Configuration;
using Oxide.Core.Libraries;
using Oxide.Core.Plugins;

namespace Oxide.Core
{
    /// <summary>Oxide's static entry point.</summary>
    public static class Interface
    {
        /// <summary>The mod instance.</summary>
        public static OxideMod Oxide { get; } = new OxideMod();

        /// <summary>Same as <see cref="Oxide"/> (older plugins).</summary>
        public static OxideMod uMod => Oxide;

        /// <summary>Calls a hook on every Oxide plugin and on BetterRusted manifest hooks. Returns the first non-null result.</summary>
        public static object CallHook(string hook, params object[] args) => OxideRuntime.CallHookOnAll(hook, args ?? Array.Empty<object>());

        /// <summary>Same as <see cref="CallHook"/>.</summary>
        public static object Call(string hook, params object[] args) => CallHook(hook, args);

        /// <summary>Typed <see cref="Call"/>.</summary>
        public static T Call<T>(string hook, params object[] args) => OxideConvert.To<T>(CallHook(hook, args));

        /// <summary>Deprecated hooks are called like normal ones.</summary>
        public static object CallDeprecatedHook(string oldHook, string newHook, DateTime expireDate, params object[] args) => CallHook(oldHook, args);

        /// <summary>The mod instance.</summary>
        public static OxideMod GetMod() => Oxide;
    }

    /// <summary>Oxide's mod object: directories, libraries, logging.</summary>
    public sealed class OxideMod
    {
        private readonly Dictionary<Type, Library> _libraries = new Dictionary<Type, Library>();

        internal OxideMod()
        {
        }

        /// <summary>Server root (the folder with RustDedicated.exe).</summary>
        public string RootDirectory => Environment.CurrentDirectory;

        /// <summary>betterrusted/oxide.</summary>
        public string InstanceDirectory => OxidePaths.Root;

        /// <summary>Data files.</summary>
        public string DataDirectory => OxidePaths.Data;

        /// <summary>Plugin configs.</summary>
        public string ConfigDirectory => OxidePaths.Config;

        /// <summary>Plugin sources.</summary>
        public string PluginDirectory => OxidePaths.Plugins;

        /// <summary>Log files.</summary>
        public string LogDirectory => OxidePaths.Logs;

        /// <summary>Language files.</summary>
        public string LangDirectory => OxidePaths.Lang;

        /// <summary>Extensions (unused).</summary>
        public string ExtensionDirectory => OxidePaths.Root;

        /// <summary>Data file access.</summary>
        public DataFileSystem DataFileSystem { get; } = new DataFileSystem(OxidePaths.Data);

        /// <summary>Plugin manager.</summary>
        public PluginManager RootPluginManager { get; } = new PluginManager();

        /// <summary>Oxide version reported to plugins.</summary>
        public VersionNumber Version { get; } = new VersionNumber(2, 0, 6000);

        /// <summary>Seconds since the framework started.</summary>
        public float Now => (float)(DateTime.UtcNow - BetterRusted.BRServices.StartedAtUtc).TotalSeconds;

        /// <summary>True once the server accepts connections.</summary>
        public bool IsShuttingDown { get; internal set; }

        /// <summary>Returns a library instance.</summary>
        public T GetLibrary<T>(string name = null) where T : Library
        {
            lock (_libraries)
            {
                if (!_libraries.TryGetValue(typeof(T), out var lib))
                {
                    lib = (Library)Activator.CreateInstance(typeof(T), true);
                    _libraries[typeof(T)] = lib;
                }
                return (T)lib;
            }
        }

        /// <summary>Reloads an Oxide plugin by name (recompiles it).</summary>
        public bool ReloadPlugin(string name) => OxideRuntime.Request(name, true);

        /// <summary>Loads an Oxide plugin by name.</summary>
        public bool LoadPlugin(string name) => OxideRuntime.Request(name, true);

        /// <summary>Unloads an Oxide plugin by name.</summary>
        public bool UnloadPlugin(string name) => OxideRuntime.Request(name, false);

        /// <summary>Runs an action on the next frame on the main thread.</summary>
        public void NextTick(Action callback) => MainThread.Post(() =>
        {
            try
            {
                callback();
            }
            catch (Exception ex)
            {
                BRLog.Error("Oxide", "NextTick callback threw", ex);
            }
        });

        /// <summary>Same as <see cref="NextTick"/>.</summary>
        public void NextFrame(Action callback) => NextTick(callback);

        /// <summary>Calls a hook on every plugin.</summary>
        public object CallHook(string hook, params object[] args) => Interface.CallHook(hook, args);

        public void LogInfo(string format, params object[] args) => BRLog.Info("Oxide", Format(format, args));

        public void LogWarning(string format, params object[] args) => BRLog.Warning("Oxide", Format(format, args));

        public void LogError(string format, params object[] args) => BRLog.Error("Oxide", Format(format, args));

        public void LogDebug(string format, params object[] args) => BRLog.Debug("Oxide", Format(format, args));

        public void LogException(string message, Exception ex) => BRLog.Error("Oxide", message, ex);

        internal static string Format(string format, object[] args)
        {
            if (args == null || args.Length == 0)
            {
                return format ?? string.Empty;
            }
            try
            {
                return string.Format(format ?? string.Empty, args);
            }
            catch (FormatException)
            {
                return format + " " + string.Join(" ", args);
            }
        }
    }

    /// <summary>Semantic version as used by Oxide's [Info] attribute.</summary>
    public struct VersionNumber : IComparable<VersionNumber>
    {
        public int Major;
        public int Minor;
        public int Patch;

        public VersionNumber(int major, int minor, int patch)
        {
            Major = major;
            Minor = minor;
            Patch = patch;
        }

        /// <summary>Parses "1.2.3", "1.2" or "1".</summary>
        public static VersionNumber Parse(string text)
        {
            var parts = (text ?? "0").Split('.');
            int P(int i) => i < parts.Length && int.TryParse(new string(parts[i].TakeWhile(char.IsDigit).ToArray()), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
            return new VersionNumber(P(0), P(1), P(2));
        }

        public int CompareTo(VersionNumber other)
        {
            var c = Major.CompareTo(other.Major);
            if (c != 0)
            {
                return c;
            }
            c = Minor.CompareTo(other.Minor);
            return c != 0 ? c : Patch.CompareTo(other.Patch);
        }

        public static bool operator <(VersionNumber a, VersionNumber b) => a.CompareTo(b) < 0;

        public static bool operator >(VersionNumber a, VersionNumber b) => a.CompareTo(b) > 0;

        public static bool operator <=(VersionNumber a, VersionNumber b) => a.CompareTo(b) <= 0;

        public static bool operator >=(VersionNumber a, VersionNumber b) => a.CompareTo(b) >= 0;

        public static bool operator ==(VersionNumber a, VersionNumber b) => a.CompareTo(b) == 0;

        public static bool operator !=(VersionNumber a, VersionNumber b) => a.CompareTo(b) != 0;

        public override bool Equals(object obj) => obj is VersionNumber v && v == this;

        public override int GetHashCode() => (Major * 397 ^ Minor) * 397 ^ Patch;

        public override string ToString() => Major + "." + Minor + "." + Patch;
    }

    /// <summary>JSON data files under the data directory.</summary>
    public sealed class DataFileSystem
    {
        private readonly Dictionary<string, DynamicConfigFile> _files = new Dictionary<string, DynamicConfigFile>(StringComparer.OrdinalIgnoreCase);

        public DataFileSystem(string directory)
        {
            Directory = directory;
        }

        /// <summary>Data directory.</summary>
        public string Directory { get; }

        private string PathOf(string name)
        {
            name = (name ?? string.Empty).Replace('\\', '/').TrimStart('/');
            if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(0, name.Length - 5);
            }
            var full = Path.GetFullPath(Path.Combine(Directory, name + ".json"));
            var root = Path.GetFullPath(Directory);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Data file name escapes the data directory: " + name);
            }
            return full;
        }

        public bool ExistsDatafile(string name) => File.Exists(PathOf(name));

        public void DeleteDataFile(string name)
        {
            var path = PathOf(name);
            lock (_files)
            {
                _files.Remove(path);
            }
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }

        public DynamicConfigFile GetFile(string name)
        {
            var path = PathOf(name);
            lock (_files)
            {
                if (!_files.TryGetValue(path, out var f))
                {
                    f = new DynamicConfigFile(path);
                    _files[path] = f;
                }
                return f;
            }
        }

        public DynamicConfigFile GetDatafile(string name)
        {
            var f = GetFile(name);
            if (f.Exists())
            {
                f.Load();
            }
            else
            {
                f.Save();
            }
            return f;
        }

        public void SaveDatafile(string name) => GetFile(name).Save();

        public T ReadObject<T>(string name)
        {
            var f = GetFile(name);
            if (!f.Exists())
            {
                var created = Activator.CreateInstance<T>();
                f.WriteObject(created);
                return created;
            }
            return f.ReadObject<T>();
        }

        public void WriteObject<T>(string name, T obj, bool sync = false) => GetFile(name).WriteObject(obj, sync);

        public string[] GetFiles(string path = "", string searchPattern = "*")
        {
            var dir = Path.Combine(Directory, path ?? string.Empty);
            return System.IO.Directory.Exists(dir) ? System.IO.Directory.GetFiles(dir, searchPattern) : Array.Empty<string>();
        }

        public void ForEachObject<T>(string name, Action<T> callback)
        {
            var dir = Path.Combine(Directory, name ?? string.Empty);
            if (!System.IO.Directory.Exists(dir))
            {
                return;
            }
            foreach (var f in System.IO.Directory.GetFiles(dir, "*.json"))
            {
                callback(new DynamicConfigFile(f).ReadObject<T>());
            }
        }
    }

    /// <summary>Value conversion used by typed Call&lt;T&gt; and config Get&lt;T&gt;.</summary>
    internal static class OxideConvert
    {
        public static T To<T>(object value)
        {
            if (value == null)
            {
                return default;
            }
            if (value is T t)
            {
                return t;
            }
            try
            {
                if (value is IConvertible && typeof(IConvertible).IsAssignableFrom(Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T)))
                {
                    return (T)Convert.ChangeType(value, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T), CultureInfo.InvariantCulture);
                }
                return JToken.FromObject(value).ToObject<T>();
            }
            catch (Exception)
            {
                return default;
            }
        }
    }
}

namespace Oxide.Core.Configuration
{
    /// <summary>A JSON file read as nested dictionaries and lists, or as a typed object.</summary>
    public class DynamicConfigFile : IEnumerable<KeyValuePair<string, object>>
    {
        private Dictionary<string, object> _keyvalues = new Dictionary<string, object>();

        public DynamicConfigFile(string filename)
        {
            Filename = filename;
            Settings = new JsonSerializerSettings();
        }

        /// <summary>Full path of the file.</summary>
        public string Filename { get; private set; }

        /// <summary>Serializer settings for ReadObject/WriteObject.</summary>
        public JsonSerializerSettings Settings { get; set; }

        public object this[string key]
        {
            get => _keyvalues.TryGetValue(key, out var v) ? v : null;
            set => _keyvalues[key] = value;
        }

        public object this[string keyLevel1, string keyLevel2]
        {
            get => Get(keyLevel1, keyLevel2);
            set => Set(keyLevel1, keyLevel2, value);
        }

        public object this[string keyLevel1, string keyLevel2, string keyLevel3]
        {
            get => Get(keyLevel1, keyLevel2, keyLevel3);
            set => Set(keyLevel1, keyLevel2, keyLevel3, value);
        }

        public bool Exists(string filename = null) => File.Exists(filename ?? Filename);

        public void Load(string filename = null)
        {
            var path = filename ?? Filename;
            var text = File.ReadAllText(path);
            _keyvalues = Normalize(JToken.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text)) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        public void Save(string filename = null)
        {
            var path = filename ?? Filename;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonConvert.SerializeObject(_keyvalues, Formatting.Indented, Settings));
        }

        public T ReadObject<T>(string filename = null)
        {
            var path = filename ?? Filename;
            if (!File.Exists(path))
            {
                var created = Activator.CreateInstance<T>();
                WriteObject(created, false, path);
                return created;
            }
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(path), Settings);
        }

        public void WriteObject<T>(T config, bool sync = false, string filename = null)
        {
            var path = filename ?? Filename;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var json = JsonConvert.SerializeObject(config, Formatting.Indented, Settings);
            File.WriteAllText(path, json);
            if (sync)
            {
                _keyvalues = Normalize(JToken.Parse(json)) as Dictionary<string, object> ?? new Dictionary<string, object>();
            }
        }

        public void Clear() => _keyvalues.Clear();

        public void Remove(string key) => _keyvalues.Remove(key);

        public object Get(params string[] path)
        {
            if (path == null || path.Length == 0)
            {
                return null;
            }
            object current = _keyvalues;
            foreach (var key in path)
            {
                if (!(current is Dictionary<string, object> d) || !d.TryGetValue(key, out current))
                {
                    return null;
                }
            }
            return current;
        }

        public T Get<T>(params string[] path) => ConvertValue<T>(Get(path));

        public void Set(params object[] pathAndTrailingValue)
        {
            if (pathAndTrailingValue == null || pathAndTrailingValue.Length < 2)
            {
                throw new ArgumentException("Set needs at least a key and a value");
            }
            var d = _keyvalues;
            for (var i = 0; i < pathAndTrailingValue.Length - 2; i++)
            {
                var key = Convert.ToString(pathAndTrailingValue[i], CultureInfo.InvariantCulture);
                if (!d.TryGetValue(key, out var next) || !(next is Dictionary<string, object> nd))
                {
                    nd = new Dictionary<string, object>();
                    d[key] = nd;
                }
                d = nd;
            }
            d[Convert.ToString(pathAndTrailingValue[pathAndTrailingValue.Length - 2], CultureInfo.InvariantCulture)] =
                pathAndTrailingValue[pathAndTrailingValue.Length - 1];
        }

        public T ConvertValue<T>(object value) => OxideConvert.To<T>(value);

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator() => _keyvalues.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>JSON to Dictionary/List/primitive like Oxide's KeyValuesConverter (integers fitting in int become int).</summary>
        internal static object Normalize(JToken token)
        {
            switch (token.Type)
            {
                case JTokenType.Object:
                    var d = new Dictionary<string, object>();
                    foreach (var p in ((JObject)token).Properties())
                    {
                        d[p.Name] = Normalize(p.Value);
                    }
                    return d;
                case JTokenType.Array:
                    return ((JArray)token).Select(Normalize).ToList();
                case JTokenType.Integer:
                    var l = token.Value<long>();
                    return l >= int.MinValue && l <= int.MaxValue ? (object)(int)l : l;
                case JTokenType.Float:
                    return token.Value<double>();
                case JTokenType.Boolean:
                    return token.Value<bool>();
                case JTokenType.Null:
                case JTokenType.Undefined:
                    return null;
                default:
                    return token.Value<string>();
            }
        }
    }
}
