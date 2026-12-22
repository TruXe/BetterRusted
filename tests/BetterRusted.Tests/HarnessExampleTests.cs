using BetterRusted.CSharp;
using BetterRusted.Game;
using BetterRusted.Hooks;
using BetterRusted.Permissions;
using BetterRusted.Testing;
using NUnit.Framework;

namespace BetterRusted.Tests;

/// <summary>
/// Examples of testing plugins without a server (BetterRusted.Testing). The C# plugin is defined here; the native tests load the
/// real BetterStacks and BetterChat libraries built by CMake (build/plugins/out) and are skipped when those are not built.
/// </summary>
[NonParallelizable]
public class HarnessExampleTests
{
    [BetterPlugin("Greeter", "1.0.0", "tests")]
    public sealed class Greeter : BetterPlugin
    {
        public int Greeted;

        protected override void OnLoad()
        {
            ChatCommand("hi", ctx => ctx.Reply("Hi " + ctx.Player!.Name + ", " + Greeted + " greeted so far"));
            Every(60, () => Broadcast("Greeted " + Greeted + " players"));
        }

        private void OnBetterPlayerConnected(BRPlayer player)
        {
            Greeted++;
            player.Message("Welcome " + player.Name);
        }

        private BRHookResult OnBetterPlayerChat(BRPlayer player, string text, BRChatChannel channel) =>
            text.Contains("badword") ? BRHookResult.Cancel : BRHookResult.Continue;
    }

    [Test]
    public void CSharpPluginHooksCommandsAndTimers()
    {
        using var h = new PluginHarness();
        var plugin = h.Load<Greeter>();
        var alice = h.Connect(76561198000000001, "alice");
        Assert.That(plugin.Greeted, Is.EqualTo(1));
        Assert.That(h.Game.Chat.Last().text, Is.EqualTo("Welcome alice"));

        Assert.That(h.ChatCommand(alice, "/hi"), Is.True);
        Assert.That(h.Game.Chat.Last().text, Is.EqualTo("Hi alice, 1 greeted so far"));

        Assert.That(h.Say(alice, "a badword here").Action, Is.EqualTo(BRHookAction.Cancel));
        Assert.That(h.Say(alice, "hello").Action, Is.EqualTo(BRHookAction.Continue));

        h.Advance(59);
        Assert.That(h.Game.Broadcasts, Is.Empty);
        h.Advance(2);
        Assert.That(h.Game.Broadcasts, Is.EqualTo(new[] { "Greeted 1 players" }));
    }

    private static string? NativeLibrary(string name)
    {
        var dir = TestContext.CurrentContext.TestDirectory;
        for (var d = new DirectoryInfo(dir); d != null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "build", "plugins", "out", name + (OperatingSystem.IsWindows() ? ".dll" : ".so"));
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    [Test]
    public void NativeBetterStacksScalesStacksAndRestoresThem()
    {
        var lib = NativeLibrary("BetterStacks") ?? throw new IgnoreException("BetterStacks is not built (cmake --build build/plugins)");
        var h = new PluginHarness();
        try
        {
            h.Game.WithItem("wood", "Resources", 1000).WithItem("rifle.ak", "Weapon", 1).WithItem("bandage", "Medical", 3)
                .WithItem("scrap", "Items", 1000).WithItem("cloth", "Resources", 1000);
            h.WriteConfig("BetterStacks", "{\"Multiplier\": 2, \"Categories\": {\"Medical\": 5}, \"Items\": {\"scrap\": 5000}, \"Exclude\": [\"cloth\"]}");
            Assert.That(h.LoadNative(lib, out var error), Is.True, error);
            Assert.That(h.Game.ItemDefinitions.Single(i => i.Shortname == "wood").Stack, Is.EqualTo(2000));
            Assert.That(h.Game.ItemDefinitions.Single(i => i.Shortname == "rifle.ak").Stack, Is.EqualTo(1), "items that do not stack stay at 1");
            Assert.That(h.Game.ItemDefinitions.Single(i => i.Shortname == "bandage").Stack, Is.EqualTo(15), "category multiplier");
            Assert.That(h.Game.ItemDefinitions.Single(i => i.Shortname == "scrap").Stack, Is.EqualTo(5000), "exact item size");
            Assert.That(h.Game.ItemDefinitions.Single(i => i.Shortname == "cloth").Stack, Is.EqualTo(1000), "excluded");
        }
        finally
        {
            h.Dispose();
        }
    }

    [Test]
    public void NativeBetterChatAddsGroupPrefixes()
    {
        var lib = NativeLibrary("BetterChat") ?? throw new IgnoreException("BetterChat is not built (cmake --build build/plugins)");
        using var h = new PluginHarness();
        BRServices.Permissions.SaveGroup(new BRGroup("vip", "VIP", 10, null, "[VIP]", "#ffaa00"));
        var bob = h.Connect(76561198000000002, "bob");
        BRServices.Permissions.SetPlayerGroup(bob.SteamId, "vip", true);
        Assert.That(h.LoadNative(lib, out var error), Is.True, error);
        var fmt = h.FormatChat(bob, "hello");
        Assert.That(fmt.Name, Does.Contain("[VIP]"));
        Assert.That(fmt.Name, Does.Contain("#ffaa00"));
        Assert.That(fmt.Name, Does.EndWith("bob"));
    }
}
