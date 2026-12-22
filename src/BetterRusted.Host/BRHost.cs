using System;
using System.IO;
using BetterRusted.Admin;
using BetterRusted.Config;
using BetterRusted.CSharp;
using BetterRusted.Data;
using BetterRusted.Game;
using BetterRusted.Logging;
using BetterRusted.Native;
using BetterRusted.Threading;

namespace BetterRusted.Bootstrap
{
    /// <summary>
    /// Framework lifecycle independent of the game: configuration, logging, data layer, admin panel and plugin runtimes.
    /// The Rust integration (or a test harness) calls <see cref="Start"/> once on the main thread, <see cref="Tick"/> every
    /// frame and <see cref="Shutdown"/> before the process exits.
    /// </summary>
    public static class BRHost
    {
        private const string Tag = "Host";
        private static BRDataLayer? _data;
        private static BRAdminPanel? _panel;
        private static CSharpPluginRuntime? _csharp;
        private static NativePluginRuntime? _native;
        private static RollingFileSink? _fileSink;
        private static bool _started;
        private static bool _stopped;

        /// <summary>True between <see cref="Start"/> and <see cref="Shutdown"/>.</summary>
        public static bool Running => _started && !_stopped;

        /// <summary>The admin panel, when it started.</summary>
        public static BRAdminPanel? AdminPanel => _panel;

        /// <summary>The data layer.</summary>
        public static BRDataLayer? Data => _data;

        /// <summary>
        /// Starts the framework. Must run on the game's main thread. Every subsystem is started in isolation: a failure is
        /// logged and the remaining subsystems still start.
        /// </summary>
        /// <param name="rootDirectory">The betterrusted folder.</param>
        /// <param name="game">The game adapter, or null to run detached (tests, tools).</param>
        /// <param name="consoleSink">Optional sink that mirrors the log to the server console.</param>
        public static void Start(string rootDirectory, IGameServer? game, IBRLogSink? consoleSink)
        {
            if (_started)
            {
                return;
            }
            _started = true;
            var paths = new BRPaths(rootDirectory);
            BRServices.Paths = paths;
            foreach (var dir in new[] { paths.Root, paths.ConfigDir, paths.PluginConfigDir, paths.Plugins, paths.Native, paths.Logs, paths.Lib })
            {
                TryCreate(dir);
            }
            if (consoleSink != null)
            {
                BRLog.AddSink(consoleSink);
            }
            try
            {
                _fileSink = new RollingFileSink(paths.Logs, 20 * 1024 * 1024, 14);
                BRLog.AddSink(_fileSink);
            }
            catch (Exception ex)
            {
                BRLog.Error(Tag, "File logging unavailable", ex);
            }
            BRLog.AddSink(BRLiveFeed.Instance);

            FrameworkConfig config;
            try
            {
                config = FrameworkConfig.LoadOrCreate(paths.ConfigFile);
            }
            catch (Exception ex)
            {
                BRLog.Error(Tag, "Cannot read " + paths.ConfigFile + "; using defaults until it is fixed", ex);
                config = new FrameworkConfig();
            }
            BRServices.Config = config;
            BRLog.MinimumLevel = config.LogLevel;
            MainThread.Initialize(config.FrameBudgetMs);
            BRServices.StartedAtUtc = DateTime.UtcNow;
            if (game != null)
            {
                BRServices.Game = game;
                BRServices.World = game as IGameWorld;
            }
            BRLog.Info(Tag, "BetterRusted " + typeof(BRHost).Assembly.GetName().Version + " starting in " + paths.Root);
            Hooks.BRProfiler.Initialize();
            BRServices.Timers.Every(Plugins.BRFrameworkOwner.Instance, 60, () => Hooks.BRProfiler.LogSlow());
            BRServices.Timers.Every(Plugins.BRFrameworkOwner.Instance, 10, Hooks.BRWatchdog.Check);
            BRLog.Info(Tag, "Profiler: timing on, allocation tracking " + (Hooks.BRProfiler.TrackAllocations ? "on" : "not supported by this runtime"));

            Guard("Data layer", () =>
            {
                _data = new BRDataLayer(config);
                _data.Start();
            });
            if (_data != null)
            {
                // The panel starts before plugins so that plugin admin routes can register during OnLoad.
                Guard("Admin panel", () =>
                {
                    _panel = new BRAdminPanel(_data, config);
                    _panel.Start();
                });
            }
            if (_data != null && !_data.WaitUntilSettled(TimeSpan.FromSeconds(10)))
            {
                BRLog.Warning(Tag, "MySQL is not online yet; plugins start without stored data and the panel stays read-only until it is");
            }
            Guard("C# plugins", () =>
            {
                _csharp = new CSharpPluginRuntime(paths.Plugins, CompilerClient.DefaultPath(paths.Lib));
                BRServices.Plugins.AddRuntime(_csharp);
                _csharp.Start();
            });
            Guard("Native plugins", () =>
            {
                _native = new NativePluginRuntime(paths.Native);
                BRServices.Plugins.AddRuntime(_native);
                _native.Start();
            });
            BRLog.Info(Tag, "Startup complete");
        }

        /// <summary>Per-frame work. Call from the main thread.</summary>
        public static void Tick()
        {
            if (Running)
            {
                BRGamePipeline.Tick();
            }
        }

        /// <summary>Unloads plugins, stops the panel and flushes pending writes. Bounded: never blocks for more than a few seconds.</summary>
        public static void Shutdown()
        {
            if (!_started || _stopped)
            {
                return;
            }
            _stopped = true;
            Guard("Shutdown hook", BRGamePipeline.ServerShutdown);
            Guard("Plugin unload", BRServices.Plugins.UnloadAll);
            Guard("C# runtime", () => _csharp?.Dispose());
            Guard("Native runtime", () => _native?.Dispose());
            Guard("Admin panel", () => _panel?.Dispose());
            Guard("Data layer", () => _data?.Dispose());
            BRLog.Info(Tag, "Stopped");
            BRLog.Flush(TimeSpan.FromSeconds(3));
            if (_fileSink != null)
            {
                BRLog.RemoveSink(_fileSink);
                _fileSink.Dispose();
            }
        }

        private static void Guard(string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                BRLog.Error(Tag, what + " failed; the server continues without it", ex);
            }
        }

        private static void TryCreate(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
            }
            catch (Exception ex)
            {
                BRLog.Error(Tag, "Cannot create " + dir, ex);
            }
        }
    }
}
