using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterRusted.Hooks;
using BetterRusted.Logging;
using BetterRusted.Plugins;
using BetterRusted.Threading;

namespace BetterRusted.CSharp
{
    /// <summary>
    /// Loads C# plugins from .cs (compiled out of process) and prebuilt .dll files, with dependency ordering and hot reload.
    /// All state is owned by the main thread; compilation and file polling run in the background and post back.
    /// </summary>
    public sealed class CSharpPluginRuntime : IBRPluginRuntime, IDisposable
    {
        private const string Source = "CSharpPlugins";

        private static readonly Regex DependencyPattern = new Regex(
            "\\[\\s*(?:BetterRusted\\.CSharp\\.)?BetterDependency(?:Attribute)?\\s*\\(\\s*\"([^\"]+)\"", RegexOptions.Compiled);

        private readonly string _directory;
        private readonly CompilerClient _compiler;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private PluginWatcher? _watcher;

        /// <summary>Creates the runtime.</summary>
        /// <param name="pluginDirectory">betterrusted/plugins.</param>
        /// <param name="compilerPath">Path of the BetterRusted.Compiler executable.</param>
        public CSharpPluginRuntime(string pluginDirectory, string compilerPath)
        {
            _directory = pluginDirectory;
            _compiler = new CompilerClient(compilerPath);
        }

        /// <inheritdoc />
        public BRPluginKind Kind => BRPluginKind.CSharp;

        /// <inheritdoc />
        public IEnumerable<BRPluginInfo> Plugins => _entries.Values.Select(e => e.Info).ToList();

        /// <summary>Discovers and loads every plugin, then starts watching for changes. Main thread.</summary>
        public void Start()
        {
            MainThread.Assert("CSharpPluginRuntime.Start");
            Directory.CreateDirectory(_directory);
            if (!_compiler.IsAvailable)
            {
                BRLog.Warning(Source, ".cs plugins cannot be compiled: compiler missing. Prebuilt .dll plugins still load.");
            }
            foreach (var file in Directory.GetFiles(_directory, "*.dll").Concat(Directory.GetFiles(_directory, "*.cs")))
            {
                Discover(file);
            }
            foreach (var e in _entries.Values.Where(e => !e.IsSource).ToList())
            {
                LoadDll(e);
            }
            var sources = _entries.Values.Where(e => e.IsSource).Select(e => e.Info.Name).ToList();
            CompileAndActivate(sources);
            _watcher = new PluginWatcher(_directory, new[] { "*.cs", "*.dll" }, TimeSpan.FromMilliseconds(500),
                (path, deleted) => MainThread.Post(() => OnFileChanged(path, deleted)));
        }

        /// <inheritdoc />
        public void Load(string name)
        {
            MainThread.Assert("Load");
            if (!_entries.TryGetValue(name, out var e))
            {
                throw new ArgumentException("Unknown C# plugin '" + name + "'");
            }
            if (e.IsSource)
            {
                CompileAndActivate(new List<string> { e.Info.Name });
            }
            else
            {
                LoadDll(e);
            }
        }

        /// <inheritdoc />
        public void Unload(string name)
        {
            MainThread.Assert("Unload");
            if (_entries.TryGetValue(name, out var e))
            {
                UnloadWithDependents(e, new List<Entry>());
            }
        }

        /// <inheritdoc />
        public void UnloadAll()
        {
            foreach (var e in _entries.Values.ToList())
            {
                UnloadWithDependents(e, new List<Entry>());
            }
        }

        /// <inheritdoc />
        public void NotifyServerReady()
        {
            foreach (var e in _entries.Values.Where(x => x.Instance != null).ToList())
            {
                try
                {
                    e.Instance!.CallOnServerReady();
                }
                catch (Exception ex)
                {
                    BRLog.Error(e.Info.Name, "OnServerReady threw", ex);
                }
            }
        }

        /// <inheritdoc />
        public void Dispose() => _watcher?.Dispose();

        /// <summary>Orders plugins so dependencies come first. Plugins in a cycle or with missing dependencies go to <paramref name="blocked"/>.</summary>
        internal static List<string> TopologicalOrder(IDictionary<string, List<string>> dependencies, ISet<string> available, out Dictionary<string, string> blocked)
        {
            var order = new List<string>();
            blocked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var blockedLocal = blocked;

            bool Visit(string n, Stack<string> path)
            {
                if (state.TryGetValue(n, out var s))
                {
                    if (s == 1)
                    {
                        blockedLocal[n] = "dependency cycle: " + string.Join(" -> ", path.Reverse().Concat(new[] { n }));
                        return false;
                    }
                    return !blockedLocal.ContainsKey(n);
                }
                state[n] = 1;
                path.Push(n);
                var ok = true;
                if (dependencies.TryGetValue(n, out var deps))
                {
                    foreach (var d in deps)
                    {
                        if (!dependencies.ContainsKey(d) && !available.Contains(d))
                        {
                            blockedLocal[n] = "missing dependency '" + d + "'";
                            ok = false;
                            continue;
                        }
                        if (dependencies.ContainsKey(d) && !Visit(d, path))
                        {
                            if (!blockedLocal.ContainsKey(n))
                            {
                                blockedLocal[n] = "dependency '" + d + "' cannot load";
                            }
                            ok = false;
                        }
                    }
                }
                path.Pop();
                state[n] = 2;
                if (ok)
                {
                    order.Add(n);
                }
                return ok;
            }

            foreach (var n in dependencies.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                Visit(n, new Stack<string>());
            }
            return order;
        }

        /// <summary>Reads [BetterDependency("X")] declarations from source text.</summary>
        internal static List<string> ScanDependencies(string source) =>
            DependencyPattern.Matches(source).Cast<Match>().Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private Entry? Discover(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var isSource = path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
            if (_entries.TryGetValue(name, out var existing))
            {
                if (existing.Info.FilePath != path)
                {
                    if (isSource && !existing.IsSource)
                    {
                        BRLog.Warning(Source, "Both " + name + ".cs and " + name + ".dll exist; using the .cs source");
                        existing.IsSource = true;
                        existing.Info.FilePath = path;
                    }
                    else if (!isSource && existing.IsSource)
                    {
                        BRLog.Warning(Source, "Both " + name + ".cs and " + name + ".dll exist; using the .cs source");
                        return null;
                    }
                }
                return existing;
            }
            var e = new Entry(new BRPluginInfo(name, BRPluginKind.CSharp, path), isSource);
            _entries[name] = e;
            return e;
        }

        private void OnFileChanged(string path, bool deleted)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (deleted)
            {
                if (_entries.TryGetValue(name, out var gone) && string.Equals(gone.Info.FilePath, path, StringComparison.Ordinal))
                {
                    BRLog.Info(Source, name + " removed from disk; unloading");
                    UnloadWithDependents(gone, new List<Entry>());
                    _entries.Remove(name);
                }
                return;
            }
            var e = Discover(path);
            if (e == null || !string.Equals(e.Info.FilePath, path, StringComparison.Ordinal))
            {
                return;
            }
            BRLog.Info(Source, name + " changed on disk; reloading");
            Load(name);
        }

        private void CompileAndActivate(List<string> names)
        {
            foreach (var busy in names.Select(n => _entries[n]).Where(e => e.CompileInFlight))
            {
                busy.RecompileQueued = true;
            }
            var targets = names.Select(n => _entries[n]).Where(e => e.IsSource && !e.CompileInFlight).ToList();
            if (targets.Count == 0)
            {
                return;
            }

            var deps = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in targets)
            {
                string text;
                try
                {
                    text = File.ReadAllText(e.Info.FilePath, Encoding.UTF8);
                }
                catch (IOException ex)
                {
                    Fail(e, BRPluginState.CompileError, "Cannot read source: " + ex.Message);
                    continue;
                }
                sources[e.Info.Name] = text;
                deps[e.Info.Name] = ScanDependencies(text);
            }
            var available = new HashSet<string>(_entries.Values.Where(x => x.Instance != null).Select(x => x.Info.Name), StringComparer.OrdinalIgnoreCase);
            var order = TopologicalOrder(deps, available, out var blocked);
            foreach (var kv in blocked)
            {
                Fail(_entries[kv.Key], BRPluginState.LoadError, kv.Value);
            }

            var requests = new List<CompileRequest>();
            var inBatch = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in order)
            {
                var e = _entries[name];
                e.Generation++;
                var asmName = "BRPlugin." + Sanitize(name) + ".g" + e.Generation + "." + DateTime.UtcNow.Ticks.ToString("x");
                var req = new CompileRequest(name, asmName, e.Info.FilePath, sources[name]);
                foreach (var d in deps[name])
                {
                    if (inBatch.TryGetValue(d, out var batchAsm))
                    {
                        req.BatchReferences.Add(batchAsm);
                    }
                    else if (_entries.TryGetValue(d, out var de) && de.Image != null)
                    {
                        req.ImageReferences.Add(de.Image);
                    }
                }
                inBatch[name] = asmName;
                e.CompileInFlight = true;
                e.Info.Dependencies = deps[name];
                if (e.Instance == null)
                {
                    e.Info.State = BRPluginState.Compiling;
                }
                requests.Add(req);
            }
            if (requests.Count == 0)
            {
                return;
            }

            var referencePaths = ReferencePaths();
            BRLog.Info(Source, "Compiling " + string.Join(", ", requests.Select(r => r.Plugin)));
            Task.Run(async () =>
            {
                List<CompileResult> results;
                try
                {
                    results = await _compiler.CompileAsync(requests, referencePaths).ConfigureAwait(false);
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
                    CompileAndActivate(new List<string> { e.Info.Name });
                    continue;
                }
                if (!r.Success)
                {
                    var message = string.Join("\n", r.Diagnostics);
                    if (e.Instance != null)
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
                foreach (var w in r.Diagnostics)
                {
                    BRLog.Debug(e.Info.Name, w);
                }
                Activate(e, r.Assembly!, r.Symbols);
            }
        }

        private void LoadDll(Entry e)
        {
            byte[] image;
            byte[]? symbols = null;
            try
            {
                image = File.ReadAllBytes(e.Info.FilePath);
                var pdb = Path.ChangeExtension(e.Info.FilePath, ".pdb");
                if (File.Exists(pdb))
                {
                    symbols = File.ReadAllBytes(pdb);
                }
            }
            catch (IOException ex)
            {
                Fail(e, BRPluginState.LoadError, "Cannot read assembly: " + ex.Message);
                return;
            }
            e.Generation++;
            Activate(e, image, symbols);
        }

        private void Activate(Entry e, byte[] image, byte[]? symbols)
        {
            Assembly asm;
            Type type;
            try
            {
                asm = symbols == null ? Assembly.Load(image) : Assembly.Load(image, symbols);
                var candidates = asm.GetTypes().Where(t => typeof(BetterPlugin).IsAssignableFrom(t) && !t.IsAbstract).ToList();
                if (candidates.Count != 1)
                {
                    Fail(e, BRPluginState.LoadError, "Expected exactly one BetterPlugin class, found " + candidates.Count);
                    return;
                }
                type = candidates[0];
            }
            catch (Exception ex)
            {
                Fail(e, BRPluginState.LoadError, "Assembly load failed: " + Describe(ex));
                return;
            }

            var meta = type.GetCustomAttribute<BetterPluginAttribute>();
            if (meta == null)
            {
                Fail(e, BRPluginState.LoadError, type.Name + " is missing [BetterPlugin(name, version, author)]");
                return;
            }
            var declaredDeps = type.GetCustomAttributes<BetterDependencyAttribute>().Select(d => d.Plugin).ToList();
            var missing = declaredDeps.Where(d => !_entries.TryGetValue(d, out var de) || de.Instance == null || ReferenceEquals(de, e)).ToList();
            if (missing.Count > 0)
            {
                Fail(e, BRPluginState.LoadError, "Missing dependencies: " + string.Join(", ", missing));
                return;
            }

            var dependents = new List<Entry>();
            if (e.Instance != null)
            {
                UnloadWithDependents(e, dependents);
            }

            var context = new BRPluginContext(e.Info.Name);
            try
            {
                var instance = (BetterPlugin)Activator.CreateInstance(type, true)!;
                e.Info.Version = meta.Version;
                e.Info.Author = meta.Author;
                e.Info.Description = meta.Description;
                e.Info.Dependencies = declaredDeps;
                var manifestProblems = new List<string>();
                e.Info.Capabilities = BRPluginManifest.ReadCapabilities(e.Info.FilePath, manifestProblems);
                foreach (var problem in manifestProblems)
                {
                    BRLog.Warning(e.Info.Name, problem);
                }
                instance.Attach(context, e.Info);
                BindHooks(instance, type, context);
                instance.CallOnLoad();
                e.Instance = instance;
                e.Context = context;
                e.Image = image;
                e.Info.State = BRPluginState.Loaded;
                e.Info.LastError = null;
                e.Info.LoadedAtUtc = DateTime.UtcNow;
                e.Info.LoadCount++;
                BRLog.Info(Source, "Loaded " + meta.Name + " " + meta.Version + " by " + meta.Author + (e.Info.LoadCount > 1 ? " (reload " + (e.Info.LoadCount - 1) + ")" : ""));
                if (BRServices.ServerReady)
                {
                    instance.CallOnServerReady();
                }
            }
            catch (Exception ex)
            {
                context.Dispose();
                e.Instance = null;
                e.Context = null;
                Fail(e, BRPluginState.LoadError, Describe(ex));
                return;
            }
            BRHooks.PluginLoaded.Invoke(e.Info.Name);

            foreach (var d in dependents)
            {
                if (d.IsSource)
                {
                    CompileAndActivate(new List<string> { d.Info.Name });
                }
                else
                {
                    LoadDll(d);
                }
            }
        }

        internal static void BindHooks(BetterPlugin instance, Type type, BRPluginContext context)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            // Manifest hooks (raw game arguments): all overloads of one name share one subscription, chosen per call by argument types.
            var gameHooks = new Dictionary<string, (List<MethodInfo> methods, int priority)>(StringComparer.Ordinal);
            for (var t = type; t != null && t != typeof(BetterPlugin); t = t.BaseType)
            {
                foreach (var m in t.GetMethods(flags))
                {
                    var attrs = m.GetCustomAttributes<BetterHookAttribute>().ToList();
                    if (attrs.Count > 0)
                    {
                        foreach (var a in attrs)
                        {
                            var slot = BRHooks.Find(a.Hook);
                            if (slot != null)
                            {
                                context.Track(slot.SubscribeMethod(context, m, instance, a.Priority));
                            }
                            else if (GameHooks.Find(a.Hook) != null)
                            {
                                AddGameHook(gameHooks, a.Hook, m, a.Priority);
                            }
                            else
                            {
                                throw new InvalidOperationException("Unknown hook '" + a.Hook + "' on " + m.Name);
                            }
                        }
                        continue;
                    }
                    var byName = BRHooks.Find(m.Name);
                    if (byName != null)
                    {
                        context.Track(byName.SubscribeMethod(context, m, instance, 0));
                    }
                    else if (GameHooks.Find(m.Name) != null && HookInvoker.IsBindable(m))
                    {
                        AddGameHook(gameHooks, m.Name, m, 0);
                    }
                }
            }
            foreach (var kv in gameHooks)
            {
                context.Track(GameHooks.Find(kv.Key)!.Subscribe(context, HookInvoker.ForMethods(kv.Value.methods, instance), kv.Value.priority));
            }
        }

        private static void AddGameHook(Dictionary<string, (List<MethodInfo> methods, int priority)> map, string hook, MethodInfo m, int priority)
        {
            if (!map.TryGetValue(hook, out var entry))
            {
                entry = (new List<MethodInfo>(), priority);
            }
            entry.methods.Add(m);
            map[hook] = (entry.methods, Math.Max(entry.priority, priority));
        }

        private void UnloadWithDependents(Entry e, List<Entry> unloadedDependents)
        {
            foreach (var d in _entries.Values.Where(x => x.Instance != null && !ReferenceEquals(x, e) &&
                                                         x.Info.Dependencies.Contains(e.Info.Name, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                UnloadWithDependents(d, unloadedDependents);
                unloadedDependents.Add(d);
            }
            if (e.Instance == null)
            {
                return;
            }
            try
            {
                e.Instance.CallOnUnload();
            }
            catch (Exception ex)
            {
                BRLog.Error(e.Info.Name, "OnUnload threw", ex);
            }
            e.Context?.Dispose();
            e.Instance = null;
            e.Context = null;
            e.Info.State = BRPluginState.Unloaded;
            BRLog.Info(Source, "Unloaded " + e.Info.Name);
            BRHooks.PluginUnloaded.Invoke(e.Info.Name);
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
                if (string.IsNullOrEmpty(location) || !File.Exists(location))
                {
                    continue;
                }
                if (seen.Add(a.GetName().Name ?? location))
                {
                    list.Add(location);
                }
            }
            return list;
        }

        private static string Sanitize(string name) => Regex.Replace(name, "[^A-Za-z0-9_]", "_");

        private static string Describe(Exception ex)
        {
            if (ex is TargetInvocationException tie && tie.InnerException != null)
            {
                ex = tie.InnerException;
            }
            if (ex is ReflectionTypeLoadException rtle)
            {
                return "Type load failed: " + string.Join("; ", rtle.LoaderExceptions.Where(x => x != null).Select(x => x!.Message).Distinct());
            }
            return ex.GetType().Name + ": " + ex.Message + "\n" + ex.StackTrace;
        }

        private sealed class Entry
        {
            public Entry(BRPluginInfo info, bool isSource)
            {
                Info = info;
                IsSource = isSource;
            }

            public BRPluginInfo Info { get; }

            public bool IsSource { get; set; }

            public BetterPlugin? Instance { get; set; }

            public BRPluginContext? Context { get; set; }

            public byte[]? Image { get; set; }

            public int Generation { get; set; }

            public bool CompileInFlight { get; set; }

            public bool RecompileQueued { get; set; }
        }
    }
}
