using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using BetterRusted.Commands;
using BetterRusted.Config;
using BetterRusted.CSharp;
using BetterRusted.Game;
using BetterRusted.Hooks;
using BetterRusted.Native;
using BetterRusted.Permissions;
using BetterRusted.Plugins;
using BetterRusted.Threading;
using BetterRusted.Timers;

namespace BetterRusted.Testing
{
    /// <summary>
    /// Runs plugins without a Rust server. Replaces the framework services with a <see cref="FakeGame"/>, a manual clock and an
    /// isolated temporary folder (configs, data), and offers a driver for hooks, commands and time. Create one per test on the
    /// test's thread (it becomes the "main thread") and dispose it at the end; the previous services are restored.
    /// <code>
    /// using var h = new PluginHarness();
    /// var plugin = h.Load&lt;MyPlugin&gt;();
    /// var p = h.Connect(76561198000000001, "alice");
    /// h.ChatCommand(p, "/hello");
    /// Assert.That(h.Game.Chat.Last().text, Does.Contain("Hello"));
    /// </code>
    /// </summary>
    public sealed class PluginHarness : IDisposable
    {
        private readonly BRPaths _oldPaths;
        private readonly IGameServer _oldGame;
        private readonly IGameWorld? _oldWorld;
        private readonly BRTimerService _oldTimers;
        private readonly BRCommandRegistry _oldCommands;
        private readonly BRPermissionService _oldPermissions;
        private readonly List<(BetterPlugin plugin, BRPluginContext context)> _csharp = new List<(BetterPlugin, BRPluginContext)>();
        private readonly List<NativePluginRuntime> _native = new List<NativePluginRuntime>();
        private long _clock = 1;

        public PluginHarness()
        {
            Root = Path.Combine(Path.GetTempPath(), "br-harness-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            _oldPaths = BRServices.Paths;
            _oldGame = BRServices.Game;
            _oldWorld = BRServices.World;
            _oldTimers = BRServices.Timers;
            _oldCommands = BRServices.Commands;
            _oldPermissions = BRServices.Permissions;

            MainThread.ResetForTests();
            MainThread.Initialize(10_000);
            BRServices.Paths = new BRPaths(Root);
            BRServices.Game = Game;
            BRServices.World = Game;
            BRServices.Timers = new BRTimerService(() => _clock);
            BRServices.Commands = new BRCommandRegistry();
            BRServices.Permissions = new BRPermissionService();
        }

        /// <summary>The fake game the plugins talk to.</summary>
        public FakeGame Game { get; } = new FakeGame();

        /// <summary>Temporary betterrusted/ folder (config/plugins holds plugin configs).</summary>
        public string Root { get; }

        /// <summary>Folder of plugin config files.</summary>
        public string ConfigDir => BRServices.Paths.PluginConfigDir;

        /// <summary>Writes a plugin config before the plugin loads.</summary>
        public void WriteConfig(string plugin, string json)
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(Path.Combine(ConfigDir, plugin + ".json"), json, new UTF8Encoding(false));
        }

        /// <summary>Loads a C# plugin: binds its hooks and calls OnLoad.</summary>
        public T Load<T>() where T : BetterPlugin, new()
        {
            var meta = typeof(T).GetCustomAttribute<BetterPluginAttribute>() ?? throw new InvalidOperationException(typeof(T).Name + " has no [BetterPlugin]");
            var info = new BRPluginInfo(meta.Name, BRPluginKind.CSharp, typeof(T).Name + ".cs") { Version = meta.Version, Author = meta.Author };
            var context = new BRPluginContext(meta.Name);
            var plugin = new T();
            plugin.Attach(context, info);
            CSharpPluginRuntime.BindHooks(plugin, typeof(T), context);
            plugin.CallOnLoad();
            info.State = BRPluginState.Loaded;
            _csharp.Add((plugin, context));
            Pump();
            return plugin;
        }

        /// <summary>
        /// Loads a native plugin library (.dll/.so built for this OS and architecture) through the real native runtime, with the
        /// fake game behind every host function. Returns false with the load error when it did not load.
        /// </summary>
        public bool LoadNative(string libraryPath, out string? error)
        {
            var dir = Path.Combine(Root, "native");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, Path.GetFileName(libraryPath));
            File.Copy(libraryPath, target, true);
            var runtime = new NativePluginRuntime(dir);
            _native.Add(runtime);
            runtime.Start();
            var name = Path.GetFileNameWithoutExtension(libraryPath);
            // Stored data is loaded in the background and the plugin initializes on the main thread afterwards.
            var deadline = Stopwatch.StartNew();
            BRPluginInfo? info = null;
            while (deadline.Elapsed < TimeSpan.FromSeconds(10))
            {
                Pump();
                info = runtime.Plugins.FirstOrDefault(p => p.Name == name);
                if (info != null && (info.State == BRPluginState.Loaded || info.State == BRPluginState.LoadError))
                {
                    break;
                }
                Thread.Sleep(5);
            }
            error = info?.State == BRPluginState.Loaded ? null : info?.LastError ?? "did not load within 10 seconds";
            return error == null;
        }

        /// <summary>Runs work queued for the main thread.</summary>
        public void Pump()
        {
            for (var i = 0; i < 100 && MainThread.PendingCount > 0; i++)
            {
                MainThread.Drain();
            }
        }

        /// <summary>Moves the clock forward and runs due timers.</summary>
        public void Advance(double seconds)
        {
            _clock += (long)(seconds * Stopwatch.Frequency);
            BRServices.Timers.Tick();
            Pump();
        }

        /// <summary>Connects a player and raises OnBetterPlayerConnected.</summary>
        public BRPlayer Connect(ulong steamId, string name)
        {
            var p = Game.AddPlayer(steamId, name);
            p.IsConnected = true;
            BRHooks.PlayerConnected.Invoke(p);
            Pump();
            return p;
        }

        /// <summary>Runs a chat line through commands and OnBetterPlayerChat. Returns the hook result (Continue when the line was a command).</summary>
        public BRHookResult Say(BRPlayer player, string text, BRChatChannel channel = BRChatChannel.Global)
        {
            if (BRServices.Commands.TryDispatchChat(player, text))
            {
                Pump();
                return BRHookResult.Continue;
            }
            var r = BRHooks.PlayerChat.Invoke(player, text, channel);
            Pump();
            return r;
        }

        /// <summary>Runs a chat command such as "/kit starter"; replies land in <see cref="FakeGame.Chat"/>. False when unknown.</summary>
        public bool ChatCommand(BRPlayer player, string line)
        {
            var handled = BRServices.Commands.TryDispatchChat(player, line);
            Pump();
            return handled;
        }

        /// <summary>Runs a console command from the server console and returns its reply, or null when no plugin registered it.</summary>
        public string? Console(string line)
        {
            var parts = BRCommandRegistry.Tokenize(line);
            var reply = new StringBuilder();
            var handled = parts.Count > 0 && BRServices.Commands.TryDispatchConsole(parts[0], parts.Skip(1).ToArray(), null, BRCommandSource.Console,
                t => reply.AppendLine(t));
            Pump();
            return handled ? reply.ToString().TrimEnd() : null;
        }

        /// <summary>Raises the chat format hook the way the game does and returns the formatted result.</summary>
        public BRChatFormat FormatChat(BRPlayer player, string message, string nameColor = "#5af")
        {
            var fmt = BRWorldObjects.ChatFormat(player, BRChatChannel.Global, message, player.Name, nameColor);
            BRHooks.PlayerChatFormat.Invoke(fmt);
            Pump();
            return fmt;
        }

        /// <summary>Unloads every plugin and restores the framework services.</summary>
        public void Dispose()
        {
            foreach (var (plugin, context) in _csharp)
            {
                try
                {
                    plugin.CallOnUnload();
                }
                finally
                {
                    context.Dispose();
                }
            }
            foreach (var rt in _native)
            {
                rt.UnloadAll();
                rt.Dispose();
            }
            Pump();
            BRServices.Paths = _oldPaths;
            BRServices.Game = _oldGame;
            BRServices.World = _oldWorld;
            BRServices.Timers = _oldTimers;
            BRServices.Commands = _oldCommands;
            BRServices.Permissions = _oldPermissions;
            MainThread.ResetForTests();
            try
            {
                Directory.Delete(Root, true);
            }
            catch (IOException)
            {
                // A native library copy may still be mapped on Windows; the temp folder is cleaned up by the OS later.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
