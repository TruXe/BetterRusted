using BetterRusted.Hooks;
using BetterRusted.Native;
using BetterRusted.Plugins;
using NUnit.Framework;

namespace BetterRusted.Tests;

[NonParallelizable]
public class FaultIsolationTests
{
    [SetUp]
    public void Reset() => BRWatchdog.ResetForTests();

    private static ProfileRow Row(string plugin, long failures, long overruns) => new() { Plugin = plugin, Failures = failures, Overruns = overruns };

    [Test]
    public void WatchdogUnloadsOnFailureBursts()
    {
        var t = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        Assert.That(BRWatchdog.Evaluate(new[] { Row("A", 50, 0) }, t), Is.Empty);
        Assert.That(BRWatchdog.Evaluate(new[] { Row("A", 120, 0) }, t.AddSeconds(10)), Is.Empty, "70 new failures stay under the limit");
        var v = BRWatchdog.Evaluate(new[] { Row("A", 300, 0) }, t.AddSeconds(20));
        Assert.That(v.Single().plugin, Is.EqualTo("A"));
        Assert.That(v.Single().reason, Does.Contain("180 exceptions"));
    }

    [Test]
    public void WatchdogUnloadsOnRepeatedOverrunsWithinTheWindow()
    {
        var t = new DateTime(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
        Assert.That(BRWatchdog.Evaluate(new[] { Row("Slow", 0, 2) }, t), Is.Empty);
        Assert.That(BRWatchdog.Evaluate(new[] { Row("Slow", 0, 2) }, t.AddMinutes(11)), Is.Empty, "no new overruns");
        Assert.That(BRWatchdog.Evaluate(new[] { Row("Slow", 0, 3) }, t.AddMinutes(12)), Is.Empty, "old overruns expired: 1 in window");
        Assert.That(BRWatchdog.Evaluate(new[] { Row("Slow", 0, 5) }, t.AddMinutes(13)).Single().plugin, Is.EqualTo("Slow"));
    }

    [Test]
    public void DisabledWatchdogNeverUnloads()
    {
        BRWatchdog.Enabled = false;
        try
        {
            Assert.That(BRWatchdog.Evaluate(new[] { Row("A", 100000, 100) }, DateTime.UtcNow), Is.Empty);
        }
        finally
        {
            BRWatchdog.Enabled = true;
        }
    }

    [Test]
    public void OverrunsAreCounted()
    {
        var s = new HookStats();
        s.Record(BRWatchdog.OverrunTicks + 1, false);
        s.Record(BRWatchdog.OverrunTicks / 2, false);
        Assert.That(s.Overruns, Is.EqualTo(1));
    }

    [Test]
    public void ManifestCapabilities()
    {
        var dir = Path.Combine(Path.GetTempPath(), "br-manifest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var plugin = Path.Combine(dir, "Kits.dll");
            var problems = new List<string>();
            Assert.That(BRPluginManifest.ReadCapabilities(plugin, problems), Is.Null, "no manifest: unrestricted");
            File.WriteAllText(Path.Combine(dir, "Kits.manifest.json"), "{\"capabilities\":[\"items\",\"ui\",\"teleport\",\"items\"]}");
            var caps = BRPluginManifest.ReadCapabilities(plugin, problems);
            Assert.That(caps, Is.EqualTo(new[] { "items", "ui" }));
            Assert.That(problems.Single(), Does.Contain("unknown capability 'teleport'"));
            File.WriteAllText(Path.Combine(dir, "Kits.manifest.json"), "{not json");
            problems.Clear();
            Assert.That(BRPluginManifest.ReadCapabilities(plugin, problems), Is.Empty, "broken manifest: no capabilities");
            Assert.That(problems, Has.Count.EqualTo(1));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Test]
    public void CrashGuardDisablesThePluginThatWasRunning()
    {
        var dir = Path.Combine(Path.GetTempPath(), "br-guard-" + Guid.NewGuid().ToString("N"));
        try
        {
            NativeCrashGuard.Start(dir);
            Assert.That(NativeCrashGuard.LastCrash, Is.Null);
            var outer = NativeCrashGuard.Enter("BetterChat", 7);
            var inner = NativeCrashGuard.Enter("BetterPVEZ", 18);
            NativeCrashGuard.Exit(inner);
            NativeCrashGuard.Exit(outer);
            NativeCrashGuard.Enter("BetterPVEZ", -4);
            NativeCrashGuard.SimulateCrashForTests();

            NativeCrashGuard.Start(dir);
            Assert.That(NativeCrashGuard.LastCrash, Is.EqualTo(("BetterPVEZ", -4)));
            Assert.That(NativeCrashGuard.IsDisabled("BetterPVEZ", out var reason), Is.True);
            Assert.That(reason, Does.Contain("a timer"));
            Assert.That(NativeCrashGuard.IsDisabled("BetterChat", out _), Is.False);
            NativeCrashGuard.Stop();

            NativeCrashGuard.Start(dir);
            Assert.That(NativeCrashGuard.LastCrash, Is.Null, "a clean stop clears the state");
            Assert.That(NativeCrashGuard.IsDisabled("BetterPVEZ", out _), Is.True, "stays disabled across restarts");
            NativeCrashGuard.Enable("BetterPVEZ");
            Assert.That(NativeCrashGuard.IsDisabled("BetterPVEZ", out _), Is.False);
            NativeCrashGuard.Stop();
        }
        finally
        {
            NativeCrashGuard.Stop();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
