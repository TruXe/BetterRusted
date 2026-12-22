using System.Diagnostics;
using BetterRusted.Hooks;
using BetterRusted.Timers;
using NUnit.Framework;

namespace BetterRusted.Tests;

[NonParallelizable]
public class ProfilerTests
{
    [Test]
    public void StatsKeepTotalsAndARollingMinute()
    {
        var s = new HookStats();
        var freq = Stopwatch.Frequency;
        var now = Stopwatch.GetTimestamp();
        s.Record(freq / 100, false, 100, now);              // 10 ms now
        s.Record(freq / 1000, true, 0, now);               // 1 ms now, failed
        s.Record(freq / 10, false, 0, now - freq * 90);     // 100 ms 90 s ago: total only
        s.Recent(out var calls, out var ms, out var max, out var bytes);
        Assert.That(s.Calls, Is.EqualTo(3));
        Assert.That(s.TotalMs, Is.EqualTo(111).Within(0.5));
        Assert.That(s.MaxMs, Is.EqualTo(100).Within(0.5));
        Assert.That(calls, Is.EqualTo(2));
        Assert.That(ms, Is.EqualTo(11).Within(0.5));
        Assert.That(max, Is.EqualTo(10).Within(0.5));
        Assert.That(bytes, Is.EqualTo(100));
        Assert.That(s.Failures, Is.EqualTo(1));
        s.Reset();
        Assert.That(s.Calls, Is.EqualTo(0));
        s.Recent(out calls, out _, out _, out _);
        Assert.That(calls, Is.EqualTo(0));
    }

    [Test]
    public void JudgeFlagsBudgetAndSlowCalls()
    {
        var budget = BRProfiler.SlowBudgetMsPerSecond;
        var single = BRProfiler.SlowSingleCallMs;
        try
        {
            BRProfiler.SlowBudgetMsPerSecond = 2;
            BRProfiler.SlowSingleCallMs = 50;
            Assert.That(BRProfiler.Judge(60, 5), Is.Null);
            Assert.That(BRProfiler.Judge(600, 5), Does.Contain("ms/s"));
            Assert.That(BRProfiler.Judge(60, 80), Does.Contain("one call took 80 ms"));
        }
        finally
        {
            BRProfiler.SlowBudgetMsPerSecond = budget;
            BRProfiler.SlowSingleCallMs = single;
        }
    }

    [Test]
    public void HookTimersAndCommandsShowUpPerPlugin()
    {
        var owner = new TestOwner("ProfiledPlugin");
        var slot = new HookSlot<int>("OnBetterProfilerTest", false, "test");
        using var sub = slot.Subscribe(owner, _ => { Thread.SpinWait(2000); return BRHookResult.Continue; });
        slot.Invoke(1);
        slot.Invoke(2);

        long t = 0;
        var timers = new BRTimerService(() => t);
        timers.Once(owner, 0, () => { });
        timers.Tick();

        var stats = BRProfiler.For(owner, "timers");
        Assert.That(stats.Calls, Is.EqualTo(1));
        Assert.That(slot.Subscriptions.Single().Stats.Calls, Is.EqualTo(2));

        var rows = new List<ProfileRow>
        {
            new() { Plugin = "ProfiledPlugin", Source = "OnBetterProfilerTest", Calls = 2, TotalMs = 3, RecentMs = 3 },
            new() { Plugin = "ProfiledPlugin", Source = "(timers)", Calls = 1, TotalMs = 1, RecentMs = 1, Failures = 1 },
            new() { Plugin = "Other", Source = "(commands)", Calls = 5, TotalMs = 10, RecentMs = 0 }
        };
        var byPlugin = BRProfiler.ByPlugin(rows);
        Assert.That(byPlugin[0].Plugin, Is.EqualTo("ProfiledPlugin"), "sorted by last-minute cost");
        Assert.That(byPlugin[0].Calls, Is.EqualTo(3));
        Assert.That(byPlugin[0].Failures, Is.EqualTo(1));
        BRProfiler.Forget(owner);
        Assert.That(BRProfiler.For(owner, "timers").Calls, Is.EqualTo(0), "forgotten owners start fresh");
        BRProfiler.Forget(owner);
    }

    [Test]
    public void MeasureDispatchOverhead()
    {
        var slot = new HookSlot<int>("OnBetterOverhead", false, "test");
        var owner = new TestOwner("Overhead");
        using var sub = slot.Subscribe(owner, _ => BRHookResult.Continue);
        const int n = 2_000_000;
        double Run()
        {
            for (var i = 0; i < 10000; i++) slot.Invoke(i);
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < n; i++) slot.Invoke(i);
            return sw.Elapsed.TotalMilliseconds * 1_000_000 / n;
        }
        var track = BRProfiler.TrackAllocations;
        try
        {
            BRProfiler.TrackAllocations = false;
            var timingOnly = Run();
            BRProfiler.TrackAllocations = true;
            var withAllocations = Run();
            TestContext.Out.WriteLine($"dispatch with timing: {timingOnly:0.0} ns/call; with allocation tracking: {withAllocations:0.0} ns/call");
            Assert.That(timingOnly, Is.LessThan(2000), "sanity bound only; numbers are reported above");
        }
        finally
        {
            BRProfiler.TrackAllocations = track;
        }
    }
}
