using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterRusted.Data.Repositories;
using BetterRusted.Json;
using BetterRusted.Moderation;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>Players, bans and mutes.</summary>
    internal static class PlayerEndpoints
    {
        private static readonly Regex ItemName = new Regex("^[a-z0-9._\\-]{1,64}$", RegexOptions.Compiled);
        private const long MaxDurationMinutes = 60L * 24 * 3650;

        public static void Map(ApiRouter router, AdminServices s)
        {
            router.Get("/api/players/online", BRAdminRole.Viewer, async ctx => new JsonObject { ["items"] = await OnlineAsync().ConfigureAwait(false) });

            router.Get("/api/players", BRAdminRole.Viewer, async ctx =>
            {
                var online = await OnlineMapAsync().ConfigureAwait(false);
                if (ctx.Query("online") == "1")
                {
                    var q = ctx.Query("q");
                    var items = online.Values.Where(p => q == null || ((string)p["name"]!).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                         (string)p["steam_id"]! == q || (string)p["address"]! == q)
                        .OrderBy(p => (string)p["name"]!, StringComparer.OrdinalIgnoreCase).Cast<object?>().ToList();
                    return ctx.Paged(items.Skip(ctx.Offset).Take(ctx.PageSize).ToList(), items.Count);
                }
                var (rows, total) = await s.Data.Players.SearchAsync(ctx.Query("q"), ctx.Query("sort") ?? "last_seen_at", ctx.Query("dir") != "asc", ctx.PageSize, ctx.Offset).ConfigureAwait(false);
                foreach (JsonObject row in rows.Cast<JsonObject>())
                {
                    row["online"] = online.ContainsKey(Convert.ToString(row["steam_id"], CultureInfo.InvariantCulture)!);
                }
                return ctx.Paged(rows, total);
            });

            router.Get("/api/players/{id}", BRAdminRole.Viewer, async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var profile = await s.Data.Players.ProfileAsync(steamId).ConfigureAwait(false) ?? new JsonObject { ["steam_id"] = steamId, ["unknown"] = true };
                var online = await OnlineMapAsync().ConfigureAwait(false);
                profile["online"] = online.TryGetValue(steamId.ToString(CultureInfo.InvariantCulture), out var live) ? live : null;
                profile["groups"] = BRServices.Permissions.PlayerGroups(steamId);
                profile["permissions"] = BRServices.Permissions.PlayerPermissions(steamId);
                profile["activeBan"] = SanctionJson(BRServices.Bans.Find(steamId));
                profile["activeMute"] = SanctionJson(BRServices.Mutes.Find(steamId));
                profile["authLevel"] = null;
                if (BRServices.World != null)
                {
                    try
                    {
                        profile["authLevel"] = await AdminServices.Game(() => BRServices.World!.GetAuthLevel(steamId)).ConfigureAwait(false);
                    }
                    catch (ApiException)
                    {
                        // Game busy or detached: the profile is still useful without the vanilla auth level.
                    }
                }
                return profile;
            });

            // Vanilla Rust auth level (users.cfg): 2 owner ("ownerid"), 1 moderator ("moderatorid"), 0 none. Owner role only,
            // because auth level 2 grants every in-game admin command.
            router.Mutate("POST", "/api/players/{id}/authlevel", BRAdminRole.Owner, "player.authlevel", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var level = ctx.Body().GetInt("level", -1);
                if (level < 0 || level > 2)
                {
                    throw ApiException.BadRequest("level must be 0 (none), 1 (moderator) or 2 (owner)");
                }
                var name = ctx.OptionalString("name", 64, "unnamed");
                var world = BRServices.World ?? throw new ApiException(503, "game_unavailable", "No game is attached");
                await AdminServices.Game(() =>
                {
                    world.SetAuthLevel(steamId, name, level);
                    return true;
                }).ConfigureAwait(false);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["level"] = level, ["name"] = name };
                return null;
            });

            router.Mutate("POST", "/api/players/{id}/kick", BRAdminRole.Moderator, "player.kick", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var reason = ctx.OptionalString("reason", 255, "Kicked by an administrator");
                var done = await AdminServices.Game(() =>
                {
                    var p = BRServices.Game.FindPlayer(steamId);
                    if (p == null || !p.IsConnected)
                    {
                        return false;
                    }
                    p.Kick(reason);
                    return true;
                }).ConfigureAwait(false);
                if (!done)
                {
                    throw ApiException.NotFound("Player is not online");
                }
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["reason"] = reason };
                return null;
            });

            router.Mutate("POST", "/api/players/{id}/ban", BRAdminRole.Moderator, "player.ban", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var reason = ctx.RequiredString("reason", 255);
                var expires = Expiry(ctx);
                var id = await s.Data.Bans.CreateAsync(steamId, reason, expires, ctx.User.Username).ConfigureAwait(false);
                BRServices.Bans.Set(new BRSanction(id, steamId, reason, expires));
                await KickIfOnline(steamId, "Banned: " + reason).ConfigureAwait(false);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["reason"] = reason, ["expiresAt"] = expires };
                return new JsonObject { ["id"] = id };
            });

            router.Mutate("POST", "/api/players/{id}/unban", BRAdminRole.Moderator, "player.unban", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var n = await s.Data.Bans.RevokePlayerAsync(steamId, ctx.User.Username).ConfigureAwait(false);
                BRServices.Bans.Remove(steamId);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                return new JsonObject { ["revoked"] = n };
            });

            router.Mutate("POST", "/api/players/{id}/mute", BRAdminRole.Moderator, "player.mute", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var reason = ctx.RequiredString("reason", 255);
                var expires = Expiry(ctx);
                var id = await s.Data.Mutes.CreateAsync(steamId, reason, expires, ctx.User.Username).ConfigureAwait(false);
                BRServices.Mutes.Set(new BRSanction(id, steamId, reason, expires));
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["reason"] = reason, ["expiresAt"] = expires };
                return new JsonObject { ["id"] = id };
            });

            router.Mutate("POST", "/api/players/{id}/unmute", BRAdminRole.Moderator, "player.unmute", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var n = await s.Data.Mutes.RevokePlayerAsync(steamId, ctx.User.Username).ConfigureAwait(false);
                BRServices.Mutes.Remove(steamId);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                return new JsonObject { ["revoked"] = n };
            });

            router.Mutate("POST", "/api/players/{id}/teleport", BRAdminRole.Admin, "player.teleport", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var b = ctx.Body();
                var x = Coordinate(b, "x");
                var y = Coordinate(b, "y");
                var z = Coordinate(b, "z");
                await RequireOnline(steamId, p => p.Teleport(x, y, z)).ConfigureAwait(false);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["x"] = x, ["y"] = y, ["z"] = z };
                return null;
            });

            router.Mutate("POST", "/api/players/{id}/give", BRAdminRole.Admin, "player.give", async ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var item = ctx.RequiredString("item", 64);
                if (!ItemName.IsMatch(item))
                {
                    throw ApiException.BadRequest("Invalid item shortname");
                }
                var amount = ctx.Body().GetInt("amount", 1);
                if (amount < 1 || amount > 100000)
                {
                    throw ApiException.BadRequest("Amount must be 1-100000");
                }
                var ok = false;
                await RequireOnline(steamId, p => ok = p.GiveItem(item, amount)).ConfigureAwait(false);
                if (!ok)
                {
                    throw ApiException.BadRequest("Unknown item '" + item + "'");
                }
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["item"] = item, ["amount"] = amount };
                return null;
            });

            router.Mutate("POST", "/api/players/{id}/groups", BRAdminRole.Admin, "player.group", ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var group = ctx.RequiredString("group", 32);
                var member = ctx.Body().GetBool("member", true);
                BRServices.Permissions.SetPlayerGroup(steamId, group, member);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["group"] = group, ["member"] = member };
                return Task.FromResult<object?>(null);
            });

            router.Mutate("POST", "/api/players/{id}/permissions", BRAdminRole.Admin, "player.permission", ctx =>
            {
                var steamId = ctx.SteamIdRoute();
                var permission = ctx.RequiredString("permission", 96);
                var granted = ctx.Body().GetBool("granted", true);
                BRServices.Permissions.SetPlayerPermission(steamId, permission, granted);
                ctx.AuditTarget = steamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["permission"] = permission, ["granted"] = granted };
                return Task.FromResult<object?>(null);
            });

            MapSanctions(router, s, "bans", s.Data.Bans, BRServices.Bans, "ban");
            MapSanctions(router, s, "mutes", s.Data.Mutes, BRServices.Mutes, "mute");

            router.Get("/api/bans/export", BRAdminRole.Admin, async ctx =>
            {
                var rows = await s.Data.Bans.ExportAsync().ConfigureAwait(false);
                return new JsonObject { ["format"] = "betterrusted.bans.v1", ["exportedAt"] = DateTime.UtcNow, ["bans"] = rows };
            });

            router.Mutate("POST", "/api/bans/import", BRAdminRole.Admin, "ban.import", async ctx =>
            {
                var list = ctx.Body().GetArray("bans") ?? throw ApiException.BadRequest("Body must contain a bans array");
                if (list.Count > 10000)
                {
                    throw ApiException.BadRequest("At most 10000 bans per import");
                }
                int imported = 0, skipped = 0;
                foreach (var item in list)
                {
                    if (!(item is JsonObject o) || !ulong.TryParse(Convert.ToString(o["steam_id"] ?? o["steamId"], CultureInfo.InvariantCulture), out var sid) || sid == 0)
                    {
                        skipped++;
                        continue;
                    }
                    var reason = (o.GetString("reason") ?? "Imported").Trim();
                    if (reason.Length == 0 || reason.Length > 255)
                    {
                        skipped++;
                        continue;
                    }
                    DateTime? expires = null;
                    var e = o.GetString("expires_at") ?? o.GetString("expiresAt");
                    if (e != null)
                    {
                        if (!DateTime.TryParse(e, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
                        {
                            skipped++;
                            continue;
                        }
                        if (parsed <= DateTime.UtcNow)
                        {
                            skipped++;
                            continue;
                        }
                        expires = parsed;
                    }
                    var id = await s.Data.Bans.CreateAsync(sid, reason, expires, ctx.User.Username).ConfigureAwait(false);
                    BRServices.Bans.Set(new BRSanction(id, sid, reason, expires));
                    imported++;
                }
                ctx.AuditTarget = "bans";
                ctx.AuditPayload = new JsonObject { ["imported"] = imported, ["skipped"] = skipped };
                return new JsonObject { ["imported"] = imported, ["skipped"] = skipped };
            });
        }

        private static void MapSanctions(ApiRouter router, AdminServices s, string path, SanctionRepository repo, BRSanctionCache cache, string action)
        {
            router.Get("/api/" + path, BRAdminRole.Viewer, async ctx =>
            {
                var status = ctx.Query("status") ?? "active";
                if (status != "active" && status != "expired" && status != "revoked" && status != "all")
                {
                    throw ApiException.BadRequest("status must be active, expired, revoked or all");
                }
                var (rows, total) = await repo.ListAsync(status, ctx.QuerySteamId("steamId"), ctx.Query("q"), ctx.PageSize, ctx.Offset).ConfigureAwait(false);
                return ctx.Paged(rows, total);
            });

            router.Mutate("PUT", "/api/" + path + "/{id}", BRAdminRole.Moderator, action + ".update", async ctx =>
            {
                var id = ctx.IdRoute();
                var existing = await repo.GetAsync(id).ConfigureAwait(false) ?? throw ApiException.NotFound("No such " + action);
                var reason = ctx.RequiredString("reason", 255);
                DateTime? expires = null;
                var raw = ctx.Body()["expiresAt"];
                if (raw is string e && e.Length > 0)
                {
                    if (!DateTime.TryParse(e, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed))
                    {
                        throw ApiException.BadRequest("Invalid expiresAt");
                    }
                    expires = parsed;
                }
                await repo.UpdateAsync(id, reason, expires).ConfigureAwait(false);
                await s.Data.ReloadSanctionsAsync().ConfigureAwait(false);
                ctx.AuditTarget = existing.SteamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["id"] = id, ["reason"] = reason, ["expiresAt"] = expires };
                return null;
            });

            router.Mutate("POST", "/api/" + path + "/{id}/expire", BRAdminRole.Moderator, action + ".expire", async ctx =>
            {
                var id = ctx.IdRoute();
                var existing = await repo.GetAsync(id).ConfigureAwait(false) ?? throw ApiException.NotFound("No such " + action);
                await repo.ExpireAsync(id).ConfigureAwait(false);
                await s.Data.ReloadSanctionsAsync().ConfigureAwait(false);
                ctx.AuditTarget = existing.SteamId.ToString(CultureInfo.InvariantCulture);
                ctx.AuditPayload = new JsonObject { ["id"] = id };
                return null;
            });
        }

        private static DateTime? Expiry(ApiContext ctx)
        {
            var minutes = ctx.Body().GetLong("durationMinutes", 0);
            if (minutes < 0 || minutes > MaxDurationMinutes)
            {
                throw ApiException.BadRequest("durationMinutes must be 0 (permanent) to " + MaxDurationMinutes);
            }
            return minutes == 0 ? (DateTime?)null : DateTime.UtcNow.AddMinutes(minutes);
        }

        private static float Coordinate(JsonObject body, string name)
        {
            if (!body.ContainsKey(name))
            {
                throw ApiException.BadRequest(name + " is required");
            }
            var v = body.GetDouble(name, double.NaN);
            if (double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 10000)
            {
                throw ApiException.BadRequest(name + " must be a number between -10000 and 10000");
            }
            return (float)v;
        }

        private static async Task RequireOnline(ulong steamId, Action<BetterRusted.Game.BRPlayer> action)
        {
            var found = await AdminServices.Game(() =>
            {
                var p = BRServices.Game.FindPlayer(steamId);
                if (p == null || !p.IsConnected)
                {
                    return false;
                }
                action(p);
                return true;
            }).ConfigureAwait(false);
            if (!found)
            {
                throw ApiException.NotFound("Player is not online");
            }
        }

        private static async Task KickIfOnline(ulong steamId, string reason)
        {
            if (!BRServices.GameAttached)
            {
                return;
            }
            await AdminServices.Game(() =>
            {
                var p = BRServices.Game.FindPlayer(steamId);
                if (p != null && p.IsConnected)
                {
                    p.Kick(reason);
                }
                return true;
            }).ConfigureAwait(false);
        }

        private static async Task<List<object?>> OnlineAsync()
        {
            if (!BRServices.GameAttached)
            {
                return new List<object?>();
            }
            return await AdminServices.Game(() => BRServices.Game.OnlinePlayers.Select(p => (object?)new JsonObject
            {
                ["steam_id"] = p.SteamId.ToString(CultureInfo.InvariantCulture),
                ["name"] = p.Name,
                ["address"] = p.Address,
                ["connected_at"] = p.ConnectedAtUtc,
                ["online"] = true
            }).ToList()).ConfigureAwait(false);
        }

        private static async Task<Dictionary<string, JsonObject>> OnlineMapAsync()
        {
            var map = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            foreach (JsonObject p in (await OnlineAsync().ConfigureAwait(false)).Cast<JsonObject>())
            {
                map[(string)p["steam_id"]!] = p;
            }
            return map;
        }

        private static JsonObject? SanctionJson(BRSanction? s) => s == null ? null : new JsonObject
        {
            ["id"] = s.Id,
            ["reason"] = s.Reason,
            ["expiresAt"] = s.ExpiresAtUtc
        };
    }
}
