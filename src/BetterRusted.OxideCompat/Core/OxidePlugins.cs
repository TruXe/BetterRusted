using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterRusted.Compat.Oxide;
using BetterRusted.Logging;
using Oxide.Core.Configuration;
using Oxide.Core.Libraries;
using Oxide.Core.Libraries.Covalence;

namespace Oxide.Core.Plugins
{
    /// <summary>Marks a method as a hook under another name.</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class HookMethodAttribute : Attribute
    {
        public HookMethodAttribute(string name)
        {
            Name = name;
        }

        public string Name { get; }
    }

    /// <summary>Base of every Oxide plugin.</summary>
    public abstract class Plugin
    {
        internal OxidePluginHost Host;

        /// <summary>Class name, equal to the file name.</summary>
        public string Name { get; set; } = string.Empty;

        public string Title { get; protected set; } = string.Empty;

        public string Author { get; protected set; } = string.Empty;

        public VersionNumber Version { get; protected set; }

        public string Description { get; protected set; } = string.Empty;

        public int ResourceId { get; protected set; }

        /// <summary>Full path of the source file.</summary>
        public string Filename { get; internal set; } = string.Empty;

        public bool IsLoaded { get; internal set; }

        public bool IsCorePlugin => false;

        public bool HasConfig { get; protected set; }

        public bool HasMessages { get; protected set; }

        /// <summary>The plugin's config file (betterrusted/oxide/config/&lt;Name&gt;.json).</summary>
        public DynamicConfigFile Config { get; internal set; }

        /// <summary>Manager the plugin belongs to.</summary>
        public PluginManager Manager => Interface.Oxide.RootPluginManager;

        /// <summary>Total seconds spent in this plugin's hooks.</summary>
        public double TotalHookTime => Host?.TotalHookSeconds ?? 0;

        /// <summary>Calls a method of this plugin by name. Returns null when it does not exist.</summary>
        public object Call(string hook, params object[] args) => Host?.CallLocal(hook, args ?? Array.Empty<object>());

        public T Call<T>(string hook, params object[] args) => OxideConvert.To<T>(Call(hook, args));

        public object CallHook(string hook, params object[] args) => Call(hook, args);

        public override string ToString() => Name;

        internal void SetInfo(string title, string author, VersionNumber version, string description, int resourceId)
        {
            Title = title;
            Author = author;
            Version = version;
            Description = description;
            ResourceId = resourceId;
        }

        internal void MarkHasConfig(bool value) => HasConfig = value;
    }

    /// <summary>Lookup of loaded Oxide plugins (also the <c>plugins</c> library of plugins).</summary>
    public sealed class PluginManager
    {
        public Plugin GetPlugin(string name) => OxideRuntime.Find(name);

        public IEnumerable<Plugin> GetPlugins() => OxideRuntime.Loaded();

        public Plugin Find(string name) => OxideRuntime.Find(name);

        /// <summary>Unloads a plugin (Oxide's RemovePlugin).</summary>
        public bool RemovePlugin(Plugin plugin) => plugin != null && OxideRuntime.Request(plugin.Name, false);

        public bool Exists(string name) => OxideRuntime.Find(name) != null;

        public Plugin[] GetAll() => OxideRuntime.Loaded().ToArray();

        public object CallHook(string hook, params object[] args) => Interface.CallHook(hook, args);

        public string ConfigPath => OxidePaths.Config;
    }
}

namespace Oxide.Plugins
{
    using Oxide.Core;
    using Oxide.Core.Plugins;

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class InfoAttribute : Attribute
    {
        public InfoAttribute(string title, string author, string version)
        {
            Title = title;
            Author = author;
            Version = VersionNumber.Parse(version);
        }

        public InfoAttribute(string title, string author, double version)
            : this(title, author, version.ToString("0.0##", System.Globalization.CultureInfo.InvariantCulture))
        {
        }

        public string Title { get; }

        public string Author { get; }

        public VersionNumber Version { get; }

        public int ResourceId { get; set; }
    }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DescriptionAttribute : Attribute
    {
        public DescriptionAttribute(string description)
        {
            Description = description;
        }

        public string Description { get; }
    }

    /// <summary>Chat command handler: void (BasePlayer player, string command, string[] args).</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class ChatCommandAttribute : Attribute
    {
        public ChatCommandAttribute(string command)
        {
            Command = command;
        }

        public string Command { get; }
    }

    /// <summary>Console command handler: void or bool (ConsoleSystem.Arg arg).</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class ConsoleCommandAttribute : Attribute
    {
        public ConsoleCommandAttribute(string command)
        {
            Command = command.Contains('.') ? command : "global." + command;
        }

        public string Command { get; }
    }

    /// <summary>Covalence command (chat and console): void (IPlayer player, string command, string[] args).</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class CommandAttribute : Attribute
    {
        public CommandAttribute(params string[] commands)
        {
            Commands = commands;
        }

        public string[] Commands { get; }
    }

    /// <summary>Required permission of a covalence command.</summary>
    [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
    public sealed class PermissionAttribute : Attribute
    {
        public PermissionAttribute(params string[] permissions)
        {
            Permission = permissions;
        }

        public string[] Permission { get; }
    }

    /// <summary>Field filled with the loaded plugin of the same name (or Name), or null.</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class PluginReferenceAttribute : Attribute
    {
        public PluginReferenceAttribute()
        {
        }

        public PluginReferenceAttribute(string name)
        {
            Name = name;
        }

        public string Name { get; }
    }

    /// <summary>Field kept as a dictionary of online players (accepted, not populated automatically).</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class OnlinePlayersAttribute : Attribute
    {
    }

    /// <summary>Accepted for compatibility; Harmony patches inside Oxide plugins are applied by the plugin itself.</summary>
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class AutoPatchAttribute : Attribute
    {
    }

    /// <summary>Base of compiled C# plugins: libraries, config, logging.</summary>
    public abstract class CSPlugin : Plugin
    {
        protected PluginTimers timer;
        protected Permission permission;
        protected Lang lang;
        protected WebRequests webrequest;
        protected Oxide.Core.Libraries.Covalence.Covalence covalence;
        protected PluginManager plugins;

        protected CSPlugin()
        {
            timer = new PluginTimers(this);
            permission = Interface.Oxide.GetLibrary<Permission>();
            lang = Interface.Oxide.GetLibrary<Lang>();
            webrequest = Interface.Oxide.GetLibrary<WebRequests>();
            covalence = Interface.Oxide.GetLibrary<Oxide.Core.Libraries.Covalence.Covalence>();
            plugins = Interface.Oxide.RootPluginManager;
        }
    }

    /// <summary>Oxide's C# plugin base.</summary>
    public abstract class CSharpPlugin : CSPlugin
    {
        /// <summary>Writes an info line to the server log, prefixed with the plugin name.</summary>
        protected void Puts(string format, params object[] args) => BRLog.Info(Name, OxideMod.Format(format, args));

        protected void PrintWarning(string format, params object[] args) => BRLog.Warning(Name, OxideMod.Format(format, args));

        protected void PrintError(string format, params object[] args) => BRLog.Error(Name, OxideMod.Format(format, args));

        protected void RaiseError(string message) => BRLog.Error(Name, message);

        protected void Log(string format, params object[] args) => BRLog.Info(Name, OxideMod.Format(format, args));

        protected void LogWarning(string format, params object[] args) => BRLog.Warning(Name, OxideMod.Format(format, args));

        protected void LogError(string format, params object[] args) => BRLog.Error(Name, OxideMod.Format(format, args));

        private HarmonyLib.Harmony _harmony;

        /// <summary>Harmony instance of this plugin (com.oxidemod.&lt;name&gt;); its patches are removed when the plugin unloads.</summary>
        protected HarmonyLib.Harmony HarmonyInstance => _harmony ??= new HarmonyLib.Harmony("com.oxidemod." + Name.ToLowerInvariant());

        internal void UnpatchHarmony()
        {
            if (_harmony != null)
            {
                _harmony.UnpatchAll(_harmony.Id);
                _harmony = null;
            }
        }

        /// <summary>Registers a chat and console command whose callback is a method (IPlayer player, string command, string[] args).</summary>
        protected void AddCovalenceCommand(string command, string callback, string perm = null) =>
            AddCovalenceCommand(new[] { command }, callback, perm == null ? null : new[] { perm });

        protected void AddCovalenceCommand(string[] commands, string callback, string perm) =>
            AddCovalenceCommand(commands, callback, perm == null ? null : new[] { perm });

        protected void AddCovalenceCommand(string[] commands, string callback, string[] perms = null)
        {
            foreach (var p in perms ?? Array.Empty<string>())
            {
                if (!permission.PermissionExists(p, this))
                {
                    permission.RegisterPermission(p, this);
                }
            }
            foreach (var c in commands ?? Array.Empty<string>())
            {
                OxideCommands.RegisterCovalence(this, c, (player, cmd, args) => Call(callback, player, cmd, args), perms?.Select(x => x.ToLowerInvariant()).ToArray());
            }
        }

        /// <summary>Appends a line to betterrusted/oxide/logs/&lt;plugin&gt;/&lt;plugin&gt;_&lt;filename&gt;[-date].txt.</summary>
        protected void LogToFile(string filename, string text, Plugin plugin, bool datedFilename = true, bool timestampPrefix = false)
        {
            var name = (plugin?.Name ?? Name).ToLowerInvariant();
            var dir = Path.Combine(OxidePaths.Logs, name);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, name + "_" + (filename ?? "log").ToLowerInvariant() + (datedFilename ? "-" + DateTime.Now.ToString("yyyy-MM-dd") : "") + ".txt");
            File.AppendAllText(file, (timestampPrefix ? "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " : "") + text + Environment.NewLine);
        }

        /// <summary>Runs on the next frame (main thread) while the plugin is still loaded.</summary>
        protected void NextTick(Action callback)
        {
            var host = Host;
            Interface.Oxide.NextTick(() =>
            {
                if (IsLoaded && ReferenceEquals(Host, host))
                {
                    callback();
                }
            });
        }

        protected void NextFrame(Action callback) => NextTick(callback);

        /// <summary>Called when no config file exists; the default implementation creates an empty one.</summary>
        protected virtual void LoadDefaultConfig()
        {
        }

        /// <summary>Loads the config file (creating defaults when missing).</summary>
        protected virtual void LoadConfig()
        {
            Config ??= new DynamicConfigFile(Path.Combine(OxidePaths.Config, Name + ".json"));
            if (Config.Exists())
            {
                Config.Load();
                return;
            }
            Config.Clear();
            LoadDefaultConfig();
            SaveConfig();
        }

        protected virtual void SaveConfig() => Config?.Save();

        protected virtual void LoadDefaultMessages()
        {
        }

        /// <summary>Stops calling a hook on this plugin until <see cref="Subscribe"/>.</summary>
        protected void Unsubscribe(string hook) => Host?.SetSubscribed(hook, false);

        protected void Subscribe(string hook) => Host?.SetSubscribed(hook, true);

        internal void CallLoadConfig() => LoadConfig();

        internal void CallLoadDefaultMessages() => LoadDefaultMessages();
    }
}
