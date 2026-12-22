# Native (C/C++) Plugin API

Native plugins are shared libraries (`.dll` on Windows, `.so` on Linux) in `betterrusted/native/`. They talk to the host only through the C ABI in `native/include/betterrusted_api.h`. The optional C++17 header `native/sdk/betterrusted.hpp` wraps it. The sample is `native/samples/HelloNative/`.

ABI version: `BR_API_VERSION 1`. The host refuses a plugin whose `br_plugin_meta.api_version` differs from its own.

Revision 1.1 appends members to `br_hook_args` (144 bytes) and `br_host_api` (328 bytes, `BR_HOST_API_SIZE_1_1`) without moving any 1.0 member, so 1.0 plugins keep working on a 1.1 host. A plugin built with the 1.1 SDK refuses to load on a 1.0 host (`br_plugin_init` returns -1). Ready-made plugins using 1.1 are in `native/plugins/` (see its README).

## Rules

- Only C types cross the boundary. No C++ types, exceptions or `longjmp` across it. The SDK's exports catch every exception.
- Strings are UTF-8 with an explicit byte length (`br_string`, or pointer plus `size_t`). They need not be NUL-terminated, except the static strings in `br_plugin_meta`.
- Every export is called on the game's main thread. Host functions other than `log` must be called on the main thread, from inside an export or a command callback; from another thread they return `BR_ERR_WRONG_THREAD`. `log` is safe from any thread.
- A crash inside a native plugin (segfault, abort, stack overflow) terminates the game server. The host validates everything it receives, but it cannot isolate native code running in its own process. Test native plugins on a staging server.

## Memory ownership

| Data | Owner | Lifetime |
|---|---|---|
| `br_hook_args` and its strings | host | the `br_plugin_on_hook` call only; copy what you keep |
| command `args` | host | the command callback only |
| `br_buffer` filled by `run_console` or `kv_get` | host | until released exactly once with `host->free_buffer` (never `free`/`delete`) |
| strings passed to host functions | plugin | read during the call only |
| `br_plugin_meta` and its strings | plugin | until `br_plugin_shutdown` returns |
| `const br_host_api*` | host | until `br_plugin_shutdown` returns |

`free_buffer` zeroes the buffer, and calling it again on a zeroed buffer is safe.

## Required exports

```c
BR_EXPORT const br_plugin_meta* BR_CALL br_plugin_info(void);
BR_EXPORT int32_t BR_CALL br_plugin_init(const br_host_api* host, br_plugin_handle self);
BR_EXPORT void    BR_CALL br_plugin_shutdown(void);
BR_EXPORT int32_t BR_CALL br_plugin_on_hook(const br_hook_args* args);
```

| Export | Contract |
|---|---|
| `br_plugin_info` | Returns static metadata: `struct_size = sizeof(br_plugin_meta)`, `api_version = BR_API_VERSION`, `name` (1 to 64 of `A-Z a-z 0-9 _`, unique), `version`, `author`, `description`. Called before `init`; must have no side effects. |
| `br_plugin_init` | Register commands, permissions and hook subscriptions here. Keep `host` and `self`. Return `BR_OK` to load; any other value unloads the library and records the error. |
| `br_plugin_shutdown` | Release resources. After it returns, the host unregisters everything the plugin registered and closes the library. |
| `br_plugin_on_hook` | Called for each subscribed hook. Return `BR_HOOK_CONTINUE` or `BR_HOOK_CANCEL`. |

`BR_CALL` is `__cdecl` on Windows and the platform default elsewhere. Build with hidden default visibility and `BR_EXPORT` on the four exports only.

## Host functions (`br_host_api`)

Check `struct_size` before using a member added in a later minor revision. All functions return `br_status` unless noted.

| Function | Description |
|---|---|
| `log(self, level, message, len)` | Writes a log line tagged with the plugin name. `BR_LOG_DEBUG`, `INFO`, `WARNING`, `ERROR`. Any thread. |
| `register_command(self, is_chat, name, name_len, permission, permission_len, fn, user_data)` | Registers `/name` (`is_chat = 1`) or a console command (`is_chat = 0`). `permission` may be NULL with length 0. `BR_ERR_CONFLICT` when the name is taken. |
| `command_reply(self, invocation, text, len)` | Replies to the command invoker. Only inside the callback, with the `invocation` it received. |
| `subscribe_hook(self, hook, priority)` | Subscribes to a `br_hook_id`. Higher priority runs first among all plugins, C# and native. |
| `register_permission(self, permission, len)` | Declares a permission for the admin panel. |
| `has_permission(self, steam_id, permission, len)` | Returns 1, 0, or a negative status. |
| `send_chat(self, steam_id, text, len)` | Chat to one player; `steam_id = 0` broadcasts. `BR_ERR_NOT_FOUND` when the player is offline. |
| `run_console(self, command, len, out)` | Runs a server console command. `out` may be NULL; otherwise release it with `free_buffer`. |
| `kv_get(self, key, key_len, out)` | Reads a stored value. `BR_ERR_NOT_FOUND` when missing. |
| `kv_set(self, key, key_len, value, value_len)` | Stores a value (up to 1 MiB). Visible to `kv_get` at once; written to MySQL asynchronously. |
| `kv_delete(self, key, key_len)` | Deletes a stored value. |
| `free_buffer(buffer)` | Releases a host buffer. Returns nothing. |

### 1.1 host functions

Functions that fill a `br_buffer` return JSON. Game functions return `BR_ERR_UNAVAILABLE` without a game, `BR_ERR_NOT_FOUND` for an offline player or unknown entity and `BR_ERR_INVALID_ARGUMENT` for an unknown item or prefab (logged as a warning).

| Function | Description |
|---|---|
| `hook_set_string(self, field, text, len)` | Output of the hook being dispatched: `BR_FIELD_TEXT` (PLAYER_CHAT replaces the message; PLAYER_CHAT_FORMAT the shown message), `BR_FIELD_PLAYER_NAME`, `BR_FIELD_NAME_COLOR` (PLAYER_CHAT_FORMAT). Only inside `br_plugin_on_hook`. |
| `hook_set_amount(self, amount)` | Output of `BR_HOOK_GATHER`: the amount the player receives (0 gives nothing). |
| `config_load(self, defaults, len, out)` | Loads `config/plugins/<Name>.json` (the admin panel's plugin config editor), fills missing keys from the `defaults` object and writes them back. A malformed file is never overwritten. |
| `player_groups(self, steam_id, out)` | `[{"name","title","rank","chatPrefix","chatColor"}]`, highest rank first, always including `default`. |
| `give_item(self, steam_id, item, len, amount, skin, container)` | `BR_OK`, or `BR_ITEM_DROPPED` (1) when the inventory was full. `container`: `BR_CONTAINER_MAIN`, `BELT`, `WEAR`. |
| `cui_add(self, steam_id, json, len)`, `cui_destroy(self, steam_id, name, len)` | Rust CUI (the JSON array the client accepts for `AddUI`). Button `command`s run as console commands of that player: register them with `register_command(is_chat = 0)`. |
| `container_items(self, net_id, out)` | `[{"slot","item","amount","category","maxStack","skin"}]` of a storage or loot container. |
| `container_set_amount(self, net_id, slot, amount)` | Sets a stack (clamped to max stack); 0 removes the item. |
| `container_add(self, net_id, item, len, amount)` | `BR_OK` or `BR_CONTAINER_FULL` (1). |
| `spawn_entity(self, prefab, len, x, y, z, rot_y, out_net_id)` | Spawns a prefab. Spawned entities are not saved; spawn them again at every start. |
| `kill_entity(self, net_id)` | Destroys an entity. |
| `monuments(self, out)` | `[{"name" (prefab path),"display","x","y","z","rotY"}]`, after the world loaded. |
| `player_state(self, steam_id, out)` | `{"x","y","z","alive","authLevel","yaw"}` of a connected player. |
| `vending_orders(self, net_id, out)` | `[{"sell","sellAmount","currency","currencyAmount","category","blueprint"}]` of an NPC vending machine. |
| `vending_add_orders(self, net_id, json, len)` | Appends orders to an NPC vending machine keeping its own; `BR_VENDING_FULL` (1) when it would exceed 7. Added orders restock after every trade. |
| `items(self, out)` | `[{"item","name","category","stack","originalStack"}]` of every item definition. |
| `item_set_stack(self, item, len, size)` | Sets a stack size (1-1000000); the game's original stays in `originalStack`. |
| `timer_start(self, seconds, repeat, fn, user_data, out_id)`, `timer_stop(self, id)` | Main-thread timers (0.05 s to 1 day), stopped when the plugin unloads. SDK: `Host::StartTimer(seconds, repeat, std::function)`. |
| `online_players(self, out)` | `[{"id","name"}]` of connected players. |
| `map_marker_add(self, x, z, radius, rgb, alpha, out_id)`, `map_marker_update(self, id, radius, rgb, alpha)` | Filled translucent circles on the map (radius in metres, 0xRRGGBB). Not saved; re-send them periodically so players who connect later get the colors. |
| `team_share_configure(self, kinds, default_enabled)` | Team authorization sharing for `BR_SHARE_*` kinds (tool cupboards, code locks, key locks, turrets): a player counts as authorized when a sharing team mate is. Covers existing buildings; 0 turns it off. |
| `team_share_set_player(self, steam_id, enabled)` | Per-player switch for sharing their authorizations. |
| `vending_setup(self, net_id, json, len)` | Sets 1-7 fixed-price trades on an NPC vending machine (`{"name","infinite","orders":[{"sell","sellAmount","currency","currencyAmount"}]}`); `infinite` refills the stock after every trade. |
| `terrain_height(self, x, z, out_y)` | Terrain height; sea level is 0. |
| `entities_in_radius(self, x, y, z, radius, out)` | `[{"id","prefab","owner","x","y","z","rotY"}]` of networked entities (real players excluded, NPCs included) within `radius` (at most 2000) metres; `owner` is 0 for map entities. |

The key/value store is per plugin and lives in MySQL (`plugin_data`). It is loaded into memory before `br_plugin_init`. If MySQL is offline at that moment the plugin starts with an empty store and a warning is logged; values set then overwrite stored values with the same key once MySQL returns.

### Status codes

| Code | Value | Meaning |
|---|---|---|
| `BR_OK` | 0 | success |
| `BR_ERR_INVALID_ARGUMENT` | -1 | NULL pointer, bad length, bad name |
| `BR_ERR_NOT_FOUND` | -2 | missing key, offline player |
| `BR_ERR_UNAVAILABLE` | -3 | game layer or database unavailable |
| `BR_ERR_CONFLICT` | -4 | name already registered |
| `BR_ERR_INTERNAL` | -5 | host-side failure (logged) |
| `BR_ERR_WRONG_THREAD` | -6 | called off the main thread |
| `BR_ERR_UNKNOWN_HANDLE` | -7 | `self` or `invocation` is not valid |

## Hooks

Unused fields of `br_hook_args` are zero or empty. `struct_size` is the size the host built; fields past what your header knows are ignored safely.

| Id | Value | Fields | Cancel |
|---|---|---|---|
| `BR_HOOK_SERVER_INIT` | 1 | none | no |
| `BR_HOOK_SERVER_READY` | 2 | none | no |
| `BR_HOOK_SERVER_SHUTDOWN` | 3 | none | no |
| `BR_HOOK_PLAYER_CONNECTING` | 4 | `steam_id`, `player_name`, `text` = IP address | rejects the connection |
| `BR_HOOK_PLAYER_CONNECTED` | 5 | `steam_id`, `player_name`, `text` = IP address | no |
| `BR_HOOK_PLAYER_DISCONNECTED` | 6 | `steam_id`, `player_name`, `text` = reason | no |
| `BR_HOOK_PLAYER_CHAT` | 7 | `steam_id`, `player_name`, `text` = message, `channel` | suppresses the message |
| `BR_HOOK_CONSOLE_COMMAND` | 8 | `steam_id` = caller or 0, `text` = full command line | blocks the command |
| `BR_HOOK_ENTITY_SPAWNED` | 9 | `entity_net_id`, `entity_prefab`, `x`, `y`, `z` | no |
| `BR_HOOK_ENTITY_KILLED` | 10 | `entity_net_id`, `entity_prefab`, `x`, `y`, `z` | no |
| `BR_HOOK_PLAYER_DEATH` | 11 | `steam_id` = victim, `other_steam_id` = attacker or 0, `text` = weapon | prevents the death |
| `BR_HOOK_PLAYER_CHAT_FORMAT` (1.1) | 12 | `steam_id`, `player_name` = escaped name, `text` = escaped message, `channel`; set outputs with `hook_set_string` | no |
| `BR_HOOK_GATHER` (1.1) | 13 | `steam_id`, `text` = item shortname, `entity_net_id`/`entity_prefab` = source, `amount`, `kind` (`br_gather_kind`); set `hook_set_amount` | no |
| `BR_HOOK_LOOT_SPAWNED` (1.1) | 14 | `entity_net_id`, `entity_prefab`, `x`, `y`, `z` after a loot container was filled (start and refresh) | no |
| `BR_HOOK_PLAYER_RESPAWNED` (1.1) | 15 | `steam_id`, `player_name`, after the default items were given | no |
| `BR_HOOK_ENTITY_DAMAGE` (1.1) | 18 | a player deals damage (directly or through an owned turret, trap, fire): `other_steam_id` = attacker, `attacker_x/y/z`, `steam_id` = victim player or 0, `owner_id` = victim owner, `entity_*`/`x,y,z` = victim, `text` = damage type, `amount`, `kind` = `br_victim_kind` | no damage |
| `BR_HOOK_WORLDGEN_MONUMENT` (1.1) | 17 | `entity_prefab` = monument prefab path while a new procedural map is generated | excluded from the generated map (no space or roads for it) |
| `BR_HOOK_WORLD_PREFAB` (1.1) | 16 | `entity_prefab` = prefab path, `text` = category, `x`, `y`, `z`, while the map loads (native plugins load before the world) | the prefab is not spawned |

`BR_HOOK_CANCEL` on a non-cancellable hook is ignored. Native and C# subscribers share one priority order per hook. The game-side sources of these hooks are UNVERIFIED Harmony patches (ARCHITECTURE.md section 9).

Struct layout on 64-bit targets, checked by the test suite against the managed mirror: `br_hook_args` 144 bytes (`text` at 32, `entity_prefab` at 72, `x` at 88, `amount` at 104, `owner_id` at 120), `br_host_api` 328 bytes (`free_buffer` at 96, the 1.1 members from 104), `br_plugin_meta` 40 bytes.

Chat formatting: when a PLAYER_CHAT_FORMAT subscriber changes anything, the framework sends the Global or Team message itself (same sanitizing, rate limit and `chat.add2` format as the game); other channels are left to the game. Gather scaling happens before the game splits items into stacks.

Console commands registered by plugins are dispatched even though the game does not know them (CUI buttons, the server console and RCON), through a patch on `ConsoleSystem.RunWithResult`.

## C++ SDK

```cpp
#include "betterrusted.hpp"
namespace br = betterrusted;

class Greeter final : public br::Plugin {
public:
    bool OnInit(br::Host& host) override {
        host.Subscribe(br::Hook::PlayerConnected);
        return host.RegisterCommand("greet", true, [](const br::CommandCall& call) { call.Reply("Hello"); });
    }

    br::HookResult OnHook(br::Host& host, const br::HookArgs& args) override {
        if (args.Id() == br::Hook::PlayerConnected) {
            host.SendChat(args.SteamId(), "Welcome");
        }
        return br::HookResult::Continue;
    }
};

BR_PLUGIN(Greeter, "Greeter", "1.0.0", "Your Name", "Greets players")
```

| SDK type | Purpose |
|---|---|
| `br::Plugin` | Base class: `OnInit(Host&)` (return false to abort loading), `OnShutdown(Host&)`, `OnHook(Host&, const HookArgs&)`. |
| `br::Host` | `Log`, `Subscribe`, `RegisterPermission`, `HasPermission`, `SendChat`, `RunConsole` (returns `std::optional<std::string>`), `Get`, `Set`, `Delete`, `RegisterCommand`. Buffers are copied into `std::string` and released for you. |
| `br::HookArgs` | Read-only view: `Id`, `SteamId`, `PlayerName`, `Text`, `Channel`, `OtherSteamId`, `EntityNetId`, `EntityPrefab`, `X`, `Y`, `Z`. Views are valid only inside `OnHook`. |
| `br::CommandCall` | `Args()` (`std::string_view`s valid during the call), `Caller()`, `Reply(text)`. |
| `BR_PLUGIN(Type, Name, Version, Author, Description)` | Defines the four exports, creates the instance in `init`, destroys it in `shutdown`, and catches every exception at the boundary (logged, then `BR_ERR_INTERNAL` or `BR_HOOK_CONTINUE`). |

## Building

```bash
cmake -S native/samples/HelloNative -B build/HelloNative -DCMAKE_BUILD_TYPE=Release
```

```bash
cmake --build build/HelloNative --config Release
```

The sample's `CMakeLists.txt` sets C++17, hidden visibility, no `lib` prefix, `/W4` and the static CRT on MSVC, and static `libstdc++` with GCC or Clang, so the library needs no runtime installed next to the server. Copy `HelloNative.so` or `HelloNative.dll` into `betterrusted/native/`.

Build Linux plugins against a glibc no newer than the server's, and Windows plugins for x64.

## Loading and reload

The host copies each library to `betterrusted/native/.shadow/` and loads the copy, so the original file can be replaced while the server runs. A changed file is reloaded: `br_plugin_shutdown`, unregister, close, load the new copy, `br_plugin_init`. The admin panel also loads, unloads and reloads native plugins.

## Manifest and capabilities

A plugin may ship `<Name>.manifest.json` next to its library:

```json
{ "capabilities": ["chat", "items", "ui"] }
```

With a manifest, host functions that change the game are only available for the declared capabilities; any other such call
returns `BR_ERR_UNAVAILABLE` and the log names the missing capability (once per function). Functions that only read state
(`player_state`, `monuments`, `items`, `entities_in_radius`, `kv_get`, `config_load`, ...) and `log` need no capability.
Without a manifest a plugin is unrestricted, as before.

| Capability | Host functions |
|---|---|
| `chat` | `send_chat` |
| `console` | `run_console` |
| `commands` | `register_command` |
| `permissions` | `register_permission` |
| `storage` | `kv_set`, `kv_delete` |
| `items` | `give_item`, `container_set_amount`, `container_add`, `item_set_stack` |
| `ui` | `cui_add`, `cui_destroy` |
| `entities` | `spawn_entity`, `kill_entity` |
| `vending` | `vending_setup`, `vending_add_orders` |
| `map` | `map_marker_add`, `map_marker_update` |
| `teams` | `team_share_configure`, `team_share_set_player` |

Capabilities restrict what a plugin can do *through the host*. Native code can still call the operating system directly
(files, sockets), so the manifest is a contract for well-behaved plugins and a review aid, not a sandbox.

## Crashes and the watchdog

A crash inside native code (access violation, stack overflow, `abort`) ends the server process; it cannot be caught in-process.
BetterRusted limits the damage instead:

- **Crash-loop protection.** Before every call into a plugin (`br_plugin_init`, `br_plugin_shutdown`, hooks, commands, timers) the
  host writes the plugin and hook into a memory-mapped file (`betterrusted/native/.state/native-crash-guard.bin`; two memory
  writes per call). The operating system keeps that page even when the process dies. On the next start the plugin that was
  running is not loaded; the panel shows it with the reason. Loading it from the panel (or replacing its file) re-enables it.
  The disabled list is `betterrusted/native/.state/native-disabled.txt`.
- **Watchdog.** Like every plugin, a native plugin is unloaded when it throws too often or blocks the main thread repeatedly
  (see the Profiler page in the admin panel). C++ exceptions never cross the ABI: the SDK catches them inside each export and
  reports them as failures.
