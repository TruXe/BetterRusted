using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BetterRusted.Logging;
using BetterRusted.Plugins;

namespace BetterRusted.Hooks
{
    /// <summary>Start of a measured call: timestamp and, when supported, the thread's allocated bytes.</summary>
    public readonly struct ProfileStart
    {
        internal ProfileStart(long ticks, long bytes)
        {
            Ticks = ticks;
            Bytes = bytes;
        }

        internal readonly long Ticks;
        internal readonly long Bytes;
    }

    /// <summary>One row of the profiler: a plugin's cost in one hook, its timers or its commands.</summary>
    public sealed class ProfileRow
    {
        /// <summary>Plugin name.</summary>
        public string Plugin { get; internal set; } = string.Empty;
        /// <summary>Hook name, "(timers)" or "(commands)".</summary>
        public string Source { get; internal set; } = string.Empty;
        /// <summary>Calls since start or reset.</summary>
        public long Calls { get; internal set; }
        /// <summary>Total milliseconds.</summary>
        public double TotalMs { get; internal set; }
        /// <summary>Mean milliseconds per call.</summary>
        public double AverageMs { get; internal set; }
        /// <summary>Slowest call in milliseconds.</summary>
        public double MaxMs { get; internal set; }
        /// <summary>Calls in the rolling window.</summary>
        public long RecentCalls { get; internal set; }
        /// <summary>Milliseconds in the rolling window.</summary>
        public double RecentMs { get; internal set; }
        /// <summary>Slowest call in the rolling window.</summary>
        public double RecentMaxMs { get; internal set; }
        /// <summary>Managed bytes allocated (0 when not tracked).</summary>
        public long AllocatedBytes { get; internal set; }
        /// <summary>Bytes allocated in the rolling window.</summary>
        public long RecentAllocatedBytes { get; internal set; }
        /// <summary>Calls that threw.</summary>
        public long Failures { get; internal set; }
        /// <summary>Calls longer than the watchdog limit.</summary>
        public long Overruns { get; internal set; }
        /// <summary>True when suspended after repeated failures.</summary>
        public bool Suspended { get; internal set; }
        /// <summary>Why the row is flagged as slow, or null.</summary>
        public string? Warning { get; internal set; }
    }

    /// <summary>
    /// Cost accounting for everything plugins run on the main thread: hook subscribers (typed and manifest), timers and commands.
    /// Every <see cref="HookStats"/> keeps totals plus a 60-second rolling window, so "which plugin is lagging the server right now"
    /// is answered by the recent columns. Allocation tracking uses GC.GetAllocatedBytesForCurrentThread when the runtime
    /// implements it (it is detected at startup).
    /// </summary>
    public static class BRProfiler
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<(IBRPluginOwner owner, string source), HookStats> Extra = new Dictionary<(IBRPluginOwner, string), HookStats>();
        private static readonly Dictionary<string, long> LastWarned = new Dictionary<string, long>(StringComparer.Ordinal);
        private static bool? _allocationsSupported;

        /// <summary>A plugin is flagged when it spends more than this many milliseconds per second in one source (rolling minute).</summary>
        public static double SlowBudgetMsPerSecond { get; set; } = 2.0;

        /// <summary>A plugin is flagged when one call took longer than this within the last minute.</summary>
        public static double SlowSingleCallMs { get; set; } = 50.0;

        /// <summary>True when allocation bytes are measured.</summary>
        public static bool TrackAllocations { get; set; }

        /// <summary>True when the runtime reports per-thread allocated bytes.</summary>
        public static bool AllocationsSupported
        {
            get
            {
                if (_allocationsSupported == null)
                {
                    try
                    {
                        var before = GC.GetAllocatedBytesForCurrentThread();
                        var junk = new byte[4096];
                        GC.KeepAlive(junk);
                        _allocationsSupported = GC.GetAllocatedBytesForCurrentThread() > before;
                    }
                    catch (Exception)
                    {
                        _allocationsSupported = false;
                    }
                }
                return _allocationsSupported.Value;
            }
        }

        /// <summary>Enables allocation tracking when supported. Call once at startup.</summary>
        public static void Initialize() => TrackAllocations = AllocationsSupported;

        /// <summary>Marks the start of a measured call.</summary>
        public static ProfileStart Begin() =>
            new ProfileStart(Stopwatch.GetTimestamp(), TrackAllocations ? GC.GetAllocatedBytesForCurrentThread() : 0);

        /// <summary>Statistics of a non-hook source (e.g. "timers", "commands") of one owner.</summary>
        public static HookStats For(IBRPluginOwner owner, string source)
        {
            lock (Gate)
            {
                if (!Extra.TryGetValue((owner, source), out var s))
                {
                    s = new HookStats();
                    Extra[(owner, source)] = s;
                }
                return s;
            }
        }

        /// <summary>Forgets the non-hook statistics of an owner (plugin unloaded).</summary>
        public static void Forget(IBRPluginOwner owner)
        {
            lock (Gate)
            {
                foreach (var k in Extra.Keys.Where(k => ReferenceEquals(k.owner, owner)).ToList())
                {
                    Extra.Remove(k);
                }
            }
        }

        /// <summary>Every row, most expensive in the last minute first.</summary>
        public static List<ProfileRow> Snapshot()
        {
            var rows = new List<ProfileRow>();
            foreach (var s in BRHooks.AllSubscriptions())
            {
                rows.Add(Row(s.Plugin, s.Hook, s.Stats));
            }
            lock (Gate)
            {
                foreach (var kv in Extra)
                {
                    rows.Add(Row(kv.Key.owner.Name, "(" + kv.Key.source + ")", kv.Value));
                }
            }
            return rows.OrderByDescending(r => r.RecentMs).ThenByDescending(r => r.TotalMs).ToList();
        }

        /// <summary>Per-plugin sums of <see cref="Snapshot"/>.</summary>
        public static List<ProfileRow> ByPlugin(List<ProfileRow> rows) =>
            rows.GroupBy(r => r.Plugin, StringComparer.OrdinalIgnoreCase).Select(g => new ProfileRow
            {
                Plugin = g.Key,
                Source = g.Count() + " sources",
                Calls = g.Sum(r => r.Calls),
                TotalMs = g.Sum(r => r.TotalMs),
                MaxMs = g.Max(r => r.MaxMs),
                RecentCalls = g.Sum(r => r.RecentCalls),
                RecentMs = g.Sum(r => r.RecentMs),
                RecentMaxMs = g.Max(r => r.RecentMaxMs),
                AllocatedBytes = g.Sum(r => r.AllocatedBytes),
                RecentAllocatedBytes = g.Sum(r => r.RecentAllocatedBytes),
                Failures = g.Sum(r => r.Failures),
                Overruns = g.Sum(r => r.Overruns),
                Suspended = g.Any(r => r.Suspended),
                AverageMs = g.Sum(r => r.Calls) == 0 ? 0 : g.Sum(r => r.TotalMs) / g.Sum(r => r.Calls),
                Warning = g.Select(r => r.Warning).FirstOrDefault(w => w != null)
            }).OrderByDescending(r => r.RecentMs).ToList();

        /// <summary>Resets every counter.</summary>
        public static void Reset()
        {
            foreach (var s in BRHooks.AllSubscriptions())
            {
                s.Stats.Reset();
            }
            lock (Gate)
            {
                foreach (var s in Extra.Values)
                {
                    s.Reset();
                }
            }
        }

        /// <summary>Logs a warning for each slow source, at most once per 5 minutes per source. Called once a minute.</summary>
        public static int LogSlow()
        {
            var now = Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            var n = 0;
            foreach (var r in Snapshot().Where(r => r.Warning != null))
            {
                var key = r.Plugin + "|" + r.Source;
                lock (Gate)
                {
                    if (LastWarned.TryGetValue(key, out var last) && now - last < 300)
                    {
                        continue;
                    }
                    LastWarned[key] = now;
                }
                n++;
                BRLog.Warning("Profiler", r.Plugin + " " + r.Source + ": " + r.Warning);
            }
            return n;
        }

        internal static string? Judge(double recentMs, double recentMaxMs)
        {
            var perSecond = recentMs / HookStats.WindowSeconds;
            if (perSecond > SlowBudgetMsPerSecond)
            {
                return perSecond.ToString("0.0") + " ms/s over the last minute (budget " + SlowBudgetMsPerSecond + " ms/s)";
            }
            if (recentMaxMs > SlowSingleCallMs)
            {
                return "one call took " + recentMaxMs.ToString("0") + " ms in the last minute";
            }
            return null;
        }

        private static ProfileRow Row(string plugin, string source, HookStats s)
        {
            s.Recent(out var calls, out var ms, out var max, out var bytes);
            return new ProfileRow
            {
                Plugin = plugin,
                Source = source,
                Calls = s.Calls,
                TotalMs = s.TotalMs,
                AverageMs = s.AverageMs,
                MaxMs = s.MaxMs,
                RecentCalls = calls,
                RecentMs = ms,
                RecentMaxMs = max,
                AllocatedBytes = s.AllocatedBytes,
                RecentAllocatedBytes = bytes,
                Failures = s.Failures,
                Overruns = s.Overruns,
                Suspended = s.Suspended,
                Warning = Judge(ms, max)
            };
        }
    }
}
