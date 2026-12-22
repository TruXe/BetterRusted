// __NAME__: describe what the plugin does. Copy to betterrusted/plugins/ (hot-reloads on save).
using BetterRusted.CSharp;
using BetterRusted.Game;
using BetterRusted.Json;

[BetterPlugin("__NAME__", "0.1.0", "__AUTHOR__", Description = "Describe __NAME__ here")]
public sealed class __NAME__ : BetterPlugin
{
    private string _greeting = "Hello from __NAME__";

    protected override void OnLoad()
    {
        var config = LoadConfig(new JsonObject { ["greeting"] = _greeting });
        _greeting = config.GetString("greeting", _greeting) ?? _greeting;
        RegisterPermission("__LOWER__.use");
        ChatCommand("__LOWER__", ctx => ctx.Reply(_greeting), "__LOWER__.use", "Says hello");
    }

    // Typed BetterRusted hook (see docs/HOOKS.md for all hooks; game hooks such as OnEntityTakeDamage work by name too).
    private void OnBetterPlayerConnected(BRPlayer player) => player.Message(_greeting);
}
