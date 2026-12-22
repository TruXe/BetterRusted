using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterRusted.Plugins
{
    /// <summary>Plugin implementation language.</summary>
    public enum BRPluginKind
    {
        /// <summary>C# source or assembly.</summary>
        CSharp,
        /// <summary>Native shared library through the C ABI.</summary>
        Native,
        /// <summary>Oxide/uMod C# plugin run by the compatibility layer.</summary>
        Oxide
    }

    /// <summary>Lifecycle state.</summary>
    public enum BRPluginState
    {
        /// <summary>Found on disk, not loaded yet.</summary>
        Discovered,
        /// <summary>Being compiled.</summary>
        Compiling,
        /// <summary>Running.</summary>
        Loaded,
        /// <summary>Compilation failed.</summary>
        CompileError,
        /// <summary>Loading or initialization failed.</summary>
        LoadError,
        /// <summary>Unloaded by request.</summary>
        Unloaded
    }

    /// <summary>Status of one plugin. Mutated only on the main thread; read anywhere.</summary>
    public sealed class BRPluginInfo
    {
        /// <summary>Creates an entry.</summary>
        public BRPluginInfo(string name, BRPluginKind kind, string filePath)
        {
            Name = name;
            Kind = kind;
            FilePath = filePath;
        }

        /// <summary>Unique name.</summary>
        public string Name { get; }

        /// <summary>Language.</summary>
        public BRPluginKind Kind { get; }

        /// <summary>Source or library path.</summary>
        public string FilePath { get; set; }

        /// <summary>Declared version.</summary>
        public string Version { get; set; } = "0.0.0";

        /// <summary>Declared author.</summary>
        public string Author { get; set; } = string.Empty;

        /// <summary>Declared description.</summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>Current state.</summary>
        public BRPluginState State { get; set; } = BRPluginState.Discovered;

        /// <summary>Last compile or load error.</summary>
        public string? LastError { get; set; }

        /// <summary>UTC time of the last successful load.</summary>
        public DateTime? LoadedAtUtc { get; set; }

        /// <summary>Successful loads since server start.</summary>
        public int LoadCount { get; set; }

        /// <summary>Names of plugins this one depends on.</summary>
        public List<string> Dependencies { get; set; } = new List<string>();

        /// <summary>Capabilities declared in the plugin manifest; null when the plugin has no manifest (unrestricted).</summary>
        public List<string>? Capabilities { get; set; }
    }

    /// <summary>A plugin runtime (C# or native). Every method runs on the main thread.</summary>
    public interface IBRPluginRuntime
    {
        /// <summary>Language handled.</summary>
        BRPluginKind Kind { get; }

        /// <summary>Known plugins.</summary>
        IEnumerable<BRPluginInfo> Plugins { get; }

        /// <summary>Loads (or reloads) a plugin by name.</summary>
        void Load(string name);

        /// <summary>Unloads a plugin by name.</summary>
        void Unload(string name);

        /// <summary>Unloads everything (server shutdown).</summary>
        void UnloadAll();

        /// <summary>Delivers OnServerReady to every loaded plugin.</summary>
        void NotifyServerReady();
    }

    /// <summary>All runtimes behind one facade for the admin panel.</summary>
    public sealed class BRPluginCatalog
    {
        private readonly List<IBRPluginRuntime> _runtimes = new List<IBRPluginRuntime>();

        /// <summary>Adds a runtime.</summary>
        public void AddRuntime(IBRPluginRuntime runtime) => _runtimes.Add(runtime);

        /// <summary>Every known plugin.</summary>
        public List<BRPluginInfo> All() => _runtimes.SelectMany(r => r.Plugins).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();

        /// <summary>Finds a plugin by name (case-insensitive).</summary>
        public BRPluginInfo? Find(string name) =>
            _runtimes.SelectMany(r => r.Plugins).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Loads or reloads a plugin. Main thread only.</summary>
        public void Load(string name) => RuntimeFor(name).Load(Find(name)!.Name);

        /// <summary>Unloads a plugin. Main thread only.</summary>
        public void Unload(string name) => RuntimeFor(name).Unload(Find(name)!.Name);

        /// <summary>Unloads everything. Main thread only.</summary>
        public void UnloadAll()
        {
            foreach (var r in _runtimes)
            {
                r.UnloadAll();
            }
        }

        /// <summary>Notifies every runtime that the server is ready.</summary>
        public void NotifyServerReady()
        {
            foreach (var r in _runtimes)
            {
                r.NotifyServerReady();
            }
        }

        private IBRPluginRuntime RuntimeFor(string name)
        {
            var info = Find(name) ?? throw new ArgumentException("Unknown plugin '" + name + "'");
            // Several runtimes may share a kind name space (C# and Oxide plugins are both C#): pick the one that owns the plugin.
            return _runtimes.FirstOrDefault(r => r.Plugins.Any(p => ReferenceEquals(p, info))) ?? _runtimes.First(r => r.Kind == info.Kind);
        }
    }
}
