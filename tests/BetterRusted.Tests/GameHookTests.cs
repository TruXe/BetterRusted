using System.Reflection;
using BetterRusted.Hooks;
using NUnit.Framework;

namespace BetterRusted.Tests;

[NonParallelizable]
public class GameHookTests
{
    [SetUp]
    public void Reset() => GameHooks.ResetForTests();

    [Test]
    public void ManifestRoundTripsAndRejectsInvalidEntries()
    {
        const string json = """
        {"version":1,"hooks":[
          {"hook":"OnEntityTakeDamage","type":"BaseCombatEntity","method":"Hurt","parameters":["HitInfo"],"returns":"System.Void",
           "placement":"prefix","args":["this","a0"],"return":"exitWhenNonNull","category":"Entity","source":"oxide"},
          {"hook":"OnLoot","type":"PlayerLoot","method":"Start","parameters":[],"placement":"postfix","args":["this.player"],"exact":false},
          {"hook":"Bad","type":"X","method":"Y","parameters":[],"args":["l0"]},
          {"hook":"Bad2","type":"X","method":"Y","parameters":[],"placement":"postfix","return":"exitWhenNonNull"},
          {"hook":"Bad3","type":"X","method":"Y","parameters":["System.Int32"],"args":["a1"]}
        ]}
        """;
        var m = HookManifest.Parse(json);
        Assert.That(m.Hooks.Select(h => h.Hook), Is.EqualTo(new[] { "OnEntityTakeDamage", "OnLoot" }));
        Assert.That(m.Errors, Has.Count.EqualTo(3));
        Assert.That(m.Errors[0], Does.Contain("l0"));
        Assert.That(m.Errors[1], Does.Contain("postfix cannot cancel"));
        Assert.That(m.Errors[2], Does.Contain("missing parameter"));

        var dmg = m.Hooks[0];
        Assert.That(dmg.Cancellable, Is.True);
        Assert.That(dmg.TargetKey, Is.EqualTo("BaseCombatEntity::Hurt(HitInfo)"));
        Assert.That(m.Hooks[1].Exact, Is.False);
        Assert.That(m.Hooks[1].Arguments[0].Members, Is.EqualTo(new[] { "player" }));

        var again = HookManifest.Parse(m.Serialize());
        Assert.That(again.Errors, Is.Empty);
        Assert.That(again.Hooks.Select(h => h.ToJson().ToString()), Is.EqualTo(m.Hooks.Select(h => h.ToJson().ToString())));
        Assert.That(BetterRusted.Json.BRJson.Serialize(again.Hooks[0].ToJson()), Is.EqualTo(BetterRusted.Json.BRJson.Serialize(dmg.ToJson())));
    }

    [TestCase("this", -1, 0)]
    [TestCase("a0", 0, 0)]
    [TestCase("a12.player.net", 12, 2)]
    [TestCase(" this.userId ", -1, 1)]
    public void ParsesSupportedArguments(string text, int index, int members)
    {
        var a = HookArgument.Parse(text);
        Assert.That(a, Is.Not.Null);
        Assert.That(a!.ParameterIndex, Is.EqualTo(index));
        Assert.That(a.Members, Has.Length.EqualTo(members));
    }

    [TestCase("l0")]
    [TestCase("a")]
    [TestCase("a0.")]
    [TestCase("a0.1x")]
    [TestCase("v0")]
    [TestCase("")]
    public void RejectsLocalsAndMalformedArguments(string text) => Assert.That(HookArgument.Parse(text), Is.Null);

    private class Outer
    {
        public class Inner
        {
        }
    }

    [Test]
    public void FormatsTypesInCecilNotation()
    {
        Assert.That(HookTypeNames.Format(typeof(int)), Is.EqualTo("System.Int32"));
        Assert.That(HookTypeNames.Format(typeof(Outer.Inner)), Is.EqualTo("BetterRusted.Tests.GameHookTests/Outer/Inner"));
        Assert.That(HookTypeNames.Format(typeof(List<Outer.Inner>)),
            Is.EqualTo("System.Collections.Generic.List`1<BetterRusted.Tests.GameHookTests/Outer/Inner>"));
        Assert.That(HookTypeNames.Format(typeof(Dictionary<string, int[]>)),
            Is.EqualTo("System.Collections.Generic.Dictionary`2<System.String,System.Int32[]>"));
        Assert.That(HookTypeNames.Format(typeof(int).MakeByRefType()), Is.EqualTo("System.Int32&"));
        Assert.That(HookTypeNames.ToReflectionName("BaseEntity/RPCMessage"), Is.EqualTo("BaseEntity+RPCMessage"));
    }

    [Test]
    public void ResultRulesFollowOxideSemantics()
    {
        Assert.That(HookResults.ShouldSkip(HookReturn.None, true, typeof(bool), out _), Is.False);
        Assert.That(HookResults.ShouldSkip(HookReturn.ExitWhenValidType, null, typeof(bool), out _), Is.False);

        Assert.That(HookResults.ShouldSkip(HookReturn.ExitWhenValidType, false, typeof(bool), out var v), Is.True);
        Assert.That(v, Is.EqualTo(false));
        Assert.That(HookResults.ShouldSkip(HookReturn.ExitWhenValidType, "nope", typeof(bool), out _), Is.False, "wrong type continues");
        Assert.That(HookResults.ShouldSkip(HookReturn.ExitWhenValidType, "x", null, out _), Is.True, "void: any non-null skips");

        Assert.That(HookResults.ShouldSkip(HookReturn.ExitWhenNonNull, "nope", typeof(bool), out v), Is.True);
        Assert.That(v, Is.EqualTo(false), "non-fitting value becomes default");
        Assert.That(HookResults.ShouldSkip(HookReturn.ExitWhenNonNull, "nope", typeof(string), out v), Is.True);
        Assert.That(v, Is.EqualTo("nope"));
    }

    [Test]
    public void SlotCallsEverySubscriberAndReturnsFirstResult()
    {
        var slot = GameHooks.Register("OnTest", "Test");
        var calls = new List<string>();
        slot.Subscribe(new TestOwner("A"), a => { calls.Add("A"); return null; });
        slot.Subscribe(new TestOwner("B"), a => { calls.Add("B"); return false; }, priority: 5);
        slot.Subscribe(new TestOwner("C"), a => { calls.Add("C"); return true; });
        var r = slot.Invoke(new object?[] { 1 });
        Assert.That(calls, Is.EqualTo(new[] { "B", "A", "C" }));
        Assert.That(r, Is.EqualTo(false));
    }

    [Test]
    public void ActivationFiresOnceAndForLateListeners()
    {
        var activated = new List<string>();
        GameHooks.Activated += s => activated.Add(s.Name);
        var a = GameHooks.Register("OnA", "Test");
        GameHooks.Register("OnB", "Test");
        var owner = new TestOwner("P");
        using (a.Subscribe(owner, _ => null))
        {
        }
        a.Subscribe(owner, _ => null);
        Assert.That(activated, Is.EqualTo(new[] { "OnA" }));

        var late = new List<string>();
        GameHooks.Activated += s => late.Add(s.Name);
        Assert.That(late, Is.EqualTo(new[] { "OnA" }), "late listeners see hooks that are already active");
        Assert.That(GameHooks.RemoveAll(owner), Is.EqualTo(1));
        Assert.That(a.HasSubscribers, Is.False);
    }

    [Test]
    public void ThrowingSubscriberIsCountedAndOthersStillRun()
    {
        var slot = GameHooks.Register("OnThrow", "Test");
        var ran = false;
        slot.Subscribe(new TestOwner("Bad"), _ => throw new InvalidOperationException("boom"), 10);
        slot.Subscribe(new TestOwner("Good"), _ => { ran = true; return null; });
        Assert.That(slot.Invoke(Array.Empty<object?>()), Is.Null);
        Assert.That(ran, Is.True);
        Assert.That(slot.Subscriptions.Single(s => s.Plugin == "Bad").Stats.Failures, Is.EqualTo(1));
    }

    private sealed class Plugin
    {
        public readonly List<string> Seen = new();

        public object? OnHit(string victim, int damage)
        {
            Seen.Add("2:" + victim + ":" + damage);
            return damage > 50 ? true : null;
        }

        public void OnHit(string victim) => Seen.Add("1:" + victim);

        public void OnSpawn() => Seen.Add("spawn");

        public void OnValue(int value) => Seen.Add("v" + value);
    }

    private static MethodInfo[] Methods(string name) =>
        typeof(Plugin).GetMethods().Where(m => m.Name == name).ToArray();

    [Test]
    public void InvokerPicksOverloadByArgumentsAndTrimsExtras()
    {
        var p = new Plugin();
        var hit = HookInvoker.ForMethods(Methods("OnHit"), p);
        Assert.That(hit(new object?[] { "bear", 10 }), Is.Null);
        Assert.That(hit(new object?[] { "bear", 90 }), Is.EqualTo(true));
        Assert.That(hit(new object?[] { "wolf", "not-an-int" }), Is.Null, "falls back to the 1-parameter overload");
        Assert.That(HookInvoker.ForMethods(Methods("OnSpawn"), p)(new object?[] { "ignored", 1 }), Is.Null);
        Assert.That(HookInvoker.ForMethods(Methods("OnValue"), p)(new object?[] { null }), Is.Null, "null does not fit int: skipped");
        Assert.That(p.Seen, Is.EqualTo(new[] { "2:bear:10", "2:bear:90", "1:wolf", "spawn" }));
    }

    [Test]
    public void InvokerRethrowsTheInnerException()
    {
        var thrower = typeof(GameHookTests).GetMethod(nameof(Throws), BindingFlags.NonPublic | BindingFlags.Static)!;
        var h = HookInvoker.ForMethods(new[] { thrower }, null);
        Assert.Throws<ArgumentException>(new Action(() => h(Array.Empty<object?>())));
    }

    private static void Throws() => throw new ArgumentException("inner");
}
