using System;
using System.Collections.Generic;
using BetterRusted.Commands;
using BetterRusted.Config;
using BetterRusted.Game;
using BetterRusted.Moderation;
using BetterRusted.Permissions;
using BetterRusted.Plugins;
using BetterRusted.Storage;
using BetterRusted.Timers;

namespace BetterRusted
{
    /// <summary>
    /// Framework service roots, wired once at bootstrap. Plugins normally use the members of their base class instead.
    /// </summary>
    public static class BRServices
    {
        private static IGameServer _game = new DetachedGameServer();
        private static FrameworkConfig _config = new FrameworkConfig();

        /// <summary>Installation paths.</summary>
        public static BRPaths Paths { get; internal set; } = new BRPaths("betterrusted");

        /// <summary>Current framework configuration (replaced atomically on edit).</summary>
        public static FrameworkConfig Config
        {
            get => _config;
            internal set => _config = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>Game operations. Main thread only.</summary>
        public static IGameServer Game
        {
            get => _game;
            internal set => _game = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>World, inventory and UI operations, or null when no game is attached. Main thread only.</summary>
        public static IGameWorld? World { get; internal set; }

        /// <summary>True once the game layer is attached.</summary>
        public static bool GameAttached => !(_game is DetachedGameServer);

        /// <summary>Permission service.</summary>
        public static BRPermissionService Permissions { get; internal set; } = new BRPermissionService();

        /// <summary>Command registry.</summary>
        public static BRCommandRegistry Commands { get; internal set; } = new BRCommandRegistry();

        /// <summary>Timer service.</summary>
        public static BRTimerService Timers { get; internal set; } = new BRTimerService();

        /// <summary>Plugin catalog across runtimes.</summary>
        public static BRPluginCatalog Plugins { get; internal set; } = new BRPluginCatalog();

        /// <summary>Active bans.</summary>
        public static BRSanctionCache Bans { get; internal set; } = new BRSanctionCache();

        /// <summary>Active mutes.</summary>
        public static BRSanctionCache Mutes { get; internal set; } = new BRSanctionCache();

        /// <summary>Plugin key-value store.</summary>
        public static IBRPluginDataStore? DataStore { get; internal set; }

        /// <summary>Plugin SQL access.</summary>
        public static IBRDatabase? Database { get; internal set; }

        /// <summary>Records player activity and chat to persistent storage.</summary>
        public static IBRActivityRecorder? Recorder { get; internal set; }

        /// <summary>Admin panel route registry for plugin endpoints.</summary>
        public static IBRWebRoutes? WebRoutes { get; internal set; }

        /// <summary>UTC time the framework started.</summary>
        public static DateTime StartedAtUtc { get; internal set; } = DateTime.UtcNow;

        /// <summary>True after the server opened for connections.</summary>
        public static bool ServerReady { get; internal set; }

        private sealed class DetachedGameServer : IGameServer
        {
            public IReadOnlyList<BRPlayer> OnlinePlayers => Array.Empty<BRPlayer>();

            public BRPlayer? FindPlayer(ulong steamId) => null;

            public void SendChat(BRPlayer player, string message) => throw Detached();

            public void Broadcast(string message) => throw Detached();

            public void Kick(BRPlayer player, string reason) => throw Detached();

            public void Teleport(BRPlayer player, float x, float y, float z) => throw Detached();

            public bool GiveItem(BRPlayer player, string shortname, int amount) => throw Detached();

            public string RunConsoleCommand(string commandLine) => throw Detached();

            public BRServerStats GetStats() => new BRServerStats();

            private static InvalidOperationException Detached() => new InvalidOperationException("Game layer is not attached");
        }
    }

    /// <summary>Persists player activity. Implementations must be non-blocking (queue the write).</summary>
    public interface IBRActivityRecorder
    {
        /// <summary>A player connected.</summary>
        void PlayerConnected(BRPlayer player);

        /// <summary>A player disconnected.</summary>
        void PlayerDisconnected(BRPlayer player, string reason);

        /// <summary>A chat line was sent.</summary>
        void Chat(BRPlayer player, string message, BRChatChannel channel, bool blocked);

        /// <summary>A console command ran.</summary>
        void Console(string command, BRPlayer? caller);
    }
}
