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
            return n;
        }

        private static T Add<T>(T slot) where T : HookSlot
        {
            ByName.Add(slot.Name, slot);
            return slot;
        }
    }
}
