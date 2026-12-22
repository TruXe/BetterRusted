using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using BetterRusted.Compat.Oxide;
using Oxide.Core.Libraries.Covalence;

namespace Oxide.Core
{
    /// <summary>Oxide's extension methods used by plugins.</summary>
    public static class ExtensionMethods
    {
        /// <summary>True for a 64-bit SteamID (not an NPC or bot id).</summary>
        public static bool IsSteamId(this ulong id) => id > 76561197960265728UL;

        /// <summary>True for a string holding a 64-bit SteamID.</summary>
        public static bool IsSteamId(this string id) => ulong.TryParse(id, out var u) && u.IsSteamId();

        /// <summary>Last element of an array, or default.</summary>
        public static T LastElement<T>(this T[] array) => array == null || array.Length == 0 ? default : array[array.Length - 1];

        /// <summary>True when the array holds the value (Oxide's array helper, works without System.Linq).</summary>
        public static bool Contains<T>(this T[] array, T value) => array != null && Array.IndexOf(array, value) >= 0;

        /// <summary>Escapes braces so the text is safe as a string.Format format.</summary>
        public static string Sanitize(this string text) => text?.Replace("{", "{{").Replace("}", "}}");

        /// <summary>"hello world" to "Hello World".</summary>
        public static string TitleCase(this string text) =>
            text == null ? null : System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(text.Contains("_") ? text.Replace('_', ' ') : text);

        /// <summary>"hELLO world" to "Hello world".</summary>
        public static string SentenceCase(this string text) =>
            string.IsNullOrEmpty(text) ? text : char.ToUpperInvariant(text[0]) + text.Substring(1).ToLowerInvariant();

        /// <summary>Same as <see cref="TitleCase"/>.</summary>
        public static string Titleize(this string text) => TitleCase(text);

        /// <summary>File name of a path without extension.</summary>
        public static string Basename(this string text, string extension = null) => Utility.GetFileNameWithoutExtension(text);

        /// <summary>Removes rich text tags.</summary>
        public static string StripTags(this string text) => Oxide.Core.Libraries.Covalence.Formatter.ToPlaintext(text);

        /// <summary>True for null or "".</summary>
        public static bool IsNullOrEmpty(this string value) => string.IsNullOrEmpty(value);

        /// <summary>"a, b and c".</summary>
        public static string ToSentence<T>(this IEnumerable<T> items)
        {
            var list = items?.Select(i => i?.ToString() ?? string.Empty).ToList() ?? new List<string>();
            return list.Count switch
            {
                0 => string.Empty,
                1 => list[0],
                _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[list.Count - 1]
            };
        }

        /// <summary>Splits a command line into words, keeping quoted parts together.</summary>
        public static string[] ToArgs(this string text) => BetterRusted.Commands.BRCommandRegistry.Tokenize(text ?? string.Empty).ToArray();
    }

    /// <summary>Oxide's general helpers.</summary>
    public static class Utility
    {
        /// <summary>File name without folder and extension, e.g. "assets/prefabs/x/box.prefab" gives "box".</summary>
        public static string GetFileNameWithoutExtension(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value;
            }
            var slash = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\'));
            var name = slash >= 0 ? value.Substring(slash + 1) : value;
            var dot = name.LastIndexOf('.');
            return dot > 0 ? name.Substring(0, dot) : name;
        }

        /// <summary>Removes rich text tags.</summary>
        public static string CleanPath(string path) => path?.Replace('\\', '/');

        /// <summary>Converts a value to an integer type, returning default on failure.</summary>
        public static T ConvertFromJson<T>(string json) => Newtonsoft.Json.JsonConvert.DeserializeObject<T>(json);

        /// <summary>Serializes a value to JSON.</summary>
        public static string ConvertToJson(object value, bool indented = false) =>
            Newtonsoft.Json.JsonConvert.SerializeObject(value, indented ? Newtonsoft.Json.Formatting.Indented : Newtonsoft.Json.Formatting.None);

        public static void LogInfo(string format, params object[] args) => Interface.Oxide.LogInfo(format, args);

        public static void LogWarning(string format, params object[] args) => Interface.Oxide.LogWarning(format, args);

        public static void LogError(string format, params object[] args) => Interface.Oxide.LogError(format, args);
    }

    /// <summary>Oxide's random numbers (thread-safe).</summary>
    public static class Random
    {
        private static readonly System.Random Shared = new System.Random();

        private static T Locked<T>(Func<System.Random, T> f)
        {
            lock (Shared)
            {
                return f(Shared);
            }
        }

        public static int Range(int min, int max) => Locked(r => r.Next(min, max));

        public static int Range(int max) => Locked(r => r.Next(max));

        public static double Range(double min, double max) => Locked(r => min + r.NextDouble() * (max - min));

        public static float Range(float min, float max) => Locked(r => (float)(min + r.NextDouble() * (max - min)));

        public static double NextDouble() => Locked(r => r.NextDouble());
    }
}

namespace Oxide.Core.Libraries.Covalence
{
    /// <summary>Converts covalence formatting ([b], [#color]) to plain text or Unity rich text.</summary>
    public static class Formatter
    {
        private static readonly Regex Covalence = new Regex(@"\[(/?)(b|i|\+\d+|#[0-9a-fA-F]{6}(?:[0-9a-fA-F]{2})?|[a-z]+)\]", RegexOptions.Compiled);
        private static readonly Regex Unity = new Regex(@"</?(b|i|size|color)(=[^>]*)?>", RegexOptions.Compiled);

        public static string ToPlaintext(string text) => text == null ? null : Unity.Replace(Covalence.Replace(text, string.Empty), string.Empty);

        public static string ToUnity(string text) =>
            text == null
                ? null
                : Covalence.Replace(text, m =>
                {
                    var close = m.Groups[1].Value == "/";
                    var tag = m.Groups[2].Value;
                    if (tag == "b" || tag == "i")
                    {
                        return close ? "</" + tag + ">" : "<" + tag + ">";
                    }
                    if (tag.StartsWith("+", StringComparison.Ordinal))
                    {
                        return close ? "</size>" : "<size=" + tag.Substring(1) + ">";
                    }
                    if (close)
                    {
                        return tag.StartsWith("#", StringComparison.Ordinal) || tag.Length > 1 ? "</color>" : string.Empty;
                    }
                    return "<color=" + tag + ">";
                });

        public static string ToRoKAnd7DTD(string text) => ToPlaintext(text);

        public static string ToTerraria(string text) => ToPlaintext(text);
    }
}

namespace Oxide.Game.Rust.Libraries.Covalence
{
    /// <summary>The server console as a covalence player (name used by Oxide's Rust extension).</summary>
    public class RustConsolePlayer : ServerConsolePlayer
    {
        public RustConsolePlayer()
            : base(null)
        {
        }

        internal RustConsolePlayer(Action<string> reply)
            : base(reply)
        {
        }
    }
}

namespace Oxide.Game.Rust
{
    /// <summary>Oxide's Rust core plugin; plugins use its static player lookups.</summary>
    public static class RustCore
    {
        public static BasePlayer FindPlayer(string nameOrIdOrIp) => BasePlayer.FindAwakeOrSleeping(nameOrIdOrIp);

        public static BasePlayer FindPlayerById(ulong id) => BasePlayer.FindByID(id) ?? BasePlayer.FindSleeping(id);

        public static BasePlayer FindPlayerByIdString(string id) => ulong.TryParse(id, out var u) ? FindPlayerById(u) : null;

        public static BasePlayer FindPlayerByName(string name) => BasePlayer.FindAwakeOrSleeping(name);
    }
}

namespace Oxide.Plugins
{
    using Oxide.Core.Libraries.Covalence;

    /// <summary>Dictionary whose indexer returns default for missing keys (Oxide's Hash).</summary>
    public class Hash<TKey, TValue> : IDictionary<TKey, TValue>
    {
        private readonly Dictionary<TKey, TValue> _dictionary;

        public Hash()
        {
            _dictionary = new Dictionary<TKey, TValue>();
        }

        public Hash(IEqualityComparer<TKey> comparer)
        {
            _dictionary = new Dictionary<TKey, TValue>(comparer);
        }

        public TValue this[TKey key]
        {
            get => _dictionary.TryGetValue(key, out var v) ? v : default;
            set
            {
                if (value == null)
                {
                    _dictionary.Remove(key);
                }
                else
                {
                    _dictionary[key] = value;
                }
            }
        }

        public ICollection<TKey> Keys => _dictionary.Keys;

        public ICollection<TValue> Values => _dictionary.Values;

        public int Count => _dictionary.Count;

        public bool IsReadOnly => false;

        public void Add(TKey key, TValue value) => _dictionary.Add(key, value);

        public void Add(KeyValuePair<TKey, TValue> item) => _dictionary.Add(item.Key, item.Value);

        public void Clear() => _dictionary.Clear();

        public bool Contains(KeyValuePair<TKey, TValue> item) => ((ICollection<KeyValuePair<TKey, TValue>>)_dictionary).Contains(item);

        public bool ContainsKey(TKey key) => _dictionary.ContainsKey(key);

        public void CopyTo(KeyValuePair<TKey, TValue>[] array, int index) => ((ICollection<KeyValuePair<TKey, TValue>>)_dictionary).CopyTo(array, index);

        public IEnumerator<KeyValuePair<TKey, TValue>> GetEnumerator() => _dictionary.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public bool Remove(TKey key) => _dictionary.Remove(key);

        public bool Remove(KeyValuePair<TKey, TValue> item) => ((ICollection<KeyValuePair<TKey, TValue>>)_dictionary).Remove(item);

        public bool TryGetValue(TKey key, out TValue value) => _dictionary.TryGetValue(key, out value);
    }

    /// <summary>The covalence player Oxide attaches to every BasePlayer (<c>player.IPlayer</c>).</summary>
    public static class BasePlayerCovalenceExtensions
    {
        extension(BasePlayer player)
        {
            public IPlayer IPlayer => OxideRuntime.Wrap(player);
        }
    }
}
