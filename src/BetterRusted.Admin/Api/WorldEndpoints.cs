using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Game;
using BetterRusted.Json;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>Live map and player inventories.</summary>
    internal static class WorldEndpoints
    {
        private static readonly object Gate = new object();
        private static string? _mapDataUrl;
        private static int _mapWidth;
        private static int _mapHeight;

        private static IGameWorld World => BRServices.World ?? throw new ApiException(503, "game_unavailable", "No game is attached");

        public static void Map(ApiRouter router)
        {
            // The map image is rendered once per server run (it only changes with a new map) and kept in memory.
            router.Get("/api/map", BRAdminRole.Viewer, async ctx =>
            {
                var world = World;
                string? url;
                lock (Gate)
                {
                    url = _mapDataUrl;
                }
                if (url == null)
                {
                    var (bytes, w, h) = await AdminServices.Game(() =>
                    {
                        var b = world.RenderMapImage(out var width, out var height);
                        return (b, width, height);
                    }).ConfigureAwait(false);
                    if (bytes == null || bytes.Length == 0)
                    {
                        throw new ApiException(503, "map_unavailable", "The map could not be rendered");
                    }
                    url = "data:image/jpeg;base64," + Convert.ToBase64String(bytes);
                    lock (Gate)
                    {
                        _mapDataUrl = url;
                        _mapWidth = w;
                        _mapHeight = h;
                    }
                }
                var size = await AdminServices.Game(() => world.WorldSize).ConfigureAwait(false);
                return new JsonObject { ["worldSize"] = size, ["image"] = url, ["width"] = _mapWidth, ["height"] = _mapHeight };
            });

            router.Get("/api/map/state", BRAdminRole.Viewer, async ctx =>
            {
                var world = World;
                var (players, markers, monuments) = await AdminServices.Game(() => (world.PlayerPositions(), world.MapMarkers(), world.Monuments())).ConfigureAwait(false);
                return new JsonObject
                {
                    ["players"] = players.Select(p => (object?)new JsonObject
                    {
                        ["steamId"] = p.SteamId.ToString(CultureInfo.InvariantCulture),
                        ["name"] = p.Name,
                        ["x"] = Math.Round(p.X, 1),
                        ["z"] = Math.Round(p.Z, 1),
                        ["yaw"] = Math.Round(p.Yaw),
                        ["dead"] = p.Dead
                    }).ToList(),
                    ["markers"] = markers.Select(m => (object?)new JsonObject
                    {
                        ["x"] = m.X,
                        ["z"] = m.Z,
                        ["radius"] = m.Radius,
                        ["color"] = "#" + m.Rgb.ToString("x6", CultureInfo.InvariantCulture),
                        ["alpha"] = m.Alpha
                    }).ToList(),
                    ["monuments"] = monuments.Select(m => (object?)new JsonObject
                    {
                        ["name"] = string.IsNullOrEmpty(m.Display) ? m.Name : m.Display,
                        ["x"] = m.X,
                        ["z"] = m.Z,
                        ["radius"] = m.Radius
                    }).ToList()
                };
            });

            router.Get("/api/players/{id}/inventory", BRAdminRole.Moderator, async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var world = World;
                var containers = await AdminServices.Game(() => new[] { BRItemContainer.Main, BRItemContainer.Belt, BRItemContainer.Wear }
                    .Select(c => (c, items: world.GetPlayerItems(steamId, c))).ToList()).ConfigureAwait(false);
                if (containers.All(c => c.items == null))
                {
                    return new JsonObject { ["present"] = false };
                }
                var o = new JsonObject { ["present"] = true };
                foreach (var (c, items) in containers)
                {
                    o[c.ToString().ToLowerInvariant()] = (items ?? Array.Empty<BRContainerItem>()).Select(i => (object?)new JsonObject
                    {
                        ["slot"] = i.Slot,
                        ["item"] = i.Shortname,
                        ["amount"] = i.Amount,
                        ["maxStack"] = i.MaxStack,
                        ["skin"] = i.Skin.ToString(CultureInfo.InvariantCulture)
                    }).ToList();
                }
                return o;
            });

            router.Mutate("POST", "/api/players/{id}/inventory/give", BRAdminRole.Admin, "player.inventory.give", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var item = ctx.RequiredString("item", 64);
                var amount = ctx.Body().GetInt("amount", 1);
                var container = ParseContainer(ctx.OptionalString("container", 8, "main"));
                if (amount < 1 || amount > 1_000_000)
                {
                    throw ApiException.BadRequest("amount must be 1 to 1000000");
                }
                var world = World;
                var fitted = await AdminServices.Game(() => world.GiveItem(steamId, item, amount, 0, container)).ConfigureAwait(false);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["item"] = item, ["amount"] = amount, ["container"] = container.ToString() };
                return new JsonObject { ["fitted"] = fitted };
            });

            router.Mutate("POST", "/api/players/{id}/inventory/set", BRAdminRole.Admin, "player.inventory.set", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var body = ctx.Body();
                var slot = body.GetInt("slot", -1);
                var amount = body.GetInt("amount", -1);
                var container = ParseContainer(ctx.OptionalString("container", 8, "main"));
                if (slot < 0 || amount < 0)
                {
                    throw ApiException.BadRequest("slot and amount (0 removes) are required");
                }
                var world = World;
                await AdminServices.Game(() =>
                {
                    world.SetPlayerItemAmount(steamId, container, slot, amount);
                    return true;
                }).ConfigureAwait(false);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["container"] = container.ToString(), ["slot"] = slot, ["amount"] = amount };
                return null;
            });
        }

        private static BRItemContainer ParseContainer(string s) => s.ToLowerInvariant() switch
        {
            "main" => BRItemContainer.Main,
            "belt" => BRItemContainer.Belt,
            "wear" => BRItemContainer.Wear,
            _ => throw ApiException.BadRequest("container must be main, belt or wear")
        };
    }
}
