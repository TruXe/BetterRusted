using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterRusted.Hooks;
using BetterRusted.Logging;
using BetterRusted.Plugins;
using BetterRusted.Threading;

namespace BetterRusted.Native
{
    /// <summary>
    /// Loads native plugins from betterrusted/native. Each load uses a uniquely named shadow copy so the original file can be
    /// replaced while the server runs (Windows locks loaded DLLs) and so dlopen does not return a cached handle on reload.
    /// </summary>
    public sealed class NativePluginRuntime : IBRPluginRuntime, IDisposable
    {
        private const string Source = "NativePlugins";
        private static readonly Regex NamePattern = new Regex("^[A-Za-z0-9_]{1,64}$", RegexOptions.Compiled);

        private readonly string _directory;
        private readonly string _shadowDirectory;
        private readonly Dictionary<string, NativePlugin> _plugins = new Dictionary<string, NativePlugin>(StringComparer.OrdinalIgnoreCase);
        private PluginWatcher? _watcher;

        /// <summary>Creates the runtime for <paramref name="directory"/>.</summary>
        public NativePluginRuntime(string directory)
        {
            _directory = directory;
            _shadowDirectory = Path.Combine(directory, ".shadow");
        }

        /// <inheritdoc />
        public BRPluginKind Kind => BRPluginKind.Native;

        /// <inheritdoc />
        public IEnumerable<BRPluginInfo> Plugins => _plugins.Values.Select(p => p.Info).ToList();

        /// <summary>Discovers and loads every library, then watches for changes. Main thread.</summary>
        public void Start()
        {
            MainThread.Assert("NativePluginRuntime.Start");
            Directory.CreateDirectory(_directory);
            if (Directory.Exists(_shadowDirectory))
            {
                foreach (var stale in Directory.GetFiles(_shadowDirectory))
                {
                    TryDelete(stale);
                }
            }
            Directory.CreateDirectory(_shadowDirectory);
            NativeCrashGuard.Start(Path.Combine(_directory, ".state"));
            foreach (var file in Directory.GetFiles(_directory, "*" + NativeLibraryLoader.Extension))
            {
                LoadUnlessDisabled(Discover(file).Info.Name);
            }
            _watcher = new PluginWatcher(_directory, new[] { "*" + NativeLibraryLoader.Extension }, TimeSpan.FromMilliseconds(750),
                (path, deleted) => MainThread.Post(() => OnFileChanged(path, deleted)));
        }

        /// <inheritdoc />
        public void Load(string name)
        {
            // An explicit load (panel, console) re-enables a plugin that was disabled after a crash.
            NativeCrashGuard.Enable(name);
            LoadInternal(name);
        }

        private void LoadUnlessDisabled(string name)
        {
            if (NativeCrashGuard.IsDisabled(name, out var reason))
            {
                if (_plugins.TryGetValue(name, out var p))
                {
                    p.Info.State = BRPluginState.LoadError;
                    p.Info.LastError = reason;
                }
                BRLog.Warning(Source, name + " not loaded: " + reason);
                return;
            }
            LoadInternal(name);
        }

        private void LoadInternal(string name)
        {
            MainThread.Assert("Load");
            if (!_plugins.TryGetValue(name, out var p))
            {
                throw new ArgumentException("Unknown native plugin '" + name + "'");
            }
            var problems = new List<string>();
            p.Info.Capabilities = BRPluginManifest.ReadCapabilities(p.Info.FilePath, problems);
            p.DeniedLogged.Clear();
            foreach (var problem in problems)
            {
                BRLog.Warning(name, problem);
            }
            if (p.IsLoaded)
            {
                UnloadPlugin(p);
            }
            if (!OpenLibrary(p))
            {
                return;
            }
            var pluginName = p.Info.Name;
            var store = BRServices.DataStore;
            Task.Run(async () =>
            {
                var kv = new Dictionary<string, string>(StringComparer.Ordinal);
                if (store != null)
                {
                    try
                    {
                        foreach (var key in await store.KeysAsync(pluginName).ConfigureAwait(false))
                        {
                            var v = await store.GetAsync(pluginName, key).ConfigureAwait(false);
                            if (v != null)
                            {
                                kv[key] = v;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        BRLog.Warning(pluginName, "Stored data unavailable; starting with empty data: " + ex.Message);
                    }
                }
                MainThread.Post(() => Initialize(p, kv));
            });
        }

        /// <inheritdoc />
        public void Unload(string name)
        {
            MainThread.Assert("Unload");
            if (_plugins.TryGetValue(name, out var p) && (p.IsLoaded || p.Library != IntPtr.Zero))
            {
                UnloadPlugin(p);
                p.Info.State = BRPluginState.Unloaded;
            }
        }

        /// <inheritdoc />
        public void UnloadAll()
        {
            foreach (var p in _plugins.Values.ToList())
            {
                Unload(p.Info.Name);
            }
            NativeCrashGuard.Stop();
        }

        /// <inheritdoc />
        public void NotifyServerReady()
        {
        }

        /// <inheritdoc />
        public void Dispose() => _watcher?.Dispose();

        private NativePlugin Discover(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!_plugins.TryGetValue(name, out var p))
            {
                p = new NativePlugin(new BRPluginInfo(name, BRPluginKind.Native, path));
                _plugins[name] = p;
            }
            return p;
        }

        private void OnFileChanged(string path, bool deleted)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (deleted)
            {
                if (_plugins.TryGetValue(name, out var gone))
                {
                    Unload(name);
                    _plugins.Remove(name);
                }
                return;
            }
            Discover(path);
            BRLog.Info(Source, name + " changed on disk; reloading");
            NativeCrashGuard.Enable(name);
            LoadInternal(name);
        }

        private bool OpenLibrary(NativePlugin p)
        {
            p.Generation++;
            var shadow = Path.Combine(_shadowDirectory, p.Info.Name + ".g" + p.Generation + "." + DateTime.UtcNow.Ticks.ToString("x") + NativeLibraryLoader.Extension);
            try
            {
                File.Copy(p.Info.FilePath, shadow, true);
                p.ShadowPath = shadow;
                p.Library = NativeLibraryLoader.Open(shadow);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is DllNotFoundException || ex is BadImageFormatException)
            {
                Fail(p, ex.Message);
                return false;
            }

            var info = NativeLibraryLoader.Symbol(p.Library, "br_plugin_info");
            var init = NativeLibraryLoader.Symbol(p.Library, "br_plugin_init");
            var shutdown = NativeLibraryLoader.Symbol(p.Library, "br_plugin_shutdown");
            var onHook = NativeLibraryLoader.Symbol(p.Library, "br_plugin_on_hook");
            var missing = new List<string>();
            if (info == IntPtr.Zero) missing.Add("br_plugin_info");
            if (init == IntPtr.Zero) missing.Add("br_plugin_init");
            if (shutdown == IntPtr.Zero) missing.Add("br_plugin_shutdown");
            if (onHook == IntPtr.Zero) missing.Add("br_plugin_on_hook");
            if (missing.Count > 0)
            {
                Fail(p, "Missing exports: " + string.Join(", ", missing));
                CloseLibrary(p);
                return false;
            }

            var metaPtr = Marshal.GetDelegateForFunctionPointer<Interop.PluginInfoFn>(info)();
            if (metaPtr == IntPtr.Zero)
            {
                Fail(p, "br_plugin_info returned NULL");
                CloseLibrary(p);
                return false;
            }
            var structSize = (uint)Marshal.ReadInt32(metaPtr);
            if (structSize < Marshal.SizeOf<Interop.BrPluginMeta>())
            {
                Fail(p, "br_plugin_meta.struct_size " + structSize + " is smaller than " + Marshal.SizeOf<Interop.BrPluginMeta>());
                CloseLibrary(p);
                return false;
            }
            var meta = Marshal.PtrToStructure<Interop.BrPluginMeta>(metaPtr);
            if (meta.ApiVersion != Interop.ApiVersion)
            {
                Fail(p, "Built against ABI version " + meta.ApiVersion + "; host provides " + Interop.ApiVersion);
                CloseLibrary(p);
                return false;
            }
            if (!Interop.TryReadCString(meta.Name, 64, out var declaredName) || !NamePattern.IsMatch(declaredName) ||
                !Interop.TryReadCString(meta.Version, 64, out var version) ||
                !Interop.TryReadCString(meta.Author, 128, out var author))
            {
                Fail(p, "br_plugin_meta has an invalid name, version or author");
                CloseLibrary(p);
                return false;
            }
            Interop.TryReadCString(meta.Description, 512, out var description);
            p.Info.Version = version;
            p.Info.Author = author;
            p.Info.Description = description;
            if (!string.Equals(declaredName, p.Info.Name, StringComparison.OrdinalIgnoreCase))
            {
                BRLog.Warning(p.Info.Name, "Declared name '" + declaredName + "' differs from the file name; the file name is used");
            }
            p.Init = Marshal.GetDelegateForFunctionPointer<Interop.PluginInitFn>(init);
            p.Shutdown = Marshal.GetDelegateForFunctionPointer<Interop.PluginShutdownFn>(shutdown);
            p.OnHook = Marshal.GetDelegateForFunctionPointer<Interop.PluginOnHookFn>(onHook);
            return true;
        }

        private void Initialize(NativePlugin p, Dictionary<string, string> kv)
        {
            if (p.Library == IntPtr.Zero || p.Init == null)
            {
                return;
            }
            p.Kv = kv;
            p.Context = new BRPluginContext(p.Info.Name);
            NativeHost.Register(p);
            int rc;
            var guard = NativeCrashGuard.Enter(p.Info.Name, -1);
            try
            {
                rc = p.Init(NativeHost.Table, p.Handle);
            }
            catch (Exception ex)
            {
                rc = Interop.ErrInternal;
                BRLog.Error(p.Info.Name, "br_plugin_init threw", ex);
            }
            finally
            {
                NativeCrashGuard.Exit(guard);
            }
            if (rc != Interop.Ok)
            {
                p.Context.Dispose();
                p.Context = null;
                NativeHost.Unregister(p);
                CloseLibrary(p);
                Fail(p, "br_plugin_init returned " + rc);
                return;
            }
            p.Info.State = BRPluginState.Loaded;
            p.Info.LastError = null;
            p.Info.LoadedAtUtc = DateTime.UtcNow;
            p.Info.LoadCount++;
            BRLog.Info(Source, "Loaded native " + p.Info.Name + " " + p.Info.Version + " by " + p.Info.Author);
            BRHooks.PluginLoaded.Invoke(p.Info.Name);
        }

        private void UnloadPlugin(NativePlugin p)
        {
            if (p.IsLoaded)
            {
                var guard = NativeCrashGuard.Enter(p.Info.Name, -2);
                try
                {
                    p.Shutdown?.Invoke();
                }
                catch (Exception ex)
                {
                    BRLog.Error(p.Info.Name, "br_plugin_shutdown threw", ex);
                }
                finally
                {
                    NativeCrashGuard.Exit(guard);
                }
                p.Context?.Dispose();
                p.Context = null;
                NativeHost.Unregister(p);
                p.CommandCallbacks.Clear();
                p.Timers.Clear();
                p.TimerCallbacks.Clear();
                p.Invocations.Clear();
                BRLog.Info(Source, "Unloaded native " + p.Info.Name);
                BRHooks.PluginUnloaded.Invoke(p.Info.Name);
            }
            CloseLibrary(p);
        }

        private static void CloseLibrary(NativePlugin p)
        {
            p.Init = null;
            p.Shutdown = null;
            p.OnHook = null;
            if (p.Library != IntPtr.Zero)
            {
                NativeLibraryLoader.Close(p.Library);
                p.Library = IntPtr.Zero;
            }
            if (p.ShadowPath != null)
            {
                TryDelete(p.ShadowPath);
                p.ShadowPath = null;
            }
        }

        private static void Fail(NativePlugin p, string message)
        {
            p.Info.State = BRPluginState.LoadError;
            p.Info.LastError = message;
            BRLog.Error(p.Info.Name, "Native load failed: " + message);
        }

        private static void TryDelete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
