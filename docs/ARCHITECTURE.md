# BetterRusted Architecture

Status: implemented and running on release#133097 (build 27502668). The UNVERIFIED notes in sections 0 and 9 date from the first build environment, which had no game install. Every game target is now checked mechanically by `tools/BetterRusted.HookVerify` against the installed `Assembly-CSharp.dll` (section 12), and the installer runs that check on every update.

## 0. Discovery results and verification status

The Phase 1 discovery ran in a container without a RustDedicated install, without a .NET SDK and without MySQL. `{{rust_server_path}}` was not supplied, and the Steam content hosts needed by SteamCMD are outside the container's network allowlist. Every statement below about Rust server internals is therefore marked **UNVERIFIED** and must be confirmed against `RustDedicated_Data/Managed` before Phase 2 code depends on it. Package facts (versions, target frameworks, transitive dependencies) were read from the public NuGet v3 API and are verified.

| Item | Expected value | Status |
|---|---|---|
| Unity version | 2022.3 LTS line, Mono scripting backend (JIT) | UNVERIFIED |
| Managed profile | `mscorlib` 4.x (.NET Framework 4.x API compat) plus `netstandard.dll` facade exposing netstandard2.1 | UNVERIFIED |
| `0Harmony.dll` in Managed | Present, HarmonyLib 2.x | UNVERIFIED |
| `HarmonyMods/` folder support | Server loads every DLL in `<server root>/HarmonyMods/` at startup and calls an `IHarmonyModHooks` implementation (`OnLoaded` / `OnUnloaded`) | UNVERIFIED |
| `System.Memory`, `System.Buffers`, `System.Runtime.CompilerServices.Unsafe` in Managed | Present, versions unknown | UNVERIFIED |

### 0.1 Verification procedure (first action of Phase 2)

Run once against the real install and paste the output into this section:

1. `ls RustDedicated_Data/Managed` and record assembly names and file versions.
2. Read `mscorlib.dll` and `netstandard.dll` assembly versions (`2.1.0.0` on `netstandard.dll` confirms the netstandard2.1 decision).
3. Reflect over `Assembly-CSharp.dll`, `Facepunch.Console.dll`, `Facepunch.Network.dll` and `Rust.Harmony.dll` (or wherever `IHarmonyModHooks` lives) with a throwaway reflection script that prints the exact signatures of every type and method in section 9.

## 1. Decisions

| Area | Decision | Justification | Flip condition |
|---|---|---|---|
| Target framework | `netstandard2.1` for all framework libraries, C# `LangVersion` 9.0 | Unity 2021+ Mono implements netstandard2.1, which removes the `System.Memory` family from every chosen dependency (BCrypt.Net-Next and MySqlConnector both drop those deps on netstandard2.1). C# 9 features used are compile-time only (records excluded; no `init` accessors needing `IsExternalInit`). | `netstandard.dll` in Managed is below 2.1: retarget to `net48` and ship `System.Memory` 4.5.x after checking Managed for an existing copy. |
| Bootstrap | One DLL `BetterRusted.Bootstrap.dll` in `HarmonyMods/` implementing the server's `IHarmonyModHooks`. `OnLoaded` sets the framework's lib directory resolver and calls `BRHost.Start()`. | Uses the server's own mod entry point; no modification of game files. | HarmonyMods unsupported: fall back to a documented `-load` launch flag is not available in Rust, so the fallback is a Doorstop-style preloader; this would require a new decision and approval. |
| Dependency loading | Framework DLLs and their dependencies live in `betterrusted/lib/`; the bootstrap installs an `AppDomain.AssemblyResolve` handler that resolves only from that folder. | Keeps `RustDedicated_Data/Managed` untouched. | A dependency already exists in Managed with a different version: use the Managed copy and compile against it. |
| C# plugin compilation | Out-of-process compiler `BetterRusted.Compiler` (Roslyn, `net8.0`, published per RID into `betterrusted/lib/compiler/<rid>/`; framework-dependent by default, so the host needs the .NET 8 runtime, or self-contained with `-p:SelfContained=true`), invoked per batch, JSON over stdin/stdout. | In-process Roslyn on Unity Mono would load `System.Collections.Immutable`, `System.Reflection.Metadata`, `System.Memory` and `Unsafe` into the game domain, where version clashes with Managed are likely and unresolvable without unload. A compiler crash or OOM in a child process cannot take down the server, and its ~150 MB working set is released after each compile. | Shipping a ~70 MB self-contained binary per OS is rejected by the owner: switch to in-process Roslyn after verifying no conflicting assemblies in Managed. |
| Hot reload | Each compile emits an assembly named `BRPlugin.<Name>.g<generation>.<ticks>`, loaded with `Assembly.Load(byte[] rawAssembly, byte[] rawSymbols)`. Unload detaches the old instance from every registry (hooks, commands, timers, HTTP routes, events) through its `BRPluginContext`, then drops references. | Mono cannot unload assemblies; unique names avoid identity collisions. Detachment is centralised so a plugin cannot leak a subscription. | None. Memory growth per reload is documented in PLUGIN_API_CSHARP.md. |
| Native plugin loading | Own P/Invoke loader: Windows `kernel32!LoadLibraryW/GetProcAddress/FreeLibrary`; Linux `libdl.so.2!dlopen/dlsym/dlclose` with `RTLD_NOW | RTLD_LOCAL`, falling back to `libc.so.6` for glibc 2.34+. | `System.Runtime.InteropServices.NativeLibrary` is .NET Core 3+ only and absent on Mono. | None. |
| Embedded HTTP | Own minimal HTTP/1.1 server on `TcpListener`. | Full control over request size limits, header limits, timeouts, keep-alive and SSE flushing on a hostile network surface. Mono's managed `HttpListener` gives no per-request header/body limits and has historical keep-alive bugs; on Windows .NET it would need a `urlacl`. | None. |
| MySQL driver | MySqlConnector 2.6.2 (netstandard2.1 asset). | Fully async, MIT, netstandard2.1 deps are only `Microsoft.Extensions.Logging.Abstractions`, `Microsoft.Extensions.DependencyInjection.Abstractions` and `System.Diagnostics.DiagnosticSource` 8.x. 3.0.0 pulls 10.x packages with no benefit here. | A Managed copy of `DiagnosticSource` with a lower major version breaks binding: pin MySqlConnector 2.4.x. |
| Password hashing | bcrypt (BCrypt.Net-Next 4.0.3, work factor 12). | Argon2id via Konscious requires `System.Memory` 4.5.4 on every target, reintroducing the conflict above. BCrypt.Net-Next on netstandard2.1 has zero dependencies. The prompt marks bcrypt acceptable. | Managed ships a compatible `System.Memory`: switch to Argon2id (Konscious 1.3.1, m=64 MiB, t=3, p=1) with transparent rehash on login. |
| Harmony | Compile against `Managed/0Harmony.dll` (reference only, `Private=false`). | Server already loads it; a second Harmony copy would split patch state. | Not present in Managed: Lib.Harmony 2.4.3 net48 asset shipped in `betterrusted/lib`. |
| Tests | NUnit 4.6.1 + NUnit3TestAdapter 6.4.0 + Microsoft.NET.Test.Sdk 18.13.0 on `net8.0`, referencing the netstandard2.1 libraries. | Game-independent logic is testable on any machine. | None. |

## 2. Structure

The STRUCTURE from the brief is kept, with two additions:

- `/src/BetterRusted.Bootstrap/`: the single HarmonyMods entry DLL plus `BRHost`, the game-independent lifecycle. The `HarmonyEntry` type references only `Rust.Harmony` and Unity; framework assemblies are first touched from a non-inlined method after the `betterrusted/lib` resolver is installed. Without a RustDedicated install the project builds `BRHost` only (used by tests and tools).
- `/src/BetterRusted.Compiler/`: the out-of-process Roslyn compiler (decision in section 1).

```
src/
  BetterRusted.Bootstrap/   -> Core, Data, Admin, CSharp, Native, Rust (HarmonyMods entry + BRHost)
  BetterRusted.Core/        -> (none)                 (no Unity refs, testable)
  BetterRusted.Rust/        -> Core, every assembly in RustDedicated_Data/Managed except BCL facades (reference only)
  BetterRusted.CSharp/      -> Core
  BetterRusted.Native/      -> Core
  BetterRusted.Data/        -> Core, MySqlConnector, BCrypt.Net-Next
  BetterRusted.Admin/       -> Core, Data
  BetterRusted.Compiler/    -> Microsoft.CodeAnalysis.CSharp (separate process)
tests/
  BetterRusted.Tests/       -> Core, Data, Admin
```

`BetterRusted.Core` defines `IGameServer` (players, chat, console, entities). `BetterRusted.Rust` is its only implementation; the interface exists for Rust-update isolation (constraint 11).

## 3. Component diagram

```
                       RustDedicated process
 +--------------------------------------------------------------------------+
 |  Unity main thread                                                       |
 |  +------------------+     +-------------------+    +------------------+  |
 |  | Rust game code   |<--->| BetterRusted.Rust |--->| HookDispatcher   |  |
 |  | (Assembly-CSharp)|     | Harmony patches   |    | (Core)           |  |
 |  +------------------+     | GameServer impl   |    +---+-------+------+  |
 |          ^                +---------+---------+        |       |         |
 |          | BRDriver.Update (Unity)  |                  v       v         |
 |          |                          v           +--------+  +---------+  |
 |          |                 +-----------------+  | C#     |  | Native  |  |
 |          +-----------------| MainThread      |  | plugins|  | bridge  |--+--> .so/.dll
 |                            | Dispatcher      |  +--------+  +---------+  |
 |                            +--------^--------+                           |
 |  -------------------------------- | ---------------------------------   |
 |  Background threads (ThreadPool)   | Post(action)                        |
 |  +-------------+   +---------------+-----+   +-----------------------+   |
 |  | Admin HTTP  |-->| Admin services      |-->| Data layer            |---+--> MySQL
 |  | :8777 (TCP) |   | auth, REST, SSE     |   | pool, repos, queue    |   |
 |  +-------------+   +---------------------+   +-----------------------+   |
 |  +-------------------+        +---------------------------+              |
 |  | Plugin watcher    |------->| Compiler client           |--------------+--> BetterRusted.Compiler
 |  | (1 s poll+debounce)|        | (process, stdin/stdout)   |              |    (child process)
 |  +-------------------+        +---------------------------+              |
 +--------------------------------------------------------------------------+
```

## 4. Threading model

- **Main thread** owns every call into Unity or Rust types. It runs: Harmony patch bodies, hook dispatch to C# and native plugins, plugin lifecycle (`OnLoad`, `OnUnload`, `OnServerReady`), timers, command handlers, and the dispatcher drain.
- **MainThreadDispatcher**: lock-free MPSC queue (`ConcurrentQueue<WorkItem>`). Drained every frame by `BRDriver.Update` (a `MonoBehaviour` on a `DontDestroyOnLoad` object created at startup) with a per-frame time budget of 2 ms (configurable); leftovers carry to the next frame. Each item runs inside try/catch; a throwing item is logged and dropped.
- **Return-to-main API**: `Task<T> MainThread.Run<T>(Func<T>)` completes a `TaskCompletionSource` from the drain; `MainThread.Post(Action)` for fire-and-forget. Plugins write `var name = await MainThread.Run(() => player.displayName);` from background code. Main-thread code never blocks on a Task result (`.Result`/`.Wait()` are forbidden and flagged in docs).
- **Thread guard**: `MainThread.Assert()` compares `Thread.CurrentThread.ManagedThreadId` with the id captured at bootstrap. Every `IGameServer` method calls it in debug builds and logs plus refuses in release builds.
- **Background**: MySQL I/O, HTTP accept/read/write, compiler process I/O, file watching, log file writing. None of these touch game types.
- **No main-thread locks**: shared state read on the main thread uses immutable snapshots swapped with `Volatile.Write` (permission cache, config). Writers on background threads build a new snapshot and publish it.

## 5. Hook lifecycle

1. A Harmony patch in `BetterRusted.Rust` fires on the main thread.
2. The patch reads a static `HookSlot` (one per hook, resolved once at patch time). If `slot.SubscriberCount == 0` it returns immediately: no allocation, no boxing, no dictionary lookup.
3. Otherwise it calls `slot.Invoke(arg1, arg2, ...)` with typed generic arguments (`HookSlot<T1,T2>`), avoiding `object[]` allocation.
4. Subscribers are held in an immutable array sorted by `(priority desc, registration order asc)`. Each call is wrapped in try/catch and timed with `Stopwatch.GetTimestamp()`; statistics accumulate per `(plugin, hook)` in a preallocated struct.
5. Cancellable hooks return `BRHookResult` (`Continue`, `Cancel`, or `Override(value)`). Dispatch stops at the first non-`Continue` result unless the hook is declared `NonCancellable`. The patch translates the result into the prefix return value or `__result`. Each hook's override semantics are documented in PLUGIN_API_CSHARP.md.
6. A subscriber that throws is logged with plugin name, hook name and stack trace, counted, and skipped; remaining subscribers still run. After 50 consecutive failures in one hook the subscription is suspended and the admin panel flags the plugin.

## 6. Plugin lifecycle

```
 discovered -> compiling -> compiled -> loading -> loaded -> ready
                   |            |          |          |
                   v            v          v          v
               compile_error  load_error  load_error  unloading -> unloaded
```

- **Discovery**: `betterrusted/plugins/*.cs`, `betterrusted/plugins/*.dll`, `betterrusted/native/*.{dll,so}`.
- **Dependencies**: `[BetterDependency("OtherPlugin")]` on C# plugins. Load order is a topological sort; cycles and missing dependencies put the plugin into `load_error`. Unloading a plugin unloads its dependents first.
- **Load**: instantiate on main thread, create `BRPluginContext`, subscribe hooks (by attribute and by method name convention), call `OnLoad`. If the server is already up, call `OnServerReady` immediately.
- **Unload**: call `OnUnload` (wrapped), then `BRPluginContext.Dispose()` removes every hook subscription, command, timer, HTTP route and event handler it registered, and flushes plugin data. The instance reference is dropped. The assembly stays in memory (Mono limitation).
- **Hot reload**: polling watcher (1 s interval; a file is reported once its size and timestamp stop changing) -> compile in child process -> on success unload old instance then load new one in the same main-thread work item, so no frame sees both or neither. On compile failure the old instance stays loaded and the error is published.

## 7. C ABI design (summary; full spec in PLUGIN_API_CPP.md)

- Header `native/include/betterrusted_api.h`, `#define BR_API_VERSION 1`. Major bump on any breaking change; the host refuses plugins whose `api_version` differs.
- Required exports: `br_plugin_info`, `br_plugin_init`, `br_plugin_shutdown`, `br_plugin_on_hook`. All `extern "C"`, platform calling convention `cdecl` (explicit `BR_CALL` macro).
- `br_plugin_init(const br_host_api* host, br_plugin_handle self)` receives a struct of function pointers prefixed by `uint32_t struct_size` and `uint32_t api_version`, so the table can grow without breaking older plugins.
- Strings: `const char*` UTF-8 plus explicit `size_t len`, never relying on NUL termination from the plugin side.
- Ownership: buffers passed host->plugin are valid only for the duration of the call. Buffers returned by the host (kv get) are host-allocated and freed with `host->free_buffer`. The plugin never frees host memory with its own allocator and vice versa.
- Hook arguments: `br_hook_args` struct with typed fields (`uint64_t steam_id`, `const char* text`, `size_t text_len`, ...) and a hook id enum. Return `BR_HOOK_CONTINUE` / `BR_HOOK_CANCEL`.
- No C++ types, no exceptions across the boundary; the SDK wrapper catches everything inside each export.
- Host validation: every pointer from native code checked for null; lengths capped (64 KiB strings); handles looked up in a table, never dereferenced as raw pointers.
- A native crash (segfault) terminates the process. This is documented and cannot be mitigated in-process.

## 8. Data access pattern

- One MySqlConnector connection pool (plain pooled `MySqlConnection`; `MySqlDataSource` is avoided because its netstandard2.1 asset carries a polyfilled base type that breaks under newer runtimes), `MaximumPoolSize=16`, `ConnectionTimeout=5s`, `DefaultCommandTimeout=15s`.
- Repositories are thin classes with parameterized `MySqlCommand`s only. No string-built SQL with values.
- **Health monitor**: background loop pings every 10 s. States `Online`, `Offline`, `Migrating`. On failure: log once per transition, admin panel shows DB offline, repositories fail fast with `BRDataUnavailableException` (caught by callers, never thrown on the main thread).
- **Write queue**: bounded `Channel`-style queue (custom, since `System.Threading.Channels` adds a dependency) of 50 000 items for `chat_log`, `console_log`, `server_metrics`, `player_sessions`. Flushed in batches of up to 500 rows per multi-row parameterized `INSERT` every 1 s. When full, oldest log rows are dropped and a dropped-row counter is exposed; game threads never block on it.
- **Permission cache**: loaded fully at startup into an immutable snapshot; mutations write to MySQL then rebuild the snapshot. Lookups are pure in-memory reads on the main thread.
- **Migrations**: embedded `.sql` resources `NNNN_name.sql`, applied in numeric order inside a transaction where DDL allows, recorded in `schema_migrations(version, name, checksum, applied_at)`. A checksum mismatch on an applied migration stops migration and logs an error; the server keeps running with the DB marked offline.

## 9. Harmony patch targets (all UNVERIFIED)

Every target below is from prior knowledge of the Rust server codebase, not from inspecting `{{rust_server_path}}`. Each must be confirmed with the procedure in 0.1; the patch site carries an `UNVERIFIED` comment until then.

| Hook (BetterRusted name) | Target type | Target method (expected signature) | Patch kind | Status |
|---|---|---|---|---|
| `OnBetterServerInit` | `ServerMgr` | `void Initialize(bool loadSave, string saveFile, bool allowOutOfDateSaves, bool skipInitialSpawn)` | postfix | UNVERIFIED |
| `OnBetterServerReady` | `ServerMgr` | `void OpenConnection()` | postfix | UNVERIFIED |
| `OnBetterServerShutdown` | `ServerMgr` | `void Shutdown()` | prefix | UNVERIFIED |
| tick (dispatcher drain, timers) | Unity `MonoBehaviour.Update` on an own `GameObject` | n/a (Unity API, no game patch) | driver component | Unity API only |
| `OnBetterPlayerConnecting` | `ConnectionAuth` | `void OnNewConnection(Network.Connection connection)` | prefix, cancellable (reject) | UNVERIFIED |
| `OnBetterPlayerConnected` | `BasePlayer` | `void PlayerInit(Network.Connection c)` | postfix | UNVERIFIED |
| `OnBetterPlayerDisconnected` | `ServerMgr` | `void OnDisconnected(string strReason, Network.Connection connection)` | prefix | UNVERIFIED |
| `OnBetterPlayerChat` | `ConVar.Chat` | `static Task<bool> sayImpl(ConVar.Chat.ChatChannel targetChannel, ConsoleSystem.Arg arg)` (message in `arg.Args[0]`) | prefix, cancellable | UNVERIFIED |
| `OnBetterConsoleCommand` | `ConsoleSystem` | `static bool Internal(ConsoleSystem.Arg arg)` | prefix, cancellable | UNVERIFIED |
| `OnBetterEntitySpawned` | `BaseNetworkable` | `void Spawn()` | postfix (hot path) | UNVERIFIED |
| `OnBetterEntityKilled` | `BaseNetworkable` | `void Kill(BaseNetworkable.DestroyMode mode)` | prefix (hot path) | UNVERIFIED |
| `OnBetterPlayerDeath` | `BasePlayer` | `void Die(HitInfo info)` | prefix, cancellable | UNVERIFIED |
| bootstrap entry | `IHarmonyModHooks` (global namespace, `Rust.Harmony.dll` assumed) | `void OnLoaded(OnHarmonyModLoadedArgs args)`, `void OnUnloaded(OnHarmonyModUnloadedArgs args)` | interface impl | UNVERIFIED |

Each hook is one `[HarmonyPatch(typeof(T), "Method")]` class in `src/BetterRusted.Rust/Patches/`, applied individually with `Harmony.CreateClassProcessor(type).Patch()` inside try/catch. If a target is not found, that single hook is disabled and an error naming the patch class is logged; the remaining patches still apply. This keeps the framework running after a Rust update renames one method.

Game API used outside patches (by `RustGameServer`, all UNVERIFIED): `BasePlayer.activePlayerList`, `BasePlayer.ChatMessage(string)`, `BasePlayer.Kick(string)`, `BasePlayer.Teleport(Vector3)`, `BasePlayer.GiveItem(Item)`, `ItemManager.FindItemDefinition(string)`, `ItemManager.Create(ItemDefinition, int)`, `ConsoleSystem.Run(ConsoleSystem.Option.Server, string)`, `BaseNetworkable.serverEntities`, `ConVar.Server.hostname`, `ConVar.Server.level`, `ConVar.Server.maxplayers`, `Network.Connection.userid/username/ipaddress`, `BaseNetworkable.net.ID.Value`, `HitInfo.InitiatorPlayer`, `HitInfo.WeaponPrefab`.

Build check performed: `BetterRusted.Rust` and the `HarmonyEntry` compiled without errors against throwaway stub assemblies that declare the members above with the expected signatures. This proves the integration code is internally consistent; it does not prove the real game exposes these members.

### 9.1 Startup order

1. `HarmonyEntry.OnLoaded` installs the `AssemblyResolve` handler for `betterrusted/lib`, then calls `BRHost.Start`.
2. Paths, logging sinks (server console, rolling file, live feed), `betterrusted.json`, main-thread dispatcher.
3. Data layer starts its background health loop (migrations, admin seed, permission and sanction caches).
4. Admin panel binds `admin.bind:admin.port`. It starts before plugins so plugins can register admin routes in `OnLoad`.
5. `BRHost` waits up to 10 s for the database to settle (online, failed or first attempt refused) so plugins see their stored data.
6. C# runtime (compile batch, then load in dependency order) and native runtime.
7. `RustIntegration.Install` creates the driver object and applies the patches.

Shutdown (`ServerMgr.Shutdown` prefix, `OnApplicationQuit` fallback, or `OnUnloaded`): `OnBetterServerShutdown`, unload all plugins, stop runtimes, stop panel, flush the write queue (bounded 5 s), flush logs.

## 10. Admin panel security model

- **Surface**: TCP 8777 bound to `admin.bind` (default `0.0.0.0`). Treated as hostile. Request line max 8 KiB, headers max 32 KiB / 64 headers, body max 1 MiB (config import 4 MiB), read timeout 15 s, max 64 concurrent connections, max 4 SSE streams per session.
- **Auth**: bcrypt hashes in `admin_users`. Session token = 32 random bytes from `RandomNumberGenerator`, sent as cookie `br_session` (`HttpOnly`, `SameSite=Strict`, `Path=/`, `Secure` when TLS is configured). Only `SHA-256(token)` is stored in `admin_sessions`. Idle timeout 30 min, absolute 12 h. Session rotated on login and password change.
- **CSRF**: per-session random token returned by `GET /api/session`, required in `X-BR-CSRF` on every non-GET request, compared in constant time. `Origin`/`Referer` must match the Host when present.
- **Rate limiting**: per IP 10 failed logins / 15 min then 15 min block; per account 5 consecutive failures lock for 15 min. Failures are audited without the attempted password.
- **Forced password change**: while `must_change_password = 1`, every API route except `GET /api/session`, `POST /api/auth/change-password` and `POST /api/auth/logout` returns `403 password_change_required`; the frontend routes to the change-password view. New password: min 12 chars, must differ from username and from `admin`.
- **Roles**: `owner > admin > moderator > viewer`. Each route declares a minimum role in its registration; there is no route without one. Only owners manage admin users and framework settings.
- **Audit**: every mutating route writes `audit_log(admin_user_id, ip, action, target, payload_json, created_at)` before responding. Payload is redacted for password fields.
- **Default credential warning**: at startup and every 10 min, while `admin` still has `must_change_password = 1`, a `WARN` line is logged.
- **Output**: JSON only, `Content-Type` always set, `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, strict `Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'`. Frontend builds DOM with `textContent` / `createElement`; no `innerHTML` with data, no `eval`.
- **Secrets**: passwords and tokens never logged; logger redacts known keys (`password`, `token`, `cookie`, `authorization`).

## 11. Recorded defaults (no user input received)

- `{{rust_server_path}}` unknown: all game internals UNVERIFIED.
- MySQL defaults: `127.0.0.1:3306`, database `betterrusted`, user and password from `betterrusted.json` only.
- Dispatcher budget 2 ms/frame; write queue 50 000 items; batch 500; flush 1 s.
- Admin bind `0.0.0.0:8777`, no TLS by default (TLS certificate automation is out of scope; an optional PFX path in config enables `SslStream`).

## 12. Hook manifest, derived hooks and Oxide compatibility

- **Typed hooks** (`BRHooks`, section 5) stay as they are: BetterRusted wrapper arguments, used by C# `BetterPlugin`s and, through
  hook ids 1-18, by native plugins.
- **Manifest hooks** (`GameHooks`, `GameHookSlot` in Core) are data: `src/BetterRusted.Rust/Hooks/manifest/*.json` (embedded) plus
  optional `betterrusted/config/hooks/*.json`. Each entry names a game method (Cecil notation, exact parameter list), prefix or
  postfix, the arguments passed to subscribers (`this`, `aN`, member paths such as `a0.player`) and the result semantics
  (`none`, `exitWhenValidType`, `exitWhenNonNull`). Arguments are raw game objects, so Oxide plugins get what they expect.
  `oxide.json` is generated from Oxide's MIT-licensed `Rust.opj` by `HookVerify import-oxide`, which keeps only entries that
  resolve against the current game build and can be expressed as a prefix or postfix.
- **Lazy patching.** `ManifestHooks.Prepare` (called by the HarmonyMods entry before the framework starts, so plugins can subscribe
  by name) resolves every entry. A game method is patched only when one of its hooks gets its first subscriber
  (`GameHooks.Activated`); unused hooks never touch game code. All manifest hooks share one generic prefix (void and
  `PrefixResult<T>` per return type, verified on Harmony 2.3.1) and one postfix, which look up the entries of the patched method
  and skip work when none has subscribers.
- **Derived hooks** (`Hooks/DerivedHooks.cs`) carry Oxide names but are raised from hand-written patches because their arguments
  only exist inside the method (`OnPlayerDisconnected`, `OnLootEntity`, `CanBuild`, `OnEntityBuilt`, `OnDispenserGather`, login
  hooks, ...).
- **Dispatch semantics** follow Oxide: every subscriber is called, the first non-null result wins, differing non-null results log a
  conflict. Plugin methods are bound with `HookInvoker`: fewer parameters than arguments are allowed, overloads are chosen by
  argument types, mismatching arguments skip the method for that call. C# `BetterPlugin`s bind manifest hooks by method name too.
- **Verification.** `HookVerify verify` resolves every manifest entry and every `[HarmonyPatch]` target in `BetterRusted.Rust.dll`
  with Mono.Cecil (the copy shipped in `RustDedicated_Data/Managed`) and fails on any missing type, overload, return type or
  argument member. `install.ps1` runs it after building and writes `betterrusted/logs/hookcheck.log`; `updater.ps1` copies the
  summary into `updater.log`. A failing manifest entry only disables that hook (the old build would lose it too, since manifests
  are resolved at runtime), so by default the install continues; `-StrictHooks` aborts and keeps the previous build.
- **Oxide compatibility** (`src/BetterRusted.OxideCompat`, optional, started by the HarmonyMods entry after the framework) is
  described in [OXIDE_COMPAT.md](OXIDE_COMPAT.md).
