using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using BetterRusted.Logging;

namespace BetterRusted.Hooks
{
    /// <summary>A plugin the watchdog unloaded.</summary>
    public sealed class WatchdogEvent
    {
        /// <summary>Plugin name.</summary>
        public string Plugin { get; internal set; } = string.Empty;

        /// <summary>Why it was unloaded.</summary>
        public string Reason { get; internal set; } = string.Empty;

        /// <summary>When (UTC).</summary>
        public DateTime AtUtc { get; internal set; }
    }

    /// <summary>
    /// Unloads plugins that keep failing or block the main thread. Checked every 10 seconds from the profiler counters:
    /// <list type="bullet">
    /// <item>more than <see cref="FailureLimit"/> exceptions (hooks, timers, commands) since the previous check, or</item>
    /// <item><see cref="OverrunLimit"/> calls longer than <see cref="OverrunMs"/> within <see cref="OverrunWindowMinutes"/> minutes.</item>
    /// </list>
    /// A single blocking call cannot be interrupted (the game is single-threaded); the watchdog stops it from happening again.
    /// The plugin stays unloaded until an admin loads it again or its file changes.
    /// </summary>
    public static class BRWatchdog
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, (long failures, long overruns)> Last = new Dictionary<string, (long, long)>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, List<DateTime>> OverrunTimes = new Dictionary<string, List<DateTime>>(StringComparer.OrdinalIgnoreCase);
        private static readonly List<WatchdogEvent> Recent = new List<WatchdogEvent>();
        private static double _overrunMs = 1000;

        /// <summary>Master switch.</summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>A call longer than this counts as an overrun.</summary>
        public static double OverrunMs
        {
            get => _overrunMs;
            set
            {
                _overrunMs = value;
                OverrunTicks = (long)(value * Stopwatch.Frequency / 1000.0);
            }
        }

        /// <summary><see cref="OverrunMs"/> in stopwatch ticks.</summary>
        public static long OverrunTicks { get; private set; } = Stopwatch.Frequency;

        /// <summary>Overruns within the window that unload a plugin.</summary>
        public static int OverrunLimit { get; set; } = 3;

        /// <summary>Window for <see cref="OverrunLimit"/>.</summary>
        public static int OverrunWindowMinutes { get; set; } = 10;

        /// <summary>Exceptions between two checks that unload a plugin.</summary>
        public static int FailureLimit { get; set; } = 100;

        /// <summary>Plugins unloaded since start, newest first (at most 50).</summary>
        public static List<WatchdogEvent> Events
        {
            get
            {
                lock (Gate)
                {
                    return Recent.ToList();
                }
            }
        }

        /// <summary>
        /// Evaluates the counters and returns the plugins that must be unloaded with the reason. Pure bookkeeping; the caller
        /// unloads. <paramref name="nowUtc"/> is injectable for tests.
        /// </summary>
        public static List<(string plugin, string reason)> Evaluate(IEnumerable<ProfileRow> byPlugin, DateTime nowUtc)
        {
            var verdicts = new List<(string, string)>();
            if (!Enabled)
            {
                return verdicts;
            }
            lock (Gate)
            {
                foreach (var r in byPlugin)
                {
                    Last.TryGetValue(r.Plugin, out var prev);
                    var failures = Math.Max(0, r.Failures - prev.failures);
                    var overruns = Math.Max(0, r.Overruns - prev.overruns);
                    Last[r.Plugin] = (r.Failures, r.Overruns);
                    if (!OverrunTimes.TryGetValue(r.Plugin, out var times))
                    {
                        OverrunTimes[r.Plugin] = times = new List<DateTime>();
                    }
                    for (var i = 0; i < overruns; i++)
                    {
                        times.Add(nowUtc);
                    }
                    times.RemoveAll(t => nowUtc - t > TimeSpan.FromMinutes(OverrunWindowMinutes));
                    if (failures > FailureLimit)
                    {
                        verdicts.Add((r.Plugin, failures + " exceptions in 10 seconds (limit " + FailureLimit + ")"));
                    }
                    else if (times.Count >= OverrunLimit)
                    {
                        verdicts.Add((r.Plugin, times.Count + " calls longer than " + OverrunMs + " ms within " + OverrunWindowMinutes + " minutes"));
                        times.Clear();
                    }
                }
            }
            return verdicts;
        }

        /// <summary>Runs a check and unloads offending plugins. Main thread; called every 10 seconds by the host.</summary>
        public static void Check()
        {
            foreach (var (plugin, reason) in Evaluate(BRProfiler.ByPlugin(BRProfiler.Snapshot()), DateTime.UtcNow))
            {
                var info = BRServices.Plugins.Find(plugin);
                if (info == null || info.State != Plugins.BRPluginState.Loaded)
                {
                    continue;
                }
                BRLog.Error("Watchdog", "Unloading " + plugin + ": " + reason);
                try
                {
                    BRServices.Plugins.Unload(plugin);
                }
                catch (Exception ex)
                {
                    BRLog.Error("Watchdog", "Unloading " + plugin + " failed", ex);
                    continue;
                }
                info.LastError = "Unloaded by the watchdog: " + reason + ". Load it again from the panel after fixing it.";
                lock (Gate)
                {
                    Recent.Insert(0, new WatchdogEvent { Plugin = plugin, Reason = reason, AtUtc = DateTime.UtcNow });
                    if (Recent.Count > 50)
                    {
                        Recent.RemoveAt(Recent.Count - 1);
                    }
                    Last.Remove(plugin);
                }
            }
        }

        /// <summary>Clears all state. Tests only.</summary>
        internal static void ResetForTests()
        {
            lock (Gate)
            {
                Last.Clear();
                OverrunTimes.Clear();
                Recent.Clear();
            }
        }
    }
}
