using System;
using BetterRusted.Game;
using BetterRusted.Hooks;
using BetterRusted.Logging;
using BetterRusted.Threading;

namespace BetterRusted
{
    /// <summary>Result of chat processing.</summary>
    public enum BRChatOutcome
    {
        /// <summary>Let the game broadcast the (possibly replaced) text.</summary>
        Allow,
        /// <summary>Suppress the message.</summary>
        Block,
        /// <summary>It was a framework command; suppress the message.</summary>
        Command
    }

    /// <summary>
    /// Game-independent processing called by the game patches. Keeps ban checks, mutes, command routing and hook order in
    /// one tested place so the Rust layer only translates game types. Every method runs on the main thread.
    /// </summary>
    public static class BRGamePipeline
    {
        /// <summary>Per-frame work: drain queued main-thread work and run timers.</summary>
        public static void Tick()
        {
            MainThread.Drain();
            try
            {
                BRServices.Timers.Tick();
            }
            catch (Exception ex)
            {
                BRLog.Error("Timers", "Timer tick failed", ex);
            }
        }

        /// <summary>Returns a rejection message, or null to allow the connection.</summary>
        public static string? PlayerConnecting(ulong steamId, string name, string address)
        {
            var ban = BRServices.Bans.Find(steamId);
            if (ban != null)
            {
                var until = ban.ExpiresAtUtc == null ? "permanently" : "until " + ban.ExpiresAtUtc.Value.ToString("yyyy-MM-dd HH:mm") + " UTC";
                BRLog.Info("Connections", "Rejected banned player " + steamId + " (" + name + ")");
                return "You are banned " + until + ": " + ban.Reason;
            }
            if (!BRHooks.PlayerConnecting.HasSubscribers)
            {
                return null;
            }
            var r = BRHooks.PlayerConnecting.Invoke(BRGameObjects.Connecting(steamId, name, address));
            switch (r.Action)
            {
                case BRHookAction.Cancel: return "Connection rejected by server.";
                case BRHookAction.Override: return r.Value as string ?? "Connection rejected by server.";
                default: return null;
            }
        }

        /// <summary>Player is fully connected.</summary>
        public static void PlayerConnected(BRPlayer player)
        {
            BRGameObjects.SetConnected(player, true);
            BRLog.Info("Connections", player + " connected from " + player.Address);
            BRServices.Recorder?.PlayerConnected(player);
            if (BRHooks.PlayerConnected.HasSubscribers)
            {
                BRHooks.PlayerConnected.Invoke(player);
            }
        }

        /// <summary>Player disconnected.</summary>
        public static void PlayerDisconnected(BRPlayer player, string reason)
        {
            if (BRHooks.PlayerDisconnected.HasSubscribers)
            {
                BRHooks.PlayerDisconnected.Invoke(player, reason);
            }
            BRServices.Recorder?.PlayerDisconnected(player, reason);
            BRLog.Info("Connections", player + " disconnected: " + reason);
            BRGameObjects.SetConnected(player, false);
        }

        /// <summary>Processes a chat line; <paramref name="text"/> may be replaced by a plugin.</summary>
        public static BRChatOutcome PlayerChat(BRPlayer player, ref string text, BRChatChannel channel)
        {
            if (BRServices.Commands.TryDispatchChat(player, text))
            {
                return BRChatOutcome.Command;
            }
            var mute = BRServices.Mutes.Find(player.SteamId);
            if (mute != null)
            {
                player.Message("You are muted" + (mute.ExpiresAtUtc == null ? "" : " until " + mute.ExpiresAtUtc.Value.ToString("yyyy-MM-dd HH:mm") + " UTC") + ".");
                Record(player, text, channel, true);
                return BRChatOutcome.Block;
            }
            if (BRHooks.PlayerChat.HasSubscribers)
            {
                var r = BRHooks.PlayerChat.Invoke(player, text, channel);
                if (r.Action == BRHookAction.Cancel)
                {
                    Record(player, text, channel, true);
                    return BRChatOutcome.Block;
                }
                if (r.Action == BRHookAction.Override && r.Value is string replaced)
                {
                    text = replaced;
                }
            }
            Record(player, text, channel, false);
            return BRChatOutcome.Allow;
        }

        /// <summary>
        /// Processes a console command. Returns true when the game must not run it (handled by a framework command or blocked
        /// by a hook); <paramref name="reply"/> receives any text for the caller.
        /// </summary>
        public static bool ConsoleCommand(BRConsoleCall call, Action<string> reply)
        {
            if (BRServices.Commands.TryDispatchConsole(call.Command, call.Args, call.Caller,
                    Commands.BRCommandSource.Console, reply))
            {
                BRServices.Recorder?.Console(call.FullText, call.Caller);
                return true;
            }
            if (BRHooks.ConsoleCommand.HasSubscribers)
            {
                var r = BRHooks.ConsoleCommand.Invoke(call);
                if (r.Action == BRHookAction.Cancel)
                {
                    return true;
                }
                if (r.Action == BRHookAction.Override)
                {
                    reply(r.Value as string ?? string.Empty);
                    return true;
                }
            }
            if (call.Caller == null)
            {
                BRServices.Recorder?.Console(call.FullText, null);
            }
            return false;
        }

        /// <summary>Returns true when the death must be prevented.</summary>
        public static bool PlayerDeath(BRPlayer victim, BRDeathInfo info) =>
            BRHooks.PlayerDeath.HasSubscribers && BRHooks.PlayerDeath.Invoke(victim, info).Action != BRHookAction.Continue;

        /// <summary>An entity finished spawning.</summary>
        public static void EntitySpawned(BREntity entity)
        {
            if (BRHooks.EntitySpawned.HasSubscribers)
            {
                BRHooks.EntitySpawned.Invoke(entity);
            }
        }

        /// <summary>An entity is about to be destroyed.</summary>
        public static void EntityKilled(BREntity entity)
        {
            if (BRHooks.EntityKilled.HasSubscribers)
            {
                BRHooks.EntityKilled.Invoke(entity);
            }
        }

        /// <summary>The server is shutting down; plugins are still loaded.</summary>
        public static void ServerShutdown()
        {
            BRLog.Info("Server", "Server shutting down");
            BRHooks.ServerShutdown.Invoke();
        }

        /// <summary>Server finished initialization.</summary>
        public static void ServerInit()
        {
            BRLog.Info("Server", "Server initialized");
            BRHooks.ServerInit.Invoke();
        }

        /// <summary>Server accepts connections.</summary>
        public static void ServerReady()
        {
            if (BRServices.ServerReady)
            {
                return;
            }
            BRServices.ServerReady = true;
            BRLog.Info("Server", "Server ready");
            BRHooks.ServerReady.Invoke();
            BRServices.Plugins.NotifyServerReady();
        }

        private static void Record(BRPlayer player, string text, BRChatChannel channel, bool blocked)
        {
            BRServices.Recorder?.Chat(player, text, channel, blocked);
            BRLiveFeed.Instance.PublishChat(new BRChatLine(DateTime.UtcNow, player.SteamId, player.Name, text, channel, blocked));
        }
    }
}
