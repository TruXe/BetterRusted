using System;
using System.Collections.Generic;
using BetterRusted.Game;

namespace BetterRusted.Hooks
{
    /// <summary>All built-in hooks. Game patches invoke these slots; plugins subscribe by name.</summary>
    public static class BRHooks
    {
        private static readonly Dictionary<string, HookSlot> ByName = new Dictionary<string, HookSlot>(StringComparer.Ordinal);

        /// <summary>Server finished loading the world, before accepting connections.</summary>
        public static readonly HookSlot0 ServerInit = Add(new HookSlot0("OnBetterServerInit", false,
            "Server world is initialized. Not cancellable."));

        /// <summary>Server accepts connections. Also delivered as OnServerReady to plugins loaded later.</summary>
        public static readonly HookSlot0 ServerReady = Add(new HookSlot0("OnBetterServerReady", false,
            "Server opened for connections. Not cancellable."));

        /// <summary>Server is shutting down.</summary>
        public static readonly HookSlot0 ServerShutdown = Add(new HookSlot0("OnBetterServerShutdown", false,
            "Server is shutting down. Not cancellable."));

        /// <summary>A client is connecting. Cancel rejects with a default message; Override(string) rejects with that message.</summary>
        public static readonly HookSlot<BRConnectingInfo> PlayerConnecting = Add(new HookSlot<BRConnectingInfo>("OnBetterPlayerConnecting", true,
            "Client connecting before spawn. Cancel rejects; Override(string reason) rejects with reason."));

        /// <summary>A player finished connecting.</summary>
        public static readonly HookSlot<BRPlayer> PlayerConnected = Add(new HookSlot<BRPlayer>("OnBetterPlayerConnected", false,
            "Player connected and initialized. Not cancellable."));

        /// <summary>A player disconnected; second argument is the reason.</summary>
        public static readonly HookSlot<BRPlayer, string> PlayerDisconnected = Add(new HookSlot<BRPlayer, string>("OnBetterPlayerDisconnected", false,
            "Player disconnected (player, reason). Not cancellable."));

        /// <summary>A chat message. Cancel suppresses it; Override(string) replaces the text.</summary>
        public static readonly HookSlot<BRPlayer, string, BRChatChannel> PlayerChat = Add(new HookSlot<BRPlayer, string, BRChatChannel>("OnBetterPlayerChat", true,
            "Chat message (player, text, channel). Cancel suppresses; Override(string text) replaces the text."));

        /// <summary>A console command. Cancel blocks it; Override(string) blocks it and replies with the text.</summary>
        public static readonly HookSlot<BRConsoleCall> ConsoleCommand = Add(new HookSlot<BRConsoleCall>("OnBetterConsoleCommand", true,
            "Console command about to run. Cancel blocks; Override(string reply) blocks and replies."));

        /// <summary>An entity spawned. Hot path.</summary>
        public static readonly HookSlot<BREntity> EntitySpawned = Add(new HookSlot<BREntity>("OnBetterEntitySpawned", false,
            "Entity spawned. Not cancellable. Hot path: keep subscribers cheap."));

        /// <summary>An entity is being destroyed. Hot path.</summary>
        public static readonly HookSlot<BREntity> EntityKilled = Add(new HookSlot<BREntity>("OnBetterEntityKilled", false,
            "Entity about to be destroyed. Not cancellable. Hot path: keep subscribers cheap."));

        /// <summary>A player is about to die. Cancel prevents the death.</summary>
        public static readonly HookSlot<BRPlayer, BRDeathInfo> PlayerDeath = Add(new HookSlot<BRPlayer, BRDeathInfo>("OnBetterPlayerDeath", true,
            "Player about to die (victim, info). Cancel prevents the death."));

        /// <summary>
        /// A chat message that passed <see cref="PlayerChat"/> is about to be sent. Subscribers change the display name, name color or
        /// message (rich text allowed); when anything changed the framework sends the message itself.
        /// </summary>
        public static readonly HookSlot<BRChatFormat> PlayerChatFormat = Add(new HookSlot<BRChatFormat>("OnBetterPlayerChatFormat", false,
            "Chat message about to be sent (format). Change Name, NameColor or Message. Not cancellable."));

        /// <summary>A player gains resources from gathering or picking up. Change Amount to scale it. Hot path.</summary>
        public static readonly HookSlot<BRGatherInfo> GatherItem = Add(new HookSlot<BRGatherInfo>("OnBetterGatherItem", false,
            "Resource gathered or picked up (info). Change Amount. Not cancellable. Hot path."));

        /// <summary>A loot container was filled (at spawn or refresh). Hot path at server start.</summary>
        public static readonly HookSlot<BREntity> LootSpawned = Add(new HookSlot<BREntity>("OnBetterLootSpawned", false,
            "Loot container filled (entity). Not cancellable. Hot path at server start."));

        /// <summary>A player respawned (after the game gave its default items).</summary>
        public static readonly HookSlot<BRPlayer> PlayerRespawned = Add(new HookSlot<BRPlayer>("OnBetterPlayerRespawned", false,
            "Player respawned. Not cancellable."));

        /// <summary>A map prefab is about to spawn while the world loads. Cancel skips it (removes monuments).</summary>
        public static readonly HookSlot<BRWorldPrefab> WorldPrefabSpawn = Add(new HookSlot<BRWorldPrefab>("OnBetterWorldPrefabSpawn", true,
            "Map prefab about to spawn during world load. Cancel skips it."));

        /// <summary>
        /// Procedural map generation considers placing a monument (Path is its prefab). Cancel keeps it off the generated map:
        /// no space is reserved and no roads lead to it. Only runs when a new map is generated (new seed, size or game version).
        /// </summary>
        public static readonly HookSlot<BRWorldPrefab> WorldGenMonument = Add(new HookSlot<BRWorldPrefab>("OnBetterWorldGenMonument", true,
            "Map generation considers a monument (prefab). Cancel excludes it from the generated map."));

        /// <summary>
        /// A player deals damage, directly or through an entity they own (turret, trap, fire, explosive). Cancel prevents it.
        /// Damage without a player behind it (animals, NPCs, decay, falls) does not raise this hook.
        /// </summary>
        public static readonly HookSlot<BRDamageInfo> EntityDamage = Add(new HookSlot<BRDamageInfo>("OnBetterEntityDamage", true,
            "A player deals damage (info). Cancel prevents it. Hot path."));

        /// <summary>A plugin finished loading.</summary>
        public static readonly HookSlot<string> PluginLoaded = Add(new HookSlot<string>("OnBetterPluginLoaded", false,
            "Plugin loaded (name). Not cancellable."));

        /// <summary>A plugin was unloaded.</summary>
        public static readonly HookSlot<string> PluginUnloaded = Add(new HookSlot<string>("OnBetterPluginUnloaded", false,
            "Plugin unloaded (name). Not cancellable."));

        /// <summary>Every hook by name.</summary>
        public static IReadOnlyDictionary<string, HookSlot> All => ByName;

        /// <summary>Finds a hook by name.</summary>
        public static HookSlot? Find(string name) => ByName.TryGetValue(name, out var s) ? s : null;

        /// <summary>Snapshot of every subscription with statistics.</summary>
        public static List<HookSubscriptionInfo> AllSubscriptions()
        {
            var list = new List<HookSubscriptionInfo>();
            foreach (var slot in ByName.Values)
            {
                list.AddRange(slot.Subscriptions);
            }
            foreach (var slot in GameHooks.All)
            {
                if (slot.HasSubscribers)
                {
                    list.AddRange(slot.Subscriptions);
                }
            }
            return list;
        }

        /// <summary>Removes every subscription of an owner across all hooks.</summary>
        public static int RemoveAll(Plugins.IBRPluginOwner owner)
        {
            var n = 0;
            foreach (var slot in ByName.Values)
            {
                n += slot.RemoveAll(owner);
            }
            n += GameHooks.RemoveAll(owner);
            return n;
        }

        private static T Add<T>(T slot) where T : HookSlot
        {
            ByName.Add(slot.Name, slot);
            return slot;
        }
    }
}
