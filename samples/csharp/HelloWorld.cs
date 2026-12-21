// Sample BetterRusted C# plugin. Copy it to betterrusted/plugins/ and it is compiled and loaded at runtime;
// edit and save it to hot-reload.
using System.Collections.Generic;
using System.Globalization;
using BetterRusted.Commands;
using BetterRusted.CSharp;
using BetterRusted.Game;
using BetterRusted.Json;
using BetterRusted.Plugins;

[BetterPlugin("HelloWorld", "1.0.0", "Szeiner Software Company", Description = "Greets players and counts greetings.")]
public sealed class HelloWorld : BetterPlugin
{
    private const string UsePermission = "helloworld.use";
    private string _greeting = "Welcome, {0}!";
    private int _announceMinutes = 30;
    private int _total;

    protected override void OnLoad()
    {
        var config = LoadConfig(new JsonObject
        {
            ["greeting"] = _greeting,
            ["announceMinutes"] = _announceMinutes
        });
        _greeting = config.GetString("greeting", _greeting) ?? _greeting;
        _announceMinutes = config.GetInt("announceMinutes", _announceMinutes);

        RegisterPermission(UsePermission);
        ChatCommand("hello", OnHelloCommand, UsePermission, "Says hello and shows how often you did");
        ConsoleCommand("helloworld.stats", OnStatsCommand, null, "Prints the total greeting count");

        if (_announceMinutes > 0)
        {
            Every(_announceMinutes * 60, () => Broadcast("This server runs BetterRusted. Type /hello."));
        }

        WebRoute("GET", "/stats", BRAdminRole.Viewer, async request =>
        {
            var total = await GetDataAsync("total");
            return new JsonObject { ["total"] = total ?? "0" };
        });

        _ = LoadTotalAsync();
        Log("Loaded with greeting '" + _greeting + "'");
    }

    private async System.Threading.Tasks.Task LoadTotalAsync()
    {
        try
        {
            var stored = int.TryParse(await GetDataAsync("total"), out var t) ? t : 0;
            await OnMainThread(() => _total = stored);
        }
        catch (System.Exception ex)
        {
            LogWarning("Stored total unavailable: " + ex.Message);
        }
    }

    [BetterHook("OnBetterPlayerConnected")]
    private void OnPlayerConnected(BRPlayer player)
    {
        Once(5, () =>
        {
            if (player.IsConnected)
            {
                player.Message(string.Format(CultureInfo.InvariantCulture, _greeting, player.Name));
            }
        });
    }

    private void OnHelloCommand(BRCommandContext ctx)
    {
        var player = ctx.Player;
        if (player == null)
        {
            return;
        }
        // Data access runs off the main thread; game calls are marshalled back with OnMainThread.
        var key = "count." + player.SteamId.ToString(CultureInfo.InvariantCulture);
        _ = CountAsync(key, player);
    }

    private async System.Threading.Tasks.Task CountAsync(string key, BRPlayer player)
    {
        try
        {
            var count = int.TryParse(await GetDataAsync(key), out var n) ? n + 1 : 1;
            await SetDataAsync(key, count.ToString(CultureInfo.InvariantCulture));
            var total = await OnMainThread(() =>
            {
                _total++;
                player.Message("Hello " + player.Name + ", you said hello " + count + " time(s).");
                return _total;
            });
            await SetDataAsync("total", total.ToString(CultureInfo.InvariantCulture));
        }
        catch (System.Exception ex)
        {
            LogError("Counting failed", ex);
        }
    }

    // Replies must be sent before the handler returns; slower database work reports through the log.
    private void OnStatsCommand(BRCommandContext ctx)
    {
        ctx.Reply("HelloWorld: " + _total + " greetings so far. Per-player statistics follow in the log.");
        _ = LogPlayerStatsAsync();
    }

    private async System.Threading.Tasks.Task LogPlayerStatsAsync()
    {
        try
        {
            var rows = await Database.QueryAsync(
                "SELECT COUNT(*) AS players FROM plugin_data WHERE plugin = @p AND data_key LIKE 'count.%'",
                new Dictionary<string, object?> { ["p"] = Name });
            Log(rows[0]["players"] + " players have greeted");
        }
        catch (System.Exception ex)
        {
            LogError("Statistics query failed", ex);
        }
    }

    protected override void OnUnload() => Log("Unloaded");
}
