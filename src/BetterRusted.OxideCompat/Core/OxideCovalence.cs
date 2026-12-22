using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BetterRusted;
using BetterRusted.Compat.Oxide;
using Oxide.Core.Plugins;
using UnityEngine;

namespace Oxide.Core.Libraries.Covalence
{
    /// <summary>Where a command came from.</summary>
    public enum CommandType
    {
        Chat,
        Console
    }

    /// <summary>A position in the game world.</summary>
    public class GenericPosition
    {
        public float X;
        public float Y;
        public float Z;

        public GenericPosition()
        {
        }

        public GenericPosition(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public override string ToString() => "(" + X + ", " + Y + ", " + Z + ")";
    }

    /// <summary>A player as seen by cross-game (covalence) plugins.</summary>
    public interface IPlayer
    {
        object Object { get; }
        CommandType LastCommand { get; set; }
        string Name { get; set; }
        string Id { get; }
        string Address { get; }
        int Ping { get; }
        CultureInfo Language { get; }
        bool IsConnected { get; }
        bool IsSleeping { get; }
        bool IsServer { get; }
        bool IsAdmin { get; }
        bool IsBanned { get; }
        TimeSpan BanTimeRemaining { get; }
        float Health { get; set; }
        float MaxHealth { get; set; }
        void Ban(string reason, TimeSpan duration = default);
        void Unban();
        void Heal(float amount);
        void Hurt(float amount);
        void Kick(string reason);
        void Kill();
        void Rename(string name);
        void Teleport(float x, float y, float z);
        void Teleport(GenericPosition pos);
        void Position(out float x, out float y, out float z);
        GenericPosition Position();
        void Message(string message, string prefix, params object[] args);
        void Message(string message);
        void Reply(string message, string prefix, params object[] args);
        void Reply(string message);
        void Command(string command, params object[] args);
        bool HasPermission(string perm);
        void GrantPermission(string perm);
        void RevokePermission(string perm);
        bool BelongsToGroup(string group);
        void AddToGroup(string group);
        void RemoveFromGroup(string group);
    }

    /// <summary>Covalence wrapper of a Rust player.</summary>
    public sealed class RustPlayer : IPlayer
    {
        private static readonly System.Reflection.FieldInfo MaxHealthField =
            typeof(BaseCombatEntity).GetField("_maxHealth", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        private readonly ulong _id;
        private string _name;

        internal RustPlayer(ulong id, string name)
        {
            _id = id;
            _name = name;
            Id = id.ToString(CultureInfo.InvariantCulture);
        }

        private BasePlayer Player => BasePlayer.FindAwakeOrSleeping(Id);

        public object Object => Player;

        public CommandType LastCommand { get; set; }

        public string Name
        {
            get => Player?.displayName ?? _name;
            set => _name = value;
        }

        public string Id { get; }

        public string Address
        {
            get
            {
                var ip = Player?.net?.connection?.ipaddress ?? string.Empty;
                var i = ip.LastIndexOf(':');
                return i > 0 && ip.IndexOf(':') == i ? ip.Substring(0, i) : ip;
            }
        }

        public int Ping => Player?.net?.connection == null ? 0 : Network.Net.sv.GetAveragePing(Player.net.connection);

        public CultureInfo Language => CultureInfo.InvariantCulture;

        public bool IsConnected => Player?.IsConnected ?? false;

        public bool IsSleeping => Player?.IsSleeping() ?? false;

        public bool IsServer => false;

        public bool IsAdmin => (Player?.IsAdmin ?? false) || ServerUsers.Is(_id, ServerUsers.UserGroup.Owner) || ServerUsers.Is(_id, ServerUsers.UserGroup.Moderator);

        public bool IsBanned => ServerUsers.Is(_id, ServerUsers.UserGroup.Banned);

        public TimeSpan BanTimeRemaining => TimeSpan.Zero;

        public float Health
        {
            get => Player?.health ?? 0f;
            set => Player?.SetHealth(value);
        }

        public float MaxHealth
        {
            get => Player?.MaxHealth() ?? 0f;
            set
            {
                var p = Player;
                if (p != null)
                {
                    MaxHealthField?.SetValue(p, value);
                }
            }
        }

        public void Ban(string reason, TimeSpan duration = default)
        {
            ServerUsers.Set(_id, ServerUsers.UserGroup.Banned, Name, reason ?? string.Empty, duration == default ? -1 : (long)(DateTimeOffset.UtcNow + duration).ToUnixTimeSeconds());
            ServerUsers.Save();
            Kick(reason);
        }

        public void Unban()
        {
            ServerUsers.Remove(_id);
            ServerUsers.Save();
        }

        public void Heal(float amount) => Player?.Heal(amount);

        public void Hurt(float amount) => Player?.Hurt(amount);

        public void Kick(string reason) => Player?.Kick(reason ?? string.Empty);

        public void Kill() => Player?.Die();

        public void Rename(string name)
        {
            var p = Player;
            if (p == null)
            {
                return;
            }
            p.displayName = name;
            p.SendNetworkUpdateImmediate();
            _name = name;
        }

        public void Teleport(float x, float y, float z) => Player?.Teleport(new Vector3(x, y, z));

        public void Teleport(GenericPosition pos) => Teleport(pos.X, pos.Y, pos.Z);

        public void Position(out float x, out float y, out float z)
        {
            var p = Player?.transform.position ?? Vector3.zero;
            x = p.x;
            y = p.y;
            z = p.z;
        }

        public GenericPosition Position()
        {
            Position(out var x, out var y, out var z);
            return new GenericPosition(x, y, z);
        }

        public void Message(string message, string prefix, params object[] args)
        {
            var text = args != null && args.Length > 0 ? OxideMod.Format(message, args) : message;
            Player?.ChatMessage(string.IsNullOrEmpty(prefix) ? text : prefix + " " + text);
        }

        public void Message(string message) => Message(message, null);

        public void Reply(string message, string prefix, params object[] args)
        {
            if (LastCommand == CommandType.Console)
            {
                var text = args != null && args.Length > 0 ? OxideMod.Format(message, args) : message;
                Player?.ConsoleMessage(string.IsNullOrEmpty(prefix) ? text : prefix + " " + text);
                return;
            }
            Message(message, prefix, args);
        }

        public void Reply(string message) => Reply(message, null);

        public void Command(string command, params object[] args) => Player?.SendConsoleCommand(command, args ?? Array.Empty<object>());

        public bool HasPermission(string perm) => BRServices.Permissions.HasPermission(_id, (perm ?? string.Empty).ToLowerInvariant());

        public void GrantPermission(string perm) => BRServices.Permissions.SetPlayerPermission(_id, (perm ?? string.Empty).ToLowerInvariant(), true);

        public void RevokePermission(string perm) => BRServices.Permissions.SetPlayerPermission(_id, (perm ?? string.Empty).ToLowerInvariant(), false);

        public bool BelongsToGroup(string group) => BRServices.Permissions.PlayerGroups(_id).Contains((group ?? string.Empty).ToLowerInvariant());

        public void AddToGroup(string group) => BRServices.Permissions.SetPlayerGroup(_id, (group ?? string.Empty).ToLowerInvariant(), true);

        public void RemoveFromGroup(string group) => BRServices.Permissions.SetPlayerGroup(_id, (group ?? string.Empty).ToLowerInvariant(), false);

        public override string ToString() => Name + " (" + Id + ")";
    }

    /// <summary>The server console as a covalence player.</summary>
    public class ServerConsolePlayer : IPlayer
    {
        private readonly Action<string> _reply;

        internal ServerConsolePlayer(Action<string> reply = null)
        {
            _reply = reply;
        }

        public object Object => null;
        public CommandType LastCommand { get; set; } = CommandType.Console;
        public string Name { get; set; } = "Server Console";
        public string Id => "server_console";
        public string Address => "127.0.0.1";
        public int Ping => 0;
        public CultureInfo Language => CultureInfo.InvariantCulture;
        public bool IsConnected => true;
        public bool IsSleeping => false;
        public bool IsServer => true;
        public bool IsAdmin => true;
        public bool IsBanned => false;
        public TimeSpan BanTimeRemaining => TimeSpan.Zero;
        public float Health { get; set; }
        public float MaxHealth { get; set; }
        public void Ban(string reason, TimeSpan duration = default) { }
        public void Unban() { }
        public void Heal(float amount) { }
        public void Hurt(float amount) { }
        public void Kick(string reason) { }
        public void Kill() { }
        public void Rename(string name) { }
        public void Teleport(float x, float y, float z) { }
        public void Teleport(GenericPosition pos) { }

        public void Position(out float x, out float y, out float z)
        {
            x = y = z = 0;
        }

        public GenericPosition Position() => new GenericPosition();

        public void Message(string message, string prefix, params object[] args)
        {
            var text = args != null && args.Length > 0 ? OxideMod.Format(message, args) : message;
            text = string.IsNullOrEmpty(prefix) ? text : prefix + " " + text;
            if (_reply != null)
            {
                _reply(text);
            }
            else
            {
                BetterRusted.Logging.BRLog.Info("Server", text);
            }
        }

        public void Message(string message) => Message(message, null);
        public void Reply(string message, string prefix, params object[] args) => Message(message, prefix, args);
        public void Reply(string message) => Message(message, null);
        public void Command(string command, params object[] args) => ConsoleSystem.Run(ConsoleSystem.Option.Server, command, args ?? Array.Empty<object>());
        public bool HasPermission(string perm) => true;
        public void GrantPermission(string perm) { }
        public void RevokePermission(string perm) { }
        public bool BelongsToGroup(string group) => group == "admin";
        public void AddToGroup(string group) { }
        public void RemoveFromGroup(string group) { }
    }

    /// <summary>Player lookup.</summary>
    public interface IPlayerManager
    {
        IEnumerable<IPlayer> All { get; }
        IEnumerable<IPlayer> Connected { get; }
        IEnumerable<IPlayer> Sleeping { get; }
        IPlayer FindPlayerById(string id);
        IPlayer FindPlayerByObj(object obj);
        IPlayer FindPlayer(string partialNameOrId);
        IEnumerable<IPlayer> FindPlayers(string partialNameOrId);
    }

    internal sealed class RustPlayerManager : IPlayerManager
    {
        private readonly Dictionary<ulong, RustPlayer> _players = new Dictionary<ulong, RustPlayer>();

        internal IPlayer Get(BasePlayer p)
        {
            if (p == null)
            {
                return null;
            }
            lock (_players)
            {
                if (!_players.TryGetValue(p.userID, out var rp))
                {
                    rp = new RustPlayer(p.userID, p.displayName);
                    _players[p.userID] = rp;
                }
                return rp;
            }
        }

        internal IPlayer Get(ulong id, string name)
        {
            lock (_players)
            {
                if (!_players.TryGetValue(id, out var rp))
                {
                    rp = new RustPlayer(id, name ?? id.ToString(CultureInfo.InvariantCulture));
                    _players[id] = rp;
                }
                return rp;
            }
        }

        public IEnumerable<IPlayer> All => BasePlayer.allPlayerList.Select(Get).ToList();

        public IEnumerable<IPlayer> Connected => BasePlayer.activePlayerList.Select(Get).ToList();

        public IEnumerable<IPlayer> Sleeping => BasePlayer.sleepingPlayerList.Select(Get).ToList();

        public IPlayer FindPlayerById(string id)
        {
            if (!ulong.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var s))
            {
                return null;
            }
            var p = BasePlayer.FindAwakeOrSleeping(id);
            return p != null ? Get(p) : null;
        }

        public IPlayer FindPlayerByObj(object obj) => obj is BasePlayer p ? Get(p) : null;

        public IPlayer FindPlayer(string partialNameOrId) => FindPlayers(partialNameOrId).FirstOrDefault();

        public IEnumerable<IPlayer> FindPlayers(string partialNameOrId)
        {
            if (string.IsNullOrEmpty(partialNameOrId))
            {
                return Enumerable.Empty<IPlayer>();
            }
            var byId = FindPlayerById(partialNameOrId);
            if (byId != null)
            {
                return new[] { byId };
            }
            var all = BasePlayer.allPlayerList.Where(p => p != null && p.displayName != null).ToList();
            var exact = all.Where(p => string.Equals(p.displayName, partialNameOrId, StringComparison.OrdinalIgnoreCase)).ToList();
            var list = exact.Count > 0 ? exact : all.Where(p => p.displayName.IndexOf(partialNameOrId, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            return list.Select(Get).ToList();
        }
    }

    /// <summary>The game server as seen by covalence plugins.</summary>
    public interface IServer
    {
        string Name { get; set; }
        string Version { get; }
        int Players { get; }
        int MaxPlayers { get; set; }
        void Broadcast(string message, string prefix, params object[] args);
        void Broadcast(string message);
        void Command(string command, params object[] args);
        void Save();
    }

    internal sealed class RustServer : IServer
    {
        public string Name
        {
            get => ConVar.Server.hostname;
            set => ConVar.Server.hostname = value;
        }

        public string Version => Rust.Protocol.printable;

        public int Players => BasePlayer.activePlayerList.Count;

        public int MaxPlayers
        {
            get => ConVar.Server.maxplayers;
            set => ConVar.Server.maxplayers = value;
        }

        public void Broadcast(string message, string prefix, params object[] args)
        {
            var text = args != null && args.Length > 0 ? OxideMod.Format(message, args) : message;
            ConsoleNetwork.BroadcastToAllClients("chat.add", 2, 0, string.IsNullOrEmpty(prefix) ? text : prefix + ": " + text);
        }

        public void Broadcast(string message) => Broadcast(message, null);

        public void Command(string command, params object[] args) => ConsoleSystem.Run(ConsoleSystem.Option.Server, command, args ?? Array.Empty<object>());

        public void Save() => ConsoleSystem.Run(ConsoleSystem.Option.Server, "server.save", Array.Empty<object>());
    }

    /// <summary>The covalence library (<c>covalence</c> field of plugins).</summary>
    public sealed class Covalence : Library
    {
        internal static readonly RustPlayerManager PlayerManager = new RustPlayerManager();
        private static readonly RustServer ServerInstance = new RustServer();

        public IPlayerManager Players => PlayerManager;

        public IServer Server => ServerInstance;

        public string Game => "Rust";

        public uint ClientAppId => 252490;

        public uint ServerAppId => 258550;

        /// <summary>Registers a covalence command callback (player, command, args) -&gt; bool.</summary>
        public void RegisterCommand(string command, Plugin plugin, Func<IPlayer, string, string[], bool> callback) =>
            OxideCommands.RegisterCovalence(plugin, command, (p, c, a) => callback(p, c, a), null);

        public void UnregisterCommand(string command, Plugin plugin) => OxideCommands.Unregister(plugin, command);

        public string FormatText(string text) => text;
    }
}
