# Plugin development

BetterRusted runs three kinds of plugins side by side:

| Kind | Language | Folder on the server | Reference |
|---|---|---|---|
| C# | `BetterPlugin` | `betterrusted/plugins/*.cs` (compiled on the server) or prebuilt `.dll` | [PLUGIN_API_CSHARP.md](PLUGIN_API_CSHARP.md) |
| Oxide | `RustPlugin` / `CovalencePlugin` | `betterrusted/oxide/plugins/*.cs` | [OXIDE_COMPAT.md](OXIDE_COMPAT.md) |
| Native | C++ (C ABI) | `betterrusted/native/*.dll` / `*.so` | [PLUGIN_API_CPP.md](PLUGIN_API_CPP.md) |

All three hot-reload when their file changes, and all appear in the admin panel with hook statistics and the profiler.

## Start a plugin

```powershell
.\tools\new-plugin.ps1 -Name RaidAlarm -Kind native -Author "You"     # native/plugins/RaidAlarm + CMake entry
.\tools\new-plugin.ps1 -Name RaidAlarm -Kind csharp -OutDir .\work      # BetterPlugin skeleton
.\tools\new-plugin.ps1 -Name RaidAlarm -Kind oxide  -OutDir .\work      # Oxide RustPlugin skeleton
```

On Linux: `tools/new-plugin.sh RaidAlarm native "You"`. The templates (`templates/`) include a config with defaults, a
permission, a chat command and a hook; the native one also has a capability manifest.

## Find the right hook

- [HOOKS.md](HOOKS.md) lists every hook: the typed `OnBetter*` hooks and 400+ game hooks with Oxide names (generated from the
  manifests; do not edit). [HOOKS_NOT_IMPORTED.md](HOOKS_NOT_IMPORTED.md) lists Oxide hook points that are not available and why.
- `BetterRusted.HookVerify sig <server>\RustDedicated_Data\Managed <Type> <Method|*>` prints the exact signatures of a game
  method, field or property, so patches and manifest entries never rely on guessed names.
- A new game hook is data: add an entry to a JSON file in `src/BetterRusted.Rust/Hooks/manifest/` (or, without rebuilding, to
  `betterrusted/config/hooks/*.json` on the server). Format and semantics: [ARCHITECTURE.md](ARCHITECTURE.md) section 12.
  `HookVerify verify` checks it against the game build.

## Test without a server

`BetterRusted.Testing` (project `src/BetterRusted.Testing`) runs plugins against a fake game that records everything:

```csharp
using var h = new PluginHarness();
h.Game.WithItem("wood", "Resources", 1000);
var plugin = h.Load<MyPlugin>();                       // C#: binds hooks, calls OnLoad
Assert.That(h.LoadNative("build/plugins/out/MyNative.dll", out var error), error);   // native: the real library
var alice = h.Connect(76561198000000001, "alice");      // raises OnBetterPlayerConnected
h.ChatCommand(alice, "/kit starter");                   // replies land in h.Game.Chat
h.Advance(60);                                          // manual clock: runs due timers
Assert.That(h.Game.GivenItems, Has.Count.EqualTo(3));
```

The harness uses a temporary `betterrusted/` folder (write configs with `h.WriteConfig`), its own permission service and command
registry, and restores everything on `Dispose`. Native libraries are loaded through the real host, so host functions, configs,
timers and hooks behave as on the server. Examples: `tests/BetterRusted.Tests/HarnessExampleTests.cs` (a C# plugin, BetterStacks
and BetterChat). Game methods that need the real engine (spawning, physics) are recorded, not simulated.

## Check Oxide plugins offline

```
BetterRusted.HookVerify oxide-check <server>\RustDedicated_Data\Managed <BetterRusted bin> <BetterRusted.Compiler.exe> <plugin folder> src\BetterRusted.Rust\Hooks\manifest [report.md]
```

compiles every `.cs` in the folder exactly like the server and lists compile errors and hook methods BetterRusted does not raise.
It works for `BetterPlugin` files too.

## Measure

The admin panel's **Profiler** shows what each plugin costs per hook, timer and command (last minute and total), and the
**watchdog** unloads plugins that keep throwing or block the main thread.
