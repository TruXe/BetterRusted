using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BetterRusted.Hooks;
using BetterRusted.Logging;
using HarmonyLib;

namespace BetterRusted.Rust.Hooks
{
    /// <summary>
    /// Turns hook manifest entries into Harmony patches. Every entry is resolved at startup, but a game method is patched only
    /// when its first hook gets a subscriber, so hooks nobody uses never touch game code. One shared prefix and postfix serve
    /// every manifest hook; they find the entries of the patched method in a table and skip work when no hook has subscribers.
    /// </summary>
    internal static class ManifestHooks
    {
        private const string Tag = "Hooks";
        private static readonly Dictionary<MethodBase, Binding[]> Prefixes = new Dictionary<MethodBase, Binding[]>();
        private static readonly Dictionary<MethodBase, Binding[]> Postfixes = new Dictionary<MethodBase, Binding[]>();
        private static readonly Dictionary<GameHookSlot, List<Binding>> BySlot = new Dictionary<GameHookSlot, List<Binding>>();
        private static readonly HashSet<string> Patched = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<string> Problems = new List<string>();
        private static Harmony? _harmony;
        private static int _resolved;
        private static int _patchedMethods;

        /// <summary>Entries that resolved against the running game.</summary>
        internal static int Resolved => _resolved;

        /// <summary>Entries that did not resolve, with reasons.</summary>
        internal static IReadOnlyList<string> Unresolved => Problems;

        /// <summary>Game methods patched so far.</summary>
        internal static int PatchedMethods => _patchedMethods;

        /// <summary>
        /// Loads the embedded manifests plus <c>betterrusted/config/hooks/*.json</c>, registers every hook and resolves its target.
        /// Must run before plugins load so they can subscribe by name. Main thread.
        /// </summary>
        internal static void Prepare(Harmony harmony, string rootDirectory)
        {
            _harmony = harmony;
            var manifests = new List<(string name, string json)>();
            var asm = typeof(ManifestHooks).Assembly;
            foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith("BetterRusted.Hooks.", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
            {
                using var s = asm.GetManifestResourceStream(res)!;
                using var r = new StreamReader(s);
                manifests.Add((res, r.ReadToEnd()));
            }
            var extra = Path.Combine(rootDirectory, "config", "hooks");
            if (Directory.Exists(extra))
            {
                foreach (var f in Directory.GetFiles(extra, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    manifests.Add((f, File.ReadAllText(f)));
                }
            }

            foreach (var (name, json) in manifests)
            {
                HookManifest m;
                try
                {
                    m = HookManifest.Parse(json);
                }
                catch (Exception ex)
                {
                    Problems.Add(name + ": " + ex.Message);
                    continue;
                }
                foreach (var e in m.Errors)
                {
                    Problems.Add(name + ": " + e);
                }
                foreach (var def in m.Hooks)
                {
                    var problem = Bind(def);
                    if (problem != null)
                    {
                        Problems.Add(def.Hook + " -> " + def.TargetKey + ": " + problem);
                    }
                }
            }
            GameHooks.Activated += OnActivated;
        }

        /// <summary>Logs the summary once logging is configured.</summary>
        internal static void LogSummary()
        {
            BRLog.Info(Tag, "Hook manifest: " + _resolved + " entries resolved (" + GameHooks.Count + " hooks), " + Problems.Count + " unresolved");
            foreach (var p in Problems.Take(50))
            {
                BRLog.Warning(Tag, "Hook unavailable on this game build: " + p);
            }
            if (Problems.Count > 50)
            {
                BRLog.Warning(Tag, (Problems.Count - 50) + " more unavailable hooks not listed");
            }
        }

        private static string? Bind(HookDefinition def)
        {
            var type = AccessTools.TypeByName(HookTypeNames.ToReflectionName(def.Type));
            if (type == null)
            {
                return "type not found";
            }
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var candidates = def.Method == ".ctor"
                ? type.GetConstructors(all).Cast<MethodBase>()
                : type.GetMethods(all).Where(m => m.Name == def.Method).Cast<MethodBase>();
            var target = candidates.FirstOrDefault(m => m.GetParameters().Select(p => HookTypeNames.Format(p.ParameterType)).SequenceEqual(def.Parameters));
            if (target == null)
            {
                return "method not found";
            }
            if (target.IsAbstract || target.ContainsGenericParameters)
            {
                return "abstract or generic method";
            }
            var returnType = target is MethodInfo mi && mi.ReturnType != typeof(void) ? mi.ReturnType : null;
            if (target.IsConstructor && def.Placement == HookPlacement.Prefix && def.Return != HookReturn.None)
            {
                return "a constructor cannot be cancelled";
            }
            var parameters = target.GetParameters();
            var getters = new Func<object?, object?[], object?>[def.Arguments.Count];
            for (var i = 0; i < def.Arguments.Count; i++)
            {
                var a = def.Arguments[i];
                if (a.IsThis && target.IsStatic)
                {
                    return "argument '" + a.Text + "' uses this on a static method";
                }
                var baseType = a.IsThis ? type : parameters[a.ParameterIndex].ParameterType;
                if (baseType.IsByRef)
                {
                    baseType = baseType.GetElementType()!;
                }
                var getter = BuildGetter(a, baseType, out var problem);
                if (getter == null)
                {
                    return problem;
                }
                getters[i] = getter;
            }
            var slot = GameHooks.Register(def.Hook, def.Category);
            var binding = new Binding(def, slot, target, getters, returnType);
            var table = def.Placement == HookPlacement.Prefix ? Prefixes : Postfixes;
            table[target] = table.TryGetValue(target, out var existing) ? existing.Concat(new[] { binding }).ToArray() : new[] { binding };
            if (!BySlot.TryGetValue(slot, out var list))
            {
                BySlot[slot] = list = new List<Binding>();
            }
            list.Add(binding);
            _resolved++;
            return null;
        }

        private static Func<object?, object?[], object?>? BuildGetter(HookArgument a, Type baseType, out string? problem)
        {
            problem = null;
            var index = a.ParameterIndex;
            var chain = new List<Func<object, object?>>();
            var current = baseType;
            foreach (var name in a.Members)
            {
                var field = AccessTools.Field(current, name);
                if (field != null)
                {
                    chain.Add(o => field.GetValue(o));
                    current = field.FieldType;
                    continue;
                }
                var prop = AccessTools.Property(current, name);
                if (prop?.GetGetMethod(true) != null)
                {
                    chain.Add(o => prop.GetValue(o, null));
                    current = prop.PropertyType;
                    continue;
                }
                problem = "argument '" + a.Text + "': member '" + name + "' not found on " + current.FullName;
                return null;
            }
            var steps = chain.ToArray();
            return (instance, args) =>
            {
                var v = index < 0 ? instance : args[index];
                for (var i = 0; i < steps.Length && v != null; i++)
                {
                    v = steps[i](v);
                }
                return v;
            };
        }

        private static void OnActivated(GameHookSlot slot)
        {
            if (_harmony == null || !BySlot.TryGetValue(slot, out var bindings))
            {
                return;
            }
            foreach (var b in bindings)
            {
                var key = (b.Def.Placement == HookPlacement.Prefix ? "pre:" : "post:") + b.Def.TargetKey;
                if (!Patched.Add(key))
                {
                    continue;
                }
                try
                {
                    if (b.Def.Placement == HookPlacement.Prefix)
                    {
                        var prefix = b.ReturnType == null
                            ? AccessTools.Method(typeof(ManifestHooks), nameof(PrefixVoid))
                            : AccessTools.Method(typeof(ManifestHooks), nameof(PrefixResult)).MakeGenericMethod(b.ReturnType);
                        _harmony.Patch(b.Target, prefix: new HarmonyMethod(prefix) { priority = Priority.High });
                    }
                    else
                    {
                        _harmony.Patch(b.Target, postfix: new HarmonyMethod(AccessTools.Method(typeof(ManifestHooks), nameof(Postfix))) { priority = Priority.Low });
                    }
                    _patchedMethods++;
                }
                catch (Exception ex)
                {
                    BRLog.Error(Tag, "Patching " + b.Def.TargetKey + " for hook " + slot.Name + " failed; the hook stays inactive", ex);
                }
            }
        }

        private static object?[] BuildArgs(Binding b, object? instance, object?[] args)
        {
            var values = new object?[b.Getters.Length];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = b.Getters[i](instance, args);
            }
            return values;
        }

        /// <summary>Shared prefix for void methods. Returning false skips the original.</summary>
        private static bool PrefixVoid(MethodBase __originalMethod, object? __instance, object?[] __args)
        {
            if (!Prefixes.TryGetValue(__originalMethod, out var bindings))
            {
                return true;
            }
            for (var i = 0; i < bindings.Length; i++)
            {
                var b = bindings[i];
                if (!b.Slot.HasSubscribers)
                {
                    continue;
                }
                try
                {
                    var r = b.Slot.Invoke(BuildArgs(b, __instance, __args));
                    if (HookResults.ShouldSkip(b.Def.Return, r, null, out _))
                    {
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    BRLog.Error(Tag, "Hook " + b.Slot.Name + " dispatch failed", ex);
                }
            }
            return true;
        }

        /// <summary>Shared prefix for methods with a result. A skipping subscriber result becomes the method's result.</summary>
        private static bool PrefixResult<T>(MethodBase __originalMethod, object? __instance, object?[] __args, ref T __result)
        {
            if (!Prefixes.TryGetValue(__originalMethod, out var bindings))
            {
                return true;
            }
            for (var i = 0; i < bindings.Length; i++)
            {
                var b = bindings[i];
                if (!b.Slot.HasSubscribers)
                {
                    continue;
                }
                try
                {
                    var r = b.Slot.Invoke(BuildArgs(b, __instance, __args));
                    if (HookResults.ShouldSkip(b.Def.Return, r, typeof(T), out var value))
                    {
                        __result = value is T t ? t : default!;
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    BRLog.Error(Tag, "Hook " + b.Slot.Name + " dispatch failed", ex);
                }
            }
            return true;
        }

        /// <summary>Shared postfix: notification only.</summary>
        private static void Postfix(MethodBase __originalMethod, object? __instance, object?[] __args)
        {
            if (!Postfixes.TryGetValue(__originalMethod, out var bindings))
            {
                return;
            }
            for (var i = 0; i < bindings.Length; i++)
            {
                var b = bindings[i];
                if (!b.Slot.HasSubscribers)
                {
                    continue;
                }
                try
                {
                    b.Slot.Invoke(BuildArgs(b, __instance, __args));
                }
                catch (Exception ex)
                {
                    BRLog.Error(Tag, "Hook " + b.Slot.Name + " dispatch failed", ex);
                }
            }
        }

        private sealed class Binding
        {
            public Binding(HookDefinition def, GameHookSlot slot, MethodBase target, Func<object?, object?[], object?>[] getters, Type? returnType)
            {
                Def = def;
                Slot = slot;
                Target = target;
                Getters = getters;
                ReturnType = returnType;
            }

            public readonly HookDefinition Def;
            public readonly GameHookSlot Slot;
            public readonly MethodBase Target;
            public readonly Func<object?, object?[], object?>[] Getters;
            public readonly Type? ReturnType;
        }
    }
}
