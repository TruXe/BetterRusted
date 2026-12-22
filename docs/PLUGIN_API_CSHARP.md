# C# Plugin API

C# plugins are single `.cs` files compiled at runtime, or prebuilt `.dll` assemblies. Both live in `betterrusted/plugins/`. The complete sample is `samples/csharp/HelloWorld.cs`.

## Quick start

```csharp
using BetterRusted.Commands;
using BetterRusted.CSharp;
using BetterRusted.Game;

[BetterPlugin("Greeter", "1.0.0", "Your Name", Description = "Says hello")]
public sealed class Greeter : BetterPlugin
{
    protected override void OnLoad()
    {
        RegisterPermission("greeter.use");
        ChatCommand("hi", ctx => ctx.Reply("Hi " + ctx.Player!.Name), "greeter.use");
    }

    private void OnBetterPlayerConnected(BRPlayer player) => player.Message("Welcome " + player.Name);
}
```

Save it as `betterrusted/plugins/Greeter.cs`. The watcher notices the file within about a second, compiles it out of process and loads it. Editing and saving the file reloads it.

## Plugin declaration

| Element | Purpose |
|---|---|
| `[BetterPlugin(name, version, author)]` | Required on the class. `name` is the unique plugin name, used for config, data and admin routes. `Description` is optional. |
| `BetterPlugin` | Required base class. Exactly one per file or assembly. |
| `[BetterDependency("Other")]` | Optional, repeatable. `Other` loads first; unloading `Other` unloads this plugin first and reloads it afterwards. A missing dependency or a cycle leaves the plugin in `LoadError`. |
| `[BetterHook("OnBetterX", Priority = n)]` | Subscribes a method to a hook. Higher priority runs first; equal priorities run in subscription order. |

A method whose name equals a hook name (for example `OnBetterPlayerConnected`) is subscribed with priority 0 without an attribute.

## Lifecycle

| Member | Called |
|---|---|
| `OnLoad()` | After the instance is created and hooks are bound. Register commands, permissions, timers and routes here. |
| `OnServerReady()` | Once the server accepts connections. A plugin loaded later gets it immediately after `OnLoad`. |
| `OnUnload()` | Before unload or reload. Everything registered through the plugin is removed automatically after it returns. |

Every lifecycle call, hook call, command and timer runs on the game's main thread, inside try/catch. An exception is logged with the plugin name and never reaches the game. A hook subscriber that fails 50 times in a row is suspended; the admin panel shows it as suspended until the plugin is reloaded.

## Members of `BetterPlugin`

| Member | Description |
|---|---|
| `Name`, `Info` | Plugin name and catalog entry (state, version, load count, last error). |
| `Server` | `IGameServer`: `OnlinePlayers`, `FindPlayer`, `SendChat`, `Broadcast`, `Kick`, `Teleport`, `GiveItem`, `RunConsoleCommand`, `GetStats`. Main thread only. |
| `Players` | Shortcut for `Server.OnlinePlayers`. |
| `Permissions` | `BRPermissionService`: `HasPermission`, groups, grants. |
| `Database` | `IBRDatabase` for parameterized SQL (`QueryAsync`, `ExecuteAsync`). Throws when MySQL is not configured. |
| `Log`, `LogWarning`, `LogError` | Framework log, tagged with the plugin name. Values that look like passwords, tokens or cookies are redacted. |
| `ChatCommand(name, handler, permission, description)` | Registers `/name`. Returns an `IDisposable` to remove it early. |
| `ConsoleCommand(name, handler, permission, description)` | Registers a server console command. Also runs from the admin panel console. |
| `RegisterPermission(name)` | Declares a permission so it appears in the admin panel. |
| `HasPermission(player, name)` | Checks a permission. |
| `Once(seconds, callback)`, `Every(seconds, callback, times)` | Main-thread timers. `times = 0` repeats until destroyed or unload. |
| `Broadcast(text)` | Chat message to every player. |
| `LoadConfig(defaults)`, `SaveConfig(json)` | `betterrusted/config/plugins/<Name>.json`. Missing keys are filled from `defaults` and written back. Comments and trailing commas are accepted. |
| `GetDataAsync`, `SetDataAsync`, `DeleteDataAsync` | Per-plugin key/value strings stored in MySQL (`plugin_data`). |
| `OnMainThread(func)` | Runs work on the main thread from background code and returns a `Task`. |
| `WebRoute(method, path, role, handler)` | Adds an admin panel endpoint at `/api/ext/<plugin lowercase><path>`. |

`BRPlayer` exposes `SteamId`, `Name`, `Address`, `IsConnected`, `ConnectedAtUtc`, and the helpers `Message`, `Kick`, `Teleport`, `GiveItem`, `HasPermission`. `Handle` holds the native game object for plugins that reference game assemblies directly.

## Hooks

| Hook | Arguments | Cancellable | Result semantics |
|---|---|---|---|
| `OnBetterServerInit` | none | no | |
| `OnBetterServerReady` | none | no | Also delivered as `OnServerReady`. |
| `OnBetterServerShutdown` | none | no | Plugins are still loaded. |
| `OnBetterPlayerConnecting` | `BRConnectingInfo` (`SteamId`, `Name`, `Address`) | yes | `Cancel` rejects with a default message; `Override("reason")` rejects with that message. Bans are checked before this hook. |
| `OnBetterPlayerConnected` | `BRPlayer` | no | |
| `OnBetterPlayerDisconnected` | `BRPlayer`, `string reason` | no | |
| `OnBetterPlayerChat` | `BRPlayer`, `string text`, `BRChatChannel` | yes | `Cancel` suppresses the message; `Override("text")` replaces it. Chat commands and mutes are handled before this hook. |
| `OnBetterConsoleCommand` | `BRConsoleCall` (`Command`, `Args`, `FullText`, `Caller`) | yes | `Cancel` blocks the command; `Override("text")` blocks it and replies with the text. |
| `OnBetterEntitySpawned` | `BREntity` (`NetId`, `PrefabName`, `X`, `Y`, `Z`, `Handle`) | no | Hot path. Nothing is allocated while no plugin subscribes. |
| `OnBetterEntityKilled` | `BREntity` | no | Hot path. |
| `OnBetterPlayerDeath` | `BRPlayer victim`, `BRDeathInfo` (`Attacker`, `Weapon`, `Handle`) | yes | `Cancel` prevents the death. |
| `OnBetterPluginLoaded` | `string name` | no | |
| `OnBetterPluginUnloaded` | `string name` | no | |

A handler may take the hook's exact parameters or none, and return `void` or `BRHookResult`. `void` means `Continue`. For cancellable hooks, dispatch stops at the first `Cancel` or `Override`; lower-priority subscribers do not run.

```csharp
[BetterHook("OnBetterPlayerChat", Priority = 10)]
private BRHookResult FilterChat(BRPlayer player, string text, BRChatChannel channel) =>
    text.Contains("discord.gg") ? BRHookResult.Cancel : BRHookResult.Continue;
```

The server hooks (`OnBetterServerInit` through `OnBetterPlayerDeath`) come from hand-written Harmony patches. Their targets are checked against the game build by `HookVerify` on every install; if one is missing, that hook never fires and the server log names the patch.

### Game hooks (manifest)

Besides the typed `OnBetter*` hooks, a plugin can use any of the 400+ game hooks in [HOOKS.md](HOOKS.md) (Oxide names, raw game
objects as arguments) by naming a method after the hook, or with `[BetterHook("OnEntityTakeDamage")]`:

```csharp
// Prevents decay damage to building blocks. Return null to continue, any value to cancel.
private object? OnEntityTakeDamage(BaseCombatEntity entity, HitInfo info) =>
    entity is BuildingBlock && info.damageTypes.Get(Rust.DamageType.Decay) > 0f ? true : null;
```

Rules (the same as Oxide's): the method may declare fewer parameters than the hook passes; several overloads with the same name
are chosen per call by argument type; a call whose arguments do not fit any overload is skipped. For cancellable hooks a non-null
result skips the game method, and for methods with a result a value of the right type becomes that result. All subscribers are
called; when two return different non-null values the first one wins and the log names both plugins. A game method is only
patched once some plugin subscribes to one of its hooks.

## Commands

```csharp
ChatCommand("tp", ctx =>
{
    if (ctx.Args.Length != 3) { ctx.Reply("Usage: /tp x y z"); return; }
    ctx.Player!.Teleport(float.Parse(ctx.Args[0]), float.Parse(ctx.Args[1]), float.Parse(ctx.Args[2]));
}, "teleport.use");
```

`BRCommandContext` has `Name`, `Args` (quotes group words, `\"` escapes a quote), `Player` (null for console and admin panel), `Source` and `Reply(text)`. When `permission` is set, the framework rejects callers without it; server console and admin panel callers always pass. Reply before the handler returns: a reply sent after an `await` is lost for console and admin panel callers. Report slower results through `Log` or `player.Message`.

## Permissions

Names are lowercase dot-separated segments (`kits.vip`, `moderation.kick`). Grants may end with `.*` to cover every permission below a prefix, and `*` grants everything. Groups have a rank and an optional parent; a group inherits its parent's grants. Every player is in `default`. Checks read an in-memory snapshot and cost no I/O.

## Main thread and background work

Every game call must happen on the main thread. Database access, HTTP calls and file I/O must not. The pattern:

```csharp
private async Task RewardAsync(BRPlayer player)
{
    var rows = await Database.QueryAsync("SELECT points FROM my_points WHERE steam_id = @id",
        new Dictionary<string, object?> { ["id"] = player.SteamId });
    var points = rows.Count == 0 ? 0 : Convert.ToInt32(rows[0]["points"]);
    await OnMainThread(() => player.Message("You have " + points + " points"));
}
```

Never call `.Result` or `.Wait()` on the main thread: the work it waits for may itself need the main thread, and the server freezes. Background work queued with `OnMainThread` runs within a per-frame budget (`frameBudgetMs`, default 2 ms); the rest carries to the next frame.

## Database

`Database.QueryAsync` and `ExecuteAsync` take SQL with `@name` placeholders and a dictionary of values. Never build SQL by concatenating values. Plugins create their own tables (`CREATE TABLE IF NOT EXISTS ...` in `OnLoad` through `ExecuteAsync`). While MySQL is offline the calls throw `BRDataUnavailableException`; catch it and degrade.

## Admin panel endpoints

```csharp
WebRoute("GET", "/stats", BRAdminRole.Viewer, async request =>
    new JsonObject { ["online"] = await OnMainThread(() => Players.Count) });
```

The route is served at `/api/ext/<plugin lowercase>/stats`. Paths are lowercase segments of `a-z 0-9 _ -`. The panel applies session authentication, the minimum role, the CSRF and origin checks for non-GET methods, and writes an audit entry (`plugin.endpoint`) for every successful non-GET call. Handlers run on a background thread; return any JSON-serializable value (`JsonObject`, lists, strings, numbers). Throwing `ArgumentException` returns 400; other exceptions return 500 and are logged.

## Prebuilt DLL plugins

Build a `netstandard2.1` class library that references `BetterRusted.Core.dll` and `BetterRusted.CSharp.dll` from `betterrusted/lib` with `Private=false`, and copy the output DLL into `betterrusted/plugins/`. A `.cs` plugin may depend on a DLL plugin and the other way round.

## What the compiler sees

`.cs` plugins compile with C# 9 against every assembly loaded in the server process that has a file location: the framework, the BCL facades and the game's own assemblies. A plugin can therefore use game types directly; doing so ties it to the game build and bypasses the UNVERIFIED-isolation of `IGameServer`. Compile errors appear in the server log and in the admin panel; the previous version of the plugin stays loaded.

The compiler runs as a separate process (`betterrusted/lib/compiler/<rid>/BetterRusted.Compiler`). It needs the .NET 8 runtime unless it was published self-contained (INSTALL.md).

## Hot reload and memory

Mono cannot unload assemblies. Each reload loads a new assembly (`BRPlugin.<Name>.g<generation>.<ticks>`) and detaches the old instance from every registry, but the old code stays in memory until the server restarts. A typical plugin costs tens to a few hundred KB per reload. Reloading the same plugin thousands of times in one server session, for example from a script, grows memory without bound; restart the server periodically during heavy development. Static fields of the old assembly keep their values and are unreachable from the new one, so keep state in instance fields, config or the data store.
