using System;
using System.Collections.Generic;

namespace BetterRusted.Game
{
    /// <summary>Where <see cref="IGameWorld.GiveItem"/> puts an item.</summary>
    public enum BRItemContainer
    {
        /// <summary>Main inventory, then belt; dropped at the player's feet when both are full.</summary>
        Main = 0,
        /// <summary>Hotbar first.</summary>
        Belt = 1,
        /// <summary>Clothing slots.</summary>
        Wear = 2
    }

    /// <summary>One item stack in a container.</summary>
    public sealed class BRContainerItem
    {
        /// <summary>Slot index.</summary>
        public int Slot { get; set; }

        /// <summary>Item shortname.</summary>
        public string Shortname { get; set; } = string.Empty;

        /// <summary>Stack size.</summary>
        public int Amount { get; set; }

        /// <summary>Item category name (Weapon, Resources, Component, ...).</summary>
        public string Category { get; set; } = string.Empty;

        /// <summary>Maximum stack size.</summary>
        public int MaxStack { get; set; }

        /// <summary>Skin id.</summary>
        public ulong Skin { get; set; }
    }

    /// <summary>A monument placed on the map.</summary>
    public sealed class BRMonument
    {
        /// <summary>Prefab path or object name, e.g. assets/bundled/prefabs/autospawn/monument/medium/compound.prefab.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>English display name, e.g. "Outpost", or empty.</summary>
        public string Display { get; set; } = string.Empty;

        /// <summary>World position.</summary>
        public float X { get; set; }

        /// <inheritdoc cref="X" />
        public float Y { get; set; }

        /// <inheritdoc cref="X" />
        public float Z { get; set; }

        /// <summary>Yaw in degrees.</summary>
        public float RotationY { get; set; }
    }

    /// <summary>A networked entity found by <see cref="IGameWorld.FindEntities"/>.</summary>
    public sealed class BREntityInfo
    {
        /// <summary>Network id.</summary>
        public ulong NetId { get; set; }

        /// <summary>Prefab path.</summary>
        public string Prefab { get; set; } = string.Empty;

        /// <summary>Owning player's SteamID, 0 for map entities.</summary>
        public ulong OwnerId { get; set; }

        /// <summary>World position.</summary>
        public float X { get; set; }

        /// <inheritdoc cref="X" />
        public float Y { get; set; }

        /// <inheritdoc cref="X" />
        public float Z { get; set; }

        /// <summary>Yaw in degrees.</summary>
        public float RotationY { get; set; }
    }

    /// <summary>One trade of a vending machine: the player pays <see cref="CurrencyAmount"/> x <see cref="CurrencyItem"/> and receives <see cref="SellAmount"/> x <see cref="SellItem"/>.</summary>
    public sealed class BRVendingOrder
    {
        /// <summary>Item the player receives.</summary>
        public string SellItem { get; set; } = string.Empty;

        /// <summary>Amount the player receives per trade.</summary>
        public int SellAmount { get; set; } = 1;

        /// <summary>Item the player pays with.</summary>
        public string CurrencyItem { get; set; } = string.Empty;

        /// <summary>Amount the player pays per trade.</summary>
        public int CurrencyAmount { get; set; } = 1;
    }

    /// <summary>An order of an existing NPC vending machine.</summary>
    public sealed class BRVendingOrderInfo
    {
        /// <summary>The trade.</summary>
        public BRVendingOrder Order { get; set; } = new BRVendingOrder();

        /// <summary>Category of the sold item (Electrical, Weapon, ...).</summary>
        public string SellCategory { get; set; } = string.Empty;

        /// <summary>True when the machine sells a blueprint of the item.</summary>
        public bool SellsBlueprint { get; set; }
    }

    /// <summary>An item definition.</summary>
    public sealed class BRItemDefinitionInfo
    {
        /// <summary>Shortname.</summary>
        public string Shortname { get; set; } = string.Empty;

        /// <summary>English display name.</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>Category.</summary>
        public string Category { get; set; } = string.Empty;

        /// <summary>Current stack size.</summary>
        public int Stack { get; set; }

        /// <summary>Stack size the game shipped with, before any <see cref="IGameWorld.SetItemStack"/>.</summary>
        public int OriginalStack { get; set; }
    }

    /// <summary>A player's live state.</summary>
    public sealed class BRPlayerState
    {
        /// <summary>World position.</summary>
        public float X { get; set; }

        /// <inheritdoc cref="X" />
        public float Y { get; set; }

        /// <inheritdoc cref="X" />
        public float Z { get; set; }

        /// <summary>True while alive (not dead or respawning).</summary>
        public bool Alive { get; set; }

        /// <summary>Vanilla auth level: 0 none, 1 moderator, 2 owner.</summary>
        public int AuthLevel { get; set; }

        /// <summary>View direction yaw in degrees.</summary>
        public float Yaw { get; set; }
    }

    /// <summary>
    /// World, inventory and UI operations beyond <see cref="IGameServer"/>. Implemented by the game layer; null when no game is
    /// attached. Every member must be called on the main thread and throws <see cref="ArgumentException"/> for unknown
    /// items, prefabs or entities and <see cref="InvalidOperationException"/> when the target player is offline.
    /// </summary>
    public interface IGameWorld
    {
        /// <summary>Gives an item to a connected player. Returns false when it did not fit and was dropped instead.</summary>
        bool GiveItem(ulong steamId, string shortname, int amount, ulong skin, BRItemContainer container);

        /// <summary>Sends a CUI element list (the JSON array clients accept for AddUI) to a connected player.</summary>
        void CuiAdd(ulong steamId, string json);

        /// <summary>Destroys a CUI element by name on a connected player.</summary>
        void CuiDestroy(ulong steamId, string name);

        /// <summary>Items of an entity's container (loot containers, boxes), or null when the entity has none.</summary>
        IReadOnlyList<BRContainerItem>? GetContainerItems(ulong netId);

        /// <summary>Sets the stack size in a container slot; 0 removes the item. Clamped to the item's max stack.</summary>
        void SetContainerItemAmount(ulong netId, int slot, int amount);

        /// <summary>Adds an item to an entity's container. Returns false when the container is full.</summary>
        bool AddContainerItem(ulong netId, string shortname, int amount);

        /// <summary>
        /// Spawns a prefab and returns its network id. Spawned entities are not written to the save: plugins recreate them at
        /// start, so they never pile up across restarts or survive a plugin's removal.
        /// </summary>
        ulong SpawnEntity(string prefab, float x, float y, float z, float rotationY);

        /// <summary>Destroys an entity. Returns false when it does not exist.</summary>
        bool KillEntity(ulong netId);

        /// <summary>Monuments of the current map.</summary>
        IReadOnlyList<BRMonument> Monuments();

        /// <summary>State of a connected player, or null when offline.</summary>
        BRPlayerState? PlayerState(ulong steamId);

        /// <summary>
        /// Replaces the trades of an NPC vending machine (prefabs under .../vendingmachine/npcvendingmachines/) with up to 7 orders
        /// at fixed prices. With <paramref name="infinite"/> the stock is refilled after every trade, so it never runs out.
        /// </summary>
        void SetupVendingMachine(ulong netId, string name, IReadOnlyList<BRVendingOrder> orders, bool infinite);

        /// <summary>Orders of an NPC vending machine as configured by the game (or by <see cref="SetupVendingMachine"/>).</summary>
        IReadOnlyList<BRVendingOrderInfo> GetVendingOrders(ulong netId);

        /// <summary>
        /// Appends orders to an NPC vending machine, keeping its own orders, prices and dynamic pricing. Orders it already has are
        /// skipped. Returns false (nothing changed) when the machine would exceed 7 orders, above which the game picks orders at
        /// random. Added orders are restocked right after every trade.
        /// </summary>
        bool AddVendingOrders(ulong netId, IReadOnlyList<BRVendingOrder> orders);

        /// <summary>Every item definition; empty before the game loaded its items.</summary>
        IReadOnlyList<BRItemDefinitionInfo> Items();

        /// <summary>Sets an item's stack size (1 to 1,000,000). The original size is remembered and reported by <see cref="Items"/>.</summary>
        void SetItemStack(string shortname, int size);

        /// <summary>
        /// Team authorization sharing: a player counts as authorized on the given kinds when a team mate who shares is authorized
        /// there. Applies to everything already built; None turns it off. <paramref name="defaultEnabled"/> is whether players
        /// share until <see cref="SetTeamShare"/> says otherwise.
        /// </summary>
        void ConfigureTeamShare(BRTeamShareKinds kinds, bool defaultEnabled);

        /// <summary>Whether a player's authorizations are shared with their team.</summary>
        void SetTeamShare(ulong steamId, bool enabled);

        /// <summary>Networked entities within <paramref name="radius"/> metres of a point; real players excluded, NPCs included.</summary>
        IReadOnlyList<BREntityInfo> FindEntities(float x, float y, float z, float radius);

        /// <summary>Terrain height at a world position (sea level is 0).</summary>
        float TerrainHeight(float x, float z);

        /// <summary>Vanilla auth level stored in users.cfg: 0 none, 1 moderator, 2 owner.</summary>
        int GetAuthLevel(ulong steamId);

        /// <summary>Sets the vanilla auth level (like ownerid / moderatorid / removeowner), saves users.cfg and updates an online player.</summary>
        void SetAuthLevel(ulong steamId, string name, int level);
    }

    /// <summary>What team authorization sharing covers.</summary>
    [Flags]
    public enum BRTeamShareKinds : uint
    {
        /// <summary>Nothing (sharing off).</summary>
        None = 0,
        /// <summary>Tool cupboards (building, upgrading, cupboard access).</summary>
        ToolCupboards = 1,
        /// <summary>Code locks (doors, boxes).</summary>
        CodeLocks = 2,
        /// <summary>Key locks (shared with the lock owner's team).</summary>
        KeyLocks = 4,
        /// <summary>Auto turrets do not target team mates of authorized players.</summary>
        Turrets = 8
    }

    /// <summary>Kinds of resource gain reported by <see cref="Hooks.BRHooks.GatherItem"/>.</summary>
    public enum BRGatherKind
    {
        /// <summary>Hitting a tree, ore node, corpse or other resource dispenser.</summary>
        Dispenser = 0,
        /// <summary>Bonus for finishing a dispenser (last hit on a tree or node).</summary>
        Bonus = 1,
        /// <summary>Picking up a collectible (hemp, stones, mushrooms, wood piles).</summary>
        Pickup = 2
    }

    /// <summary>Mutable argument of <see cref="Hooks.BRHooks.GatherItem"/>.</summary>
    public sealed class BRGatherInfo
    {
        internal BRGatherInfo(BRPlayer? player, BRGatherKind kind, string sourcePrefab, ulong sourceNetId, string item, int amount)
        {
            Player = player;
            Kind = kind;
            SourcePrefab = sourcePrefab;
            SourceNetId = sourceNetId;
            Item = item;
            Amount = amount;
        }

        /// <summary>Gathering player, when known.</summary>
        public BRPlayer? Player { get; }

        /// <summary>How the resource was gained.</summary>
        public BRGatherKind Kind { get; }

        /// <summary>Prefab of the dispenser or collectible.</summary>
        public string SourcePrefab { get; }

        /// <summary>Network id of the dispenser or collectible.</summary>
        public ulong SourceNetId { get; }

        /// <summary>Item shortname.</summary>
        public string Item { get; }

        /// <summary>Amount the player receives. Subscribers may change it; values below 0 are treated as 0.</summary>
        public int Amount { get; set; }
    }

    /// <summary>Mutable argument of <see cref="Hooks.BRHooks.PlayerChatFormat"/>.</summary>
    public sealed class BRChatFormat
    {
        internal BRChatFormat(BRPlayer player, BRChatChannel channel, string message, string name, string nameColor)
        {
            Player = player;
            Channel = channel;
            Message = message;
            Name = name;
            NameColor = nameColor;
        }

        /// <summary>Speaker.</summary>
        public BRPlayer Player { get; }

        /// <summary>Channel.</summary>
        public BRChatChannel Channel { get; }

        /// <summary>Sanitized message; Unity rich text in it is already escaped. May be replaced, rich text allowed.</summary>
        public string Message { get; set; }

        /// <summary>Display name; escaped. May be replaced with rich text such as a colored group prefix.</summary>
        public string Name { get; set; }

        /// <summary>Color the client applies to the whole name (#RRGGBB). May be replaced.</summary>
        public string NameColor { get; set; }
    }

    /// <summary>A world prefab about to be spawned while the map loads.</summary>
    public sealed class BRWorldPrefab
    {
        internal BRWorldPrefab(string path, string category, float x, float y, float z)
        {
            Path = path;
            Category = category;
            X = x;
            Y = y;
            Z = z;
        }

        /// <summary>Prefab path, e.g. assets/bundled/prefabs/autospawn/monument/medium/bandit_town.prefab.</summary>
        public string Path { get; }

        /// <summary>World serialization category.</summary>
        public string Category { get; }

        /// <summary>Position.</summary>
        public float X { get; }

        /// <inheritdoc cref="X" />
        public float Y { get; }

        /// <inheritdoc cref="X" />
        public float Z { get; }
    }

    /// <summary>Factories for the argument types above, used by the game layer.</summary>
    public static class BRWorldObjects
    {
        /// <summary>Creates a gather argument.</summary>
        public static BRGatherInfo Gather(BRPlayer? player, BRGatherKind kind, string sourcePrefab, ulong sourceNetId, string item, int amount) =>
            new BRGatherInfo(player, kind, sourcePrefab, sourceNetId, item, amount);

        /// <summary>Creates a chat format argument.</summary>
        public static BRChatFormat ChatFormat(BRPlayer player, BRChatChannel channel, string message, string name, string nameColor) =>
            new BRChatFormat(player, channel, message, name, nameColor);

        /// <summary>Creates a world prefab argument.</summary>
        public static BRWorldPrefab WorldPrefab(string path, string category, float x, float y, float z) =>
            new BRWorldPrefab(path, category, x, y, z);
    }
}
