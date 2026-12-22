using System;
using System.Collections.Generic;
using System.Linq;
using BetterRusted.Game;

namespace BetterRusted.Testing
{
    /// <summary>
    /// A game that exists only in memory. Players, items and entities are plain data; every call a plugin makes is recorded so a
    /// test can assert on it. Behaviour that needs the real game (physics, networking) is not simulated.
    /// </summary>
    public sealed class FakeGame : IGameServer, IGameWorld
    {
        private readonly Dictionary<ulong, BRPlayer> _players = new Dictionary<ulong, BRPlayer>();
        private ulong _nextNetId = 1000;

        /// <summary>Chat messages sent to single players: (player, text).</summary>
        public List<(ulong steamId, string text)> Chat { get; } = new List<(ulong, string)>();

        /// <summary>Broadcast messages.</summary>
        public List<string> Broadcasts { get; } = new List<string>();

        /// <summary>Console commands run by plugins.</summary>
        public List<string> ConsoleCommands { get; } = new List<string>();

        /// <summary>Answers to console commands; return null for the default empty reply.</summary>
        public Func<string, string?>? ConsoleResponder { get; set; }

        /// <summary>Items given: (player, shortname, amount, container).</summary>
        public List<(ulong steamId, string shortname, int amount, BRItemContainer container)> GivenItems { get; } = new List<(ulong, string, int, BRItemContainer)>();

        /// <summary>Item definitions returned by <see cref="Items"/>; <see cref="SetItemStack"/> updates them.</summary>
        public List<BRItemDefinitionInfo> ItemDefinitions { get; } = new List<BRItemDefinitionInfo>();

        /// <summary>UI added per player: (player, json).</summary>
        public List<(ulong steamId, string json)> CuiAdded { get; } = new List<(ulong, string)>();

        /// <summary>UI destroyed per player: (player, element name).</summary>
        public List<(ulong steamId, string name)> CuiDestroyed { get; } = new List<(ulong, string)>();

        /// <summary>Spawned entities by id.</summary>
        public Dictionary<ulong, BREntityInfo> Entities { get; } = new Dictionary<ulong, BREntityInfo>();

        /// <summary>Monuments returned by <see cref="Monuments"/>.</summary>
        public List<BRMonument> MonumentList { get; } = new List<BRMonument>();

        /// <summary>Map markers by id.</summary>
        public Dictionary<ulong, BRMapMarkerInfo> Markers { get; } = new Dictionary<ulong, BRMapMarkerInfo>();

        /// <summary>Player positions by SteamID (used by PlayerState and PlayerPositions).</summary>
        public Dictionary<ulong, BRPlayerState> States { get; } = new Dictionary<ulong, BRPlayerState>();

        /// <summary>Player inventories: (player, container) to items.</summary>
        public Dictionary<(ulong, BRItemContainer), List<BRContainerItem>> Inventories { get; } = new Dictionary<(ulong, BRItemContainer), List<BRContainerItem>>();

        /// <summary>Vanilla auth levels.</summary>
        public Dictionary<ulong, int> AuthLevels { get; } = new Dictionary<ulong, int>();

        /// <summary>Flat terrain height.</summary>
        public float GroundHeight { get; set; }

        /// <inheritdoc />
        public int WorldSize { get; set; } = 3000;

        /// <summary>Adds a connected player.</summary>
        public BRPlayer AddPlayer(ulong steamId, string name, float x = 0, float y = 0, float z = 0)
        {
            var p = BRGameObjects.GetOrCreatePlayer(steamId, name, "127.0.0.1", null);
            _players[steamId] = p;
            States[steamId] = new BRPlayerState { X = x, Y = y, Z = z, Alive = true };
            return p;
        }

        /// <summary>Adds an item definition (stack = original stack).</summary>
        public FakeGame WithItem(string shortname, string category, int stack)
        {
            ItemDefinitions.Add(new BRItemDefinitionInfo { Shortname = shortname, Name = shortname, Category = category, Stack = stack, OriginalStack = stack });
            return this;
        }

        // ------------------------------------------------------------------ IGameServer

        /// <inheritdoc />
        public IReadOnlyList<BRPlayer> OnlinePlayers => _players.Values.ToList();

        /// <inheritdoc />
        public BRPlayer? FindPlayer(ulong steamId) => _players.TryGetValue(steamId, out var p) ? p : null;

        /// <inheritdoc />
        public void SendChat(BRPlayer player, string message) => Chat.Add((player.SteamId, message));

        /// <inheritdoc />
        public void Broadcast(string message) => Broadcasts.Add(message);

        /// <inheritdoc />
        public void Kick(BRPlayer player, string reason) => _players.Remove(player.SteamId);

        /// <inheritdoc />
        public void Teleport(BRPlayer player, float x, float y, float z) => States[player.SteamId] = new BRPlayerState { X = x, Y = y, Z = z, Alive = true };

        /// <inheritdoc />
        public bool GiveItem(BRPlayer player, string shortname, int amount) => GiveItem(player.SteamId, shortname, amount, 0, BRItemContainer.Main);

        /// <inheritdoc />
        public string RunConsoleCommand(string commandLine)
        {
            ConsoleCommands.Add(commandLine);
            return ConsoleResponder?.Invoke(commandLine) ?? string.Empty;
        }

        /// <inheritdoc />
        public BRServerStats GetStats() => new BRServerStats { Players = _players.Count, Hostname = "fake", Map = "fake" };

        // ------------------------------------------------------------------ IGameWorld

        /// <inheritdoc />
        public bool GiveItem(ulong steamId, string shortname, int amount, ulong skin, BRItemContainer container)
        {
            if (!_players.ContainsKey(steamId))
            {
                throw new InvalidOperationException("Player " + steamId + " is not online");
            }
            GivenItems.Add((steamId, shortname, amount, container));
            return true;
        }

        /// <inheritdoc />
        public void CuiAdd(ulong steamId, string json) => CuiAdded.Add((steamId, json));

        /// <inheritdoc />
        public void CuiDestroy(ulong steamId, string name) => CuiDestroyed.Add((steamId, name));

        /// <inheritdoc />
        public IReadOnlyList<BRContainerItem>? GetContainerItems(ulong netId) => null;

        /// <inheritdoc />
        public void SetContainerItemAmount(ulong netId, int slot, int amount) => throw new ArgumentException("Entity " + netId + " has no container");

        /// <inheritdoc />
        public bool AddContainerItem(ulong netId, string shortname, int amount) => throw new ArgumentException("Entity " + netId + " has no container");

        /// <inheritdoc />
        public ulong SpawnEntity(string prefab, float x, float y, float z, float rotationY)
        {
            var id = ++_nextNetId;
            Entities[id] = new BREntityInfo { NetId = id, Prefab = prefab, X = x, Y = y, Z = z };
            return id;
        }

        /// <inheritdoc />
        public bool KillEntity(ulong netId) => Entities.Remove(netId);

        /// <inheritdoc />
        public IReadOnlyList<BRMonument> Monuments() => MonumentList.ToList();

        /// <inheritdoc />
        public BRPlayerState? PlayerState(ulong steamId) => States.TryGetValue(steamId, out var s) ? s : null;

        /// <inheritdoc />
        public void SetupVendingMachine(ulong netId, string name, IReadOnlyList<BRVendingOrder> orders, bool infinite)
        {
        }

        /// <inheritdoc />
        public IReadOnlyList<BRVendingOrderInfo> GetVendingOrders(ulong netId) => Array.Empty<BRVendingOrderInfo>();

        /// <inheritdoc />
        public bool AddVendingOrders(ulong netId, IReadOnlyList<BRVendingOrder> orders) => false;

        /// <inheritdoc />
        public IReadOnlyList<BRItemDefinitionInfo> Items() => ItemDefinitions.ToList();

        /// <inheritdoc />
        public void SetItemStack(string shortname, int size)
        {
            var def = ItemDefinitions.FirstOrDefault(d => d.Shortname == shortname) ?? throw new ArgumentException("Unknown item '" + shortname + "'");
            def.Stack = size;
        }

        /// <inheritdoc />
        public void ConfigureTeamShare(BRTeamShareKinds kinds, bool defaultEnabled)
        {
        }

        /// <inheritdoc />
        public void SetTeamShare(ulong steamId, bool enabled)
        {
        }

        /// <inheritdoc />
        public ulong AddMapMarker(float x, float z, float radius, uint rgb, float alpha)
        {
            var id = ++_nextNetId;
            Markers[id] = new BRMapMarkerInfo { NetId = id, X = x, Z = z, Radius = radius, Rgb = rgb, Alpha = alpha };
            return id;
        }

        /// <inheritdoc />
        public void UpdateMapMarker(ulong netId, float radius, uint rgb, float alpha)
        {
            if (!Markers.TryGetValue(netId, out var m))
            {
                throw new ArgumentException("Entity " + netId + " is not a radius map marker");
            }
            m.Radius = radius;
            m.Rgb = rgb;
            m.Alpha = alpha;
        }

        /// <inheritdoc />
        public IReadOnlyList<BREntityInfo> FindEntities(float x, float y, float z, float radius) =>
            Entities.Values.Where(e => (e.X - x) * (e.X - x) + (e.Y - y) * (e.Y - y) + (e.Z - z) * (e.Z - z) <= radius * radius).ToList();

        /// <inheritdoc />
        public float TerrainHeight(float x, float z) => GroundHeight;

        /// <inheritdoc />
        public int GetAuthLevel(ulong steamId) => AuthLevels.TryGetValue(steamId, out var l) ? l : 0;

        /// <inheritdoc />
        public void SetAuthLevel(ulong steamId, string name, int level) => AuthLevels[steamId] = level;

        /// <inheritdoc />
        public byte[]? RenderMapImage(out int width, out int height)
        {
            width = height = 0;
            return null;
        }

        /// <inheritdoc />
        public IReadOnlyList<BRMapMarkerInfo> MapMarkers() => Markers.Values.ToList();

        /// <inheritdoc />
        public IReadOnlyList<BRMapPlayer> PlayerPositions() =>
            _players.Values.Select(p => new BRMapPlayer { SteamId = p.SteamId, Name = p.Name, X = States[p.SteamId].X, Z = States[p.SteamId].Z }).ToList();

        /// <inheritdoc />
        public IReadOnlyList<BRContainerItem>? GetPlayerItems(ulong steamId, BRItemContainer container) =>
            _players.ContainsKey(steamId) ? (Inventories.TryGetValue((steamId, container), out var l) ? l.ToList() : new List<BRContainerItem>()) : null;

        /// <inheritdoc />
        public void SetPlayerItemAmount(ulong steamId, BRItemContainer container, int slot, int amount)
        {
            var list = Inventories.TryGetValue((steamId, container), out var l) ? l : throw new ArgumentException("Slot " + slot + " is empty");
            var item = list.FirstOrDefault(i => i.Slot == slot) ?? throw new ArgumentException("Slot " + slot + " is empty");
            if (amount <= 0)
            {
                list.Remove(item);
            }
            else
            {
                item.Amount = amount;
            }
        }
    }
}
