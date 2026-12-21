using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using BetterRusted.Rust;

namespace BetterRusted.Bootstrap
{
    /// <summary>
    /// Entry point loaded by the dedicated server from the HarmonyMods folder.
    /// UNVERIFIED: the IHarmonyModHooks interface, its OnLoaded/OnUnloaded members and their argument types are taken from
    /// the Rust.Harmony assembly as believed at the time of writing; verify against the installed server build.
    /// </summary>
    public sealed class HarmonyEntry : IHarmonyModHooks
    {
        private const string HarmonyId = "com.szeiner.betterrusted";
        private static string _libDir = string.Empty;

        /// <summary>Called by the server after the mod assembly is loaded.</summary>
        public void OnLoaded(OnHarmonyModLoadedArgs args)
        {
            try
            {
                var root = Path.Combine(Environment.CurrentDirectory, "betterrusted");
                _libDir = Path.Combine(root, "lib");
                AppDomain.CurrentDomain.AssemblyResolve += ResolveFromLib;
                Startup(root);
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[BetterRusted] Startup failed; the server continues without BetterRusted: " + ex);
            }
        }

        /// <summary>Called by the server when the mod is unloaded.</summary>
        public void OnUnloaded(OnHarmonyModUnloadedArgs args)
        {
            try
            {
                Teardown();
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogError("[BetterRusted] Unload failed: " + ex);
            }
        }

        // Kept out of line so the framework assemblies are resolved only after the resolver is installed.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Startup(string root)
        {
            BRHost.Start(root, new RustGameServer(), new UnityConsoleSink());
            RustIntegration.Install(HarmonyId, BRHost.Tick, BRHost.Shutdown);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Teardown()
        {
            RustIntegration.Uninstall();
            BRHost.Shutdown();
        }

        private static Assembly? ResolveFromLib(object? sender, ResolveEventArgs e)
        {
            var name = new AssemblyName(e.Name).Name;
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }
            var path = Path.Combine(_libDir, name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        }
    }
}
