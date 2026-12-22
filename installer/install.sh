#!/usr/bin/env bash
# BetterRusted installer for Linux.
# Installs or updates RustDedicated through SteamCMD (anonymous login), builds BetterRusted against
# that server's Managed assemblies and deploys it. Safe to run again for updates: config/, plugins/,
# native/ and logs/ under <server>/betterrusted are never touched.
set -euo pipefail

readonly RUST_APP_ID=258550
readonly STEAMCMD_URL="https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
readonly SCRIPT_DIR

SERVER_DIR="$PWD/rustserver"
STEAMCMD_DIR="${HOME:-$PWD}/steamcmd"
BRANCH=""
VALIDATE=0
SOURCE_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
PACKAGE=""
PACK_OUT=""
SKIP_SERVER=0
SKIP_BR=0
SKIP_HOOK_CHECK=0
STRICT_HOOKS=0
NATIVE_PLUGINS=0
SELF_CONTAINED=0
START_SCRIPT=1
FORCE=0
STEAM_RETRIES=3

usage() {
  cat <<'EOF'
Usage: install.sh [options]

Server (SteamCMD, anonymous login):
  --server-dir DIR         RustDedicated install folder (default: ./rustserver)
  --steamcmd-dir DIR       SteamCMD folder; downloaded when missing (default: ~/steamcmd)
  --branch NAME            Rust beta branch, for example staging (default: public)
  --validate               Verify all server files (slower)
  --skip-server            Do not run SteamCMD; use the existing server install

BetterRusted:
  --source DIR             BetterRusted source tree to build (default: this repository)
  --package PATH           Deploy a prebuilt package (.zip or folder) instead of building
  --pack FILE.zip          Also write the built package to FILE.zip for other servers
  --self-contained-compiler  Bundle the .NET runtime with the plugin compiler (no .NET on server)
  --skip-betterrusted      Only install or update the server
  --no-start-script        Do not create start-server.sh
  --native-plugins         Also build native/plugins with CMake (needs cmake and a C++17 compiler) and deploy the .so files
  --skip-hook-check        Do not check hook targets against the game build
  --strict-hooks           Abort (deploy nothing) when a hook target is missing in the game build

  --force                  Continue even if the server appears to be running
  -h, --help               Show this help
EOF
}

log()  { printf '[betterrusted] %s\n' "$*"; }
warn() { printf '[betterrusted] WARNING: %s\n' "$*" >&2; }
die()  { printf '[betterrusted] ERROR: %s\n' "$*" >&2; exit 1; }

abspath() { mkdir -p "$1" && (cd "$1" && pwd); }

while [[ $# -gt 0 ]]; do
  case "$1" in
    --server-dir) SERVER_DIR="${2:?}"; shift 2 ;;
    --steamcmd-dir) STEAMCMD_DIR="${2:?}"; shift 2 ;;
    --branch) BRANCH="${2:?}"; shift 2 ;;
    --validate) VALIDATE=1; shift ;;
    --skip-server) SKIP_SERVER=1; shift ;;
    --source) SOURCE_DIR="${2:?}"; shift 2 ;;
    --package) PACKAGE="${2:?}"; shift 2 ;;
    --pack) PACK_OUT="${2:?}"; shift 2 ;;
    --self-contained-compiler) SELF_CONTAINED=1; shift ;;
    --skip-betterrusted) SKIP_BR=1; shift ;;
    --no-start-script) START_SCRIPT=0; shift ;;
    --native-plugins) NATIVE_PLUGINS=1; shift ;;
    --skip-hook-check) SKIP_HOOK_CHECK=1; shift ;;
    --strict-hooks) STRICT_HOOKS=1; shift ;;
    --force) FORCE=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) usage >&2; die "Unknown option: $1" ;;
  esac
done

[[ "$(uname -s)" == "Linux" ]] || die "install.sh is for Linux. Use install.ps1 on Windows."
[[ -z "$BRANCH" || "$BRANCH" =~ ^[A-Za-z0-9._-]+$ ]] || die "Invalid branch name: $BRANCH"
[[ -n "$PACKAGE" && -n "$PACK_OUT" ]] && die "--pack builds a package; it cannot be combined with --package"

SERVER_DIR="$(abspath "$SERVER_DIR")"
MANAGED_DIR="$SERVER_DIR/RustDedicated_Data/Managed"

if [[ "$(id -u)" == "0" ]]; then
  warn "Running as root. A dedicated user account for the game server is recommended."
fi

server_running() {
  local pid exe
  for pid in $(pgrep -x RustDedicated 2>/dev/null || true); do
    exe="$(readlink -f "/proc/$pid/exe" 2>/dev/null || true)"
    [[ "$exe" == "$SERVER_DIR/RustDedicated" ]] && return 0
  done
  return 1
}

if server_running; then
  if [[ "$FORCE" == "1" ]]; then
    warn "RustDedicated in $SERVER_DIR is running; files in use may not update correctly."
  else
    die "RustDedicated in $SERVER_DIR is running. Stop it first or pass --force."
  fi
fi

# ---------------------------------------------------------------- SteamCMD

ensure_steamcmd() {
  STEAMCMD_DIR="$(abspath "$STEAMCMD_DIR")"
  if [[ -x "$STEAMCMD_DIR/steamcmd.sh" ]]; then
    return
  fi
  command -v curl >/dev/null || die "curl is required to download SteamCMD."
  log "Downloading SteamCMD to $STEAMCMD_DIR"
  local tmp
  tmp="$(mktemp)"
  curl -fsSL --retry 3 -o "$tmp" "$STEAMCMD_URL" || { rm -f "$tmp"; die "SteamCMD download failed ($STEAMCMD_URL)."; }
  tar -xzf "$tmp" -C "$STEAMCMD_DIR" || { rm -f "$tmp"; die "SteamCMD archive could not be extracted."; }
  rm -f "$tmp"
  [[ -x "$STEAMCMD_DIR/steamcmd.sh" ]] || die "steamcmd.sh missing after extraction."
}

steam_hint() {
  cat >&2 <<'EOF'
[betterrusted] SteamCMD needs 32-bit runtime libraries. On Debian/Ubuntu:
    sudo dpkg --add-architecture i386 && sudo apt-get update && sudo apt-get install lib32gcc-s1
  On Fedora/RHEL: sudo dnf install glibc.i686 libstdc++.i686
EOF
}

update_server() {
  ensure_steamcmd
  local args=(+force_install_dir "$SERVER_DIR" +login anonymous +app_update "$RUST_APP_ID")
  [[ -n "$BRANCH" ]] && args+=(-beta "$BRANCH")
  [[ "$VALIDATE" == "1" ]] && args+=(validate)
  args+=(+quit)

  local attempt out status
  out="$(mktemp)"
  for ((attempt = 1; attempt <= STEAM_RETRIES; attempt++)); do
    log "SteamCMD app_update $RUST_APP_ID${BRANCH:+ (branch $BRANCH)}, attempt $attempt/$STEAM_RETRIES"
    set +e
    "$STEAMCMD_DIR/steamcmd.sh" "${args[@]}" 2>&1 | tee "$out"
    status=${PIPESTATUS[0]}
    set -e
    if grep -q "Success! App '$RUST_APP_ID'" "$out" && [[ -x "$SERVER_DIR/RustDedicated" ]]; then
      rm -f "$out"
      log "RustDedicated is up to date in $SERVER_DIR"
      return
    fi
    if grep -qiE "No such file or directory|cannot execute|wrong ELF class" "$out"; then
      rm -f "$out"
      steam_hint
      die "SteamCMD could not start."
    fi
    warn "SteamCMD did not report success (exit $status)."
    sleep $((attempt * ${BR_RETRY_DELAY:-5}))
  done
  rm -f "$out"
  die "RustDedicated install failed after $STEAM_RETRIES attempts. Run again, or add --validate."
}

if [[ "$SKIP_SERVER" == "0" ]]; then
  update_server
else
  log "Skipping SteamCMD (--skip-server)"
fi

if [[ "$SKIP_BR" == "1" ]]; then
  log "Skipping BetterRusted (--skip-betterrusted)"
  exit 0
fi

[[ -d "$MANAGED_DIR" ]] || die "$MANAGED_DIR not found. Install the server first (omit --skip-server)."

# ---------------------------------------------------------------- package

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT

# Resolves every hook manifest entry and hand-written patch target against the game build (report: logs/hookcheck.log).
# A failing manifest entry only disables that hook; with --strict-hooks the install stops and nothing is deployed.
HOOK_REPORT=""
test_hooks() {
  local lib="$1" tool="$STAGE/hookverify" code=0
  log "Checking hook targets against the game build"
  dotnet build "$SOURCE_DIR/tools/BetterRusted.HookVerify" -c Release -nologo -v quiet "-p:RustManagedDir=$MANAGED_DIR" -o "$tool" \
    || die "Hook checker build failed."
  HOOK_REPORT="$(dotnet "$tool/BetterRusted.HookVerify.dll" verify "$MANAGED_DIR" "$SOURCE_DIR"/src/BetterRusted.Rust/Hooks/manifest/*.json \
    --patches "$lib/BetterRusted.Rust.dll")" || code=$?
  local summary
  summary="$(printf '%s\n' "$HOOK_REPORT" | grep '^Hook verification:' | tail -n 1)"
  if [[ "$code" == "0" ]]; then
    log "$summary"
    return
  fi
  printf '%s\n' "$HOOK_REPORT" | grep '^FAIL' | head -n 20 | while IFS= read -r line; do warn "$line"; done
  [[ "$STRICT_HOOKS" == "1" ]] && die "$summary. --strict-hooks is set: nothing was deployed."
  warn "$summary. The failing hooks stay inactive on this game build; everything else works."
}

# Builds native/plugins with CMake into the stage (only with --native-plugins).
build_native_plugins() {
  command -v cmake >/dev/null || die "--native-plugins needs cmake."
  log "Building native plugins"
  cmake -S "$SOURCE_DIR/native/plugins" -B "$STAGE/native-build" -DCMAKE_BUILD_TYPE=Release >/dev/null || die "CMake configure failed."
  cmake --build "$STAGE/native-build" --config Release -j "$(nproc 2>/dev/null || echo 2)" || die "Native plugin build failed."
  mkdir -p "$STAGE/betterrusted/native"
  cp -f "$STAGE/native-build/out/"*.so "$STAGE/betterrusted/native/" || die "No native plugins were built."
}

build_package() {
  command -v dotnet >/dev/null || die "The .NET 8 SDK is required to build BetterRusted (or pass --package)."
  [[ -f "$SOURCE_DIR/BetterRusted.sln" ]] || die "$SOURCE_DIR is not a BetterRusted source tree."
  local lib="$STAGE/betterrusted/lib"
  mkdir -p "$STAGE/HarmonyMods" "$lib"

  log "Building BetterRusted against $MANAGED_DIR"
  dotnet publish "$SOURCE_DIR/src/BetterRusted.Bootstrap" -c Release -nologo -v quiet \
    "-p:RustManagedDir=$MANAGED_DIR" -o "$lib" || die "BetterRusted build failed."
  [[ -f "$lib/BetterRusted.Rust.dll" ]] || die "BetterRusted.Rust was not built; the game assemblies in $MANAGED_DIR were not found or did not compile."

  [[ "$SKIP_HOOK_CHECK" == "1" ]] || test_hooks "$lib"

  local compiler_args=(-c Release -nologo -v quiet -r linux-x64 -o "$lib/compiler/linux-x64")
  if [[ "$SELF_CONTAINED" == "1" ]]; then
    compiler_args+=(--self-contained true)
  else
    compiler_args+=(--self-contained false)
  fi
  log "Building the C# plugin compiler"
  dotnet publish "$SOURCE_DIR/src/BetterRusted.Compiler" "${compiler_args[@]}" || die "Compiler build failed."

  mv "$lib/BetterRusted.Bootstrap.dll" "$STAGE/HarmonyMods/"
  [[ -f "$lib/BetterRusted.Bootstrap.pdb" ]] && mv "$lib/BetterRusted.Bootstrap.pdb" "$STAGE/HarmonyMods/"
  rm -f "$lib/BetterRusted.Bootstrap.xml"

  # The server provides these; a second copy in lib/ would never be loaded.
  local f
  for f in "$lib"/*.dll; do
    [[ -e "$MANAGED_DIR/$(basename "$f")" ]] && rm -f "$f" "${f%.dll}.pdb"
  done
  rm -f "$lib"/*.deps.json
}

unpack_package() {
  if [[ -d "$PACKAGE" ]]; then
    cp -a "$PACKAGE/." "$STAGE/"
  elif [[ -f "$PACKAGE" ]]; then
    command -v unzip >/dev/null || die "unzip is required to read $PACKAGE."
    unzip -q "$PACKAGE" -d "$STAGE" || die "$PACKAGE could not be extracted."
  else
    die "Package not found: $PACKAGE"
  fi
}

if [[ -n "$PACKAGE" ]]; then
  log "Using package $PACKAGE"
  unpack_package
else
  build_package
  if [[ "$NATIVE_PLUGINS" == "1" ]]; then
    build_native_plugins
  fi
fi

[[ -f "$STAGE/HarmonyMods/BetterRusted.Bootstrap.dll" ]] || die "Package has no HarmonyMods/BetterRusted.Bootstrap.dll."
[[ -d "$STAGE/betterrusted/lib" ]] || die "Package has no betterrusted/lib folder."

if [[ -n "$PACK_OUT" ]]; then
  command -v zip >/dev/null || die "zip is required for --pack."
  PACK_OUT="$(cd "$(dirname "$PACK_OUT")" && pwd)/$(basename "$PACK_OUT")"
  rm -f "$PACK_OUT"
  (cd "$STAGE" && zip -qr "$PACK_OUT" HarmonyMods betterrusted)
  log "Package written to $PACK_OUT"
fi

# ---------------------------------------------------------------- deploy

deploy() {
  local br="$SERVER_DIR/betterrusted"
  mkdir -p "$SERVER_DIR/HarmonyMods" "$br/plugins" "$br/native" "$br/config" "$br/logs"

  rm -rf "$br/lib.new" "$br/lib.old"
  cp -a "$STAGE/betterrusted/lib" "$br/lib.new"
  find "$br/lib.new/compiler" -type f -name 'BetterRusted.Compiler' -exec chmod +x {} + 2>/dev/null || true
  [[ -d "$br/lib" ]] && mv "$br/lib" "$br/lib.old"
  mv "$br/lib.new" "$br/lib"
  rm -rf "$br/lib.old"

  cp -f "$STAGE/HarmonyMods/BetterRusted.Bootstrap.dll" "$SERVER_DIR/HarmonyMods/"
  [[ -f "$STAGE/HarmonyMods/BetterRusted.Bootstrap.pdb" ]] && cp -f "$STAGE/HarmonyMods/BetterRusted.Bootstrap.pdb" "$SERVER_DIR/HarmonyMods/"

  # Native plugins: replaced files are kept in betterrusted/backups/native-<time>; the server hot-reloads changed libraries.
  if compgen -G "$STAGE/betterrusted/native/*.so" >/dev/null; then
    local backup f
    backup="$br/backups/native-$(date +%Y%m%d-%H%M%S)"
    for f in "$STAGE/betterrusted/native/"*.so; do
      if [[ -f "$br/native/$(basename "$f")" ]]; then
        mkdir -p "$backup"
        cp -f "$br/native/$(basename "$f")" "$backup/"
      fi
      cp -f "$f" "$br/native/"
    done
    log "Native plugins deployed to $br/native"
  fi

  # The wipe scheduler and the update timer use the deployed copy of updater.sh.
  mkdir -p "$br/tools"
  if [[ -f "$SOURCE_DIR/installer/updater.sh" ]]; then
    cp -f "$SOURCE_DIR/installer/updater.sh" "$br/tools/updater.sh"
    chmod 755 "$br/tools/updater.sh"
  fi
  if [[ -n "$HOOK_REPORT" ]]; then
    printf '%s\n' "$HOOK_REPORT" > "$br/logs/hookcheck.log"
  fi
  log "BetterRusted deployed to $SERVER_DIR"
}

deploy

write_start_script() {
  local file="$SERVER_DIR/start-server.sh"
  if [[ -e "$file" ]]; then
    log "Keeping existing $file"
    return
  fi
  local rcon
  rcon="$(head -c 18 /dev/urandom | base64 | tr -d '/+=' | head -c 24)"
  cat > "$file" <<EOF
#!/usr/bin/env bash
# Generated by the BetterRusted installer. Edit freely; the installer never overwrites this file.
cd "\$(dirname "\$0")"
export LD_LIBRARY_PATH="\$PWD/RustDedicated_Data/Plugins/x86_64\${LD_LIBRARY_PATH:+:\$LD_LIBRARY_PATH}"
exec ./RustDedicated -batchmode -nographics \\
  +server.identity "betterrusted" \\
  +server.hostname "BetterRusted server" \\
  +server.port 28015 \\
  +server.queryport 28016 \\
  +rcon.port 28017 \\
  +rcon.web 1 \\
  +rcon.password "$rcon" \\
  +server.maxplayers 50 \\
  +server.worldsize 3000 \\
  +server.seed 12345 \\
  "\$@"
EOF
  chmod 700 "$file"
  log "Created $file (RCON password generated; it is stored in that file)"
}

[[ "$START_SCRIPT" == "1" ]] && write_start_script

cat <<EOF

[betterrusted] Done.
  Next steps:
  1. Create the MySQL database and user (docs/INSTALL.md, section 3).
  2. Start the server once; it writes $SERVER_DIR/betterrusted/config/betterrusted.json.
  3. Stop it, set mysql.password in that file, start again.
  4. Open http://<server>:8777/ and log in as admin / admin to set a new password.
  To update the game and BetterRusted later, stop the server and run this installer again.
EOF
