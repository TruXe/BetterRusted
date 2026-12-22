using System;
using System.Collections.Generic;
using System.Diagnostics;
using BetterRusted.Game;
using BetterRusted.Threading;
using UnityEngine;

namespace BetterRusted.Rust
{
    /// <summary>
    /// <see cref="IGameServer"/> on top of the RustDedicated API. Every member runs on the main thread.
    /// UNVERIFIED: BasePlayer.ChatMessage, BasePlayer.Kick, BasePlayer.Teleport(Vector3), BasePlayer.GiveItem(Item),
    /// ItemManager.FindItemDefinition, ItemManager.Create, ConsoleSystem.Run(ConsoleSystem.Option.Server, string),
    /// BaseNetworkable.serverEntities, BasePlayer.activePlayerList, ConVar.Server.hostname/level/maxplayers.
    /// </summary>
    public sealed partial class RustGameServer : IGameServer
    {
        private static readonly Process Self = Process.GetCurrentProcess();

        /// <summary>Frames per second measured by the driver.</summary>
        internal static double Fps { get; set; }

        /// <inheritdoc />
        public IReadOnlyList<BRPlayer> OnlinePlayers
        {
            get
            {
                MainThread.Assert("OnlinePlayers");
                return BRGameObjects.Connected();
            }
        }

        /// <inheritdoc />
        public BRPlayer? FindPlayer(ulong steamId)
        {
            MainThread.Assert("FindPlayer");
            var p = BRGameObjects.TryGetPlayer(steamId);
            return p != null && p.IsConnected ? p : null;
        }

        /// <inheritdoc />
        public void SendChat(BRPlayer player, string message)
        {
            MainThread.Assert("SendChat");
            Native(player)?.ChatMessage(message);
        }

        /// <inheritdoc />
        public void Broadcast(string message)
        {
            MainThread.Assert("Broadcast");
            foreach (var bp in BasePlayer.activePlayerList)
            {
                bp.ChatMessage(message);
            }
        }

        /// <inheritdoc />
        public void Kick(BRPlayer player, string reason)
        {
            MainThread.Assert("Kick");
            Native(player)?.Kick(reason);
        }

        /// <inheritdoc />
        public void Teleport(BRPlayer player, float x, float y, float z)
        {
            MainThread.Assert("Teleport");
            var bp = Native(player) ?? throw new InvalidOperationException("Player is not connected");
            bp.Teleport(new Vector3(x, y, z));
        }

        /// <inheritdoc />
        public bool GiveItem(BRPlayer player, string shortname, int amount)
        {
            MainThread.Assert("GiveItem");
            var bp = Native(player);
            if (bp == null || amount < 1)
            {
                return false;
            }
            var def = ItemManager.FindItemDefinition(shortname);
            if (def == null)
            {
                return false;
            }
            var item = ItemManager.Create(def, amount);
            if (item == null)
            {
                return false;
            }
            bp.GiveItem(item);
            return true;
        }

        /// <inheritdoc />
        public string RunConsoleCommand(string commandLine)
        {
            MainThread.Assert("RunConsoleCommand");
            return ConsoleSystem.Run(ConsoleSystem.Option.Server, commandLine) ?? string.Empty;
        }

        /// <inheritdoc />
        public BRServerStats GetStats()
        {
            MainThread.Assert("GetStats");
            Self.Refresh();
            return new BRServerStats
            {
                Fps = Fps,
                Entities = BaseNetworkable.serverEntities.Count,
                Players = BasePlayer.activePlayerList.Count,
                MaxPlayers = ConVar.Server.maxplayers,
                UptimeSeconds = Time.realtimeSinceStartup,
                ManagedMemoryBytes = GC.GetTotalMemory(false),
                ProcessMemoryBytes = Self.WorkingSet64,
                Hostname = ConVar.Server.hostname ?? string.Empty,
                Map = ConVar.Server.level ?? string.Empty
            };
        }

        private static BasePlayer? Native(BRPlayer player)
        {
            var bp = player.Handle as BasePlayer;
            return bp != null && player.IsConnected ? bp : null;
        }
    }
}
