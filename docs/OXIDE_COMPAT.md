# Oxide plugin compatibility

BetterRusted runs unmodified Oxide/uMod plugins (`RustPlugin` and `CovalencePlugin`) next to its own C# and C++ plugins.
They appear in the admin panel's plugin list, use BetterRusted's permission groups (so groups edited in the panel apply to
Oxide permissions too), and their hooks are counted in the same per-plugin statistics.

## Folders

Everything Oxide-specific lives under `betterrusted/oxide/` so that it never collides with BetterRusted's own plugins (uMod's
*Kits* and BetterRusted's native *Kits* can coexist):

| Oxide | BetterRusted |
|---|---|
| `oxide/plugins/*.cs` | `betterrusted/oxide/plugins/*.cs` |
| `oxide/config/<Plugin>.json` | `betterrusted/oxide/config/<Plugin>.json` |
| `oxide/data/` | `betterrusted/oxide/data/` |
| `oxide/lang/<lang>/<Plugin>.json` | `betterrusted/oxide/lang/<lang>/<Plugin>.json` |
| `oxide/logs/` | `betterrusted/oxide/logs/` |

Migrating a server: copy the four Oxide folders into `betterrusted/oxide/` and remove the Oxide DLLs from `RustDedicated_Data/Managed`
(running both frameworks at once patches the same methods twice).

Plugins hot reload when their file changes; a plugin that fails to compile keeps its previous version running.

## What is implemented

| Area | API |
|---|---|
| Helpers | `Hash<,>`, `player.IPlayer`, `IsSteamId()`, `ToSentence`, `Sanitize`, `TitleCase`, `SentenceCase`, array `Contains`, `Utility`, `Oxide.Core.Random`, `Formatter`, `RustCore.FindPlayer*`, `RustConsolePlayer`, `AddCovalenceCommand`, `Log`/`LogWarning`/`LogError`, `HarmonyInstance` (patches removed on unload), `plugins.Find`/`GetAll`, `Interface.Oxide.LoadPlugin`/`UnloadPlugin`/`ReloadPlugin`, `Player` ban/unban/kick helpers |
| Plugin model | `RustPlugin`, `CovalencePlugin`, `CSharpPlugin`, `[Info]`, `[Description]`, `[PluginReference]` (by field name or explicit name, refreshed when plugins load or unload), `[HookMethod]`, `Init` / `Loaded` / `Unload`, `OnServerInitialized(bool initial)` (also called with `false` for plugins loaded later), `OnPluginLoaded` / `OnPluginUnloaded`, `Subscribe` / `Unsubscribe`, `Plugin.Call` / `Call<T>`, `Interface.CallHook` / `Interface.Call<T>` (custom inter-plugin hooks work) |
| Hooks | Every manifest hook by method name with Oxide's rules: fewer parameters allowed, overloads chosen by argument type, non-null result cancels or overrides, conflicting results logged. See [HOOKS.md](HOOKS.md) (407 Oxide hooks on 460 game methods plus the derived hooks below). |
| Config | `Config` (`DynamicConfigFile`: indexers, `Get<T>`, `Set`, `ReadObject<T>`, `WriteObject`, `Save`, `Load`), `LoadDefaultConfig`, `LoadConfig`, `SaveConfig` overrides |
| Data | `Interface.Oxide.DataFileSystem` (`ReadObject<T>`, `WriteObject`, `GetFile`, `GetDatafile`, `ExistsDatafile`, `GetFiles`) |
| Lang | `lang.RegisterMessages` (merges new keys into existing files), `GetMessage`, `GetMessages`, `GetLanguage`, `SetLanguage`, `GetLanguages`, server language |
| Permissions | `permission.*`: register, user and group checks, grant/revoke, groups (create, remove, title, rank, parent), backed by BetterRusted permissions |
| Timers | `timer.Once` / `In` / `Repeat` / `Every` / `NextFrame`, `Timer.Destroy` / `Reset`, `NextTick`, `NextFrame` |
| Commands | `[ChatCommand]`, `[ConsoleCommand]` (a real `ConsoleSystem.Arg` is passed; `global.` prefix optional), covalence `[Command]` + `[Permission]`, `cmd.AddChatCommand` / `AddConsoleCommand` (callback or method name) |
| Covalence | `IPlayer` (Rust players and the server console), `covalence.Players` (`FindPlayer`, `FindPlayerById`, `Connected`, `All`), `covalence.Server`, `OnUserConnected` / `OnUserDisconnected` / `OnUserChat` / `OnUserRespawned` / `OnUserSleep` / `OnUserSleepEnded` |
| Rust helpers | `rust.*` (`BroadcastChat`, `SendChatMessage`, `RunServerCommand`, `RunClientCommand`, `FindPlayer*`, `QuoteSafe`), `PrintToChat`, `SendReply` (player and console), `PrintToConsole`, `Puts`, `PrintWarning`, `PrintError`, `LogToFile` |
| UI | `CuiHelper` (`AddUi`, `DestroyUi`, `ToJson`, `GetGuid`), `CuiElementContainer`, `CuiPanel`, `CuiLabel`, `CuiButton`, `CuiInputField` and every component type including countdown, outline, raw image, cursor and keyboard |
| Web | `webrequest.Enqueue` / `EnqueueGet` / `EnqueuePost` / `EnqueuePut` (callback on the main thread, dropped if the plugin unloaded) |

Compilation: C# `latest`, nullable analysis off, symbols `RUST`, `OXIDE` and `BETTERRUSTED` defined. Plugins compile against every
assembly the server has loaded, so `Newtonsoft.Json`, `UnityEngine`, `Facepunch` and `ProtoBuf` work as under Oxide.

## Derived hooks

These hooks read values that only exist inside the game method, so they cannot come from the data manifest. BetterRusted raises
them from hand-written patches with Oxide's names and arguments:

`OnServerInitialized`, `OnServerShutdown`, `OnPlayerConnected`, `OnPlayerDisconnected`, `OnPlayerChat`, `OnServerCommand`,
`CanClientLogin`, `CanUserLogin`, `OnUserApproved`, `OnLootEntity`, `CanBuild`, `OnEntityBuilt`, `OnDispenserGather`,
`OnDispenserBonus`, `OnFrame`.

## Known gaps

- **Hooks inside methods.** 407 Oxide hook points are not available (list: [HOOKS_NOT_IMPORTED.md](HOOKS_NOT_IMPORTED.md)): they
  read local variables, modify IL ("Modify" hooks) or target compiler-generated methods. Oxide injects IL at an offset; Harmony
  prefixes and postfixes cannot reach those values. Widely used ones that are still missing include `OnItemCraft`,
  `OnPlayerRespawn`, `OnCodeEntered`, `OnItemDropped`, `OnWeaponFired`, `OnMeleeAttack`, `OnPlayerVoice` and `OnPlayerBanned`.
  Each needs a hand-written patch or transpiler; a plugin that uses one loads fine but never receives that hook.
- **Approximate placement.** Oxide hooks that sit inside a method run at its start (cancellable hooks) or end (notification
  hooks). They are marked *approximate* in HOOKS.md. A cancellable hook may therefore fire before the game's own validation.
- **Small methods.** 28 hook targets are small enough for the JIT to inline them, which would bypass a Harmony patch; they
  are not imported (listed with "inline risk").
- **Not implemented:** protobuf-net and websocket-sharp (bundled by Oxide), `CuiDraggableComponent` / scroll view UI types,
  `Oxide.Core.Database` (SQLite/MySQL libraries), `Oxide.Core.Libraries.Time`, the `Oxide.Ext.*` extension
  APIs (Discord, Chaos), plugin-side Harmony `[AutoPatch]` (the attribute is accepted; the plugin must apply its patches itself),
  `IPlayer.BanTimeRemaining` (always zero), `Permission.GetPermissionUsers` (empty).
- **Console commands** are matched by the name typed first on the line (`mycmd` and `global.mycmd` both work); Rust's own
  console autocomplete does not list them.

## Checking plugins offline

`BetterRusted.HookVerify oxide-check` compiles a folder of plugins exactly like the server does and lists, per plugin, compile
errors and declared hook methods BetterRusted does not raise:

```
BetterRusted.HookVerify oxide-check <server>\RustDedicated_Data\Managed <BetterRusted bin dir> <BetterRusted.Compiler.exe> <plugin dir> src\BetterRusted.Rust\Hooks\manifest [report.md]
```

## Private game members

Oxide plugins are compiled against game assemblies whose members are all public, so many use private fields and methods
directly (`item._condition`, `StringPool.toString`, `BaseNetworkable.isSpawned`, ...). BetterRusted does the same at compile time:
`betterrusted/oxide/.publicized/` holds public copies of `Assembly-CSharp.dll` and `Assembly-CSharp-firstpass.dll`, created
once per game build with the game's own Mono.Cecil. Only the game's own assemblies are publicized; publicizing `Facepunch.*` exposes
internal extension methods that make common calls ambiguous.

At run time the game's Mono enforces field access (it ignores `IgnoresAccessChecksTo`), and swapping a publicized
`Assembly-CSharp.dll` into the game crashes Unity at startup (tested on a copy; the game files are never changed). Instead,
after compiling, the **access bridge** rewrites each plugin: every read, write and address-of of a non-public game field goes
through a Harmony field reference (`OxideAccess.Ref<T>` / `StaticRef<T>`), which skips visibility checks. Fields of value-type
owners and fields whose type is itself non-public are left as they are (rare). No `MethodAccessException` was seen in testing,
so method calls are not rewritten.

`// Requires: OtherPlugin` is supported: the required plugin compiles first, the plugin compiles against its types, and it is
unloaded and recompiled with it.

## Compatibility with the 50 most-downloaded uMod plugins

Tested 2026-12-22 against Rust build 27502668: the 50 most-downloaded Rust plugins from umod.org (one, SpawnHeli, failed to
download). The plugin files are not part of the repository.

| Stage | Result |
|---|---|
| Compile (`HookVerify oxide-check`) | 36 of 49 |
| Load and run on a server copy | 36 of 36 compiled plugins loaded; 0 access exceptions; no hook threw during start-up and a few minutes of running |

The 13 that do not compile:

| Reason | Plugins |
|---|---|
| Written for another Rust build (types or members this build does not have: `EncryptedValue<>`, `SetFlag`, `Pool.GetList`, `ItemCraftTask.cancelled`, `BurstUtil.Get`, `ItemModCookable.CanBeCookedByAtTemperature`). They fail on Oxide on this build too. | Backpacks, ServerRewards, HumanNPC, BuildingActions, CraftingController, MagicLoot, QuickSmelt, Vanish, ZoneManager, VehicleLicence |
| Needs a library Oxide bundles: protobuf-net | BetterLoot |
| Needs a library Oxide bundles: websocket-sharp | GUIShop |
| Uses a newer UI component BetterRusted does not implement yet (`CuiDraggableComponent`) | ZLevelsRemastered |

So every plugin written for the current game build, except the three with missing libraries or UI types, compiles and loads.
Gameplay behaviour of each plugin was not tested with players.

The five samples in `samples/oxide` also compile and load ([OXIDE_COMPAT_SAMPLES.md](OXIDE_COMPAT_SAMPLES.md)).
