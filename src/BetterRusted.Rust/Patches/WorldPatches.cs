using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BetterRusted.Game;
using BetterRusted.Hooks;
using BetterRusted.Rust.Hooks;
using Facepunch;
using HarmonyLib;
using UnityEngine;

namespace BetterRusted.Rust.Patches
{
    /// <summary>
    /// Chat formatting (OnBetterPlayerChatFormat). Verified against release#133097: ConVar.Chat.sayAs(ChatChannel, ulong, string,
    /// string, BasePlayer) returning ValueTask&lt;bool&gt; escapes the name and broadcasts "chat.add2" (channel, userId, text,
    /// name, color, alpha, "", premium). When a subscriber changes the name, color or text, this prefix sends the message
    /// itself for the Global and Team channels with the same sanitizing; other channels and unchanged messages run the game code.
    /// The client shows rich text in the chat.add2 name literally, so formatted lines go out as "chat.add" (channel, userId,
    /// text) with "&lt;color=NameColor&gt;Name&lt;/color&gt;: Message" as the text: colors render and the avatar still comes from userId.
    /// </summary>
    [HarmonyPatch(typeof(ConVar.Chat), "sayAs")]
    internal static class ChatFormatPatch
    {
        private static readonly Func<ulong, BasePlayer?, string> NameColor = BuildNameColor();

        private static bool Prefix(ConVar.Chat.ChatChannel targetChannel, ulong userId, string username, string message, BasePlayer player,
            ref ValueTask<bool> __result)
        {
            if (!BRHooks.PlayerChatFormat.HasSubscribers || player == null || !ConVar.Chat.enabled ||
                (targetChannel != ConVar.Chat.ChatChannel.Global && targetChannel != ConVar.Chat.ChatChannel.Team) ||
                player.HasPlayerFlag(BasePlayer.PlayerFlags.ChatMute) ||
                (ServerUsers.Get(userId)?.group ?? ServerUsers.UserGroup.None) == ServerUsers.UserGroup.Banned)
            {
                return true;
            }
            var handled = false;
            var result = false;
            RustIntegration.Safe("PlayerChatFormat", () =>
            {
                var text = Sanitize(message);
                if (text == null)
                {
                    return;
                }
                var brPlayer = BRGameObjects.TryGetPlayer(userId);
                if (brPlayer == null)
                {
                    return;
                }
                var name = (username ?? string.Empty).EscapeRichText();
                var color = NameColor(userId, player);
                var channel = targetChannel == ConVar.Chat.ChatChannel.Team ? BRChatChannel.Team : BRChatChannel.Global;
                var fmt = BRWorldObjects.ChatFormat(brPlayer, channel, text, name, color);
                BRHooks.PlayerChatFormat.Invoke(fmt);
                if (fmt.Name == name && fmt.NameColor == color && fmt.Message == text)
                {
                    return;
                }
                handled = true;
                result = Send(targetChannel, userId, username ?? string.Empty, text, fmt);
            });
            if (!handled)
            {
                return true;
            }
            __result = new ValueTask<bool>(result);
            return false;
        }

        private static bool Send(ConVar.Chat.ChatChannel channel, ulong userId, string username, string plain, BRChatFormat fmt)
        {
            if (ConVar.Chat.serverlog)
            {
                ServerConsole.PrintColoured("[" + channel + "] " + username + " : " + plain, ConsoleColor.Green);
            }
            ConVar.Chat.Record(new ConVar.Chat.ChatEntry
            {
                Channel = channel,
                Message = plain,
                UserId = userId.ToString(),
                Username = username,
                Color = fmt.NameColor,
                Time = Facepunch.Math.Epoch.Current
            });
            var line = "<color=" + fmt.NameColor + ">" + fmt.Name + "</color>: " + fmt.Message;
            if (channel == ConVar.Chat.ChatChannel.Global)
            {
                ConsoleNetwork.BroadcastToAllClients("chat.add", 0, userId, line);
                return true;
            }
            var team = RelationshipManager.ServerInstance.FindPlayersTeam(userId);
            if (team == null)
            {
                return false;
            }
            var connections = team.GetOnlineMemberConnections();
            if (connections != null)
            {
                ConsoleNetwork.SendClientCommand(connections, "chat.add", 1, userId, line);
            }
            return true;
        }

        /// <summary>The game's sanitizing from sayAs: control characters, length 128, no commands, escaped rich text.</summary>
        private static string? Sanitize(string? message)
        {
            if (message == null)
            {
                return null;
            }
            var text = message.Replace("\n", "").Replace("\r", "").Replace("\v", "").Replace("\u2028", "").Replace("\u2029", "").Trim();
            if (text.Length > 128)
            {
                text = text.Substring(0, 128);
            }
            if (text.Length == 0 || text.StartsWith("/") || text.StartsWith("\\"))
            {
                return null;
            }
            return text.EscapeRichText();
        }

        private static Func<ulong, BasePlayer?, string> BuildNameColor()
        {
            var method = AccessTools.Method(typeof(ConVar.Chat), "GetNameColor");
            if (method == null)
            {
                return (id, p) => "#5af";
            }
            return (id, p) => method.Invoke(null, new object?[] { id, p }) as string ?? "#5af";
        }
    }

    /// <summary>Tracks which gather source is creating items, so ItemManager.Create can scale them.</summary>
    internal static class GatherContext
    {
        [ThreadStatic] private static Frame? _current;
        [ThreadStatic] private static int _suppress;

        internal sealed class Frame
        {
            public BRGatherKind Kind;
            public BasePlayer? Player;
            public BaseEntity? Source;
            public ResourceDispenser? Dispenser;
            public Frame? Outer;
        }

        public static void Begin(BRGatherKind kind, BasePlayer? player, BaseEntity? source, ResourceDispenser? dispenser = null) =>
            _current = new Frame { Kind = kind, Player = player, Source = source, Dispenser = dispenser, Outer = _current };

        public static void End() => _current = _current?.Outer;

        public static void Suppress() => _suppress++;

        public static void Unsuppress() => _suppress = Math.Max(0, _suppress - 1);

        public static Frame? Active => _suppress == 0 ? _current : null;
    }

    /// <summary>Verified: private void ResourceDispenser.GiveResourceFromItem(BasePlayer entity, ItemAmount, float, float, AttackEntity).</summary>
    [HarmonyPatch(typeof(ResourceDispenser), "GiveResourceFromItem")]
    internal static class GatherDispenserPatch
    {
        private static void Prefix(ResourceDispenser __instance, BasePlayer entity) =>
            GatherContext.Begin(BRGatherKind.Dispenser, entity, __instance.GetComponent<BaseEntity>(), __instance);

        private static Exception? Finalizer(Exception? __exception)
        {
            GatherContext.End();
            return __exception;
        }
    }

    /// <summary>Verified: public void ResourceDispenser.AssignFinishBonus(BasePlayer player, float fraction, AttackEntity weapon).</summary>
    [HarmonyPatch(typeof(ResourceDispenser), "AssignFinishBonus")]
    internal static class GatherBonusPatch
    {
        private static void Prefix(ResourceDispenser __instance, BasePlayer player) =>
            GatherContext.Begin(BRGatherKind.Bonus, player, __instance.GetComponent<BaseEntity>(), __instance);

        private static Exception? Finalizer(Exception? __exception)
        {
            GatherContext.End();
            return __exception;
        }
    }

    /// <summary>Verified: public void CollectibleEntity.DoPickup(BasePlayer reciever, bool eat).</summary>
    [HarmonyPatch(typeof(CollectibleEntity), "DoPickup")]
    internal static class GatherPickupPatch
    {
        private static void Prefix(CollectibleEntity __instance, BasePlayer reciever) =>
            GatherContext.Begin(BRGatherKind.Pickup, reciever, __instance);

        private static Exception? Finalizer(Exception? __exception)
        {
            GatherContext.End();
            return __exception;
        }
    }

    /// <summary>Stack splits during gathering create items too; they must not be scaled again.</summary>
    [HarmonyPatch(typeof(Item), "SplitItem")]
    internal static class GatherSplitGuardPatch
    {
        private static void Prefix() => GatherContext.Suppress();

        private static Exception? Finalizer(Exception? __exception)
        {
            GatherContext.Unsuppress();
            return __exception;
        }
    }

    /// <summary>
    /// Scales gathered items before the game splits them into stacks (OnBetterGatherItem). Verified: public static Item
    /// ItemManager.Create(ItemDefinition template, int iAmount, ulong skin, bool isServerSide, ulong attachment); callers in the
    /// three gather paths skip a null item, which is what an amount of 0 produces.
    /// </summary>
    [HarmonyPatch(typeof(ItemManager), nameof(ItemManager.Create))]
    internal static class GatherCreatePatch
    {
        private static bool Prefix(ItemDefinition template, ref int iAmount, ref Item? __result)
        {
            var frame = GatherContext.Active;
            if (frame == null || template == null || !BRHooks.GatherItem.HasSubscribers)
            {
                return true;
            }
            var amount = iAmount;
            RustIntegration.Safe("GatherItem", () =>
            {
                var player = frame.Player != null ? BRGameObjects.TryGetPlayer(frame.Player.userID) : null;
                var src = frame.Source;
                var info = BRWorldObjects.Gather(player, frame.Kind, src != null ? src.PrefabName ?? string.Empty : string.Empty,
                    src != null && src.net != null ? src.net.ID.Value : 0, template.shortname, amount);
                BRHooks.GatherItem.Invoke(info);
                amount = Math.Max(0, info.Amount);
            });
            if (amount <= 0)
            {
                __result = null;
                return false;
            }
            iAmount = amount;
            return true;
        }

        /// <summary>OnDispenserGather / OnDispenserBonus (dispenser, player, item): plugins may change item.amount before it is given.</summary>
        private static void Postfix(Item? __result)
        {
            var frame = GatherContext.Active;
            if (__result == null || frame?.Dispenser == null)
            {
                return;
            }
            var slot = frame.Kind == BRGatherKind.Dispenser ? DerivedHooks.DispenserGather : frame.Kind == BRGatherKind.Bonus ? DerivedHooks.DispenserBonus : null;
            if (slot != null && slot.HasSubscribers)
            {
                DerivedHooks.Raise(slot, frame.Dispenser, frame.Player, __result);
            }
        }
    }

    /// <summary>Verified: public virtual void LootContainer.SpawnLoot() fills the container at spawn and on refresh.</summary>
    [HarmonyPatch(typeof(LootContainer), nameof(LootContainer.SpawnLoot))]
    internal static class LootSpawnedPatch
    {
        private static void Postfix(LootContainer __instance)
        {
            if (!BRHooks.LootSpawned.HasSubscribers || __instance == null || __instance.IsDestroyed || __instance.net == null)
            {
                return;
            }
            RustIntegration.Safe("LootSpawned", () =>
            {
                var p = __instance.transform.position;
                RustGameServer.HookEntity = __instance;
                try
                {
                    BRHooks.LootSpawned.Invoke(BRGameObjects.Entity(__instance, __instance.net.ID.Value, __instance.PrefabName ?? string.Empty, p.x, p.y, p.z));
                }
                finally
                {
                    RustGameServer.HookEntity = null;
                }
            });
        }
    }

    /// <summary>Asks OnBetterWorldGenMonument once per monument prefab during procedural generation.</summary>
    internal static class WorldGenFilter
    {
        private static readonly Dictionary<string, bool> Excluded = new Dictionary<string, bool>(StringComparer.Ordinal);

        public static bool IsExcluded(Prefab? prefab)
        {
            var name = prefab?.Name;
            if (string.IsNullOrEmpty(name) || !BRHooks.WorldGenMonument.HasSubscribers)
            {
                return false;
            }
            if (Excluded.TryGetValue(name!, out var excluded))
            {
                return excluded;
            }
            excluded = false;
            RustIntegration.Safe("WorldGenMonument", () =>
            {
                excluded = BRHooks.WorldGenMonument.Invoke(BRWorldObjects.WorldPrefab(name!, "Monument", 0, 0, 0)).Action != BRHookAction.Continue;
            });
            Excluded[name!] = excluded;
            if (excluded)
            {
                BetterRusted.Logging.BRLog.Info("WorldGen", "Excluded from map generation: " + name);
            }
            return excluded;
        }
    }

    /// <summary>
    /// Map generation without some monuments. Verified against release#133097: PlaceMonuments.Process tries every candidate with
    /// private bool TryFindSpawn(Prefab&lt;MonumentInfo&gt; prefab, ...) and ranks it with private static PrefabPriority
    /// GetPriority(Prefab&lt;MonumentInfo&gt;). An excluded monument never finds a spawn and has the lowest priority, so it does not
    /// count as a required monument either.
    /// </summary>
    [HarmonyPatch(typeof(PlaceMonuments), "TryFindSpawn")]
    internal static class WorldGenSpawnPatch
    {
        private static bool Prefix(Prefab<MonumentInfo> prefab, ref bool __result)
        {
            if (!WorldGenFilter.IsExcluded(prefab))
            {
                return true;
            }
            __result = false;
            return false;
        }
    }

    /// <summary>See <see cref="WorldGenSpawnPatch"/>.</summary>
    [HarmonyPatch(typeof(PlaceMonuments), "GetPriority")]
    internal static class WorldGenPriorityPatch
    {
        private static void Postfix(Prefab<MonumentInfo> prefab, ref PrefabPriority __result)
        {
            if (WorldGenFilter.IsExcluded(prefab))
            {
                __result = PrefabPriority.Lowest;
            }
        }
    }

    /// <summary>
    /// Infinite stock for vending machines set up with IGameWorld.SetupVendingMachine. Verified: public bool
    /// VendingMachine.DoTransaction(BasePlayer, int, int, ItemContainer, Action, Action, MarketTerminal) and NPCVendingMachine.Refill(),
    /// which tops every order up to its max stock once its refill delay (0 here) has passed.
    /// </summary>
    [HarmonyPatch(typeof(VendingMachine), nameof(VendingMachine.DoTransaction))]
    internal static class VendingTransactionPatch
    {
        private static void Postfix(VendingMachine __instance, bool __result)
        {
            if (__result && __instance is NPCVendingMachine vm && RustGameServer.InfiniteVending.Contains(vm))
            {
                RustIntegration.Safe("VendingRefill", vm.Refill);
            }
        }
    }

    /// <summary>Verified: public void BasePlayer.RespawnAt(Vector3, Quaternion, BaseEntity); default items are given inside it.</summary>
    [HarmonyPatch(typeof(BasePlayer), nameof(BasePlayer.RespawnAt))]
    internal static class PlayerRespawnPatch
    {
        private static void Postfix(BasePlayer __instance)
        {
            if (!BRHooks.PlayerRespawned.HasSubscribers || __instance == null || __instance.IsDead() || !__instance.IsConnected)
            {
                return;
            }
            RustIntegration.Safe("PlayerRespawned", () =>
            {
                var p = BRGameObjects.TryGetPlayer(__instance.userID);
                if (p != null && p.IsConnected)
                {
                    BRHooks.PlayerRespawned.Invoke(p);
                }
            });
        }
    }

    /// <summary>
    /// Map prefabs while the world loads (OnBetterWorldPrefabSpawn). Verified: private static void World.SpawnPrefabData(PrefabData)
    /// is called once per serialized prefab by every World.Spawn overload; StringPool.Get(id) is the prefab path.
    /// </summary>
    [HarmonyPatch(typeof(World), "SpawnPrefabData")]
    internal static class WorldPrefabPatch
    {
        private static bool Prefix(ProtoBuf.PrefabData prefab)
        {
            if (!BRHooks.WorldPrefabSpawn.HasSubscribers || prefab == null)
            {
                return true;
            }
            var spawn = true;
            RustIntegration.Safe("WorldPrefabSpawn", () =>
            {
                var path = StringPool.Get(prefab.id) ?? string.Empty;
                var pos = prefab.position;
                var r = BRHooks.WorldPrefabSpawn.Invoke(BRWorldObjects.WorldPrefab(path, prefab.category ?? string.Empty, pos.x, pos.y, pos.z));
                spawn = r.Action == BRHookAction.Continue;
            });
            return spawn;
        }
    }
}
