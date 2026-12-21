# Native (C/C++) Plugin API

Native plugins are shared libraries (`.dll` on Windows, `.so` on Linux) in `betterrusted/native/`. They talk to the host only through the C ABI in `native/include/betterrusted_api.h`. The optional C++17 header `native/sdk/betterrusted.hpp` wraps it. The sample is `native/samples/HelloNative/`.

ABI version: `BR_API_VERSION 1`. The host refuses a plugin whose `br_plugin_meta.api_version` differs from its own.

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

`BR_HOOK_CANCEL` on a non-cancellable hook is ignored. Native and C# subscribers share one priority order per hook. The game-side sources of these hooks are UNVERIFIED Harmony patches (ARCHITECTURE.md section 9).

Struct layout on 64-bit targets, checked by the test suite against the managed mirror: `br_hook_args` 104 bytes (`text` at 32, `entity_prefab` at 72, `x` at 88), `br_host_api` 104 bytes, `br_plugin_meta` 40 bytes.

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
