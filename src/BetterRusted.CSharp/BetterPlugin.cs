using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Commands;
using BetterRusted.Game;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Permissions;
using BetterRusted.Plugins;
using BetterRusted.Storage;
using BetterRusted.Threading;
using BetterRusted.Timers;

namespace BetterRusted.CSharp
{
    /// <summary>Declares plugin metadata. Required on every plugin class.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class BetterPluginAttribute : Attribute
    {
        /// <summary>Declares a plugin.</summary>
        /// <param name="name">Display name.</param>
        /// <param name="version">Semantic version, e.g. 1.2.0.</param>
        /// <param name="author">Author.</param>
        public BetterPluginAttribute(string name, string version, string author)
        {
            Name = name;
            Version = version;
            Author = author;
        }

        /// <summary>Display name.</summary>
        public string Name { get; }

        /// <summary>Version.</summary>
        public string Version { get; }

        /// <summary>Author.</summary>
        public string Author { get; }

        /// <summary>One-line description.</summary>
        public string Description { get; set; } = string.Empty;
    }

    /// <summary>Subscribes a method to a hook by name, regardless of the method's own name.</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
    public sealed class BetterHookAttribute : Attribute
    {
        /// <summary>Subscribes to <paramref name="hook"/>.</summary>
        public BetterHookAttribute(string hook)
        {
            Hook = hook;
        }

        /// <summary>Hook name, e.g. OnBetterPlayerChat.</summary>
        public string Hook { get; }

        /// <summary>Higher priority runs first. Default 0.</summary>
        public int Priority { get; set; }
    }

    /// <summary>Declares that this plugin requires another plugin to be loaded first.</summary>
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class BetterDependencyAttribute : Attribute
    {
        /// <summary>Declares a dependency on the plugin with file name <paramref name="plugin"/>.</summary>
        public BetterDependencyAttribute(string plugin)
        {
            Plugin = plugin;
        }

        /// <summary>Plugin file name without extension.</summary>
        public string Plugin { get; }
    }

    /// <summary>
    /// Base class of every C# plugin. Hooks are bound from methods named exactly like a hook (for example
    /// <c>OnBetterPlayerConnected</c>) and from methods marked <see cref="BetterHookAttribute"/>. All lifecycle methods,
    /// hooks, commands and timers run on the main thread.
    /// </summary>
    public abstract class BetterPlugin
    {
        private BRPluginContext? _context;
        private BRPluginInfo? _info;

        /// <summary>Plugin name (file name without extension).</summary>
        public string Name => _info?.Name ?? GetType().Name;

        /// <summary>Status entry shown in the admin panel.</summary>
        public BRPluginInfo Info => _info ?? throw new InvalidOperationException("Plugin is not attached");

        /// <summary>Registration tracker; everything registered through it is removed on unload.</summary>
        protected BRPluginContext Context => _context ?? throw new InvalidOperationException("Plugin is not attached");

        /// <summary>Game operations. Main thread only.</summary>
        protected IGameServer Server => BRServices.Game;

        /// <summary>Connected players.</summary>
        protected IReadOnlyList<BRPlayer> Players => BRServices.Game.OnlinePlayers;

        /// <summary>Permission service.</summary>
        protected BRPermissionService Permissions => BRServices.Permissions;

        /// <summary>
        /// Parameterized SQL access to the BetterRusted database. Await calls; never block the main thread on them.
        /// Throws when the data layer is not configured.
        /// </summary>
        protected IBRDatabase Database => BRServices.Database ?? throw new InvalidOperationException("Database is not configured");

        /// <summary>Called after hooks are bound. Register commands, permissions and timers here.</summary>
        protected virtual void OnLoad()
        {
        }

        /// <summary>Called before the plugin is detached. Registrations are removed automatically afterwards.</summary>
        protected virtual void OnUnload()
        {
        }

        /// <summary>Called once the server accepts connections, or right after OnLoad when it already does.</summary>
        protected virtual void OnServerReady()
        {
        }

        /// <summary>Writes an info line to the log.</summary>
        protected void Log(string message) => BRLog.Info(Name, message);

        /// <summary>Writes a warning line to the log.</summary>
        protected void LogWarning(string message) => BRLog.Warning(Name, message);

        /// <summary>Writes an error line to the log.</summary>
        protected void LogError(string message, Exception? ex = null)
        {
            if (ex == null)
            {
                BRLog.Error(Name, message);
            }
            else
            {
                BRLog.Error(Name, message, ex);
            }
        }

        /// <summary>Registers a chat command used as /name.</summary>
        /// <param name="name">Command name without slash.</param>
        /// <param name="handler">Handler.</param>
        /// <param name="permission">Permission required, or null for everyone.</param>
        /// <param name="description">Help text.</param>
        protected IDisposable ChatCommand(string name, BRCommandHandler handler, string? permission = null, string description = "") =>
            BRServices.Commands.RegisterChat(Context, name, handler, permission, description);

        /// <summary>Registers a console command (usable from the server console, RCON, the admin panel and F1 console).</summary>
        /// <param name="name">Command name, conventionally "pluginname.action".</param>
        /// <param name="handler">Handler.</param>
        /// <param name="permission">Permission required for player callers, or null.</param>
        /// <param name="description">Help text.</param>
        protected IDisposable ConsoleCommand(string name, BRCommandHandler handler, string? permission = null, string description = "") =>
            BRServices.Commands.RegisterConsole(Context, name, handler, permission, description);

        /// <summary>Declares a permission so it appears in the admin panel.</summary>
        protected void RegisterPermission(string permission) => BRServices.Permissions.Register(Context, permission);

        /// <summary>True when the player holds the permission.</summary>
        protected bool HasPermission(BRPlayer player, string permission) => BRServices.Permissions.HasPermission(player.SteamId, permission);

        /// <summary>Runs <paramref name="callback"/> once after <paramref name="seconds"/>.</summary>
        protected BRTimer Once(double seconds, Action callback) => BRServices.Timers.Once(Context, seconds, callback);

        /// <summary>Runs <paramref name="callback"/> every <paramref name="seconds"/>; <paramref name="times"/> 0 repeats forever.</summary>
        protected BRTimer Every(double seconds, Action callback, int times = 0) => BRServices.Timers.Every(Context, seconds, callback, times);

        /// <summary>Sends a chat message to every player.</summary>
        protected void Broadcast(string message) => BRServices.Game.Broadcast(message);

        /// <summary>
        /// Loads betterrusted/config/plugins/&lt;Name&gt;.json, adding missing keys from <paramref name="defaults"/>.
        /// Returns <paramref name="defaults"/> and logs an error when the file is malformed.
        /// </summary>
        protected JsonObject LoadConfig(JsonObject defaults)
        {
            try
            {
                return new BRPluginConfig(BRServices.Paths.PluginConfigDir, Name).Load(defaults);
            }
            catch (Exception ex)
            {
                LogError("Config file is invalid; using defaults", ex);
                return defaults;
            }
        }

        /// <summary>Writes the plugin config file.</summary>
        protected void SaveConfig(JsonObject config) => new BRPluginConfig(BRServices.Paths.PluginConfigDir, Name).Save(config);

        /// <summary>Reads a stored value of this plugin, or null. Runs off the main thread.</summary>
        protected Task<string?> GetDataAsync(string key) => Store().GetAsync(Name, key);

        /// <summary>Stores a value for this plugin. Runs off the main thread.</summary>
        protected Task SetDataAsync(string key, string value) => Store().SetAsync(Name, key, value);

        /// <summary>Deletes a stored value of this plugin.</summary>
        protected Task<bool> DeleteDataAsync(string key) => Store().DeleteAsync(Name, key);

        /// <summary>Runs <paramref name="func"/> on the main thread from background code.</summary>
        protected Task<T> OnMainThread<T>(Func<T> func) => MainThread.Run(func);

        /// <summary>Runs <paramref name="action"/> on the main thread from background code.</summary>
        protected Task OnMainThread(Action action) => MainThread.Run(action);

        /// <summary>Registers an admin panel endpoint at /api/ext/&lt;Name&gt;&lt;path&gt;. Handlers run off the main thread.</summary>
        protected IDisposable WebRoute(string method, string path, BRAdminRole minimumRole, BRWebHandler handler) =>
            (BRServices.WebRoutes ?? throw new InvalidOperationException("Admin panel is disabled")).Register(Context, method, path, minimumRole, handler);

        internal void Attach(BRPluginContext context, BRPluginInfo info)
        {
            _context = context;
            _info = info;
        }

        internal void CallOnLoad() => OnLoad();

        internal void CallOnUnload() => OnUnload();

        internal void CallOnServerReady() => OnServerReady();

        private static IBRPluginDataStore Store() => BRServices.DataStore ?? throw new InvalidOperationException("Data store is not configured");
    }
}
