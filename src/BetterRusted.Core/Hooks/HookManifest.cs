using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BetterRusted.Json;

namespace BetterRusted.Hooks
{
    /// <summary>Where the generic patch runs relative to the game method.</summary>
    public enum HookPlacement
    {
        /// <summary>Before the method body. May cancel it or replace its result.</summary>
        Prefix,

        /// <summary>After the method body. Notification only.</summary>
        Postfix
    }

    /// <summary>What a non-null subscriber result does.</summary>
    public enum HookReturn
    {
        /// <summary>Results are ignored (notification hook).</summary>
        None,

        /// <summary>A result assignable to the method's return type skips the method and becomes its result (void: any non-null skips).</summary>
        ExitWhenValidType,

        /// <summary>Any non-null result skips the method; non-void methods return the result if it fits, otherwise default.</summary>
        ExitWhenNonNull
    }

    /// <summary>One argument passed to subscribers: <c>this</c> or a method parameter, optionally followed by a member path.</summary>
    public sealed class HookArgument
    {
        private HookArgument(int parameterIndex, string[] members, string text)
        {
            ParameterIndex = parameterIndex;
            Members = members;
            Text = text;
        }

        /// <summary>-1 for <c>this</c>, otherwise the zero-based parameter index.</summary>
        public int ParameterIndex { get; }

        /// <summary>Field or property names read from the base value, in order.</summary>
        public string[] Members { get; }

        /// <summary>Original expression, e.g. <c>a0.player</c>.</summary>
        public string Text { get; }

        /// <summary>True when the base value is the instance.</summary>
        public bool IsThis => ParameterIndex < 0;

        /// <summary>Parses <c>this</c>, <c>aN</c> or either followed by <c>.member</c> segments. Returns null for anything else (locals, returns).</summary>
        public static HookArgument? Parse(string text)
        {
            var t = text.Trim();
            if (t.Length == 0)
            {
                return null;
            }
            var parts = t.Split('.');
            int index;
            if (parts[0] == "this")
            {
                index = -1;
            }
            else if (parts[0].Length >= 2 && parts[0][0] == 'a' &&
                     int.TryParse(parts[0].Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                index = n;
            }
            else
            {
                return null;
            }
            var members = new string[parts.Length - 1];
            for (var i = 1; i < parts.Length; i++)
            {
                if (!IsIdentifier(parts[i]))
                {
                    return null;
                }
                members[i - 1] = parts[i];
            }
            return new HookArgument(index, members, t);
        }

        private static bool IsIdentifier(string s)
        {
            if (s.Length == 0 || !(char.IsLetter(s[0]) || s[0] == '_'))
            {
                return false;
            }
            foreach (var c in s)
            {
                if (!(char.IsLetterOrDigit(c) || c == '_'))
                {
                    return false;
                }
            }
            return true;
        }

        /// <inheritdoc />
        public override string ToString() => Text;
    }

    /// <summary>One manifest entry: a hook name bound to one game method.</summary>
    public sealed class HookDefinition
    {
        /// <summary>Hook name plugins subscribe to.</summary>
        public string Hook { get; set; } = string.Empty;

        /// <summary>Assembly file of the target, e.g. Assembly-CSharp.dll.</summary>
        public string Assembly { get; set; } = "Assembly-CSharp.dll";

        /// <summary>Declaring type in Cecil notation (nested types use '/').</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>Method name (.ctor for constructors).</summary>
        public string Method { get; set; } = string.Empty;

        /// <summary>Parameter types in Cecil notation, used for overload resolution.</summary>
        public List<string> Parameters { get; set; } = new List<string>();

        /// <summary>Return type in Cecil notation.</summary>
        public string Returns { get; set; } = "System.Void";

        /// <summary>Patch placement.</summary>
        public HookPlacement Placement { get; set; }

        /// <summary>False when the original hook point is inside the method and placement only approximates it.</summary>
        public bool Exact { get; set; } = true;

        /// <summary>Arguments passed to subscribers.</summary>
        public List<HookArgument> Arguments { get; set; } = new List<HookArgument>();

        /// <summary>Result semantics.</summary>
        public HookReturn Return { get; set; }

        /// <summary>Category for docs and the admin panel.</summary>
        public string Category { get; set; } = "General";

        /// <summary>Where the entry came from (oxide, betterrusted).</summary>
        public string Source { get; set; } = "betterrusted";

        /// <summary>True when the hook may stop the game action or replace its result.</summary>
        public bool Cancellable => Return != HookReturn.None && Placement == HookPlacement.Prefix;

        /// <summary>Stable identity of the target method, e.g. <c>BasePlayer::Die(HitInfo)</c>.</summary>
        public string TargetKey => Type + "::" + Method + "(" + string.Join(",", Parameters) + ")";

        /// <summary>Serializes the entry.</summary>
        public JsonObject ToJson()
        {
            var o = new JsonObject
            {
                ["hook"] = Hook,
                ["type"] = Type,
                ["method"] = Method,
                ["parameters"] = new List<object?>(Parameters),
                ["returns"] = Returns,
                ["placement"] = Placement == HookPlacement.Prefix ? "prefix" : "postfix",
                ["args"] = Arguments.ConvertAll(a => (object?)a.Text),
                ["return"] = ReturnName(Return),
                ["category"] = Category,
                ["source"] = Source
            };
            if (!string.Equals(Assembly, "Assembly-CSharp.dll", StringComparison.OrdinalIgnoreCase))
            {
                o["assembly"] = Assembly;
            }
            if (!Exact)
            {
                o["exact"] = false;
            }
            return o;
        }

        /// <summary>Reads an entry. Throws <see cref="FormatException"/> with the reason when the entry is invalid.</summary>
        public static HookDefinition FromJson(JsonObject o)
        {
            var d = new HookDefinition
            {
                Hook = Require(o, "hook"),
                Type = Require(o, "type"),
                Method = Require(o, "method"),
                Returns = o.GetString("returns") ?? "System.Void",
                Assembly = o.GetString("assembly") ?? "Assembly-CSharp.dll",
                Category = o.GetString("category") ?? "General",
                Source = o.GetString("source") ?? "betterrusted",
                Exact = o.GetBool("exact", true)
            };
            foreach (var p in o.GetArray("parameters") ?? new List<object?>())
            {
                d.Parameters.Add(p as string ?? throw new FormatException(d.Hook + ": parameter types must be strings"));
            }
            d.Placement = (o.GetString("placement") ?? "prefix") switch
            {
                "prefix" => HookPlacement.Prefix,
                "postfix" => HookPlacement.Postfix,
                var other => throw new FormatException(d.Hook + ": unknown placement '" + other + "'")
            };
            d.Return = (o.GetString("return") ?? "none") switch
            {
                "none" => HookReturn.None,
                "exitWhenValidType" => HookReturn.ExitWhenValidType,
                "exitWhenNonNull" => HookReturn.ExitWhenNonNull,
                var other => throw new FormatException(d.Hook + ": unknown return '" + other + "'")
            };
            foreach (var a in o.GetArray("args") ?? new List<object?>())
            {
                var parsed = a is string s ? HookArgument.Parse(s) : null;
                if (parsed == null)
                {
                    throw new FormatException(d.Hook + ": unsupported argument '" + a + "'");
                }
                if (parsed.ParameterIndex >= d.Parameters.Count)
                {
                    throw new FormatException(d.Hook + ": argument '" + parsed.Text + "' refers to a missing parameter");
                }
                d.Arguments.Add(parsed);
            }
            if (d.Return != HookReturn.None && d.Placement == HookPlacement.Postfix)
            {
                throw new FormatException(d.Hook + ": a postfix cannot cancel or override; use return 'none'");
            }
            return d;
        }

        private static string Require(JsonObject o, string key)
        {
            var v = o.GetString(key);
            if (string.IsNullOrEmpty(v))
            {
                throw new FormatException("hook entry is missing '" + key + "'");
            }
            return v!;
        }

        internal static string ReturnName(HookReturn r) => r switch
        {
            HookReturn.ExitWhenValidType => "exitWhenValidType",
            HookReturn.ExitWhenNonNull => "exitWhenNonNull",
            _ => "none"
        };
    }

    /// <summary>A parsed manifest file.</summary>
    public sealed class HookManifest
    {
        /// <summary>Entries in file order.</summary>
        public List<HookDefinition> Hooks { get; } = new List<HookDefinition>();

        /// <summary>Entries that could not be read, with the reason.</summary>
        public List<string> Errors { get; } = new List<string>();

        /// <summary>Parses <c>{"version":1,"hooks":[...]}</c>. Invalid entries are reported in <see cref="Errors"/> and skipped.</summary>
        public static HookManifest Parse(string json)
        {
            var m = new HookManifest();
            var root = BRJson.ParseObject(json);
            var version = root.GetInt("version", 1);
            if (version != 1)
            {
                m.Errors.Add("unsupported manifest version " + version);
                return m;
            }
            var i = 0;
            foreach (var item in root.GetArray("hooks") ?? new List<object?>())
            {
                i++;
                if (!(item is JsonObject o))
                {
                    m.Errors.Add("entry " + i + " is not an object");
                    continue;
                }
                try
                {
                    m.Hooks.Add(HookDefinition.FromJson(o));
                }
                catch (FormatException ex)
                {
                    m.Errors.Add("entry " + i + ": " + ex.Message);
                }
            }
            return m;
        }

        /// <summary>Serializes the manifest with one entry per line.</summary>
        public string Serialize()
        {
            var sb = new StringBuilder();
            sb.Append("{\n  \"version\": 1,\n  \"hooks\": [\n");
            for (var i = 0; i < Hooks.Count; i++)
            {
                sb.Append("    ").Append(BRJson.Serialize(Hooks[i].ToJson()));
                sb.Append(i + 1 < Hooks.Count ? ",\n" : "\n");
            }
            sb.Append("  ]\n}\n");
            return sb.ToString();
        }
    }

    /// <summary>Formats reflection types in the notation the manifest uses (Mono.Cecil full names).</summary>
    public static class HookTypeNames
    {
        /// <summary>Formats a type, e.g. <c>System.Collections.Generic.List`1&lt;BaseEntity/RPCMessage&gt;</c>.</summary>
        public static string Format(Type t)
        {
            if (t.IsByRef)
            {
                return Format(t.GetElementType()!) + "&";
            }
            if (t.IsPointer)
            {
                return Format(t.GetElementType()!) + "*";
            }
            if (t.IsArray)
            {
                var rank = t.GetArrayRank();
                return Format(t.GetElementType()!) + (rank == 1 ? "[]" : "[" + new string(',', rank - 1) + "]");
            }
            if (t.IsGenericParameter)
            {
                return t.Name;
            }
            if (t.IsGenericType && !t.IsGenericTypeDefinition)
            {
                var def = t.GetGenericTypeDefinition();
                var args = t.GetGenericArguments();
                var sb = new StringBuilder(Plain(def)).Append('<');
                for (var i = 0; i < args.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(',');
                    }
                    sb.Append(Format(args[i]));
                }
                return sb.Append('>').ToString();
            }
            return Plain(t);
        }

        private static string Plain(Type t)
        {
            if (t.IsNested && t.DeclaringType != null)
            {
                return Plain(t.DeclaringType) + "/" + t.Name;
            }
            return string.IsNullOrEmpty(t.Namespace) ? t.Name : t.Namespace + "." + t.Name;
        }

        /// <summary>Converts a Cecil type name of a non-generic type to the reflection name (nested '/' becomes '+').</summary>
        public static string ToReflectionName(string cecilName) => cecilName.Replace('/', '+');
    }

    /// <summary>Pure decision logic shared by the generic patches.</summary>
    public static class HookResults
    {
        /// <summary>
        /// Decides whether a prefix skips the original method and which value it returns.
        /// <paramref name="returnType"/> is null for void methods.
        /// </summary>
        public static bool ShouldSkip(HookReturn mode, object? result, Type? returnType, out object? value)
        {
            value = null;
            if (mode == HookReturn.None || result == null)
            {
                return false;
            }
            if (returnType == null)
            {
                return true;
            }
            var fits = returnType.IsInstanceOfType(result);
            if (mode == HookReturn.ExitWhenValidType)
            {
                if (!fits)
                {
                    return false;
                }
                value = result;
                return true;
            }
            value = fits ? result : (returnType.IsValueType ? Activator.CreateInstance(returnType) : null);
            return true;
        }
    }
}
