# Installing BetterRusted

BetterRusted runs inside the RustDedicated process. It adds one DLL to the server's `HarmonyMods/` folder and keeps everything else under `<server root>/betterrusted/`. It never writes to `RustDedicated_Data/`.

The game integration (Harmony patch targets, `IHarmonyModHooks`, the game API in `RustGameServer`) is UNVERIFIED against a real server build. Run the checks in "First start" on a staging server before production.

## Requirements

| Component | Version | Notes |
|---|---|---|
| RustDedicated | current build with `HarmonyMods/` support | Windows x64 or Linux x64 |
| .NET SDK | 8.0 | build machine only |
| .NET runtime | 8.0 | on the server, for the C# plugin compiler only; not needed if the compiler is published self-contained or no `.cs` plugins are used |
| MySQL | 8.0 | InnoDB, `utf8mb4` |
| CMake + C++17 compiler | 3.16+, MSVC 2019+ / GCC 9+ / Clang 10+ | only to build native plugins |

## Quick install with SteamCMD

`installer/install.sh` (Linux) and `installer/install.ps1` (Windows) carry out sections 1 and 2 in one run:

1. Download SteamCMD if it is missing.
2. Install or update RustDedicated (app 258550) with `+login anonymous`.
3. Build BetterRusted against that server's `RustDedicated_Data/Managed`.
4. Deploy BetterRusted into the server.
5. Create `start-server.sh` or `start-server.bat` with a generated RCON password if no start script exists.

They need the .NET 8 SDK on the machine they run on, unless `--package` is used. MySQL is not set up by the installer (section 3).

Linux:

```bash
./installer/install.sh --server-dir /srv/rust
```

Windows (PowerShell):

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\install.ps1 -ServerDir C:\rustserver
```

Run the same command again to update the game and BetterRusted; stop the server first. The installer refuses to run while that server's RustDedicated process is running, unless forced. It replaces `betterrusted/lib/` and `HarmonyMods/BetterRusted.Bootstrap.dll` and never touches `config/`, `plugins/`, `native/`, `logs/` or an existing start script.

| Linux | Windows | Meaning |
|---|---|---|
| `--server-dir DIR` | `-ServerDir` | Server folder. Default `./rustserver`. |
| `--steamcmd-dir DIR` | `-SteamCmdDir` | SteamCMD folder. Default `~/steamcmd` or `C:\steamcmd`. |
| `--branch NAME` | `-Branch` | Rust beta branch such as `staging`. Default public. |
| `--validate` | `-Validate` | Verify every server file. |
| `--skip-server` | `-SkipServer` | Do not run SteamCMD. |
| `--source DIR` | `-Source` | BetterRusted source tree. Default the repository containing the installer. |
| `--package PATH` | `-Package` | Deploy a prebuilt `.zip` or folder instead of building. |
| `--pack FILE.zip` | `-Pack` | Also write the built package, for servers without the .NET SDK. |
| `--self-contained-compiler` | `-SelfContainedCompiler` | Bundle the .NET runtime with the plugin compiler. |
| `--skip-betterrusted` | `-SkipBetterRusted` | Only install or update the server. |
| `--no-start-script` | `-NoStartScript` | Do not create a start script. |
| `--force` | `-Force` | Continue while the server is running. |

On Linux, SteamCMD needs 32-bit libraries. On Debian or Ubuntu:

```bash
sudo dpkg --add-architecture i386 && sudo apt-get update && sudo apt-get install lib32gcc-s1
```

To deploy to several servers, build once with `--pack br.zip` and run `install.sh --package br.zip` on the others. A package built against one Rust version must be rebuilt after a Rust update (section 8).

## 1. Build

On a machine with the .NET 8 SDK and a copy of the server's `RustDedicated_Data/Managed` folder:

```bash
dotnet build BetterRusted.sln -c Release -p:RustManagedDir=/path/to/rustserver/RustDedicated_Data/Managed
```

```bash
dotnet test tests/BetterRusted.Tests -c Release
```

```bash
dotnet publish src/BetterRusted.Bootstrap -c Release -p:RustManagedDir=/path/to/rustserver/RustDedicated_Data/Managed -o out/lib
```

```bash
dotnet publish src/BetterRusted.Compiler -c Release -r linux-x64 --self-contained false -o out/lib/compiler/linux-x64
```

Use `-r win-x64` and `out/lib/compiler/win-x64` for a Windows server. Add `-p:SelfContained=true` (and drop `--self-contained false`) to ship the compiler with its own runtime, about 70 MB, so the server needs no .NET installation.

Without `RustManagedDir` the solution still builds and tests run, but `BetterRusted.Rust` and the HarmonyMods entry point are skipped with a warning.

## 2. Lay out the files

```
<server root>/
  HarmonyMods/
    BetterRusted.Bootstrap.dll          from out/lib
  betterrusted/
    lib/                                everything else from out/lib, except BetterRusted.Bootstrap.dll
      compiler/linux-x64/               or win-x64, from the compiler publish
    plugins/                            C# plugins (.cs, .dll)
    native/                             native plugins (.so, .dll)
    config/                             created on first start
    logs/                               created on first start
```

Only `BetterRusted.Bootstrap.dll` goes into `HarmonyMods/`. The server loads every DLL in that folder as a mod; the framework DLLs are resolved from `betterrusted/lib/` by the bootstrap.

`out/lib` also contains `System.Buffers.dll`, `System.Memory.dll`, `System.Numerics.Vectors.dll`, `System.Runtime.CompilerServices.Unsafe.dll` and `System.Diagnostics.DiagnosticSource.dll`. When the server's `Managed/` folder already has an assembly with the same name, the server's copy is used and the one in `lib/` is ignored. Delete the duplicates from `lib/` if you prefer a clean folder.

On Linux, make the compiler executable:

```bash
chmod +x betterrusted/lib/compiler/linux-x64/BetterRusted.Compiler
```

## 3. MySQL

```sql
CREATE DATABASE betterrusted CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
CREATE USER 'betterrusted'@'127.0.0.1' IDENTIFIED BY 'choose-a-long-random-password';
GRANT SELECT, INSERT, UPDATE, DELETE, CREATE, ALTER, INDEX, DROP, REFERENCES ON betterrusted.* TO 'betterrusted'@'127.0.0.1';
```

The tables are created by the embedded migrations on first start and recorded in `schema_migrations`. A changed migration checksum stops migration and leaves the database offline with an error in the log; the game keeps running.

If MySQL is unreachable, the server still starts. The panel's API answers 503 until the database is back, plugins see `BRDataUnavailableException`, and logs and chat history buffer in memory (up to 50 000 rows) until the connection returns.

## 4. First start

Start the server. `betterrusted/config/betterrusted.json` is created with defaults and comments. Stop the server, set the MySQL password and review the other keys, then start again. Check the server console for:

- `BetterRusted ... starting in ...`
- `MySQL online (...)`
- `Created default admin panel account admin/admin. It must be changed at first login.`
- `Listening on http://0.0.0.0:8777/`
- `Game integration installed: N patches applied, M failed`

`M failed` above 0 means a patch target does not match this game build; the log names each one. That hook stays inactive; everything else works.

Open `http://<server>:8777/`, log in as `admin` / `admin` and set a new password. No other action is possible until you do, and the server logs a warning every 10 minutes while the initial password is unchanged. The account is created only when the `admin_users` table is empty.

## 5. Firewall

The panel listens on TCP 8777, separate from the game, query and RCON ports. Expose it only to administrators.

Linux (ufw):

```bash
sudo ufw allow from 203.0.113.0/24 to any port 8777 proto tcp
```

Windows:

```powershell
New-NetFirewallRule -DisplayName "BetterRusted admin" -Direction Inbound -Protocol TCP -LocalPort 8777 -RemoteAddress 203.0.113.0/24 -Action Allow
```

Plain HTTP sends the session cookie in clear text. On anything but a trusted LAN, either set `admin.tls.pfxPath` (section 6) or bind to `127.0.0.1` and put a TLS reverse proxy in front.

## 6. Configuration reference

`betterrusted/config/betterrusted.json` accepts `//` and `/* */` comments. Keys marked restart apply after a server restart; the others can also be changed live in the panel's Settings page (owner role).

| Key | Default | Restart | Description |
|---|---|---|---|
| `admin.enabled` | `true` | yes | Serve the admin panel. |
| `admin.bind` | `0.0.0.0` | yes | Listen address. `127.0.0.1` for local only (reverse proxy). |
| `admin.port` | `8777` | yes | Panel TCP port. |
| `admin.tls.pfxPath` | empty | yes | PKCS#12 certificate, absolute or relative to `betterrusted/`. Empty serves plain HTTP. |
| `admin.tls.pfxPassword` | empty | yes | Password of the `.pfx` file. |
| `mysql.host` | `127.0.0.1` | yes | MySQL host. |
| `mysql.port` | `3306` | yes | MySQL port. |
| `mysql.database` | `betterrusted` | yes | Database name; must exist. |
| `mysql.user` | `betterrusted` | yes | MySQL user. |
| `mysql.password` | empty | yes | MySQL password. |
| `mysql.maxPoolSize` | `16` | yes | Maximum pooled connections. |
| `logLevel` | `Info` | no | `Debug`, `Info`, `Warning` or `Error`. |
| `frameBudgetMs` | `2` | no | Main-thread milliseconds per frame for queued work. |
| `metricsIntervalSeconds` | `10` | no | Dashboard sample interval. |
| `historyRetentionDays` | `30` | no | Days of chat, console and metric history kept. `0` keeps everything. |

The file contains the MySQL and certificate passwords. Restrict it to the account that runs the server:

```bash
chmod 600 betterrusted/config/betterrusted.json
```

Logs are written to `betterrusted/logs/` (daily files, 20 MB parts, 14 days kept). Values that look like passwords, tokens or cookies are redacted before they are written anywhere.

## 7. Plugins

- C#: copy `.cs` or `.dll` files into `betterrusted/plugins/`. Try `samples/csharp/HelloWorld.cs`.
- Native: build with CMake (PLUGIN_API_CPP.md) and copy the library into `betterrusted/native/`.

Both folders are watched; new, changed and deleted files are loaded, reloaded and unloaded while the server runs.

## 8. After a Rust update

With the installer, stop the server and run it again: it updates the game and rebuilds BetterRusted against the new assemblies in one step. A build failure stops it before anything is deployed, so the previous BetterRusted stays in place. The manual steps:

1. Copy the new `RustDedicated_Data/Managed` to the build machine and rebuild with `-p:RustManagedDir=...`. A compile error in `BetterRusted.Rust` names the game member that changed.
2. Start a staging server and read the `Game integration installed` line. A failed patch lists the patch class in the error; update the target in `src/BetterRusted.Rust/Patches/` and its UNVERIFIED note.
3. Replace `HarmonyMods/BetterRusted.Bootstrap.dll` and `betterrusted/lib/BetterRusted.Rust.dll`. The other framework DLLs only change when BetterRusted itself changes.

C# plugins that use only the BetterRusted API need no change. Plugins that use game types directly recompile automatically at startup and report errors if the game API moved.

### Automatic updates (Windows)

`installer/updater.ps1` checks Steam for a new RustDedicated build and applies it with an in-game warning:

1. compares the installed build (`steamapps/appmanifest_258550.acf`) with the branch's build from `steamcmd +app_info_print 258550`,
2. announces the update for `-NoticeMinutes` (default 10) with the BetterUpdate plugin's countdown banner and chat messages (chat only without the plugin; `betterupdate.cancel` in game postpones it to the next check),
3. saves and stops the server over RCON (password and port from the start script),
4. runs `install.ps1` (SteamCMD update, BetterRusted rebuild and deploy; a failed build keeps the previous BetterRusted),
5. starts the server with its start script. With `-MySqlStart` it also starts MySQL when nothing listens on `-MySqlPort`.

```powershell
.\installer\updater.ps1 -ServerDir C:\rustserver -CheckOnly                         # check only
.\installer\updater.ps1 -ServerDir C:\rustserver -MySqlStart C:\mysql\start.bat -Install   # every 15 minutes
.\installer\updater.ps1 -ServerDir C:\rustserver -Uninstall
```

`-Install` registers a scheduled task for the current user (`-IntervalMinutes`, default 15). Only one updater runs at a time; everything is logged to `betterrusted/logs/updater.log` and each install to `betterrusted/logs/install-*.log`.

### Hook check

After building, the installer resolves every hook manifest entry and every hand-written patch target against the game's
`Assembly-CSharp.dll` (tool: `tools/BetterRusted.HookVerify`) and writes the result to `betterrusted/logs/hookcheck.log`; the
updater copies the summary into `updater.log`. A missing target only disables that hook, so the install continues and warns.
`-StrictHooks` (`--strict-hooks`) stops the install instead and keeps the previous build; `-SkipHookCheck`
(`--skip-hook-check`) skips the check.

### Native plugins

`-NativePlugins` (`--native-plugins` on Linux) also builds `native/plugins` with CMake and deploys the `.dll`/`.so` files to
`betterrusted/native/` (replaced files are copied to `betterrusted/backups/native-<time>/`; the server hot-reloads them). It
needs CMake and a C++17 compiler (MSVC, GCC or Clang).

### Automatic updates (Linux)

`installer/updater.sh` does the same as `updater.ps1` (needs `python3` for WebRCON, `flock`, `pgrep`):

```bash
installer/updater.sh --server-dir ~/rustserver --check-only
installer/updater.sh --server-dir ~/rustserver --install-systemd     # systemd user timer, every 15 minutes
loginctl enable-linger "$USER"                                        # keep the timer running without a login session
installer/updater.sh --server-dir ~/rustserver --uninstall-systemd
```

The service uses `KillMode=process` so the game server it restarts outside the timer run keeps running. Without systemd, run
the script from cron every 15 minutes (`*/15 * * * * /path/to/updater.sh --server-dir /path/to/server`).

Linux is checked by two GitHub Actions workflows: `linux` (every push: native plugins with GCC and Clang, warnings as errors;
ShellCheck; `updater.sh` wipe mode on a test folder) and `e2e-linux` (manual: SteamCMD server install, `install.sh` with
`--native-plugins`, `updater.sh --check-only`, server start with MySQL and the Oxide samples, log checks). The update countdown and
the systemd timer have not been exercised on Linux.

## 9. Upgrading BetterRusted

Stop the server, replace `HarmonyMods/BetterRusted.Bootstrap.dll` and the contents of `betterrusted/lib/`, start the server. New migrations apply automatically. Keep `config/`, `plugins/` and `native/`.

## 10. Uninstall

Delete `HarmonyMods/BetterRusted.Bootstrap.dll` and `betterrusted/`. Drop the MySQL database if the data is no longer needed.
