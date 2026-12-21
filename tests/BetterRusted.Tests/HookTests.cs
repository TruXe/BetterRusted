using BetterRusted.Hooks;
using NUnit.Framework;

namespace BetterRusted.Tests;

public class HookTests
{
    [Test]
    public void HigherPriorityRunsFirstAndCancelStopsDispatch()
    {
        var slot = new HookSlot<string>("OnBetterTest", true, "test");
        var order = new List<string>();
        slot.Subscribe(new TestOwner("Low"), _ => { order.Add("low"); return BRHookResult.Continue; }, priority: -5);
        slot.Subscribe(new TestOwner("High"), _ => { order.Add("high"); return BRHookResult.Cancel; }, priority: 10);
        var r = slot.Invoke("x");
        Assert.That(r.Action, Is.EqualTo(BRHookAction.Cancel));
        Assert.That(order, Is.EqualTo(new[] { "high" }));
    }

    [Test]
    public void EqualPriorityKeepsSubscriptionOrder()
    {
        var slot = new HookSlot<int>("OnBetterTest", false, "test");
        var order = new List<int>();
        slot.Subscribe(new TestOwner("A"), _ => { order.Add(1); return BRHookResult.Continue; });
        slot.Subscribe(new TestOwner("B"), _ => { order.Add(2); return BRHookResult.Continue; });
        slot.Invoke(0);
        Assert.That(order, Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public void NonCancellableHooksIgnoreCancel()
    {
        var slot = new HookSlot<int>("OnBetterTest", false, "test");
        var calls = 0;
        slot.Subscribe(new TestOwner("A"), _ => { calls++; return BRHookResult.Cancel; }, 5);
        slot.Subscribe(new TestOwner("B"), _ => { calls++; return BRHookResult.Continue; });
        Assert.That(slot.Invoke(0).Action, Is.EqualTo(BRHookAction.Continue));
        Assert.That(calls, Is.EqualTo(2));
    }

    [Test]
    public void ThrowingSubscriberIsIsolatedAndSuspended()
    {
        var slot = new HookSlot<int>("OnBetterTest", false, "test");
        var good = 0;
        slot.Subscribe(new TestOwner("Bad"), _ => throw new InvalidOperationException("boom"), 10);
        slot.Subscribe(new TestOwner("Good"), _ => { good++; return BRHookResult.Continue; });
        for (var i = 0; i < HookStats.SuspendAfterConsecutiveFailures + 5; i++)
        {
            slot.Invoke(i);
        }
        Assert.That(good, Is.EqualTo(HookStats.SuspendAfterConsecutiveFailures + 5));
        var bad = slot.Subscriptions.Single(s => s.Plugin == "Bad");
        Assert.That(bad.Stats.Suspended, Is.True);
        Assert.That(bad.Stats.Failures, Is.EqualTo(HookStats.SuspendAfterConsecutiveFailures));
    }

    [Test]
    public void DisposeAndRemoveAllUnsubscribe()
    {
        var slot = new HookSlot<int>("OnBetterTest", false, "test");
        var owner = new TestOwner("P");
        var sub = slot.Subscribe(owner, _ => BRHookResult.Continue);
        slot.Subscribe(owner, _ => BRHookResult.Continue);
        Assert.That(slot.Subscriptions.Count, Is.EqualTo(2));
        sub.Dispose();
        Assert.That(slot.Subscriptions.Count, Is.EqualTo(1));
        Assert.That(slot.RemoveAll(owner), Is.EqualTo(1));
        Assert.That(slot.HasSubscribers, Is.False);
    }

    private sealed class Target
    {
        public int Calls;

        public void Plain(int value) => Calls += value;

        public BRHookResult Blocking(int value) => BRHookResult.Override("v" + value);

        public void WrongType(string value) => Calls++;
    }

    [Test]
    public void MethodSubscriptionSupportsVoidAndResultReturns()
    {
        var slot = new HookSlot<int>("OnBetterTest", true, "test");
        var t = new Target();
        slot.SubscribeMethod(new TestOwner("P"), typeof(Target).GetMethod(nameof(Target.Plain))!, t, 0);
        Assert.That(slot.Invoke(3).Action, Is.EqualTo(BRHookAction.Continue));
        Assert.That(t.Calls, Is.EqualTo(3));
        slot.SubscribeMethod(new TestOwner("Q"), typeof(Target).GetMethod(nameof(Target.Blocking))!, t, 0);
        var r = slot.Invoke(4);
        Assert.That(r.Action, Is.EqualTo(BRHookAction.Override));
        Assert.That(r.Value, Is.EqualTo("v4"));
    }

    [Test]
    public void MismatchedSignatureIsReported()
    {
        var slot = new HookSlot<int>("OnBetterTest", true, "test");
        Assert.That(slot.CheckSignature(typeof(Target).GetMethod(nameof(Target.WrongType))!), Is.Not.Null);
        Assert.That(slot.CheckSignature(typeof(Target).GetMethod(nameof(Target.Plain))!), Is.Null);
    }

    [Test]
    public void PublicHookNamesUseTheBetterPrefix()
    {
        foreach (var s in BRHooks.All.Values)
        {
            Assert.That(s.Name, Does.StartWith("OnBetter"));
        }
        Assert.That(BRHooks.Find("OnBetterPlayerChat"), Is.SameAs(BRHooks.PlayerChat));
    }
}
