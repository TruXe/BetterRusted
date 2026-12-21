using BetterRusted.Commands;
using BetterRusted.CSharp;
using BetterRusted.Json;
using BetterRusted.Logging;
using BetterRusted.Timers;
using NUnit.Framework;

namespace BetterRusted.Tests;

public class JsonTests
{
    [Test]
    public void RoundTripsNestedValuesAndAcceptsComments()
    {
        var o = BRJson.ParseObject("// header\n{ \"a\": 1, /* inline */ \"b\": [true, null, \"x\\u0041\"], \"c\": { \"d\": -2.5e1 } }");
        Assert.That(o.GetInt("a"), Is.EqualTo(1));
        var b = (List<object?>)o["b"]!;
        Assert.That(b[0], Is.EqualTo(true));
        Assert.That(b[1], Is.Null);
        Assert.That(b[2], Is.EqualTo("xA"));
        Assert.That(((JsonObject)o["c"]!).GetDouble("d"), Is.EqualTo(-25.0));
        var again = BRJson.ParseObject(BRJson.Serialize(o));
        Assert.That(BRJson.Serialize(again), Is.EqualTo(BRJson.Serialize(o)));
    }

    [Test]
    public void HtmlSensitiveCharactersAreEscaped()
    {
        var s = BRJson.Serialize(new JsonObject { ["x"] = "</script><b>&" });
        Assert.That(s, Does.Not.Contain("<").And.Not.Contain(">").And.Not.Contain("&"));
        Assert.That(((JsonObject)BRJson.Parse(s)!).GetString("x"), Is.EqualTo("</script><b>&"));
    }

    [Test]
    public void LargeIdsAreSerializedAsStrings()
    {
        Assert.That(BRJson.Serialize(new JsonObject { ["id"] = 76561198000000001UL }), Is.EqualTo("{\"id\":\"76561198000000001\"}"));
        Assert.That(BRJson.Serialize(new JsonObject { ["n"] = 42L }), Is.EqualTo("{\"n\":42}"));
    }

    [Test]
    public void TrailingCommasAreAcceptedForHandEditedConfig()
    {
        Assert.That(BRJson.ParseObject("{\"a\": [1, 2,], }").Count, Is.EqualTo(1));
    }

    [TestCase("{")]
    [TestCase("{\"a\":}")]
    [TestCase("[1,,2]")]
    [TestCase("{\"a\":1} x")]
    public void MalformedJsonThrows(string text)
    {
        Assert.That(new Action(() => { BRJson.Parse(text); }), Throws.InstanceOf<JsonParseException>());
    }
}

public class CommandTests
{
    [Test]
    public void TokenizerHandlesQuotesAndEscapes()
    {
        Assert.That(BRCommandRegistry.Tokenize("ban 7656 \"for \\\"cheating\\\" a lot\" 60"),
            Is.EqualTo(new[] { "ban", "7656", "for \"cheating\" a lot", "60" }));
        Assert.That(BRCommandRegistry.Tokenize("  a   b  "), Is.EqualTo(new[] { "a", "b" }));
        Assert.That(BRCommandRegistry.Tokenize(""), Is.Empty);
    }

    [Test]
    public void ConsoleCommandsDispatchAndUnregister()
    {
        var reg = new BRCommandRegistry();
        var owner = new TestOwner("P");
        var got = new List<string>();
        var handle = reg.RegisterConsole(owner, "demo.echo", ctx => ctx.Reply(string.Join(",", ctx.Args)));
        Assert.That(reg.TryDispatchConsole("demo.echo", new[] { "a", "b" }, null, BRCommandSource.Console, got.Add), Is.True);
        Assert.That(got, Is.EqualTo(new[] { "a,b" }));
        handle.Dispose();
        Assert.That(reg.TryDispatchConsole("demo.echo", Array.Empty<string>(), null, BRCommandSource.Console, got.Add), Is.False);
    }

    [Test]
    public void ThrowingCommandIsContained()
    {
        var reg = new BRCommandRegistry();
        reg.RegisterConsole(new TestOwner("P"), "demo.fail", _ => throw new InvalidOperationException("boom"));
        var replies = new List<string>();
        Assert.That(new Action(() => { reg.TryDispatchConsole("demo.fail", Array.Empty<string>(), null, BRCommandSource.Console, replies.Add); }), Throws.Nothing);
    }
}

public class TimerTests
{
    [Test]
    public void OnceAndEveryFireOnScheduleAndStopWithOwner()
    {
        long now = 0;
        var timers = new BRTimerService(() => now);
        var owner = new TestOwner("P");
        int once = 0, every = 0;
        timers.Once(owner, 1, () => once++);
        timers.Every(owner, 0.5, () => every++, 3);
        var second = System.Diagnostics.Stopwatch.Frequency;
        for (var i = 0; i < 10; i++)
        {
            now += second / 2;
            timers.Tick();
        }
        Assert.That(once, Is.EqualTo(1));
        Assert.That(every, Is.EqualTo(3));

        var repeating = 0;
        timers.Every(owner, 0.5, () => repeating++);
        now += second;
        timers.Tick();
        timers.RemoveAll(owner);
        now += second * 10;
        timers.Tick();
        Assert.That(repeating, Is.EqualTo(1));
    }
}

public class LogTests
{
    [TestCase("password=hunter2", "hunter2")]
    [TestCase("Authorization: Bearer abc.def", "abc.def")]
    [TestCase("Cookie: br_session=tok123", "tok123")]
    [TestCase("\"pfxPassword\": \"secret-value\"", "secret-value")]
    public void SecretsAreRedacted(string line, string secret)
    {
        Assert.That(BRLog.Redact(line), Does.Not.Contain(secret));
    }
}

public class PluginOrderTests
{
    [Test]
    public void DependenciesLoadFirstAndCyclesAreBlocked()
    {
        var deps = new Dictionary<string, List<string>>
        {
            ["App"] = new() { "Lib" },
            ["Lib"] = new() { "Base" },
            ["Base"] = new(),
            ["X"] = new() { "Y" },
            ["Y"] = new() { "X" },
            ["Orphan"] = new() { "Missing" }
        };
        var order = CSharpPluginRuntime.TopologicalOrder(deps, new HashSet<string>(deps.Keys), out var blocked);
        Assert.That(order.IndexOf("Base"), Is.LessThan(order.IndexOf("Lib")));
        Assert.That(order.IndexOf("Lib"), Is.LessThan(order.IndexOf("App")));
        Assert.That(blocked.Keys, Is.EquivalentTo(new[] { "X", "Y", "Orphan" }));
    }

    [Test]
    public void DependencyAttributesAreFoundInSource()
    {
        var src = "[BetterDependency(\"Economy\")]\n[BetterDependency( \"Kits\" )]\npublic sealed class A : BetterPlugin {}";
        Assert.That(CSharpPluginRuntime.ScanDependencies(src), Is.EquivalentTo(new[] { "Economy", "Kits" }));
    }
}
