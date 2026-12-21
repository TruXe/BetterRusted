using System;
using System.Collections.Generic;
using BetterRusted.Threading;

namespace BetterRusted.Game
{
    /// <summary>A player known to the server. One instance per SteamID for the lifetime of the server process.</summary>
    public sealed class BRPlayer
    {
        internal BRPlayer(ulong steamId, string name, string address)
        {
            SteamId = steamId;
            Name = name;
            Address = address;
        }

        /// <summary>64-bit SteamID.</summary>
        public ulong SteamId { get; }

        /// <summary>Current display name.</summary>
        public string Name { get; internal set; }

        /// <summary>Remote IP address without port.</summary>
        public string Address { get; internal set; }

        /// <summary>True while connected.</summary>
        public bool IsConnected { get; internal set; }

        /// <summary>UTC time of the current connection.</summary>
        public DateTime ConnectedAtUtc { get; internal set; }

        /// <summary>Underlying game object (BasePlayer on Rust). Use only on the main thread; may be null when offline.</summary>
        public object? Handle { get; internal set; }

        /// <summary>Sends a chat message to this player. Main thread only.</summary>
        public void Message(string text) => BRServices.Game.SendChat(this, text);

        /// <summary>Disconnects the player with a reason. Main thread only.</summary>
        public void Kick(string reason) => BRServices.Game.Kick(this, reason);

        /// <summary>Moves the player to world coordinates. Main thread only.</summary>
        public void Teleport(float x, float y, float z) => BRServices.Game.Teleport(this, x, y, z);

        /// <summary>Gives an item by shortname. Returns false when the item is unknown. Main thread only.</summary>
        public bool GiveItem(string shortname, int amount) => BRServices.Game.GiveItem(this, shortname, amount);

        /// <summary>True when the player holds the permission directly or through a group.</summary>
        public bool HasPermission(string permission) => BRServices.Permissions.HasPermission(SteamId, permission);

        /// <inheritdoc />
        public override string ToString() => Name + " (" + SteamId + ")";
    }

    /// <summary>Chat channel of a message.</summary>
    public enum BRChatChannel
    {
        /// <summary>Global chat.</summary>
        Global = 0,
        /// <summary>Team chat.</summary>
        Team = 1,
        /// <summary>Any other channel the game adds.</summary>
        Other = 2
    }

    /// <summary>An incoming connection before the player has spawned.</summary>
    public sealed class BRConnectingInfo
    {
        internal BRConnectingInfo(ulong steamId, string name, string address)
        {
            SteamId = steamId;
            Name = name;
            Address = address;
        }

        /// <summary>SteamID.</summary>
        public ulong SteamId { get; }

        /// <summary>Display name sent by the client.</summary>
        public string Name { get; }

        /// <summary>Remote IP address.</summary>
        public string Address { get; }
    }

    /// <summary>A console command about to execute.</summary>
    public sealed class BRConsoleCall
    {
        internal BRConsoleCall(string command, string[] args, string fullText, BRPlayer? caller)
        {
            Command = command;
            Args = args;
            FullText = fullText;
            Caller = caller;
        }

        /// <summary>Lower-case command name including its prefix, e.g. "global.kick".</summary>
        public string Command { get; }

        /// <summary>Parsed arguments.</summary>
        public string[] Args { get; }

        /// <summary>Raw command line.</summary>
        public string FullText { get; }

        /// <summary>Player who issued it, or null for the server console, RCON or the admin panel.</summary>
        public BRPlayer? Caller { get; }
    }

    /// <summary>A networked entity. Created per hook call; do not keep references across frames.</summary>
    public sealed class BREntity
    {
        internal BREntity(object handle, ulong netId, string prefabName, float x, float y, float z)
        {
            Handle = handle;
            NetId = netId;
            PrefabName = prefabName;
            X = x;
            Y = y;
            Z = z;
        }

        /// <summary>Underlying game object (BaseNetworkable on Rust). Main thread only.</summary>
        public object Handle { get; }

        /// <summary>Network id.</summary>
        public ulong NetId { get; }

        /// <summary>Prefab path.</summary>
        public string PrefabName { get; }

        /// <summary>World X.</summary>
        public float X { get; }

        /// <summary>World Y.</summary>
        public float Y { get; }

        /// <summary>World Z.</summary>
        public float Z { get; }
    }

    /// <summary>Details of a player death.</summary>
    public sealed class BRDeathInfo
    {
        internal BRDeathInfo(BRPlayer? attacker, string? weapon, object? handle)
        {
            Attacker = attacker;
            Weapon = weapon;
            Handle = handle;
        }

        /// <summary>Killing player, if any.</summary>
        public BRPlayer? Attacker { get; }

        /// <summary>Weapon item shortname, if known.</summary>
        public string? Weapon { get; }

        /// <summary>Underlying hit information (HitInfo on Rust). Main thread only.</summary>
        public object? Handle { get; }
    }

    /// <summary>Snapshot of server performance.</summary>
    public sealed class BRServerStats
    {
        /// <summary>Frames per second.</summary>
        public double Fps { get; set; }

        /// <summary>Networked entity count.</summary>
        public int Entities { get; set; }

        /// <summary>Connected players.</summary>
        public int Players { get; set; }

        /// <summary>Maximum players.</summary>
        public int MaxPlayers { get; set; }

        /// <summary>Seconds since the process started.</summary>
        public double UptimeSeconds { get; set; }

        /// <summary>Managed heap bytes.</summary>
        public long ManagedMemoryBytes { get; set; }

        /// <summary>Process working set bytes.</summary>
        public long ProcessMemoryBytes { get; set; }

        /// <summary>Server hostname.</summary>
        public string Hostname { get; set; } = string.Empty;

        /// <summary>Map name.</summary>
        public string Map { get; set; } = string.Empty;
    }

    /// <summary>
    /// Game-specific operations. Implemented once per game build in BetterRusted.Rust, which isolates the framework from
    /// Rust update churn. Every member must be called on the main thread.
    /// </summary>
    public interface IGameServer
    {
        /// <summary>Connected players.</summary>
        IReadOnlyList<BRPlayer> OnlinePlayers { get; }

        /// <summary>Finds a connected or previously seen player.</summary>
        BRPlayer? FindPlayer(ulong steamId);

        /// <summary>Sends a chat message to one player.</summary>
        void SendChat(BRPlayer player, string message);

        /// <summary>Sends a chat message to everyone.</summary>
        void Broadcast(string message);

        /// <summary>Disconnects a player.</summary>
        void Kick(BRPlayer player, string reason);

        /// <summary>Teleports a player.</summary>
        void Teleport(BRPlayer player, float x, float y, float z);

        /// <summary>Gives an item by shortname.</summary>
        bool GiveItem(BRPlayer player, string shortname, int amount);

        /// <summary>Runs a server console command and returns its text output.</summary>
        string RunConsoleCommand(string commandLine);

        /// <summary>Samples performance counters.</summary>
        BRServerStats GetStats();
    }

    /// <summary>Creates player and argument objects for the game layer; keeps one <see cref="BRPlayer"/> per SteamID.</summary>
    public static class BRGameObjects
    {
        private static readonly Dictionary<ulong, BRPlayer> Players = new Dictionary<ulong, BRPlayer>();

        /// <summary>Returns the cached player for a SteamID, creating it if needed. Main thread only.</summary>
        public static BRPlayer GetOrCreatePlayer(ulong steamId, string name, string address, object? handle)
        {
            MainThread.Assert("GetOrCreatePlayer");
            if (!Players.TryGetValue(steamId, out var p))
            {
                p = new BRPlayer(steamId, name, address);
                Players[steamId] = p;
            }
            if (!string.IsNullOrEmpty(name))
            {
                p.Name = name;
            }
            if (!string.IsNullOrEmpty(address))
            {
                p.Address = address;
            }
            if (handle != null)
            {
                p.Handle = handle;
            }
            return p;
        }

        /// <summary>Players currently marked connected. Main thread only.</summary>
        internal static List<BRPlayer> Connected()
        {
            var list = new List<BRPlayer>();
            foreach (var p in Players.Values)
            {
                if (p.IsConnected)
                {
                    list.Add(p);
                }
            }
            return list;
        }

        /// <summary>Returns a cached player or null.</summary>
        public static BRPlayer? TryGetPlayer(ulong steamId) => Players.TryGetValue(steamId, out var p) ? p : null;

        /// <summary>Marks a player online.</summary>
        public static void SetConnected(BRPlayer player, bool connected)
        {
            player.IsConnected = connected;
            if (connected)
            {
                player.ConnectedAtUtc = DateTime.UtcNow;
            }
            else
            {
                player.Handle = null;
            }
        }

        /// <summary>Creates a connecting-info argument.</summary>
        public static BRConnectingInfo Connecting(ulong steamId, string name, string address) => new BRConnectingInfo(steamId, name, address);

        /// <summary>Creates a console-call argument.</summary>
        public static BRConsoleCall ConsoleCall(string command, string[] args, string fullText, BRPlayer? caller) =>
            new BRConsoleCall(command, args, fullText, caller);

        /// <summary>Creates an entity argument.</summary>
        public static BREntity Entity(object handle, ulong netId, string prefab, float x, float y, float z) =>
            new BREntity(handle, netId, prefab, x, y, z);

        /// <summary>Creates a death-info argument.</summary>
        public static BRDeathInfo Death(BRPlayer? attacker, string? weapon, object? handle) => new BRDeathInfo(attacker, weapon, handle);

        /// <summary>Creates a player without registering it. Test use only.</summary>
        internal static BRPlayer CreateDetached(ulong steamId, string name) => new BRPlayer(steamId, name, string.Empty);
    }
}
