using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BetterRusted.Admin.Auth;
using BetterRusted.Hooks;
using BetterRusted.Json;
using BetterRusted.Plugins;

namespace BetterRusted.Admin.Api
{
    /// <summary>Profiler: what each plugin costs the main thread, per hook, timers and commands.</summary>
    internal static class ProfilerEndpoints
    {
        public static void Map(ApiRouter router)
        {
            router.Get("/api/profiler", BRAdminRole.Viewer, async ctx =>
            {
                var rows = await AdminServices.Main(BRProfiler.Snapshot).ConfigureAwait(false);
                return new JsonObject
                {
                    ["windowSeconds"] = HookStats.WindowSeconds,
                    ["budgetMsPerSecond"] = BRProfiler.SlowBudgetMsPerSecond,
                    ["slowCallMs"] = BRProfiler.SlowSingleCallMs,
                    ["allocations"] = BRProfiler.TrackAllocations,
                    ["watchdog"] = new JsonObject
                    {
                        ["enabled"] = BRWatchdog.Enabled,
                        ["overrunMs"] = BRWatchdog.OverrunMs,
                        ["overrunLimit"] = BRWatchdog.OverrunLimit,
                        ["overrunWindowMinutes"] = BRWatchdog.OverrunWindowMinutes,
                        ["failureLimit"] = BRWatchdog.FailureLimit,
                        ["events"] = BRWatchdog.Events.Select(e => (object?)new JsonObject
                        {
                            ["plugin"] = e.Plugin,
                            ["reason"] = e.Reason,
                            ["at"] = e.AtUtc
                        }).ToList()
                    },
                    ["plugins"] = BRProfiler.ByPlugin(rows).Select(r => (object?)ToJson(r)).ToList(),
                    ["rows"] = rows.Select(r => (object?)ToJson(r)).ToList()
                };
            });

            router.Mutate("POST", "/api/profiler/reset", BRAdminRole.Admin, "profiler.reset", async ctx =>
            {
                await AdminServices.Main(() =>
                {
                    BRProfiler.Reset();
                    return true;
                }).ConfigureAwait(false);
                return new JsonObject { ["ok"] = true };
            });

            router.Mutate("PUT", "/api/profiler/thresholds", BRAdminRole.Admin, "profiler.thresholds", ctx =>
            {
                var body = ctx.Body();
                var budget = body.GetDouble("budgetMsPerSecond", BRProfiler.SlowBudgetMsPerSecond);
                var single = body.GetDouble("slowCallMs", BRProfiler.SlowSingleCallMs);
                var overrunMs = body.GetDouble("overrunMs", BRWatchdog.OverrunMs);
                var overrunLimit = body.GetInt("overrunLimit", BRWatchdog.OverrunLimit);
                var failureLimit = body.GetInt("failureLimit", BRWatchdog.FailureLimit);
                if (budget <= 0 || budget > 1000 || single <= 0 || single > 60000 || overrunMs < 50 || overrunMs > 60000 ||
                    overrunLimit < 1 || overrunLimit > 1000 || failureLimit < 1 || failureLimit > 100000)
                {
                    throw new ApiException(400, "invalid_threshold", "Thresholds out of range");
                }
                BRWatchdog.Enabled = body.GetBool("watchdogEnabled", BRWatchdog.Enabled);
                BRWatchdog.OverrunMs = overrunMs;
                BRWatchdog.OverrunLimit = overrunLimit;
                BRWatchdog.FailureLimit = failureLimit;
                BRProfiler.SlowBudgetMsPerSecond = budget;
                BRProfiler.SlowSingleCallMs = single;
                return Task.FromResult<object?>(new JsonObject { ["ok"] = true });
            });
        }

        private static JsonObject ToJson(ProfileRow r) => new JsonObject
        {
            ["plugin"] = r.Plugin,
            ["source"] = r.Source,
            ["calls"] = r.Calls,
            ["totalMs"] = Math.Round(r.TotalMs, 2),
            ["avgMs"] = Math.Round(r.AverageMs, 4),
            ["maxMs"] = Math.Round(r.MaxMs, 3),
            ["recentCalls"] = r.RecentCalls,
            ["recentMs"] = Math.Round(r.RecentMs, 2),
            ["recentMaxMs"] = Math.Round(r.RecentMaxMs, 3),
            ["allocated"] = r.AllocatedBytes,
            ["recentAllocated"] = r.RecentAllocatedBytes,
            ["failures"] = r.Failures,
            ["suspended"] = r.Suspended,
            ["warning"] = r.Warning
        };
    }
}
