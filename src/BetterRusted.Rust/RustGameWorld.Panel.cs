using System;
using System.Collections.Generic;
using System.Linq;
using BetterRusted.Game;
using BetterRusted.Threading;
using UnityEngine;

namespace BetterRusted.Rust
{
    /// <summary>World data for the admin panel: live map and player inventories.</summary>
    public sealed partial class RustGameServer
    {
        private static readonly Dictionary<ulong, BRMapMarkerInfo> Markers = new Dictionary<ulong, BRMapMarkerInfo>();

        /// <inheritdoc />
        public int WorldSize => (int)World.Size;

        /// <inheritdoc />
        public byte[]? RenderMapImage(out int width, out int height)
        {
            MainThread.Assert("RenderMapImage");
            // Verified: public static byte[] MapImageRenderer.Render(out int, out int, out Color, float scale, bool lossy, bool transparent, int oceanMargin).
            // oceanMargin 0 makes the image cover exactly the world square; scale 0.5 gives 1 px per 2 m.
            return MapImageRenderer.Render(out width, out height, out _, 0.5f, true, false, 0);
        }

        /// <inheritdoc />
        public IReadOnlyList<BRMapMarkerInfo> MapMarkers()
        {
            MainThread.Assert("MapMarkers");
            foreach (var gone in Markers.Keys.Where(id => Find(id) == null).ToList())
            {
                Markers.Remove(gone);
            }
            return Markers.Values.Select(m => new BRMapMarkerInfo { NetId = m.NetId, X = m.X, Z = m.Z, Radius = m.Radius, Rgb = m.Rgb, Alpha = m.Alpha }).ToList();
        }

        /// <inheritdoc />
        public IReadOnlyList<BRMapPlayer> PlayerPositions()
        {
            MainThread.Assert("PlayerPositions");
            var list = new List<BRMapPlayer>(BasePlayer.activePlayerList.Count);
            foreach (var p in BasePlayer.activePlayerList)
            {
                if (p == null)
                {
                    continue;
                }
                var pos = p.transform.position;
                list.Add(new BRMapPlayer
                {
                    SteamId = p.userID,
                    Name = p.displayName ?? string.Empty,
                    X = pos.x,
                    Z = pos.z,
                    Yaw = p.eyes != null ? p.eyes.rotation.eulerAngles.y : 0f,
                    Dead = p.IsDead()
                });
            }
            return list;
        }

        /// <inheritdoc />
        public IReadOnlyList<BRContainerItem>? GetPlayerItems(ulong steamId, BRItemContainer container)
        {
            MainThread.Assert("GetPlayerItems");
            var c = PlayerContainer(steamId, container);
            if (c == null)
            {
                return null;
            }
            return c.itemList.Select(item => new BRContainerItem
            {
                Slot = item.position,
                Shortname = item.info.shortname,
                Amount = item.amount,
                Category = item.info.category.ToString(),
                MaxStack = item.MaxStackable(),
                Skin = item.skin
            }).OrderBy(i => i.Slot).ToList();
        }

        /// <inheritdoc />
        public void SetPlayerItemAmount(ulong steamId, BRItemContainer container, int slot, int amount)
        {
            MainThread.Assert("SetPlayerItemAmount");
            var c = PlayerContainer(steamId, container) ?? throw new InvalidOperationException("Player " + steamId + " is not on the server");
            var item = c.GetSlot(slot) ?? throw new ArgumentException("Slot " + slot + " is empty");
            if (amount <= 0)
            {
                item.RemoveFromContainer();
                item.Remove();
            }
            else
            {
                item.amount = Math.Min(amount, Math.Max(1, item.MaxStackable()));
                item.MarkDirty();
            }
            ItemManager.DoRemoves();
        }

        private static ItemContainer? PlayerContainer(ulong steamId, BRItemContainer container)
        {
            var p = BasePlayer.FindByID(steamId) ?? BasePlayer.FindSleeping(steamId);
            if (p == null || p.inventory == null)
            {
                return null;
            }
            return container switch
            {
                BRItemContainer.Belt => p.inventory.containerBelt,
                BRItemContainer.Wear => p.inventory.containerWear,
                _ => p.inventory.containerMain
            };
        }
    }
}
