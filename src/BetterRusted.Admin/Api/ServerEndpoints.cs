using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Admin.Live;
using BetterRusted.Commands;
using BetterRusted.Config;
using BetterRusted.Hooks;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Permissions;
using BetterRusted.Plugins;
using BetterRusted.Storage;
using BetterRusted.Threading;

namespace BetterRusted.Admin.Api
{
    /// <summary>Dashboard, permissions, plugins, console, chat, audit and settings.</summary>
    internal static class ServerEndpoints
    {
        public static void Map(ApiRouter router, AdminServices s)
        {
            MapDashboard(router, s);
            MapPermissions(router, s);
            MapPlugins(router, s);
            MapConsoleAndChat(router, s);
            MapSettings(router, s);
            ProfilerEndpoints.Map(router);
            WorldEndpoints.Map(router);
            RegistryEndpoints.Map(router);
            WipeEndpoints.Map(router);
            BRServices.Timers.Every(BRFrameworkOwner.Instance, 15, WipeScheduler.Tick);
        }

        private static void MapDashboard(ApiRouter router, AdminServices s)
        {
            router.Get("/api/dashboard", BRAdminRole.Viewer, async ctx =>
            {
                JsonObject? stats = null;
                if (BRServices.GameAttached)
                {
                    try
                    {
                        var st = await AdminServices.Game(() => BRServices.Game.GetStats()).ConfigureAwait(false);
                        stats = new JsonObject
                        {
                            ["hostname"] = st.Hostname,
                            ["map"] = st.Map,
                            ["fps"] = Math.Round(st.Fps, 1),
                            ["entities"] = st.Entities,
                            ["players"] = st.Players,
                            ["maxPlayers"] = st.MaxPlayers,
                            ["uptimeSeconds"] = (long)st.UptimeSeconds,
                            ["managedMemoryMb"] = st.ManagedMemoryBytes / (1024 * 1024),
                            ["processMemoryMb"] = st.ProcessMemoryBytes / (1024 * 1024)
                        };
                    }
                    catch (ApiException)
                    {
                        stats = null;
                    }
                }
                var plugins = await AdminServices.Main(() => BRServices.Plugins.All()).ConfigureAwait(false);
                var since = DateTime.UtcNow.AddHours(-6);
                List<object?> history;
                List<object?> errors;
                try
                {
                    history = await s.Data.History.MetricsAsync(since, 120).ConfigureAwait(false);
                    errors = await s.Data.History.RecentErrorsAsync(10).ConfigureAwait(false);
                }
                catch (Data.Infrastructure.BRDataUnavailableException)
                {
                    history = s.Metrics.History();
                    errors = new List<object?>();
                }
                return new JsonObject
                {
                    ["server"] = stats,
                    ["frameworkUptimeSeconds"] = (long)(DateTime.UtcNow - BRServices.StartedAtUtc).TotalSeconds,
                    ["serverReady"] = BRServices.ServerReady,
                    ["plugins"] = new JsonObject
                    {
                        ["total"] = plugins.Count,
                        ["loaded"] = plugins.Count(p => p.State == BRPluginState.Loaded),
                        ["failed"] = plugins.Count(p => p.State == BRPluginState.CompileError || p.State == BRPluginState.LoadError)
                    },
                    ["database"] = new JsonObject
                    {
                        ["state"] = s.Data.Database.State.ToString(),
                        ["queuePending"] = s.Data.QueuePending,
                        ["queueDropped"] = s.Data.QueueDropped
                    },
                    ["mainThread"] = new JsonObject { ["pending"] = MainThread.PendingCount, ["failed"] = MainThread.FailedCount },
                    ["defaultPasswordActive"] = await s.Data.Admins.DefaultAdminPendingAsync().ConfigureAwait(false),
                    ["history"] = history,
                    ["recentErrors"] = errors,
                    ["liveStreams"] = s.Sse.ClientCount
                };
            });

            router.Get("/api/audit", BRAdminRole.Admin, async ctx =>
            {
                var (rows, total) = await s.Data.History.AuditListAsync(ctx.Query("user"), ctx.Query("action"), ctx.Query("q"),
                    ctx.QueryTime("from"), ctx.QueryTime("to"), ctx.PageSize, ctx.Offset).ConfigureAwait(false);
                return ctx.Paged(rows, total);
            });
        }

        private static void MapPermissions(ApiRouter router, AdminServices s)
        {
            router.Get("/api/groups", BRAdminRole.Viewer, ctx =>
            {
                var perms = BRServices.Permissions;
                var items = perms.Groups().Select(g => (object?)new JsonObject
                {
                    ["name"] = g.Name,
                    ["title"] = g.Title,
                    ["rank"] = g.Rank,
                    ["parent"] = g.Parent,
                    ["chatPrefix"] = g.ChatPrefix,
                    ["chatColor"] = g.ChatColor,
                    ["permissions"] = perms.GroupPermissions(g.Name),
                    ["effective"] = perms.EffectiveGroupPermissions(g.Name),
                    ["members"] = perms.GroupMembers(g.Name).Count,
                    ["builtIn"] = g.Name == BRPermissionService.DefaultGroup || g.Name == BRPermissionService.AdminGroup
                }).ToList();
                return Task.FromResult<object?>(new JsonObject { ["items"] = items });
            });

            router.Get("/api/groups/{name}/members", BRAdminRole.Viewer, ctx =>
                Task.FromResult<object?>(new JsonObject { ["items"] = BRServices.Permissions.GroupMembers(ctx.Route("name")).Select(x => (object?)x.ToString()).ToList() }));

            router.Get("/api/permissions", BRAdminRole.Viewer, ctx =>
            {
                var items = BRServices.Permissions.RegisteredPermissions().OrderBy(kv => kv.Key)
                    .Select(kv => (object?)new JsonObject { ["name"] = kv.Key, ["plugin"] = kv.Value }).ToList();
                return Task.FromResult<object?>(new JsonObject { ["items"] = items });
            });

            router.Mutate("POST", "/api/groups", BRAdminRole.Admin, "group.create", ctx =>
            {
                var name = ctx.RequiredString("name", 32).ToLowerInvariant();
                if (BRServices.Permissions.Groups().Any(g => g.Name == name))
                {
                    throw new ApiException(409, "conflict", "Group exists");
                }
                SaveGroup(ctx, name);
                return Task.FromResult<object?>(null);
            });

            router.Mutate("PUT", "/api/groups/{name}", BRAdminRole.Admin, "group.update", ctx =>
            {
                var name = ctx.Route("name");
                if (BRServices.Permissions.Groups().All(g => g.Name != name))
                {
                    throw ApiException.NotFound("No such group");
                }
                SaveGroup(ctx, name);
                return Task.FromResult<object?>(null);
            });

            router.Mutate("DELETE", "/api/groups/{name}", BRAdminRole.Admin, "group.delete", ctx =>
            {
                var name = ctx.Route("name");
                BRServices.Permissions.DeleteGroup(name);
                ctx.AuditTarget = name;
                return Task.FromResult<object?>(null);
            });

            router.Mutate("POST", "/api/groups/{name}/permissions", BRAdminRole.Admin, "group.permission", ctx =>
            {
                var name = ctx.Route("name");
                var permission = ctx.RequiredString("permission", 96);
                var granted = ctx.Body().GetBool("granted", true);
                BRServices.Permissions.SetGroupPermission(name, permission, granted);
                ctx.AuditTarget = name;
                ctx.AuditPayload = new JsonObject { ["permission"] = permission, ["granted"] = granted };
                return Task.FromResult<object?>(null);
            });
        }

        private static void SaveGroup(ApiContext ctx, string name)
        {
            var title = ctx.OptionalString("title", 64, name);
            var rank = ctx.Body().GetInt("rank", 0);
            var parent = ctx.OptionalString("parent", 32);
            var chatPrefix = ctx.OptionalString("chatPrefix", 32).Trim();
            var chatColor = ctx.OptionalString("chatColor", 7).Trim();
            if (!BRGroup.IsValidColor(chatColor))
            {
                throw ApiException.BadRequest("chatColor must be #RGB or #RRGGBB");
            }
            BRServices.Permissions.SaveGroup(new BRGroup(name, title.Length == 0 ? name : title, rank, parent.Length == 0 ? null : parent,
                chatPrefix, chatColor));
            ctx.AuditTarget = name;
            ctx.AuditPayload = new JsonObject
            {
                ["title"] = title, ["rank"] = rank, ["parent"] = parent, ["chatPrefix"] = chatPrefix, ["chatColor"] = chatColor
            };
        }

        private static void MapPlugins(ApiRouter router, AdminServices s)
        {
            router.Get("/api/plugins", BRAdminRole.Viewer, async ctx =>
            {
                var (plugins, subs, commands) = await AdminServices.Main(() =>
                    (BRServices.Plugins.All(), BRHooks.AllSubscriptions(), BRServices.Commands.List())).ConfigureAwait(false);
                var items = plugins.Select(p => (object?)new JsonObject
                {
                    ["name"] = p.Name,
                    ["kind"] = p.Kind == BRPluginKind.CSharp ? "csharp" : p.Kind == BRPluginKind.Oxide ? "oxide" : "native",
                    ["version"] = p.Version,
                    ["author"] = p.Author,
                    ["description"] = p.Description,
                    ["state"] = p.State.ToString(),
                    ["lastError"] = p.LastError,
                    ["loadedAt"] = p.LoadedAtUtc,
                    ["loadCount"] = p.LoadCount,
                    ["file"] = Path.GetFileName(p.FilePath),
                    ["dependencies"] = p.Dependencies,
                    ["commands"] = commands.Where(c => c.Owner.Name == p.Name).Select(c => (object?)((c.IsChat ? "/" : "") + c.Name)).ToList(),
                    ["hooks"] = subs.Where(h => h.Plugin == p.Name).Select(h => (object?)new JsonObject
                    {
                        ["hook"] = h.Hook,
                        ["priority"] = h.Priority,
                        ["calls"] = h.Stats.Calls,
                        ["avgMs"] = Math.Round(h.Stats.AverageMs, 4),
                        ["maxMs"] = Math.Round(h.Stats.MaxMs, 3),
                        ["totalMs"] = Math.Round(h.Stats.TotalMs, 2),
                        ["failures"] = h.Stats.Failures,
                        ["suspended"] = h.Stats.Suspended
                    }).ToList()
                }).ToList();
                return new JsonObject { ["items"] = items };
            });

            foreach (var action in new[] { "load", "unload", "reload" })
            {
                var a = action;
                router.Mutate("POST", "/api/plugins/{name}/" + a, BRAdminRole.Admin, "plugin." + a, async ctx =>
                {
                    var name = ctx.Route("name");
                    await AdminServices.Main(() =>
                    {
                        var info = BRServices.Plugins.Find(name) ?? throw ApiException.NotFound("No such plugin");
                        if (a == "unload")
                        {
                            BRServices.Plugins.Unload(info.Name);
                        }
                        else
                        {
                            BRServices.Plugins.Load(info.Name);
                        }
                        return true;
                    }).ConfigureAwait(false);
                    ctx.AuditTarget = name;
                    return null;
                });
            }

            router.Get("/api/plugins/{name}/config", BRAdminRole.Admin, ctx =>
            {
                var name = ctx.Route("name");
                var cfg = ConfigFor(name);
                var text = File.Exists(cfg.FilePath) ? File.ReadAllText(cfg.FilePath, Encoding.UTF8) : "{}";
                var result = new JsonObject { ["exists"] = File.Exists(cfg.FilePath), ["text"] = text, ["path"] = cfg.FilePath };
                var schemaPath = SchemaFor(name, cfg.FilePath);
                if (schemaPath != null)
                {
                    try
                    {
                        result["schema"] = BRJson.ParseObject(File.ReadAllText(schemaPath, Encoding.UTF8));
                    }
                    catch (JsonParseException ex)
                    {
                        result["schemaError"] = Path.GetFileName(schemaPath) + ": " + ex.Message;
                    }
                }
                return Task.FromResult<object?>(result);
            });

            router.Mutate("PUT", "/api/plugins/{name}/config", BRAdminRole.Admin, "plugin.config", ctx =>
            {
                var name = ctx.Route("name");
                var cfg = ConfigFor(name);
                var text = ctx.Body().GetString("text") ?? throw ApiException.BadRequest("text is required");
                if (text.Length > 1024 * 1024)
                {
                    throw ApiException.BadRequest("Config is larger than 1 MiB");
                }
                try
                {
                    BRJson.ParseObject(text);
                }
                catch (JsonParseException ex)
                {
                    throw ApiException.BadRequest("Invalid JSON: " + ex.Message);
                }
                var tmp = cfg.FilePath + ".tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(cfg.FilePath)!);
                File.WriteAllText(tmp, text, new UTF8Encoding(false));
                if (File.Exists(cfg.FilePath))
                {
                    File.Replace(tmp, cfg.FilePath, null);
                }
                else
                {
                    File.Move(tmp, cfg.FilePath);
                }
                ctx.AuditTarget = name;
                ctx.AuditPayload = new JsonObject { ["bytes"] = Encoding.UTF8.GetByteCount(text) };
                return Task.FromResult<object?>(new JsonObject { ["ok"] = true, ["reloadRequired"] = true });
            });
        }

        private static BRPluginConfig ConfigFor(string name)
        {
            var info = BRServices.Plugins.Find(name) ?? throw ApiException.NotFound("No such plugin");
            var dir = info.Kind == BRPluginKind.Oxide ? Path.Combine(BRServices.Paths.Root, "oxide", "config") : BRServices.Paths.PluginConfigDir;
            return new BRPluginConfig(dir, info.Name);
        }

        /// <summary>
        /// Optional JSON schema for the settings form: &lt;Plugin&gt;.schema.json next to the config file or next to the plugin file.
        /// Without one the panel builds the form from the current values.
        /// </summary>
        private static string? SchemaFor(string name, string configPath)
        {
            var info = BRServices.Plugins.Find(name);
            var candidates = new List<string> { Path.Combine(Path.GetDirectoryName(configPath) ?? ".", (info?.Name ?? name) + ".schema.json") };
            if (info != null)
            {
                candidates.Add(Path.Combine(Path.GetDirectoryName(info.FilePath) ?? ".", info.Name + ".schema.json"));
            }
            return candidates.FirstOrDefault(File.Exists);
        }

        private static void MapConsoleAndChat(ApiRouter router, AdminServices s)
        {
            router.Mutate("POST", "/api/console", BRAdminRole.Admin, "console.execute", async ctx =>
            {
                var command = ctx.RequiredString("command", 1000);
                var output = await AdminServices.Main(() =>
                {
                    var parts = BRCommandRegistry.Tokenize(command);
                    var sb = new StringBuilder();
                    if (parts.Count > 0 && BRServices.Commands.TryDispatchConsole(parts[0], parts.Skip(1).ToArray(), null, BRCommandSource.AdminPanel, t => sb.AppendLine(t)))
                    {
                        return sb.ToString();
                    }
                    if (!BRServices.GameAttached)
                    {
                        throw new ApiException(503, "game_unavailable", "Game layer is not attached; only framework console commands are available");
                    }
                    return BRServices.Game.RunConsoleCommand(command);
                }).ConfigureAwait(false);
                BRLog.Info("AdminConsole", ctx.User.Username + " ran: " + command);
                ctx.AuditTarget = command.Length > 190 ? command.Substring(0, 190) : command;
                return new JsonObject { ["output"] = output };
            });

            router.Get("/api/console/history", BRAdminRole.Viewer, async ctx =>
            {
                var (rows, total) = await s.Data.History.ConsoleAsync(ctx.Query("q"), ctx.Query("level"), ctx.QueryTime("from"), ctx.QueryTime("to"), ctx.PageSize, ctx.Offset).ConfigureAwait(false);
                return ctx.Paged(rows, total);
            });

            router.Get("/api/chat", BRAdminRole.Viewer, async ctx =>
            {
                var (rows, total) = await s.Data.History.ChatAsync(ctx.Query("q"), ctx.QuerySteamId("steamId"), ctx.QueryTime("from"), ctx.QueryTime("to"), ctx.PageSize, ctx.Offset).ConfigureAwait(false);
                return ctx.Paged(rows, total);
            });

            router.Get("/api/stream/console", BRAdminRole.Viewer, ctx =>
                Task.FromResult<object?>(s.Sse.Open(SseHub.Kind.Console, ctx.Session!.Id, ctx.Request.Cookie(AdminAuth.CookieName)!)));

            router.Get("/api/stream/chat", BRAdminRole.Viewer, ctx =>
                Task.FromResult<object?>(s.Sse.Open(SseHub.Kind.Chat, ctx.Session!.Id, ctx.Request.Cookie(AdminAuth.CookieName)!)));
        }

        private static void MapSettings(ApiRouter router, AdminServices s)
        {
            router.Get("/api/settings", BRAdminRole.Admin, ctx =>
            {
                var current = BRServices.Config;
                return Task.FromResult<object?>(new JsonObject
                {
                    ["config"] = current.ToPublicJson(),
                    ["restartRequired"] = RestartRequired(s.StartupConfig, current),
                    ["restartKeys"] = new List<object?> { "admin.enabled", "admin.bind", "admin.port", "admin.tls", "mysql" },
                    ["database"] = new JsonObject
                    {
                        ["state"] = s.Data.Database.State.ToString(),
                        ["endpoint"] = s.Data.Database.Endpoint,
                        ["lastError"] = s.Data.Database.LastError
                    },
                    ["paths"] = new JsonObject
                    {
                        ["root"] = BRServices.Paths.Root,
                        ["plugins"] = BRServices.Paths.Plugins,
                        ["native"] = BRServices.Paths.Native,
                        ["logs"] = BRServices.Paths.Logs
                    }
                });
            });

            router.Mutate("PUT", "/api/settings", BRAdminRole.Owner, "settings.update", ctx =>
            {
                var body = ctx.Body();
                var current = BRServices.Config;
                var next = current.Clone();
                var admin = body.GetObject("admin");
                if (admin != null)
                {
                    next.AdminEnabled = admin.GetBool("enabled", next.AdminEnabled);
                    next.AdminBind = admin.GetString("bind", next.AdminBind) ?? next.AdminBind;
                    next.AdminPort = admin.GetInt("port", next.AdminPort);
                    var tls = admin.GetObject("tls");
                    if (tls != null)
                    {
                        next.AdminTlsPfxPath = tls.GetString("pfxPath", next.AdminTlsPfxPath) ?? next.AdminTlsPfxPath;
                        var pfxPassword = tls.GetString("pfxPassword");
                        if (!string.IsNullOrEmpty(pfxPassword))
                        {
                            next.AdminTlsPfxPassword = pfxPassword!;
                        }
                    }
                }
                var mysql = body.GetObject("mysql");
                if (mysql != null)
                {
                    next.MySqlHost = mysql.GetString("host", next.MySqlHost) ?? next.MySqlHost;
                    next.MySqlPort = mysql.GetInt("port", next.MySqlPort);
                    next.MySqlDatabase = mysql.GetString("database", next.MySqlDatabase) ?? next.MySqlDatabase;
                    next.MySqlUser = mysql.GetString("user", next.MySqlUser) ?? next.MySqlUser;
                    next.MySqlMaxPoolSize = mysql.GetInt("maxPoolSize", next.MySqlMaxPoolSize);
                    var pw = mysql.GetString("password");
                    if (!string.IsNullOrEmpty(pw))
                    {
                        next.MySqlPassword = pw!;
                    }
                }
                if (body.GetString("logLevel") is string lvl)
                {
                    if (!Enum.TryParse(lvl, true, out BRLogLevel parsed))
                    {
                        throw ApiException.BadRequest("Unknown log level");
                    }
                    next.LogLevel = parsed;
                }
                next.FrameBudgetMs = body.GetDouble("frameBudgetMs", next.FrameBudgetMs);
                next.MetricsIntervalSeconds = body.GetInt("metricsIntervalSeconds", next.MetricsIntervalSeconds);
                next.HistoryRetentionDays = body.GetInt("historyRetentionDays", next.HistoryRetentionDays);
                next.Validate();
                next.Save(BRServices.Paths.ConfigFile);
                BRServices.Config = next;
                BRLog.MinimumLevel = next.LogLevel;
                MainThread.SetBudget(next.FrameBudgetMs);
                s.Metrics.SetInterval(next.MetricsIntervalSeconds);
                ctx.AuditTarget = "betterrusted.json";
                ctx.AuditPayload = next.ToPublicJson();
                return Task.FromResult<object?>(new JsonObject { ["restartRequired"] = RestartRequired(s.StartupConfig, next) });
            });
        }

        private static bool RestartRequired(FrameworkConfig running, FrameworkConfig saved) =>
            running.AdminEnabled != saved.AdminEnabled || running.AdminBind != saved.AdminBind || running.AdminPort != saved.AdminPort ||
            running.AdminTlsPfxPath != saved.AdminTlsPfxPath || running.AdminTlsPfxPassword != saved.AdminTlsPfxPassword ||
            running.MySqlHost != saved.MySqlHost || running.MySqlPort != saved.MySqlPort || running.MySqlDatabase != saved.MySqlDatabase ||
            running.MySqlUser != saved.MySqlUser || running.MySqlPassword != saved.MySqlPassword || running.MySqlMaxPoolSize != saved.MySqlMaxPoolSize;
    }
}
