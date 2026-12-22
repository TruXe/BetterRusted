using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Commands;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>A scheduled wipe.</summary>
    public sealed class WipeEntry
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 12);
        public DateTime AtUtc { get; set; }
        public string Type { get; set; } = "map";
        public string Seed { get; set; } = "random";
        public string State { get; set; } = "scheduled";
        public string? Message { get; set; }

        public JsonObject ToJson() => new JsonObject
        {
            ["id"] = Id,
            ["at"] = AtUtc.ToString("o", CultureInfo.InvariantCulture),
            ["type"] = Type,
            ["seed"] = Seed,
            ["state"] = State,
            ["message"] = Message
        };

        public static WipeEntry FromJson(JsonObject o) => new WipeEntry
        {
            Id = o.GetString("id") ?? Guid.NewGuid().ToString("N").Substring(0, 12),
            AtUtc = DateTime.Parse(o.GetString("at") ?? throw new FormatException("at missing"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
            Type = o.GetString("type") ?? "map",
            Seed = o.GetString("seed") ?? "random",
            State = o.GetString("state") ?? "scheduled",
            Message = o.GetString("message")
        };
    }

    /// <summary>
    /// Scheduled map/full wipes with seed rotation. Ten minutes before a wipe the server announces it (BetterUpdate's countdown
    /// banner when that plugin is loaded, otherwise chat); at the time it starts <c>betterrusted/tools/updater.ps1 -Wipe</c>,
    /// saves and quits. The updater (updater.ps1 on Windows, updater.sh on Linux) moves the save files to a backup folder, sets
    /// the seed and starts the server again. Seeds: <c>keep</c>, <c>random</c>, <c>next</c> (rotates through the seed list) or a
    /// number. Schedule file: betterrusted/config/wipes.json.
    /// </summary>
    public static class WipeScheduler
    {
        private const string Tag = "Wipes";
        private static readonly object Gate = new object();
        private static List<WipeEntry> _entries = new List<WipeEntry>();
        private static List<long> _seedList = new List<long>();
        private static int _seedIndex;
        private static bool _loaded;

        private static string FilePath => Path.Combine(BRServices.Paths.ConfigDir, "wipes.json");

        /// <summary>Seconds of warning before a wipe.</summary>
        public static int NoticeSeconds { get; set; } = 600;

        public static List<WipeEntry> Entries
        {
            get
            {
                Load();
                lock (Gate)
                {
                    return _entries.OrderBy(e => e.AtUtc).ToList();
                }
            }
        }

        public static List<long> SeedList
        {
            get
            {
                Load();
                lock (Gate)
                {
                    return _seedList.ToList();
                }
            }
        }

        /// <summary>Validates a seed setting: keep, random, next or a number 1-2147483647.</summary>
        public static bool IsValidSeed(string seed) =>
            seed == "keep" || seed == "random" || seed == "next" ||
            (long.TryParse(seed, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= int.MaxValue);

        public static WipeEntry Add(DateTime atUtc, string type, string seed)
        {
            if (type != "map" && type != "full")
            {
                throw new ArgumentException("type must be map or full");
            }
            if (!IsValidSeed(seed))
            {
                throw new ArgumentException("seed must be keep, random, next or a number from 1 to 2147483647");
            }
            if (atUtc < DateTime.UtcNow.AddMinutes(1))
            {
                throw new ArgumentException("A wipe must be at least one minute in the future");
            }
            Load();
            var e = new WipeEntry { AtUtc = atUtc, Type = type, Seed = seed };
            lock (Gate)
            {
                _entries.Add(e);
            }
            Save();
            return e;
        }

        public static bool Remove(string id)
        {
            Load();
            bool removed;
            lock (Gate)
            {
                removed = _entries.RemoveAll(e => e.Id == id && e.State != "running") > 0;
            }
            if (removed)
            {
                Save();
            }
            return removed;
        }

        public static void SetSeedList(IEnumerable<long> seeds)
        {
            Load();
            lock (Gate)
            {
                _seedList = seeds.Where(s => s >= 1 && s <= int.MaxValue).Distinct().ToList();
                _seedIndex = 0;
            }
            Save();
        }

        /// <summary>Resolves "next" to a number from the list (or random when the list is empty); other values pass through.</summary>
        public static string ResolveSeed(string seed)
        {
            if (seed != "next")
            {
                return seed;
            }
            lock (Gate)
            {
                if (_seedList.Count == 0)
                {
                    return "random";
                }
                var s = _seedList[_seedIndex % _seedList.Count];
                _seedIndex = (_seedIndex + 1) % _seedList.Count;
                return s.ToString(CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Runs every 15 seconds on the main thread.</summary>
        public static void Tick()
        {
            Load();
            WipeEntry? due = null;
            var changed = false;
            var now = DateTime.UtcNow;
            lock (Gate)
            {
                foreach (var e in _entries.Where(e => e.State == "scheduled" || e.State == "announced"))
                {
                    if (e.State == "scheduled" && now >= e.AtUtc.AddSeconds(-NoticeSeconds))
                    {
                        e.State = "announced";
                        changed = true;
                        Announce(e, Math.Max(10, (int)(e.AtUtc - now).TotalSeconds));
                    }
                    if (now >= e.AtUtc && due == null)
                    {
                        due = e;
                    }
                }
                // Wipes missed while the server was down are not run late.
                foreach (var e in _entries.Where(e => e.State == "scheduled" && now > e.AtUtc.AddMinutes(30)))
                {
                    e.State = "missed";
                    e.Message = "The server was not running at the scheduled time";
                    changed = true;
                }
            }
            if (due != null)
            {
                Run(due);
                changed = true;
            }
            if (changed)
            {
                Save();
            }
        }

        private static void Announce(WipeEntry e, int seconds)
        {
            var label = e.Type == "full" ? "Full wipe" : "Map wipe";
            var reply = new StringBuilder();
            if (!BRServices.Commands.TryDispatchConsole("betterupdate.notify", new[] { seconds.ToString(CultureInfo.InvariantCulture), label }, null,
                    BRCommandSource.Console, t => reply.Append(t)))
            {
                BRServices.Game.Broadcast(label + " in " + Math.Max(1, seconds / 60) + " minutes. The server restarts on a new map.");
            }
            BRLog.Info(Tag, label + " " + e.Id + " announced, " + seconds + " s to go");
        }

        private static void Run(WipeEntry e)
        {
            var seed = ResolveSeed(e.Seed);
            var windows = Path.DirectorySeparatorChar == '\\';
            var updater = Path.Combine(BRServices.Paths.Root, "tools", windows ? "updater.ps1" : "updater.sh");
            if (!File.Exists(updater))
            {
                e.State = "failed";
                e.Message = updater + " is missing; run the installer once to deploy it";
                BRLog.Error(Tag, e.Message);
                return;
            }
            var serverDir = Environment.CurrentDirectory;
            ProcessStartInfo psi;
            if (windows)
            {
                var args = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + updater + "\" -ServerDir \"" + serverDir + "\" -Wipe " + e.Type + " -Seed " + seed;
                var mysql = Path.Combine(Path.GetDirectoryName(serverDir) ?? serverDir, "start-mysql.bat");
                if (File.Exists(mysql))
                {
                    args += " -MySqlStart \"" + mysql + "\"";
                }
                psi = new ProcessStartInfo("powershell.exe", args);
            }
            else
            {
                // setsid: the helper must outlive the server process it waits for.
                psi = new ProcessStartInfo("setsid", "bash \"" + updater + "\" --server-dir \"" + serverDir + "\" --wipe " + e.Type + " --seed " + seed);
            }
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = serverDir;
            try
            {
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                e.State = "failed";
                e.Message = "Could not start the updater: " + ex.Message;
                BRLog.Error(Tag, e.Message);
                return;
            }
            e.State = "running";
            e.Message = "Seed " + seed + "; the server saves, quits and restarts on the new map";
            BRLog.Warning(Tag, (e.Type == "full" ? "Full" : "Map") + " wipe " + e.Id + " starting: " + e.Message);
            BRServices.Game.RunConsoleCommand("server.save");
            BRServices.Timers.Once(BRFrameworkOwner.Instance, 5, () => BRServices.Game.RunConsoleCommand("quit"));
        }

        private static void Load()
        {
            lock (Gate)
            {
                if (_loaded)
                {
                    return;
                }
                _loaded = true;
                if (!File.Exists(FilePath))
                {
                    return;
                }
                try
                {
                    var o = BRJson.ParseObject(File.ReadAllText(FilePath));
                    _entries = (o.GetArray("wipes") ?? new List<object?>()).OfType<JsonObject>().Select(WipeEntry.FromJson).ToList();
                    _seedList = (o.GetArray("seeds") ?? new List<object?>()).Select(x => Convert.ToInt64(x, CultureInfo.InvariantCulture)).ToList();
                    _seedIndex = o.GetInt("seedIndex", 0);
                    // A wipe still "running" at load means the server came back from it.
                    foreach (var e in _entries.Where(e => e.State == "running"))
                    {
                        e.State = "done";
                    }
                }
                catch (Exception ex)
                {
                    BRLog.Error(Tag, FilePath + " is invalid; scheduled wipes are ignored until it is fixed", ex);
                }
            }
        }

        private static void Save()
        {
            JsonObject o;
            lock (Gate)
            {
                o = new JsonObject
                {
                    ["wipes"] = _entries.Select(e => (object?)e.ToJson()).ToList(),
                    ["seeds"] = _seedList.Select(s => (object?)s).ToList(),
                    ["seedIndex"] = _seedIndex
                };
            }
            Directory.CreateDirectory(BRServices.Paths.ConfigDir);
            File.WriteAllText(FilePath, BRJson.Serialize(o, true), new UTF8Encoding(false));
        }

        /// <summary>Forgets loaded state. Tests only.</summary>
        internal static void ResetForTests()
        {
            lock (Gate)
            {
                _entries = new List<WipeEntry>();
                _seedList = new List<long>();
                _seedIndex = 0;
                _loaded = false;
            }
        }
    }

    internal static class WipeEndpoints
    {
        public static void Map(ApiRouter router)
        {
            router.Get("/api/wipes", BRAdminRole.Admin, async ctx =>
            {
                var (entries, seeds) = await AdminServices.Main(() => (WipeScheduler.Entries, WipeScheduler.SeedList)).ConfigureAwait(false);
                return new JsonObject
                {
                    ["wipes"] = entries.Select(e => (object?)e.ToJson()).ToList(),
                    ["seeds"] = seeds.Select(s => (object?)s).ToList(),
                    ["noticeSeconds"] = WipeScheduler.NoticeSeconds,
                    ["supported"] = true
                };
            });

            router.Mutate("POST", "/api/wipes", BRAdminRole.Owner, "wipe.schedule", async ctx =>
            {
                var body = ctx.Body();
                var atText = body.GetString("at") ?? throw ApiException.BadRequest("at (ISO time) is required");
                if (!DateTime.TryParse(atText, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
                {
                    throw ApiException.BadRequest("at is not a valid time");
                }
                var type = body.GetString("type") ?? "map";
                var seed = body.GetString("seed") ?? "random";
                var e = await AdminServices.Main(() =>
                {
                    try
                    {
                        return WipeScheduler.Add(at, type, seed);
                    }
                    catch (ArgumentException ex)
                    {
                        throw ApiException.BadRequest(ex.Message);
                    }
                }).ConfigureAwait(false);
                ctx.AuditTarget = e.Id;
                ctx.AuditPayload = e.ToJson();
                return e.ToJson();
            });

            router.Mutate("DELETE", "/api/wipes/{id}", BRAdminRole.Owner, "wipe.cancel", async ctx =>
            {
                var id = ctx.Route("id");
                var removed = await AdminServices.Main(() => WipeScheduler.Remove(id)).ConfigureAwait(false);
                if (!removed)
                {
                    throw ApiException.NotFound("No cancellable wipe " + id);
                }
                ctx.AuditTarget = id;
                return null;
            });

            router.Mutate("PUT", "/api/wipes/seeds", BRAdminRole.Owner, "wipe.seeds", async ctx =>
            {
                var list = new List<long>();
                foreach (var x in ctx.Body().GetArray("seeds") ?? new List<object?>())
                {
                    if (!long.TryParse(Convert.ToString(x, CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < 1 || n > int.MaxValue)
                    {
                        throw ApiException.BadRequest("Seeds must be numbers from 1 to 2147483647");
                    }
                    list.Add(n);
                }
                await AdminServices.Main(() =>
                {
                    WipeScheduler.SetSeedList(list);
                    return true;
                }).ConfigureAwait(false);
                ctx.AuditPayload = new JsonObject { ["count"] = list.Count };
                return null;
            });
        }
    }
}
