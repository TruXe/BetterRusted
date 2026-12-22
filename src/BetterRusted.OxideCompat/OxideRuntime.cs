using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterRusted.Commands;
using BetterRusted.CSharp;
using BetterRusted.Hooks;
using BetterRusted.Logging;
using BetterRusted.Plugins;
using BetterRusted.Threading;
using Oxide.Core;
using Oxide.Core.Configuration;
using Oxide.Core.Libraries;
using Oxide.Core.Libraries.Covalence;
using Oxide.Core.Plugins;
using Oxide.Plugins;

namespace BetterRusted.Compat.Oxide
{
    /// <summary>Folders used by Oxide plugins: betterrusted/oxide/{plugins,config,data,lang,logs}.</summary>
    public static class OxidePaths
    {
        public static string Root { get; private set; } = Path.GetFullPath(Path.Combine("betterrusted", "oxide"));
        public static string Plugins => Path.Combine(Root, "plugins");
        public static string Config => Path.Combine(Root, "config");
        public static string Data => Path.Combine(Root, "data");
        public static string Lang => Path.Combine(Root, "lang");
        public static string Logs => Path.Combine(Root, "logs");

        internal static void SetRoot(string betterRustedRoot)
        {
            Root = Path.GetFullPath(Path.Combine(betterRustedRoot, "oxide"));
            foreach (var d in new[] { Plugins, Config, Data, Lang, Logs })
            {
                Directory.CreateDirectory(d);
            }
        }
    }

    /// <summary>
    /// Compiles and runs unmodified Oxide/uMod plugins from betterrusted/oxide/plugins. Hooks are bound by method name to the
    /// manifest hooks (raw game arguments, Oxide semantics); commands, permissions, timers and UI go through BetterRusted, so
    /// Oxide plugins show up in the admin panel next to C# and native plugins. Main thread only.
    /// </summary>
    public sealed class OxideRuntime : IBRPluginRuntime, IDisposable
    {
        private const string Source = "Oxide";
        private static OxideRuntime _instance;

        /// <summary>Methods every plugin has that are called directly, never bound as game hooks.</summary>
        private static readonly HashSet<string> Lifecycle = new HashSet<string>(StringComparer.Ordinal)
        {
            "Init", "Loaded", "Unload", "LoadDefaultConfig", "LoadConfig", "SaveConfig", "LoadDefaultMessages"
        };

        /// <summary>Oxide hooks raised by this runtime from another hook (game hook name, Oxide name, argument adapter).</summary>
        private static readonly (string from, string to, Func<object[], object[]> adapt)[] CompatHooks =
        {
            ("OnPlayerConnected", "OnUserConnected", a => new object[] { Wrap(a[0]) }),
            ("OnPlayerDisconnected", "OnUserDisconnected", a => new object[] { Wrap(a[0]), a.Length > 1 ? a[1] : string.Empty }),
            ("OnPlayerChat", "OnUserChat", a => new object[] { Wrap(a[0]), a.Length > 1 ? a[1] : string.Empty }),
            ("OnPlayerRespawned", "OnUserRespawned", a => new object[] { Wrap(a[0]) }),
            ("OnPlayerSleepEnded", "OnUserSleepEnded", a => new object[] { Wrap(a[0]) }),
            ("OnPlayerSleep", "OnUserSleep", a => new object[] { Wrap(a[0]) }),
        };

        private static readonly object PublicizeGate = new object();

        /// <summary>Oxide's "// Requires: OtherPlugin" directive: compile against that plugin's types and load after it.</summary>
        private static readonly Regex RequiresPattern = new Regex(@"^\s*//\s*Requires:\s*([A-Za-z0-9_]+)", RegexOptions.Multiline | RegexOptions.Compiled);
        private readonly string _directory;
        private readonly CompilerClient _compiler;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private PluginWatcher _watcher;

        public OxideRuntime(string betterRustedRoot, string compilerPath)
        {
            OxidePaths.SetRoot(betterRustedRoot);
            _directory = OxidePaths.Plugins;
            _compiler = new CompilerClient(compilerPath);
            _instance = this;
        }

        /// <summary>Creates, registers and starts the runtime. Called by the HarmonyMods entry after the framework started.</summary>
        public static OxideRuntime StartFor(string betterRustedRoot)
        {
            var runtime = new OxideRuntime(betterRustedRoot, CompilerClient.DefaultPath(BRServices.Paths.Lib));
            BRServices.Plugins.AddRuntime(runtime);
            runtime.Start();
            return runtime;
        }

        public BRPluginKind Kind => BRPluginKind.Oxide;

        public IEnumerable<BRPluginInfo> Plugins => _entries.Values.Select(e => e.Info).ToList();

        // ------------------------------------------------------------------ static API used by the Oxide surface

        internal static Plugin Find(string name) =>
            _instance != null && name != null && _instance._entries.TryGetValue(name, out var e) && e.Host?.IsActive == true ? e.Host.Plugin : null;

        internal static IEnumerable<Plugin> Loaded() =>
            _instance == null ? Enumerable.Empty<Plugin>() : _instance._entries.Values.Where(e => e.Host?.IsActive == true).Select(e => e.Host.Plugin).ToList();

        /// <summary>Loads (recompiles) or unloads a plugin on the next frame. False when no such plugin file exists.</summary>
        internal static bool Request(string name, bool load)
        {
            var rt = _instance;
            if (rt == null || name == null || !rt._entries.ContainsKey(name))
            {
                return false;
            }
            MainThread.Post(() =>
            {
                if (load)
                {
                    rt.Load(name);
                }
                else
                {
                    rt.Unload(name);
                }
            });
            return true;
        }

        internal static IBRPluginOwner OwnerOf(Plugin plugin) => (IBRPluginOwner)plugin?.Host?.Context ?? BRFrameworkOwner.Instance;

        internal static IPlayer Wrap(object player) => player is BasePlayer bp ? Covalence.PlayerManager.Get(bp) : null;

        /// <summary>Calls a hook on every subscriber: manifest hooks through their slot, other names on every Oxide plugin that has the method.</summary>
        internal static object CallHookOnAll(string hook, object[] args)
        {
            var slot = GameHooks.Find(hook);
            if (slot != null)
            {
                return slot.HasSubscribers ? slot.Invoke(args) : null;
            }
            return _instance?.CallOnPlugins(hook, args);
        }

        private object CallOnPlugins(string hook, object[] args)
        {
            object result = null;
            foreach (var e in _entries.Values.Where(x => x.Host?.IsActive == true).ToList())
            {
                var r = e.Host.Dispatch(hook, args);
                if (result == null && r != null)
                {
                    result = r;
                }
            }
            return result;
        }

        // ------------------------------------------------------------------ lifecycle

        /// <summary>Discovers and compiles every plugin, then watches the folder. Main thread.</summary>
        public void Start()
        {
            MainThread.Assert("OxideRuntime.Start");
            foreach (var (from, to, adapt) in CompatHooks)
            {
                var slot = GameHooks.Find(from);
                slot?.Subscribe(BRFrameworkOwner.Instance, a => CallOnPlugins(to, adapt(a)), -1000);
            }
            if (!_compiler.IsAvailable)
            {
                BRLog.Warning(Source, "Oxide plugins cannot be compiled: compiler missing");
            }
            foreach (var file in Directory.GetFiles(_directory, "*.cs"))
            {
                Discover(file);
            }
            Compile(_entries.Keys.ToList());
            _watcher = new PluginWatcher(_directory, new[] { "*.cs" }, TimeSpan.FromMilliseconds(500),
                (path, deleted) => MainThread.Post(() => OnFileChanged(path, deleted)));
            BRLog.Info(Source, "Oxide compatibility active: plugins in " + _directory);
        }

        public void Load(string name)
        {
            if (_entries.ContainsKey(name))
            {
                Compile(new List<string> { name });
            }
        }

        public void Unload(string name)
        {
            if (_entries.TryGetValue(name, out var e))
            {
                UnloadEntry(e);
            }
        }

        public void UnloadAll()
        {
            Interface.Oxide.IsShuttingDown = true;
            foreach (var e in _entries.Values.ToList())
            {
                UnloadEntry(e);
            }
        }

        public void NotifyServerReady()
        {
        }

        public void Dispose() => _watcher?.Dispose();

        private void Discover(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!_entries.ContainsKey(name))
            {
                _entries[name] = new Entry(new BRPluginInfo(name, BRPluginKind.Oxide, path));
            }
        }

        private void OnFileChanged(string path, bool deleted)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (deleted)
            {
                if (_entries.TryGetValue(name, out var gone))
                {
                    BRLog.Info(Source, name + " removed from disk; unloading");
                    UnloadEntry(gone);
                    _entries.Remove(name);
                }
                return;
            }
            Discover(path);
            BRLog.Info(Source, name + " changed on disk; reloading");
            Compile(new List<string> { name });
        }

        private void Compile(List<string> names)
        {
            // Read sources and "// Requires:" lines first, pull in required plugins that are not loaded, and order the batch so
            // required plugins compile first (the compiler session lets later requests reference earlier ones).
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var pending = new Queue<string>(names);
            while (pending.Count > 0)
            {
                var n = pending.Dequeue();
                if (sources.ContainsKey(n) || !_entries.TryGetValue(n, out var pe))
                {
                    continue;
                }
                try
                {
                    sources[n] = File.ReadAllText(pe.Info.FilePath, Encoding.UTF8);
                }
                catch (IOException ex)
                {
                    Fail(pe, BRPluginState.CompileError, "Cannot read source: " + ex.Message);
                    continue;
                }
                pe.Requires = RequiresPattern.Matches(sources[n]).Cast<Match>().Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                pe.Info.Dependencies = pe.Requires;
                foreach (var dep in pe.Requires.Where(d => _entries.TryGetValue(d, out var de) && de.Image == null))
                {
                    pending.Enqueue(dep);
                }
            }
            var ordered = new List<string>();
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Visit(string n)
            {
                if (ordered.Contains(n, StringComparer.OrdinalIgnoreCase) || !visiting.Add(n))
                {
                    return;
                }
                foreach (var dep in _entries[n].Requires.Where(sources.ContainsKey))
                {
                    Visit(dep);
                }
                ordered.Add(n);
            }
            foreach (var n in sources.Keys.ToList())
            {
                Visit(n);
            }
            names = ordered;

            var requests = new List<CompileRequest>();
            var inBatch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in names)
            {
                var e = _entries[name];
                if (e.CompileInFlight)
                {
                    e.RecompileQueued = true;
                    continue;
                }
                var text = sources[name];
                var missingDeps = e.Requires.Where(d => !_entries.ContainsKey(d)).ToList();
                if (missingDeps.Count > 0)
                {
                    Fail(e, BRPluginState.LoadError, "Requires " + string.Join(", ", missingDeps) + ", which is not installed");
                    continue;
                }
                e.Generation++;
                var req = new CompileRequest(name, "Oxide." + Regex.Replace(name, "[^A-Za-z0-9_]", "_") + ".g" + e.Generation + "." + DateTime.UtcNow.Ticks.ToString("x"),
                    e.Info.FilePath, text) { LanguageVersion = "latest", Nullable = false };
                req.Defines.AddRange(new[] { "RUST", "OXIDE", "BETTERRUSTED" });
                foreach (var dep in e.Requires)
                {
                    if (inBatch.TryGetValue(dep, out var depAssembly))
                    {
                        req.BatchReferences.Add(depAssembly);
                    }
                    else if (_entries[dep].Image != null)
                    {
                        req.ImageReferences.Add(_entries[dep].Image);
                    }
                }
                inBatch[name] = req.AssemblyName;
                e.CompileInFlight = true;
                if (e.Host == null)
                {
                    e.Info.State = BRPluginState.Compiling;
                }
                requests.Add(req);
            }
            if (requests.Count == 0)
            {
                return;
            }
            var refs = ReferencePaths();
            BRLog.Info(Source, "Compiling " + string.Join(", ", requests.Select(r => r.Plugin)));
            Task.Run(async () =>
            {
                List<CompileResult> results;
                try
                {
                    // Compile against public copies of the game assemblies, like Oxide (created once per game build).
                    Dictionary<string, string> map;
                    lock (PublicizeGate)
                    {
                        map = Publicizer.Ensure(refs, Path.Combine(OxidePaths.Root, ".publicized"));
                    }
                    var compileRefs = refs.Select(r => map.TryGetValue(r, out var p) ? p : r).ToList();
                    var access = Publicizer.AccessSource(map.Keys);
                    foreach (var r in requests)
                    {
                        r.ExtraSources.Add(access);
                    }
                    results = await _compiler.CompileAsync(requests, compileRefs).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    results = requests.Select(r => new CompileResult(r.Plugin, false, null, null, new List<string> { "Compiler error: " + ex.Message })).ToList();
                }
                MainThread.Post(() => OnCompiled(results));
            });
        }

        private void OnCompiled(List<CompileResult> results)
        {
            foreach (var r in results)
            {
                if (!_entries.TryGetValue(r.Plugin, out var e))
                {
                    continue;
                }
                e.CompileInFlight = false;
                if (e.RecompileQueued)
                {
                    e.RecompileQueued = false;
                    Compile(new List<string> { e.Info.Name });
                    continue;
                }
                if (!r.Success)
                {
                    var message = string.Join("\n", r.Diagnostics);
                    if (e.Host != null)
                    {
                        e.Info.LastError = message;
                        BRLog.Error(e.Info.Name, "Compilation failed; previous version stays loaded:\n" + message);
                    }
                    else
                    {
                        Fail(e, BRPluginState.CompileError, message);
                    }
                    continue;
                }
                var image = r.Assembly;
                var symbols = r.Symbols;
                try
                {
                    image = BridgeAccess(image, symbols, out var count, out symbols);
                    if (count > 0)
                    {
                        BRLog.Debug(e.Info.Name, count + " non-public game field accesses routed through the access bridge");
                    }
                }
                catch (Exception ex)
                {
                    BRLog.Warning(e.Info.Name, "Access bridge failed; loading the plugin unchanged (private game fields may throw FieldAccessException): " + ex.Message);
                    image = r.Assembly;
                    symbols = r.Symbols;
                }
                Activate(e, image, symbols);
            }
        }

        /// <summary>Routes accesses to non-public game fields through <see cref="OxideAccess"/> (see <see cref="AccessRewriter"/>).</summary>
        private static byte[] BridgeAccess(byte[] image, byte[] symbols, out int count, out byte[] newSymbols)
        {
            var managed = Path.GetDirectoryName(typeof(BasePlayer).Assembly.Location) ?? string.Empty;
            var game = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { managed };
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string location;
                try
                {
                    location = a.IsDynamic ? null : a.Location;
                }
                catch (NotSupportedException)
                {
                    continue;
                }
                if (string.IsNullOrEmpty(location))
                {
                    continue;
                }
                var dir = Path.GetDirectoryName(location) ?? string.Empty;
                dirs.Add(dir);
                if (string.Equals(dir, managed, StringComparison.OrdinalIgnoreCase))
                {
                    game.Add(a.GetName().Name);
                }
            }
            return AccessRewriter.Rewrite(image, symbols, dirs, game.Contains, out count, out newSymbols);
        }

        private void Activate(Entry e, byte[] image, byte[] symbols)
        {
            Type type;
            try
            {
                var asm = symbols == null ? Assembly.Load(image) : Assembly.Load(image, symbols);
                var candidates = asm.GetTypes().Where(t => typeof(CSPlugin).IsAssignableFrom(t) && !t.IsAbstract).ToList();
                type = candidates.FirstOrDefault(t => t.Name == e.Info.Name) ?? (candidates.Count == 1 ? candidates[0] : null);
                if (type == null)
                {
                    Fail(e, BRPluginState.LoadError, "Expected a class " + e.Info.Name + " deriving from RustPlugin or CovalencePlugin; found " +
                                                     (candidates.Count == 0 ? "none" : string.Join(", ", candidates.Select(c => c.Name))));
                    return;
                }
            }
            catch (Exception ex)
            {
                Fail(e, BRPluginState.LoadError, "Assembly load failed: " + Describe(ex));
                return;
            }

            if (e.Host != null)
            {
                UnloadEntry(e);
            }
            var info = type.GetCustomAttribute<InfoAttribute>();
            var description = type.GetCustomAttribute<global::Oxide.Plugins.DescriptionAttribute>()?.Description ?? string.Empty;
            var context = new BRPluginContext(e.Info.Name);
            OxidePluginHost host = null;
            try
            {
                var plugin = (CSPlugin)Activator.CreateInstance(type, true);
                plugin.Name = e.Info.Name;
                plugin.Filename = e.Info.FilePath;
                plugin.SetInfo(info?.Title ?? e.Info.Name, info?.Author ?? string.Empty, info?.Version ?? default, description, info?.ResourceId ?? 0);
                plugin.Config = new DynamicConfigFile(Path.Combine(OxidePaths.Config, e.Info.Name + ".json"));
                host = new OxidePluginHost(plugin, context, type);
                plugin.Host = host;
                plugin.IsLoaded = true;
                e.Host = host;

                InjectReferences(plugin);
                if (host.HasConfig && plugin is CSharpPlugin csp)
                {
                    plugin.MarkHasConfig(true);
                    csp.CallLoadConfig();
                }
                if (plugin is CSharpPlugin msgs)
                {
                    msgs.CallLoadDefaultMessages();
                }
                host.CallLifecycle("Init");
                host.BindGameHooks(Lifecycle);
                OxideCommands.BindAttributes(plugin, type);
                host.CallLifecycle("Loaded");
                if (BRServices.ServerReady)
                {
                    host.CallLifecycle("OnServerInitialized", false);
                }

                e.Info.Version = plugin.Version.ToString();
                e.Info.Capabilities = BRPluginManifest.ReadCapabilities(e.Info.FilePath, new List<string>());
                e.Info.Author = plugin.Author;
                e.Info.Description = string.IsNullOrEmpty(description) ? plugin.Title : description;
                e.Info.State = BRPluginState.Loaded;
                e.Image = image;
                e.Info.LastError = null;
                e.Info.LoadedAtUtc = DateTime.UtcNow;
                e.Info.LoadCount++;
                BRLog.Info(Source, "Loaded " + plugin.Title + " v" + plugin.Version + " by " + plugin.Author + " (Oxide)");
            }
            catch (Exception ex)
            {
                host?.Deactivate();
                context.Dispose();
                e.Host = null;
                Fail(e, BRPluginState.LoadError, Describe(ex));
                return;
            }
            RefreshReferences();
            CallOnPlugins("OnPluginLoaded", new object[] { host.Plugin });
            BRHooks.PluginLoaded.Invoke(e.Info.Name);
            // Plugins that require this one and are not loaded (first start order or unloaded by a reload) compile against it now.
            var waiting = _entries.Values.Where(x => x.Host == null && !x.CompileInFlight && x.Requires.Contains(e.Info.Name, StringComparer.OrdinalIgnoreCase))
                .Select(x => x.Info.Name).ToList();
            if (waiting.Count > 0)
            {
                Compile(waiting);
            }
        }

        private void UnloadEntry(Entry e)
        {
            var host = e.Host;
            if (host == null)
            {
                return;
            }
            // Plugins compiled against this one go first (Oxide unloads dependents with their requirement).
            foreach (var dependent in _entries.Values.Where(x => x.Host != null && !ReferenceEquals(x, e) &&
                                                                 x.Requires.Contains(e.Info.Name, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                UnloadEntry(dependent);
            }
            try
            {
                host.CallLifecycle("Unload");
            }
            catch (Exception ex)
            {
                BRLog.Error(e.Info.Name, "Unload threw", ex);
            }
            host.Deactivate();
            OxideCommands.UnregisterAll(host.Plugin);
            if (host.Plugin is CSharpPlugin withHarmony)
            {
                withHarmony.UnpatchHarmony();
            }
            host.Context.Dispose();
            Interface.Oxide.GetLibrary<Lang>().Forget(e.Info.Name);
            e.Host = null;
            e.Info.State = BRPluginState.Unloaded;
            BRLog.Info(Source, "Unloaded " + e.Info.Name);
            RefreshReferences();
            CallOnPlugins("OnPluginUnloaded", new object[] { host.Plugin });
            BRHooks.PluginUnloaded.Invoke(e.Info.Name);
        }

        private void InjectReferences(Plugin plugin)
        {
            foreach (var f in ReferenceFields(plugin.GetType()))
            {
                var name = f.GetCustomAttribute<PluginReferenceAttribute>()?.Name ?? f.Name;
                f.SetValue(plugin, Find(name));
            }
        }

        private void RefreshReferences()
        {
            foreach (var e in _entries.Values.Where(x => x.Host?.IsActive == true))
            {
                InjectReferences(e.Host.Plugin);
            }
        }

        private static IEnumerable<FieldInfo> ReferenceFields(Type t)
        {
            for (; t != null && t != typeof(CSPlugin); t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsDefined(typeof(PluginReferenceAttribute)) && typeof(Plugin).IsAssignableFrom(f.FieldType))
                    {
                        yield return f;
                    }
                }
            }
        }

        private static void Fail(Entry e, BRPluginState state, string message)
        {
            e.Info.State = state;
            e.Info.LastError = message;
            e.CompileInFlight = false;
            BRLog.Error(e.Info.Name, (state == BRPluginState.CompileError ? "Compilation failed:\n" : "Load failed: ") + message);
        }

        private static List<string> ReferencePaths()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                string location;
                try
                {
                    if (a.IsDynamic)
                    {
                        continue;
                    }
                    location = a.Location;
                }
                catch (NotSupportedException)
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(location) && File.Exists(location) && seen.Add(a.GetName().Name ?? location))
                {
                    list.Add(location);
                }
            }
            // Like Oxide, plugins may use any assembly the game ships (System.Drawing, ...), loaded yet or not.
            var managed = Path.GetDirectoryName(typeof(BasePlayer).Assembly.Location);
            if (!string.IsNullOrEmpty(managed) && Directory.Exists(managed))
            {
                foreach (var file in Directory.GetFiles(managed, "*.dll"))
                {
                    string name;
                    try
                    {
                        name = AssemblyName.GetAssemblyName(file).Name;
                    }
                    catch (Exception)
                    {
                        continue;
                    }
                    if (seen.Add(name))
                    {
                        list.Add(file);
                    }
                }
            }
            return list;
        }

        private static string Describe(Exception ex)
        {
            if (ex is TargetInvocationException tie && tie.InnerException != null)
            {
                ex = tie.InnerException;
            }
            if (ex is ReflectionTypeLoadException rtle)
            {
                return "Type load failed: " + string.Join("; ", rtle.LoaderExceptions.Where(x => x != null).Select(x => x.Message).Distinct());
            }
            return ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace;
        }

        private sealed class Entry
        {
            public Entry(BRPluginInfo info)
            {
                Info = info;
            }

            public BRPluginInfo Info { get; }
            public OxidePluginHost Host { get; set; }
            public byte[] Image { get; set; }
            public List<string> Requires { get; set; } = new List<string>();
            public int Generation { get; set; }
            public bool CompileInFlight { get; set; }
            public bool RecompileQueued { get; set; }
        }
    }

    /// <summary>One loaded Oxide plugin: its method table, hook subscriptions and timing.</summary>
    internal sealed class OxidePluginHost
    {
        private readonly Dictionary<string, Func<object[], object>> _methods = new Dictionary<string, Func<object[], object>>(StringComparer.Ordinal);
        private readonly HashSet<string> _unsubscribed = new HashSet<string>(StringComparer.Ordinal);
        private long _ticks;

        public OxidePluginHost(Plugin plugin, BRPluginContext context, Type type)
        {
            Plugin = plugin;
            Context = context;
            var groups = new Dictionary<string, List<MethodInfo>>(StringComparer.Ordinal);
            for (var t = type; t != null && t != typeof(RustPlugin) && t != typeof(CovalencePlugin) && t != typeof(CSharpPlugin); t = t.BaseType)
            {
                foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (m.IsSpecialName || m.IsGenericMethodDefinition || m.Name.Contains('<'))
                    {
                        continue;
                    }
                    var names = m.GetCustomAttributes<HookMethodAttribute>().Select(a => a.Name).DefaultIfEmpty(m.Name);
                    foreach (var n in names)
                    {
                        if (!groups.TryGetValue(n, out var list))
                        {
                            groups[n] = list = new List<MethodInfo>();
                        }
                        list.Add(m);
                    }
                }
            }
            foreach (var g in groups)
            {
                _methods[g.Key] = HookInvoker.ForMethods(g.Value, g.Value.All(m => m.IsStatic) ? null : plugin);
            }
            HasConfig = Overrides(type, "LoadDefaultConfig") || Overrides(type, "LoadConfig");
        }

        public Plugin Plugin { get; }

        public BRPluginContext Context { get; }

        public bool IsActive { get; private set; } = true;

        public bool HasConfig { get; }

        public double TotalHookSeconds => _ticks / (double)Stopwatch.Frequency;

        public void Deactivate()
        {
            IsActive = false;
            Plugin.IsLoaded = false;
        }

        public void SetSubscribed(string hook, bool subscribed)
        {
            if (subscribed)
            {
                _unsubscribed.Remove(hook);
            }
            else
            {
                _unsubscribed.Add(hook);
            }
        }

        /// <summary>Subscribes every method named like a manifest hook (except lifecycle methods called directly).</summary>
        public void BindGameHooks(HashSet<string> lifecycle)
        {
            foreach (var name in _methods.Keys)
            {
                if (lifecycle.Contains(name))
                {
                    continue;
                }
                var slot = GameHooks.Find(name);
                if (slot == null)
                {
                    continue;
                }
                var hook = name;
                Context.Track(slot.Subscribe(Context, args => Dispatch(hook, args)));
            }
        }

        /// <summary>Calls a hook method if present, active and subscribed. Exceptions propagate to the slot (counted there).</summary>
        public object Dispatch(string hook, object[] args)
        {
            if (!IsActive || _unsubscribed.Contains(hook) || !_methods.TryGetValue(hook, out var call))
            {
                return null;
            }
            var t0 = Stopwatch.GetTimestamp();
            try
            {
                return call(args);
            }
            finally
            {
                _ticks += Stopwatch.GetTimestamp() - t0;
            }
        }

        /// <summary>Plugin.Call: any method by name, exceptions logged and swallowed like Oxide.</summary>
        public object CallLocal(string hook, object[] args)
        {
            if (!IsActive || !_methods.TryGetValue(hook, out var call))
            {
                return null;
            }
            try
            {
                return call(args);
            }
            catch (Exception ex)
            {
                BRLog.Error(Plugin.Name, "Failed to call " + hook, ex);
                return null;
            }
        }

        /// <summary>Calls a lifecycle method; exceptions abort loading (Init/Loaded) like in Oxide.</summary>
        public void CallLifecycle(string hook, params object[] args)
        {
            if (_methods.TryGetValue(hook, out var call))
            {
                call(args);
            }
        }

        private static bool Overrides(Type type, string method)
        {
            var m = type.GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null, Type.EmptyTypes, null);
            return m != null && m.DeclaringType != typeof(CSharpPlugin) && m.DeclaringType != typeof(RustPlugin) && m.DeclaringType != typeof(CovalencePlugin);
        }
    }

    /// <summary>Chat, console and covalence commands of Oxide plugins, registered in BetterRusted's command registry.</summary>
    internal static class OxideCommands
    {
        private static readonly Dictionary<Plugin, Dictionary<string, List<IDisposable>>> Registrations = new Dictionary<Plugin, Dictionary<string, List<IDisposable>>>();

        private static void Track(Plugin plugin, string name, IDisposable reg)
        {
            if (!Registrations.TryGetValue(plugin, out var byName))
            {
                Registrations[plugin] = byName = new Dictionary<string, List<IDisposable>>(StringComparer.OrdinalIgnoreCase);
            }
            if (!byName.TryGetValue(name, out var list))
            {
                byName[name] = list = new List<IDisposable>();
            }
            list.Add(reg);
        }

        private static IBRPluginOwner Owner(Plugin plugin) => OxideRuntime.OwnerOf(plugin);

        private static BasePlayer ToBase(BRCommandContext ctx) => ctx.Player == null ? null : BasePlayer.FindByID(ctx.Player.SteamId);

        private static IDisposable TryRegister(Plugin plugin, Func<IDisposable> register, string name)
        {
            try
            {
                return register();
            }
            catch (Exception ex)
            {
                BRLog.Warning(plugin?.Name ?? "Oxide", "Command '" + name + "' not registered: " + ex.Message);
                return null;
            }
        }

        public static void RegisterChat(Plugin plugin, string name, Action<BasePlayer, string, string[]> callback)
        {
            var reg = TryRegister(plugin, () => BRServices.Commands.RegisterChat(Owner(plugin), name, ctx =>
            {
                var bp = ToBase(ctx);
                if (bp != null)
                {
                    callback(bp, ctx.Name, ctx.Args);
                }
            }, null, plugin.Title), name);
            if (reg != null)
            {
                Track(plugin, name, reg);
            }
        }

        public static void RegisterConsole(Plugin plugin, string name, Func<ConsoleSystem.Arg, bool> callback)
        {
            var shortName = name.StartsWith("global.", StringComparison.OrdinalIgnoreCase) ? name.Substring(7) : name;
            foreach (var n in shortName == name ? new[] { name } : new[] { shortName, name })
            {
                var reg = TryRegister(plugin, () => BRServices.Commands.RegisterConsole(Owner(plugin), n, ctx =>
                {
                    var bp = ToBase(ctx);
                    var option = bp?.net?.connection != null ? ConsoleSystem.Option.Server.FromConnection(bp.net.connection) : ConsoleSystem.Option.Server;
                    var full = n + (ctx.Args.Length > 0 ? " " + string.Join(" ", ctx.Args.Select(Quote)) : string.Empty);
                    var arg = new ConsoleSystem.Arg(option, full);
                    callback(arg);
                    if (!string.IsNullOrEmpty(arg.Reply))
                    {
                        ctx.Reply(arg.Reply);
                    }
                }, null, plugin.Title), n);
                if (reg != null)
                {
                    Track(plugin, name, reg);
                }
            }
        }

        public static void RegisterCovalence(Plugin plugin, string name, Action<IPlayer, string, string[]> callback, string[] permissions)
        {
            void Run(BRCommandContext ctx, CommandType type)
            {
                IPlayer player = ctx.Player == null
                    ? new global::Oxide.Game.Rust.Libraries.Covalence.RustConsolePlayer(ctx.Reply)
                    : Covalence.PlayerManager.Get(ctx.Player.SteamId, ctx.Player.Name);
                player.LastCommand = type;
                if (permissions != null && permissions.Length > 0 && !player.IsServer && !permissions.Any(player.HasPermission))
                {
                    player.Reply("You don't have permission to use the command '" + ctx.Name + "'!");
                    return;
                }
                callback(player, ctx.Name, ctx.Args);
            }
            var chat = TryRegister(plugin, () => BRServices.Commands.RegisterChat(Owner(plugin), name, ctx => Run(ctx, CommandType.Chat), null, plugin.Title), name);
            if (chat != null)
            {
                Track(plugin, name, chat);
            }
            var console = TryRegister(plugin, () => BRServices.Commands.RegisterConsole(Owner(plugin), name, ctx => Run(ctx, CommandType.Console), null, plugin.Title), name);
            if (console != null)
            {
                Track(plugin, name, console);
            }
        }

        public static void Unregister(Plugin plugin, string name)
        {
            if (plugin != null && Registrations.TryGetValue(plugin, out var byName) && byName.TryGetValue(name, out var list))
            {
                foreach (var r in list)
                {
                    r.Dispose();
                }
                byName.Remove(name);
            }
        }

        public static void UnregisterAll(Plugin plugin)
        {
            if (plugin != null && Registrations.TryGetValue(plugin, out var byName))
            {
                foreach (var r in byName.Values.SelectMany(x => x))
                {
                    r.Dispose();
                }
                Registrations.Remove(plugin);
            }
        }

        /// <summary>Registers [ChatCommand], [ConsoleCommand] and [Command] methods.</summary>
        public static void BindAttributes(Plugin plugin, Type type)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var m in type.GetMethods(flags))
            {
                foreach (var a in m.GetCustomAttributes<ChatCommandAttribute>())
                {
                    var method = m;
                    RegisterChat(plugin, a.Command, (p, c, args) => Invoke(plugin, method, p, c, args));
                }
                foreach (var a in m.GetCustomAttributes<ConsoleCommandAttribute>())
                {
                    var method = m;
                    RegisterConsole(plugin, a.Command, arg => Invoke(plugin, method, arg) is bool b ? b : true);
                }
                var perms = m.GetCustomAttributes<PermissionAttribute>().SelectMany(p => p.Permission).Select(p => p.ToLowerInvariant()).ToArray();
                foreach (var a in m.GetCustomAttributes<CommandAttribute>())
                {
                    var method = m;
                    foreach (var name in a.Commands)
                    {
                        RegisterCovalence(plugin, name, (p, c, args) => Invoke(plugin, method, p, c, args), perms);
                    }
                }
            }
        }

        private static object Invoke(Plugin plugin, MethodInfo method, params object[] args)
        {
            var ps = method.GetParameters();
            var call = new object[ps.Length];
            Array.Copy(args, call, Math.Min(args.Length, ps.Length));
            try
            {
                return method.Invoke(plugin, call);
            }
            catch (TargetInvocationException tie)
            {
                BRLog.Error(plugin.Name, "Command " + method.Name + " threw", tie.InnerException ?? tie);
                return null;
            }
        }

        private static string Quote(string s) => s.IndexOf(' ') >= 0 ? "\"" + s.Replace("\"", "\\\"") + "\"" : s;
    }
}
