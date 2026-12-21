using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BetterRusted.Json
{
    /// <summary>Ordered JSON object. Keys are case-sensitive.</summary>
    public sealed class JsonObject : IEnumerable<KeyValuePair<string, object?>>
    {
        private readonly List<string> _order = new List<string>();
        private readonly Dictionary<string, object?> _values = new Dictionary<string, object?>(StringComparer.Ordinal);

        /// <summary>Number of properties.</summary>
        public int Count => _order.Count;

        /// <summary>Property names in insertion order.</summary>
        public IReadOnlyList<string> Keys => _order;

        /// <summary>Gets or sets a property. Getting a missing property returns null.</summary>
        public object? this[string key]
        {
            get => _values.TryGetValue(key, out var v) ? v : null;
            set
            {
                if (!_values.ContainsKey(key))
                {
                    _order.Add(key);
                }
                _values[key] = value;
            }
        }

        /// <summary>True when the property exists.</summary>
        public bool ContainsKey(string key) => _values.ContainsKey(key);

        /// <summary>Removes a property.</summary>
        public bool Remove(string key)
        {
            if (!_values.Remove(key))
            {
                return false;
            }
            _order.Remove(key);
            return true;
        }

        /// <summary>Tries to read a property.</summary>
        public bool TryGetValue(string key, out object? value) => _values.TryGetValue(key, out value);

        /// <summary>Reads a string property or returns <paramref name="fallback"/>.</summary>
        public string? GetString(string key, string? fallback = null) => this[key] is string s ? s : fallback;

        /// <summary>Reads an integer property or returns <paramref name="fallback"/>.</summary>
        public long GetLong(string key, long fallback = 0)
        {
            switch (this[key])
            {
                case long l: return l;
                case double d when d >= long.MinValue && d <= long.MaxValue: return (long)d;
                case string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p): return p;
                default: return fallback;
            }
        }

        /// <summary>Reads an integer property or returns <paramref name="fallback"/>.</summary>
        public int GetInt(string key, int fallback = 0)
        {
            var l = GetLong(key, fallback);
            return l < int.MinValue || l > int.MaxValue ? fallback : (int)l;
        }

        /// <summary>Reads a numeric property or returns <paramref name="fallback"/>.</summary>
        public double GetDouble(string key, double fallback = 0)
        {
            switch (this[key])
            {
                case long l: return l;
                case double d: return d;
                default: return fallback;
            }
        }

        /// <summary>Reads a boolean property or returns <paramref name="fallback"/>.</summary>
        public bool GetBool(string key, bool fallback = false) => this[key] is bool b ? b : fallback;

        /// <summary>Reads a nested object property or returns null.</summary>
        public JsonObject? GetObject(string key) => this[key] as JsonObject;

        /// <summary>Reads an array property or returns null.</summary>
        public List<object?>? GetArray(string key) => this[key] as List<object?>;

        /// <inheritdoc />
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
        {
            foreach (var k in _order)
            {
                yield return new KeyValuePair<string, object?>(k, _values[k]);
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        /// <summary>Adds a property (collection initializer support).</summary>
        public void Add(string key, object? value) => this[key] = value;
    }

    /// <summary>Thrown when JSON text is malformed.</summary>
    public sealed class JsonParseException : Exception
    {
        /// <summary>Creates the exception.</summary>
        public JsonParseException(string message, int position) : base(message + " at position " + position)
        {
            Position = position;
        }

        /// <summary>Character offset of the error.</summary>
        public int Position { get; }
    }

    /// <summary>
    /// Dependency-free JSON reader and writer. Values map to: <see cref="JsonObject"/>, <see cref="List{T}"/> of object,
    /// string, long, double, bool and null. The reader accepts // and /* */ comments so config files can be documented inline.
    /// </summary>
    public static class BRJson
    {
        private const int MaxDepth = 128;

        /// <summary>Parses JSON text (comments allowed).</summary>
        public static object? Parse(string text)
        {
            if (text == null)
            {
                throw new ArgumentNullException(nameof(text));
            }
            var p = new Parser(text);
            p.SkipWhitespace();
            var value = p.ReadValue(0);
            p.SkipWhitespace();
            if (!p.AtEnd)
            {
                throw new JsonParseException("Unexpected trailing content", p.Position);
            }
            return value;
        }

        /// <summary>Parses JSON text whose root must be an object.</summary>
        public static JsonObject ParseObject(string text) =>
            Parse(text) as JsonObject ?? throw new JsonParseException("Root is not an object", 0);

        /// <summary>Serializes a value to JSON.</summary>
        public static string Serialize(object? value, bool indented = false)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, indented, 0, 0);
            return sb.ToString();
        }

        /// <summary>Escapes a string as a JSON string literal including quotes.</summary>
        public static string Quote(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            WriteString(sb, s);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object? value, bool indented, int level, int depth)
        {
            if (depth > MaxDepth)
            {
                throw new InvalidOperationException("JSON nesting too deep");
            }
            switch (value)
            {
                case null:
                    sb.Append("null");
                    break;
                case string s:
                    WriteString(sb, s);
                    break;
                case bool b:
                    sb.Append(b ? "true" : "false");
                    break;
                case double d:
                    sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case float f:
                    sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "null" : f.ToString("R", CultureInfo.InvariantCulture));
                    break;
                case decimal m:
                    sb.Append(m.ToString(CultureInfo.InvariantCulture));
                    break;
                case ulong ul:
                    // SteamIDs exceed 2^53; emit as string so JavaScript keeps precision.
                    if (ul > 9007199254740991UL)
                    {
                        WriteString(sb, ul.ToString(CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(ul.ToString(CultureInfo.InvariantCulture));
                    }
                    break;
                case long l:
                    if (l > 9007199254740991L || l < -9007199254740991L)
                    {
                        WriteString(sb, l.ToString(CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(l.ToString(CultureInfo.InvariantCulture));
                    }
                    break;
                case int or uint or short or ushort or byte or sbyte:
                    sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                    break;
                case DateTime dt:
                    WriteString(sb, (dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt.ToUniversalTime())
                        .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
                    break;
                case Enum e:
                    WriteString(sb, e.ToString());
                    break;
                case JsonObject obj:
                    WriteObject(sb, obj, indented, level, depth);
                    break;
                case IDictionary dict:
                    var tmp = new JsonObject();
                    foreach (DictionaryEntry de in dict)
                    {
                        tmp[Convert.ToString(de.Key, CultureInfo.InvariantCulture) ?? string.Empty] = de.Value;
                    }
                    WriteObject(sb, tmp, indented, level, depth);
                    break;
                case IEnumerable seq:
                    WriteArray(sb, seq, indented, level, depth);
                    break;
                case IJsonWritable w:
                    WriteValue(sb, w.ToJson(), indented, level, depth + 1);
                    break;
                default:
                    WriteString(sb, Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
                    break;
            }
        }

        private static void WriteObject(StringBuilder sb, JsonObject obj, bool indented, int level, int depth)
        {
            if (obj.Count == 0)
            {
                sb.Append("{}");
                return;
            }
            sb.Append('{');
            var first = true;
            foreach (var kv in obj)
            {
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                NewLine(sb, indented, level + 1);
                WriteString(sb, kv.Key);
                sb.Append(indented ? ": " : ":");
                WriteValue(sb, kv.Value, indented, level + 1, depth + 1);
            }
            NewLine(sb, indented, level);
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, IEnumerable seq, bool indented, int level, int depth)
        {
            sb.Append('[');
            var first = true;
            foreach (var item in seq)
            {
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                NewLine(sb, indented, level + 1);
                WriteValue(sb, item, indented, level + 1, depth + 1);
            }
            if (!first)
            {
                NewLine(sb, indented, level);
            }
            sb.Append(']');
        }

        private static void NewLine(StringBuilder sb, bool indented, int level)
        {
            if (!indented)
            {
                return;
            }
            sb.Append('\n');
            sb.Append(' ', level * 2);
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (var c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '<': sb.Append("\\u003c"); break;
                    case '>': sb.Append("\\u003e"); break;
                    case '&': sb.Append("\\u0026"); break;
                    case '\u2028': sb.Append("\\u2028"); break;
                    case '\u2029': sb.Append("\\u2029"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _s;
            private int _i;

            public Parser(string s)
            {
                _s = s;
            }

            public int Position => _i;

            public bool AtEnd => _i >= _s.Length;

            public void SkipWhitespace()
            {
                while (_i < _s.Length)
                {
                    var c = _s[_i];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\uFEFF')
                    {
                        _i++;
                    }
                    else if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '/')
                    {
                        while (_i < _s.Length && _s[_i] != '\n')
                        {
                            _i++;
                        }
                    }
                    else if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '*')
                    {
                        var end = _s.IndexOf("*/", _i + 2, StringComparison.Ordinal);
                        if (end < 0)
                        {
                            throw new JsonParseException("Unterminated comment", _i);
                        }
                        _i = end + 2;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            public object? ReadValue(int depth)
            {
                if (depth > MaxDepth)
                {
                    throw new JsonParseException("Nesting too deep", _i);
                }
                if (AtEnd)
                {
                    throw new JsonParseException("Unexpected end of input", _i);
                }
                var c = _s[_i];
                switch (c)
                {
                    case '{': return ReadObject(depth);
                    case '[': return ReadArray(depth);
                    case '"': return ReadString();
                    case 't': Expect("true"); return true;
                    case 'f': Expect("false"); return false;
                    case 'n': Expect("null"); return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                        {
                            return ReadNumber();
                        }
                        throw new JsonParseException("Unexpected character '" + c + "'", _i);
                }
            }

            private void Expect(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0)
                {
                    throw new JsonParseException("Expected '" + word + "'", _i);
                }
                _i += word.Length;
            }

            private JsonObject ReadObject(int depth)
            {
                var obj = new JsonObject();
                _i++;
                SkipWhitespace();
                if (!AtEnd && _s[_i] == '}')
                {
                    _i++;
                    return obj;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != '"')
                    {
                        throw new JsonParseException("Expected property name", _i);
                    }
                    var key = ReadString();
                    SkipWhitespace();
                    if (AtEnd || _s[_i] != ':')
                    {
                        throw new JsonParseException("Expected ':'", _i);
                    }
                    _i++;
                    SkipWhitespace();
                    obj[key] = ReadValue(depth + 1);
                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw new JsonParseException("Unterminated object", _i);
                    }
                    if (_s[_i] == ',')
                    {
                        _i++;
                        SkipWhitespace();
                        if (!AtEnd && _s[_i] == '}')
                        {
                            _i++;
                            return obj;
                        }
                        continue;
                    }
                    if (_s[_i] == '}')
                    {
                        _i++;
                        return obj;
                    }
                    throw new JsonParseException("Expected ',' or '}'", _i);
                }
            }

            private List<object?> ReadArray(int depth)
            {
                var list = new List<object?>();
                _i++;
                SkipWhitespace();
                if (!AtEnd && _s[_i] == ']')
                {
                    _i++;
                    return list;
                }
                while (true)
                {
                    SkipWhitespace();
                    list.Add(ReadValue(depth + 1));
                    SkipWhitespace();
                    if (AtEnd)
                    {
                        throw new JsonParseException("Unterminated array", _i);
                    }
                    if (_s[_i] == ',')
                    {
                        _i++;
                        SkipWhitespace();
                        if (!AtEnd && _s[_i] == ']')
                        {
                            _i++;
                            return list;
                        }
                        continue;
                    }
                    if (_s[_i] == ']')
                    {
                        _i++;
                        return list;
                    }
                    throw new JsonParseException("Expected ',' or ']'", _i);
                }
            }

            private string ReadString()
            {
                _i++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (AtEnd)
                    {
                        throw new JsonParseException("Unterminated string", _i);
                    }
                    var c = _s[_i++];
                    if (c == '"')
                    {
                        return sb.ToString();
                    }
                    if (c == '\\')
                    {
                        if (AtEnd)
                        {
                            throw new JsonParseException("Bad escape", _i);
                        }
                        var e = _s[_i++];
                        switch (e)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (_i + 4 > _s.Length ||
                                    !int.TryParse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                                {
                                    throw new JsonParseException("Bad unicode escape", _i);
                                }
                                sb.Append((char)code);
                                _i += 4;
                                break;
                            default:
                                throw new JsonParseException("Bad escape", _i);
                        }
                    }
                    else if (c < 0x20)
                    {
                        throw new JsonParseException("Control character in string", _i);
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
            }

            private object ReadNumber()
            {
                var start = _i;
                if (_s[_i] == '-')
                {
                    _i++;
                }
                var isFloat = false;
                while (_i < _s.Length)
                {
                    var c = _s[_i];
                    if (c >= '0' && c <= '9')
                    {
                        _i++;
                    }
                    else if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-')
                    {
                        isFloat = true;
                        _i++;
                    }
                    else
                    {
                        break;
                    }
                }
                var token = _s.Substring(start, _i - start);
                if (!isFloat && long.TryParse(token, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
                {
                    return l;
                }
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
                {
                    return d;
                }
                throw new JsonParseException("Bad number '" + token + "'", start);
            }
        }
    }

    /// <summary>Implemented by types that convert themselves into JSON values.</summary>
    public interface IJsonWritable
    {
        /// <summary>Returns a JSON value (JsonObject, list, string, number, bool or null).</summary>
        object? ToJson();
    }
}
