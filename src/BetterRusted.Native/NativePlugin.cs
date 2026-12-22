using System;
using System.Collections.Generic;
using BetterRusted.Plugins;

namespace BetterRusted.Native
{
    /// <summary>State of one loaded native library.</summary>
    internal sealed class NativePlugin
    {
        public NativePlugin(BRPluginInfo info)
        {
            Info = info;
        }

        public BRPluginInfo Info { get; }

        public ulong Handle { get; set; }

        public IntPtr Library { get; set; }

        public string? ShadowPath { get; set; }

        public Interop.PluginInitFn? Init { get; set; }

        public Interop.PluginShutdownFn? Shutdown { get; set; }

        public Interop.PluginOnHookFn? OnHook { get; set; }

        public BRPluginContext? Context { get; set; }

        public Dictionary<string, string> Kv { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public Dictionary<ulong, Action<string>> Invocations { get; } = new Dictionary<ulong, Action<string>>();

        /// <summary>Command callbacks kept alive while registered.</summary>
        public List<Interop.CommandFn> CommandCallbacks { get; } = new List<Interop.CommandFn>();

        /// <summary>Timer callbacks kept alive while the plugin is loaded, and the timers by id.</summary>
        public List<Interop.TimerFn> TimerCallbacks { get; } = new List<Interop.TimerFn>();

        public Dictionary<ulong, BetterRusted.Timers.BRTimer> Timers { get; } = new Dictionary<ulong, BetterRusted.Timers.BRTimer>();

        public int Generation { get; set; }

        /// <summary>Host functions already reported as refused by the capability check.</summary>
        public HashSet<string> DeniedLogged { get; } = new HashSet<string>(StringComparer.Ordinal);

        public bool IsLoaded => Handle != 0;
    }
}
