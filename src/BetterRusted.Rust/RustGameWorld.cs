using System;
using System.Collections.Generic;
using BetterRusted.Game;
using BetterRusted.Threading;
using Network;
using UnityEngine;

namespace BetterRusted.Rust
{
    /// <summary>
    /// <see cref="IGameWorld"/> on top of the RustDedicated API. Verified against RustDedicated release#133097:
    /// PlayerInventory.GiveItem(Item, ItemContainer, GiveItemOptions), CommunityEntity.ClientRPC(RpcTarget, T),
    /// BaseNetworkable.serverEntities.Find(NetworkableId), TerrainMeta.Path.Monuments, ServerUsers.Set/Remove/Save.
    /// </summary>
    public sealed partial class RustGameServer : IGameWorld
    {
        /// <summary>Entity of the hook being dispatched, so lookups work before the entity is registered by id.</summary>
        [ThreadStatic] internal static BaseNetworkable? HookEntity;

        // Called through reflection: overload resolution against the game's mscorlib fails on Span-typed overloads, and
        // TerrainPath.Monuments is internal.
        private static readonly System.Reflection.MethodInfo? ClientRpcString =
            typeof(BaseEntity).GetMethod("ClientRPC", new[] { typeof(RpcTarget), typeof(string) });
        private static readonly System.Reflection.FieldInfo? MonumentsField = HarmonyLib.AccessTools.Field(typeof(TerrainPath), "Monuments");

        /// <inheritdoc />
        public bool GiveItem(ulong steamId, string shortname, int amount, ulong skin, BRItemContainer container)
        {
            MainThread.Assert("GiveItem");
            var bp = OnlinePlayer(steamId);
            if (amount < 1)
            {
                throw new ArgumentException("amount must be at least 1");
            }
            var def = ItemManager.FindItemDefinition(shortname) ?? throw new ArgumentException("Unknown item '" + shortname + "'");
            var item = ItemManager.Create(def, amount, skin) ?? throw new ArgumentException("Item '" + shortname + "' could not be created");
            var target = container switch
            {
                BRItemContainer.Belt => bp.inventory.containerBelt,
                BRItemContainer.Wear => bp.inventory.containerWear,
                _ => null
            };
            if (target != null && item.MoveToContainer(target))
            {
                return true;
            }
            if (bp.inventory.GiveItem(item))
            {
                return true;
            }
            item.Drop(bp.GetDropPosition(), bp.GetDropVelocity());
            return false;
        }

        /// <inheritdoc />
        public void CuiAdd(ulong steamId, string json)
        {
            MainThread.Assert("CuiAdd");
            var bp = OnlinePlayer(steamId);
            var ce = CommunityEntity.ServerInstance ?? throw new InvalidOperationException("CommunityEntity is not ready");
            SendRpc(ce, RpcTarget.Player("AddUI", bp.net.connection), json);
        }

        /// <inheritdoc />
        public void CuiDestroy(ulong steamId, string name)
        {
            MainThread.Assert("CuiDestroy");
            var bp = OnlinePlayer(steamId);
            var ce = CommunityEntity.ServerInstance ?? throw new InvalidOperationException("CommunityEntity is not ready");
            SendRpc(ce, RpcTarget.Player("DestroyUI", bp.net.connection), name);
        }

        /// <inheritdoc />
        public IReadOnlyList<BRContainerItem>? GetContainerItems(ulong netId)
        {
            MainThread.Assert("GetContainerItems");
            var inv = Inventory(netId);
            if (inv == null)
            {
                return null;
            }
            var list = new List<BRContainerItem>(inv.itemList.Count);
            foreach (var item in inv.itemList)
            {
                list.Add(new BRContainerItem
                {
                    Slot = item.position,
                    Shortname = item.info.shortname,
                    Amount = item.amount,
                    Category = item.info.category.ToString(),
                    MaxStack = item.MaxStackable(),
                    Skin = item.skin
                });
            }
            return list;
        }

        /// <inheritdoc />
        public void SetContainerItemAmount(ulong netId, int slot, int amount)
        {
            MainThread.Assert("SetContainerItemAmount");
            var inv = Inventory(netId) ?? throw new ArgumentException("Entity " + netId + " has no container");
            var item = inv.GetSlot(slot) ?? throw new ArgumentException("Slot " + slot + " is empty");
            if (amount <= 0)
            {
                item.RemoveFromContainer();
                item.Remove();
                return;
            }
            item.amount = Math.Min(amount, item.MaxStackable());
            item.MarkDirty();
        }

        /// <inheritdoc />
        public bool AddContainerItem(ulong netId, string shortname, int amount)
        {
            MainThread.Assert("AddContainerItem");
            var inv = Inventory(netId) ?? throw new ArgumentException("Entity " + netId + " has no container");
            if (amount < 1)
            {
                throw new ArgumentException("amount must be at least 1");
            }
            var def = ItemManager.FindItemDefinition(shortname) ?? throw new ArgumentException("Unknown item '" + shortname + "'");
            var item = ItemManager.Create(def, amount);
            if (item == null)
            {
                return false;
            }
            if (item.MoveToContainer(inv))
            {
                return true;
            }
            item.Remove();
            return false;
        }

        /// <inheritdoc />
        public ulong SpawnEntity(string prefab, float x, float y, float z, float rotationY)
        {
            MainThread.Assert("SpawnEntity");
            var entity = GameManager.server.CreateEntity(prefab, new Vector3(x, y, z), Quaternion.Euler(0f, rotationY, 0f), true)
                ?? throw new ArgumentException("Prefab '" + prefab + "' is not an entity or does not exist");
            entity.EnableSaving(false);
            entity.Spawn();
            // Sub-entities created during Spawn (e.g. a marketplace's terminals) must not be saved either, or they would load
            // without their parent after a restart.
            DisableSavingRecursive(entity);
            return entity.net?.ID.Value ?? 0;
        }

        private static void DisableSavingRecursive(BaseEntity entity)
        {
            entity.EnableSaving(false);
            if (entity.children == null)
            {
                return;
            }
            foreach (var child in entity.children)
            {
                if (child != null)
                {
                    DisableSavingRecursive(child);
                }
            }
        }

        /// <inheritdoc />
        public bool KillEntity(ulong netId)
        {
            MainThread.Assert("KillEntity");
            var e = Find(netId);
            if (e == null || e.IsDestroyed)
            {
                return false;
            }
            e.Kill();
            return true;
        }

        /// <inheritdoc />
        public IReadOnlyList<BRMonument> Monuments()
        {
            MainThread.Assert("Monuments");
            var list = new List<BRMonument>();
            var monuments = TerrainMeta.Path != null ? MonumentsField?.GetValue(TerrainMeta.Path) as List<MonumentInfo> : null;
            if (monuments == null)
            {
                return list;
            }
            foreach (var m in monuments)
            {
                if (m == null)
                {
                    continue;
                }
                var t = m.transform;
                list.Add(new BRMonument
                {
                    Name = m.name ?? string.Empty,
                    Display = m.displayPhrase?.english ?? string.Empty,
                    X = t.position.x,
                    Y = t.position.y,
                    Z = t.position.z,
                    RotationY = t.rotation.eulerAngles.y,
                    Radius = Math.Max(m.Bounds.extents.x, m.Bounds.extents.z) * Math.Max(t.lossyScale.x, t.lossyScale.z)
                });
            }
            return list;
        }

        /// <inheritdoc />
        public BRPlayerState? PlayerState(ulong steamId)
        {
            MainThread.Assert("PlayerState");
            var bp = BasePlayer.FindByID(steamId);
            if (bp == null || !bp.IsConnected)
            {
                return null;
            }
            var pos = bp.transform.position;
            return new BRPlayerState
            {
                X = pos.x,
                Y = pos.y,
                Z = pos.z,
                Alive = !bp.IsDead(),
                AuthLevel = (int)(bp.net?.connection?.authLevel ?? 0),
                Yaw = (bp.eyes != null ? bp.eyes.rotation : bp.transform.rotation).eulerAngles.y
            };
        }

        /// <summary>NPC vending machines set up with infinite stock; refilled after each trade by VendingTransactionPatch.</summary>
        internal static readonly HashSet<NPCVendingMachine> InfiniteVending = new HashSet<NPCVendingMachine>();

        /// <inheritdoc />
        public void SetupVendingMachine(ulong netId, string name, IReadOnlyList<BRVendingOrder> orders, bool infinite)
        {
            MainThread.Assert("SetupVendingMachine");
            var vm = Find(netId) as NPCVendingMachine ?? throw new ArgumentException("Entity " + netId + " is not an NPC vending machine");
            if (orders == null || orders.Count == 0 || orders.Count > 7)
            {
                throw new ArgumentException("A vending machine takes 1 to 7 orders");
            }
            var entries = new NPCVendingOrder.Entry[orders.Count];
            for (var i = 0; i < orders.Count; i++)
            {
                var o = orders[i];
                if (o.SellAmount < 1 || o.CurrencyAmount < 1)
                {
                    throw new ArgumentException("Order amounts must be at least 1");
                }
                entries[i] = new NPCVendingOrder.Entry
                {
                    sellItem = ItemManager.FindItemDefinition(o.SellItem) ?? throw new ArgumentException("Unknown item '" + o.SellItem + "'"),
                    sellItemAmount = o.SellAmount,
                    currencyItem = ItemManager.FindItemDefinition(o.CurrencyItem) ?? throw new ArgumentException("Unknown item '" + o.CurrencyItem + "'"),
                    currencyAmount = o.CurrencyAmount,
                    // Enough stock for many trades; with infinite it is topped up after every trade.
                    maxStock = Math.Max(1, Math.Min(100, 100000 / Math.Max(1, o.SellAmount))),
                    refillAmount = 100,
                    refillDelay = infinite ? 0f : 10f
                };
            }
            var order = UnityEngine.ScriptableObject.CreateInstance<NPCVendingOrder>();
            order.orders = entries;
            vm.alternativeVendingOrders = null;
            vm.vendingOrders = order;
            vm.BypassDynamicPricing = true;
            if (!string.IsNullOrEmpty(name))
            {
                vm.shopName = name;
            }
            vm.InstallFromVendingOrders();
            if (infinite)
            {
                InfiniteVending.RemoveWhere(m => m == null || m.IsDestroyed);
                InfiniteVending.Add(vm);
            }
            else
            {
                InfiniteVending.Remove(vm);
            }
            vm.UpdateMapMarker();
            vm.SendNetworkUpdate();
        }

        /// <inheritdoc />
        public IReadOnlyList<BRVendingOrderInfo> GetVendingOrders(ulong netId)
        {
            MainThread.Assert("GetVendingOrders");
            var vm = Find(netId) as NPCVendingMachine ?? throw new ArgumentException("Entity " + netId + " is not an NPC vending machine");
            var list = new List<BRVendingOrderInfo>();
            var orders = vm.vendingOrders?.orders;
            if (orders == null)
            {
                return list;
            }
            foreach (var e in orders)
            {
                if (e?.sellItem == null || e.currencyItem == null)
                {
                    continue;
                }
                list.Add(new BRVendingOrderInfo
                {
                    Order = new BRVendingOrder
                    {
                        SellItem = e.sellItem.shortname,
                        SellAmount = e.sellItemAmount,
                        CurrencyItem = e.currencyItem.shortname,
                        CurrencyAmount = e.currencyAmount
                    },
                    SellCategory = e.sellItem.category.ToString(),
                    SellsBlueprint = e.sellItemAsBP
                });
            }
            return list;
        }

        /// <inheritdoc />
        public bool AddVendingOrders(ulong netId, IReadOnlyList<BRVendingOrder> orders)
        {
            MainThread.Assert("AddVendingOrders");
            var vm = Find(netId) as NPCVendingMachine ?? throw new ArgumentException("Entity " + netId + " is not an NPC vending machine");
            var current = vm.vendingOrders?.orders ?? Array.Empty<NPCVendingOrder.Entry>();
            var added = new List<NPCVendingOrder.Entry>();
            foreach (var o in orders)
            {
                var sell = ItemManager.FindItemDefinition(o.SellItem) ?? throw new ArgumentException("Unknown item '" + o.SellItem + "'");
                var currency = ItemManager.FindItemDefinition(o.CurrencyItem) ?? throw new ArgumentException("Unknown item '" + o.CurrencyItem + "'");
                if (o.SellAmount < 1 || o.CurrencyAmount < 1)
                {
                    throw new ArgumentException("Order amounts must be at least 1");
                }
                var exists = false;
                foreach (var e in current)
                {
                    if (e != null && e.sellItem == sell && e.currencyItem == currency && e.sellItemAmount == o.SellAmount && !e.sellItemAsBP)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists)
                {
                    continue;
                }
                added.Add(new NPCVendingOrder.Entry
                {
                    sellItem = sell,
                    sellItemAmount = o.SellAmount,
                    currencyItem = currency,
                    currencyAmount = o.CurrencyAmount,
                    maxStock = Math.Max(1, Math.Min(10, 100000 / Math.Max(1, o.SellAmount))),
                    refillAmount = 10,
                    refillDelay = 0f
                });
            }
            if (added.Count == 0)
            {
                return true;
            }
            if (current.Length + added.Count > 7)
            {
                return false;
            }
            var clone = UnityEngine.ScriptableObject.CreateInstance<NPCVendingOrder>();
            var all = new NPCVendingOrder.Entry[current.Length + added.Count];
            current.CopyTo(all, 0);
            added.CopyTo(all, current.Length);
            clone.orders = all;
            vm.alternativeVendingOrders = null;
            vm.vendingOrders = clone;
            vm.InstallFromVendingOrders();
            InfiniteVending.RemoveWhere(m => m == null || m.IsDestroyed);
            InfiniteVending.Add(vm);
            vm.SendNetworkUpdate();
            return true;
        }

        private static readonly Dictionary<string, int> OriginalStacks = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <inheritdoc />
        public IReadOnlyList<BRItemDefinitionInfo> Items()
        {
            MainThread.Assert("Items");
            var list = new List<BRItemDefinitionInfo>();
            if (ItemManager.itemList == null)
            {
                return list;
            }
            foreach (var def in ItemManager.itemList)
            {
                if (def == null)
                {
                    continue;
                }
                list.Add(new BRItemDefinitionInfo
                {
                    Shortname = def.shortname,
                    Name = def.displayName?.english ?? string.Empty,
                    Category = def.category.ToString(),
                    Stack = def.stackable,
                    OriginalStack = OriginalStacks.TryGetValue(def.shortname, out var o) ? o : def.stackable
                });
            }
            return list;
        }

        /// <inheritdoc />
        public void SetItemStack(string shortname, int size)
        {
            MainThread.Assert("SetItemStack");
            var def = ItemManager.FindItemDefinition(shortname) ?? throw new ArgumentException("Unknown item '" + shortname + "'");
            if (size < 1 || size > 1000000)
            {
                throw new ArgumentException("Stack size must be 1 to 1000000");
            }
            if (!OriginalStacks.ContainsKey(def.shortname))
            {
                OriginalStacks[def.shortname] = def.stackable;
            }
            def.stackable = size;
        }

        private const string RadiusMarkerPrefab = "assets/prefabs/tools/map/genericradiusmarker.prefab";

        // MapMarkerGenericRadius.radius is in map grid cells (146.3 m).
        private const float MapGridCell = 146.3f;

        /// <inheritdoc />
        public ulong AddMapMarker(float x, float z, float radius, uint rgb, float alpha)
        {
            MainThread.Assert("AddMapMarker");
            var marker = GameManager.server.CreateEntity(RadiusMarkerPrefab, new Vector3(x, 0f, z)) as MapMarkerGenericRadius
                ?? throw new InvalidOperationException("Could not create " + RadiusMarkerPrefab);
            ApplyMarker(marker, radius, rgb, alpha);
            marker.EnableSaving(false);
            marker.Spawn();
            marker.SendUpdate();
            var id = marker.net?.ID.Value ?? 0;
            Markers[id] = new BRMapMarkerInfo { NetId = id, X = x, Z = z, Radius = radius, Rgb = rgb, Alpha = alpha };
            return id;
        }

        /// <inheritdoc />
        public void UpdateMapMarker(ulong netId, float radius, uint rgb, float alpha)
        {
            MainThread.Assert("UpdateMapMarker");
            var marker = Find(netId) as MapMarkerGenericRadius ?? throw new ArgumentException("Entity " + netId + " is not a radius map marker");
            ApplyMarker(marker, radius, rgb, alpha);
            marker.SendUpdate();
            if (Markers.TryGetValue(netId, out var info))
            {
                info.Radius = radius;
                info.Rgb = rgb;
                info.Alpha = alpha;
            }
        }

        private static void ApplyMarker(MapMarkerGenericRadius marker, float radius, uint rgb, float alpha)
        {
            var color = new Color(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);
            marker.color1 = color;
            marker.color2 = color;
            marker.alpha = Mathf.Clamp01(alpha);
            marker.radius = Mathf.Max(0.01f, radius / MapGridCell);
        }

        /// <inheritdoc />
        public void ConfigureTeamShare(BRTeamShareKinds kinds, bool defaultEnabled)
        {
            MainThread.Assert("ConfigureTeamShare");
            Patches.TeamShare.Configure(kinds, defaultEnabled);
        }

        /// <inheritdoc />
        public void SetTeamShare(ulong steamId, bool enabled)
        {
            MainThread.Assert("SetTeamShare");
            Patches.TeamShare.SetPlayer(steamId, enabled);
        }

        /// <inheritdoc />
        public IReadOnlyList<BREntityInfo> FindEntities(float x, float y, float z, float radius)
        {
            MainThread.Assert("FindEntities");
            var center = new Vector3(x, y, z);
            var r2 = radius * radius;
            var list = new List<BREntityInfo>();
            foreach (var n in BaseNetworkable.serverEntities)
            {
                // Real players are never returned; NPCs (shopkeepers, scientists) are BasePlayer subclasses and are.
                if (!(n is BaseEntity e) || e.IsDestroyed || e.net == null || (e is BasePlayer bp && !bp.IsNpc))
                {
                    continue;
                }
                var pos = e.transform.position;
                if ((pos - center).sqrMagnitude > r2)
                {
                    continue;
                }
                list.Add(new BREntityInfo
                {
                    NetId = e.net.ID.Value,
                    Prefab = e.PrefabName ?? string.Empty,
                    OwnerId = e.OwnerID,
                    X = pos.x,
                    Y = pos.y,
                    Z = pos.z,
                    RotationY = e.transform.rotation.eulerAngles.y
                });
            }
            return list;
        }

        /// <inheritdoc />
        public float TerrainHeight(float x, float z)
        {
            MainThread.Assert("TerrainHeight");
            var map = TerrainMeta.HeightMap ?? throw new InvalidOperationException("Terrain is not loaded");
            return map.GetHeight(new Vector3(x, 0f, z));
        }

        /// <inheritdoc />
        public int GetAuthLevel(ulong steamId)
        {
            MainThread.Assert("GetAuthLevel");
            switch (ServerUsers.Get(steamId)?.group ?? ServerUsers.UserGroup.None)
            {
                case ServerUsers.UserGroup.Owner: return 2;
                case ServerUsers.UserGroup.Moderator: return 1;
                default: return 0;
            }
        }

        /// <inheritdoc />
        public void SetAuthLevel(ulong steamId, string name, int level)
        {
            MainThread.Assert("SetAuthLevel");
            if (steamId < 70000000000000000UL)
            {
                throw new ArgumentException("Not a 64-bit SteamID: " + steamId);
            }
            if (level < 0 || level > 2)
            {
                throw new ArgumentException("level must be 0, 1 or 2");
            }
            var current = ServerUsers.Get(steamId)?.group ?? ServerUsers.UserGroup.None;
            if (current == ServerUsers.UserGroup.Banned)
            {
                throw new InvalidOperationException("Player is banned in users.cfg; unban first");
            }
            if (level == 0)
            {
                if (current == ServerUsers.UserGroup.Owner || current == ServerUsers.UserGroup.Moderator)
                {
                    ServerUsers.Remove(steamId);
                }
            }
            else
            {
                var group = level == 2 ? ServerUsers.UserGroup.Owner : ServerUsers.UserGroup.Moderator;
                ServerUsers.Set(steamId, group, string.IsNullOrEmpty(name) ? "unnamed" : name, "set from BetterRusted admin panel", -1L);
            }
            ServerUsers.Save();
            var bp = BasePlayer.FindByID(steamId);
            if (bp != null && bp.net?.connection != null)
            {
                bp.SetPlayerFlag(BasePlayer.PlayerFlags.IsAdmin, level > 0);
                bp.net.connection.authLevel = (uint)level;
                bp.SendNetworkUpdate();
            }
        }

        private static void SendRpc(BaseEntity entity, RpcTarget target, string arg)
        {
            var m = ClientRpcString ?? throw new InvalidOperationException("BaseEntity.ClientRPC(RpcTarget, string) not found in this game build");
            m.Invoke(entity, new object[] { target, arg });
        }

        private static BasePlayer OnlinePlayer(ulong steamId)
        {
            var bp = BasePlayer.FindByID(steamId);
            if (bp == null || !bp.IsConnected || bp.net?.connection == null)
            {
                throw new InvalidOperationException("Player " + steamId + " is not connected");
            }
            return bp;
        }

        internal static BaseNetworkable? Find(ulong netId)
        {
            var hook = HookEntity;
            if (hook != null && hook.net != null && hook.net.ID.Value == netId)
            {
                return hook;
            }
            return BaseNetworkable.serverEntities.Find(new NetworkableId(netId));
        }

        private static ItemContainer? Inventory(ulong netId) => Find(netId) switch
        {
            StorageContainer sc => sc.inventory,
            DroppedItemContainer dc => dc.inventory,
            _ => null
        };
    }
}
