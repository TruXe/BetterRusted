#!/usr/bin/env bash
# BetterRusted automatic updater and wipe helper for Linux (counterpart of updater.ps1).
#
# Update check (run every 15 minutes by a systemd timer, see --install-systemd):
#   1. asks SteamCMD for the latest RustDedicated build of the branch and compares it with the installed one,
#   2. announces the update in game (BetterUpdate's countdown banner, chat otherwise) for --notice-minutes,
#   3. saves and stops the server over WebRCON,
#   4. runs install.sh (SteamCMD update + BetterRusted rebuild/deploy) and starts the server again.
# Wipe (started by the admin panel's wipe scheduler): waits for the server to exit, moves the map/save files (and blueprints for
# a full wipe) into the backup folder, sets +server.seed in the start script and starts the server. Nothing is deleted.
#
# Needs: bash, python3 (WebRCON client, standard library only), flock, pgrep. Log: <server>/betterrusted/logs/updater.log.
set -euo pipefail

SERVER_DIR=""
STEAMCMD_DIR="${HOME:-/root}/steamcmd"
BRANCH="public"
NOTICE_MINUTES=10
START_SCRIPT=""
SOURCE_DIR=""
INTERVAL_MINUTES=15
CHECK_ONLY=0
FORCE=0
WIPE=""
SEED="keep"
BACKUP_DIR=""
INSTALL_SYSTEMD=0
UNINSTALL_SYSTEMD=0
readonly RUST_APP_ID=258550

usage() {
  cat <<'EOF'
Usage: updater.sh --server-dir DIR [options]
  --steamcmd-dir DIR      SteamCMD folder (default: ~/steamcmd)
  --branch NAME           Rust branch (default: public)
  --notice-minutes N      In-game warning before an update (default: 10)
  --start-script FILE     Server start script (default: <server>/start-server.sh)
  --source DIR            BetterRusted source tree with installer/install.sh (default: this script's repository)
  --check-only            Only report whether an update is available
  --force                 Update even when the build is current
  --wipe map|full         Wipe mode (used by the admin panel's wipe scheduler)
  --seed keep|random|N    Seed for --wipe (default: keep)
  --backup-dir DIR        Where wiped files go (default: <server parent>/backups)
  --install-systemd       Install a systemd user timer that runs the update check every --interval-minutes (default 15)
  --uninstall-systemd     Remove that timer
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --server-dir) SERVER_DIR="${2:?}"; shift 2 ;;
    --steamcmd-dir) STEAMCMD_DIR="${2:?}"; shift 2 ;;
    --branch) BRANCH="${2:?}"; shift 2 ;;
    --notice-minutes) NOTICE_MINUTES="${2:?}"; shift 2 ;;
    --start-script) START_SCRIPT="${2:?}"; shift 2 ;;
    --source) SOURCE_DIR="${2:?}"; shift 2 ;;
    --interval-minutes) INTERVAL_MINUTES="${2:?}"; shift 2 ;;
    --check-only) CHECK_ONLY=1; shift ;;
    --force) FORCE=1; shift ;;
    --wipe) WIPE="${2:?}"; shift 2 ;;
    --seed) SEED="${2:?}"; shift 2 ;;
    --backup-dir) BACKUP_DIR="${2:?}"; shift 2 ;;
    --install-systemd) INSTALL_SYSTEMD=1; shift ;;
    --uninstall-systemd) UNINSTALL_SYSTEMD=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1" >&2; usage >&2; exit 2 ;;
  esac
done

[[ -n "$SERVER_DIR" ]] || { usage >&2; exit 2; }
SERVER_DIR="$(cd "$SERVER_DIR" && pwd)"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
[[ -n "$START_SCRIPT" ]] || START_SCRIPT="$SERVER_DIR/start-server.sh"
[[ -n "$SOURCE_DIR" ]] || SOURCE_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
[[ -z "$WIPE" || "$WIPE" == "map" || "$WIPE" == "full" ]] || { echo "--wipe must be map or full" >&2; exit 2; }
[[ "$SEED" == "keep" || "$SEED" == "random" || "$SEED" =~ ^[0-9]{1,10}$ ]] || { echo "--seed must be keep, random or a number" >&2; exit 2; }
[[ "$BRANCH" =~ ^[A-Za-z0-9._-]+$ ]] || { echo "Invalid branch" >&2; exit 2; }

LOG_DIR="$SERVER_DIR/betterrusted/logs"
mkdir -p "$LOG_DIR"
LOG_FILE="$LOG_DIR/updater.log"
log() { printf '%s %s\n' "$(date '+%Y-%m-%d %H:%M:%S')" "$*" | tee -a "$LOG_FILE"; }

# ---------------------------------------------------------------- systemd timer

UNIT="betterrusted-updater-$(printf '%s' "$SERVER_DIR" | md5sum | cut -c1-8)"
if [[ "$INSTALL_SYSTEMD" == "1" || "$UNINSTALL_SYSTEMD" == "1" ]]; then
  dir="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
  if [[ "$UNINSTALL_SYSTEMD" == "1" ]]; then
    systemctl --user disable --now "$UNIT.timer" 2>/dev/null || true
    rm -f "$dir/$UNIT.service" "$dir/$UNIT.timer"
    systemctl --user daemon-reload
    log "systemd timer $UNIT removed"
    exit 0
  fi
  mkdir -p "$dir"
  # KillMode=process: the game server started by this oneshot service must survive the service ending.
  cat > "$dir/$UNIT.service" <<EOF
[Unit]
Description=BetterRusted update check for $SERVER_DIR

[Service]
Type=oneshot
KillMode=process
ExecStart=$SCRIPT_DIR/updater.sh --server-dir "$SERVER_DIR" --steamcmd-dir "$STEAMCMD_DIR" --branch $BRANCH --notice-minutes $NOTICE_MINUTES --start-script "$START_SCRIPT" --source "$SOURCE_DIR"
EOF
  cat > "$dir/$UNIT.timer" <<EOF
[Unit]
Description=Run the BetterRusted update check every $INTERVAL_MINUTES minutes

[Timer]
OnBootSec=2min
OnUnitActiveSec=${INTERVAL_MINUTES}min

[Install]
WantedBy=timers.target
EOF
  systemctl --user daemon-reload
  systemctl --user enable --now "$UNIT.timer"
  log "systemd timer $UNIT runs every $INTERVAL_MINUTES minutes (for runs without a login session: loginctl enable-linger $USER)"
  exit 0
fi

# ---------------------------------------------------------------- single instance

exec 9>"$SERVER_DIR/updater.lock"
if [[ -n "$WIPE" ]]; then
  flock -w 600 9 || { log "Another updater run holds the lock; wipe aborted"; exit 1; }
else
  flock -n 9 || exit 0
fi

# ---------------------------------------------------------------- helpers

server_pid() {
  local pid exe
  for pid in $(pgrep -x RustDedicated 2>/dev/null || true); do
    exe="$(readlink -f "/proc/$pid/exe" 2>/dev/null || true)"
    [[ "$exe" == "$SERVER_DIR/RustDedicated" ]] && { echo "$pid"; return 0; }
  done
  return 1
}

start_server() {
  local log_path="$SERVER_DIR/server.log"
  [[ -f "$log_path" ]] && mv -f "$log_path" "$SERVER_DIR/server.prev.log"
  (cd "$SERVER_DIR" && setsid nohup "$START_SCRIPT" -logfile "$log_path" >/dev/null 2>&1 &)
  log "Server started"
}

wait_for_exit() {
  local pid="$1" i
  for ((i = 0; i < 180; i++)); do
    kill -0 "$pid" 2>/dev/null || return 0
    sleep 1
  done
  log "Server did not quit in 3 minutes; killing it"
  kill -9 "$pid" 2>/dev/null || true
  sleep 5
}

rcon_setting() { grep -oP "\\+rcon\\.$1\\s+\"?\\K[^\"\\s\\\\]+" "$START_SCRIPT" | head -n 1; }

# Sends one WebRCON command and prints the reply (empty when none arrives).
rcon() {
  local port password
  port="$(rcon_setting port || true)"
  password="$(rcon_setting password || true)"
  python3 - "${port:-28016}" "$password" "$1" <<'PY' 2>/dev/null || true
import base64, json, os, random, socket, struct, sys, time, urllib.parse
port, password, command = int(sys.argv[1]), sys.argv[2], sys.argv[3]
s = socket.create_connection(("127.0.0.1", port), timeout=15)
key = base64.b64encode(os.urandom(16)).decode()
s.sendall(("GET /" + urllib.parse.quote(password, safe="") + " HTTP/1.1\r\nHost: 127.0.0.1:%d\r\nUpgrade: websocket\r\n"
           "Connection: Upgrade\r\nSec-WebSocket-Key: %s\r\nSec-WebSocket-Version: 13\r\n\r\n" % (port, key)).encode())
buf = b""
while b"\r\n\r\n" not in buf:
    chunk = s.recv(4096)
    if not chunk:
        sys.exit(1)
    buf += chunk
head, buf = buf.split(b"\r\n\r\n", 1)
if b" 101 " not in head.split(b"\r\n", 1)[0]:
    sys.exit(1)

def send(opcode, payload):
    mask = os.urandom(4)
    n = len(payload)
    header = bytes([0x80 | opcode]) + (bytes([0x80 | n]) if n < 126 else bytes([0x80 | 126]) + struct.pack(">H", n) if n < 65536
                                        else bytes([0x80 | 127]) + struct.pack(">Q", n))
    s.sendall(header + mask + bytes(b ^ mask[i % 4] for i, b in enumerate(payload)))

def take(k):
    global buf
    while len(buf) < k:
        chunk = s.recv(65536)
        if not chunk:
            raise EOFError
        buf += chunk
    out, buf = buf[:k], buf[k:]
    return out

ident = random.randint(1000, 1000000)
send(1, json.dumps({"Identifier": ident, "Message": command, "Name": "BetterRustedUpdater"}).encode())
deadline = time.time() + 15
message = b""
while time.time() < deadline:
    b1, b2 = take(2)
    n = b2 & 0x7F
    if n == 126:
        n = struct.unpack(">H", take(2))[0]
    elif n == 127:
        n = struct.unpack(">Q", take(8))[0]
    mask = take(4) if b2 & 0x80 else None
    data = take(n)
    if mask:
        data = bytes(b ^ mask[i % 4] for i, b in enumerate(data))
    opcode = b1 & 0x0F
    if opcode == 8:
        break
    if opcode == 9:
        send(10, data)
        continue
    message += data
    if not b1 & 0x80:
        continue
    try:
        reply = json.loads(message.decode("utf-8", "replace"))
    except ValueError:
        reply = {}
    message = b""
    if reply.get("Identifier") == ident:
        print(reply.get("Message", ""))
        break
PY
}

installed_build() {
  local acf="$SERVER_DIR/steamapps/appmanifest_$RUST_APP_ID.acf"
  [[ -f "$acf" ]] && grep -oP '"buildid"\s+"\K\d+' "$acf" | head -n 1 || true
}

latest_build() {
  local exe="$STEAMCMD_DIR/steamcmd.sh"
  [[ -x "$exe" ]] || { log "ERROR: steamcmd.sh not found in $STEAMCMD_DIR"; exit 1; }
  rm -f "$STEAMCMD_DIR/appcache/appinfo.vdf"
  "$exe" +login anonymous +app_info_update 1 +app_info_print "$RUST_APP_ID" +quit 2>/dev/null |
    python3 -c '
import re, sys
text = sys.stdin.read()
m = re.search(r"\"branches\"\s*\{.*?\"" + re.escape(sys.argv[1]) + r"\"\s*\{[^{}]*?\"buildid\"\s+\"(\d+)\"", text, re.S)
print(m.group(1) if m else "")' "$BRANCH"
}

# ---------------------------------------------------------------- wipe

do_wipe() {
  log "Wipe requested: $WIPE, seed $SEED"
  local pid identity save_dir dest moved=0 f
  if pid="$(server_pid)"; then wait_for_exit "$pid"; fi
  identity="$(grep -oP '\+server\.identity\s+"?\K[^"\s\\]+' "$START_SCRIPT" | head -n 1 || true)"
  [[ -n "$identity" ]] || { log "ERROR: server.identity not found in $START_SCRIPT"; return 1; }
  save_dir="$SERVER_DIR/server/$identity"
  dest="${BACKUP_DIR:-$(dirname "$SERVER_DIR")/backups}/wipe-$(date +%Y%m%d-%H%M%S)"
  mkdir -p "$dest"
  shopt -s nullglob
  local patterns=("$save_dir"/*.map "$save_dir"/*.sav "$save_dir"/*.sav.*)
  [[ "$WIPE" == "full" ]] && patterns+=("$save_dir"/player.blueprints.*.db "$save_dir"/player.blueprints.*.db-*)
  for f in "${patterns[@]}"; do
    mv -f "$f" "$dest/"
    moved=$((moved + 1))
  done
  shopt -u nullglob
  cp -f "$START_SCRIPT" "$dest/"
  log "Moved $moved file(s) from $save_dir to $dest"
  if [[ "$SEED" != "keep" ]]; then
    local new_seed="$SEED"
    [[ "$SEED" == "random" ]] && new_seed=$(( (RANDOM << 16 | RANDOM) % 2147483646 + 1 ))
    grep -qE '\+server\.seed\s+[0-9]+' "$START_SCRIPT" || { log "ERROR: server.seed not found in $START_SCRIPT"; return 1; }
    sed -i -E "s/\+server\.seed\s+[0-9]+/+server.seed $new_seed/" "$START_SCRIPT"
    log "Seed set to $new_seed"
  fi
}

if [[ -n "$WIPE" ]]; then
  if do_wipe; then start_server; exit 0; fi
  server_pid >/dev/null || start_server
  exit 1
fi

# ---------------------------------------------------------------- update

installed="$(installed_build)"
latest="$(latest_build)"
[[ -n "$latest" ]] || { log "ERROR: SteamCMD did not report a build for branch $BRANCH"; exit 1; }
if [[ "$installed" == "$latest" && "$FORCE" != "1" ]]; then
  log "Up to date (build $installed, branch $BRANCH)"
  exit 0
fi
log "Update available: build $installed -> $latest (branch $BRANCH)"
[[ "$CHECK_ONLY" == "1" ]] && exit 0
[[ -x "$SOURCE_DIR/installer/install.sh" || -f "$SOURCE_DIR/installer/install.sh" ]] || { log "ERROR: $SOURCE_DIR/installer/install.sh not found (pass --source)"; exit 1; }

stopped=0
if pid="$(server_pid)"; then
  seconds=$((NOTICE_MINUTES * 60))
  if [[ "$seconds" -gt 0 ]]; then
    reply="$(rcon "betterupdate.notify $seconds Build $latest")"
    if [[ -z "$reply" || "$reply" == *"Unknown command"* ]]; then
      rcon "say Server update in $NOTICE_MINUTES minutes - the server restarts afterwards." >/dev/null
    fi
    log "Countdown of $NOTICE_MINUTES minutes announced"
    end=$(( $(date +%s) + seconds ))
    while [[ "$(date +%s)" -lt "$end" ]]; do
      sleep 5
      if [[ "$(rcon 'betterupdate.status')" == idle* ]]; then
        log "Countdown cancelled in game; update postponed to the next check"
        exit 0
      fi
    done
  fi
  log "Saving and stopping the server"
  rcon "server.save" >/dev/null
  sleep 8
  rcon "quit" >/dev/null
  wait_for_exit "$pid"
  stopped=1
fi

install_log="$LOG_DIR/install-$(date +%Y%m%d-%H%M%S).log"
log "Running install.sh (SteamCMD update, BetterRusted rebuild and deploy)"
if bash "$SOURCE_DIR/installer/install.sh" --server-dir "$SERVER_DIR" --steamcmd-dir "$STEAMCMD_DIR" --source "$SOURCE_DIR" \
     --branch "$BRANCH" --no-start-script >"$install_log" 2>&1; then
  log "Installed build $(installed_build)"
  if [[ -f "$LOG_DIR/hookcheck.log" ]]; then
    grep '^Hook verification:' "$LOG_DIR/hookcheck.log" | tail -n 1 | while IFS= read -r line; do log "$line"; done
    grep '^FAIL' "$LOG_DIR/hookcheck.log" | head -n 20 | while IFS= read -r line; do log "  $line"; done
  fi
else
  log "ERROR: install.sh failed; see $install_log. The previous BetterRusted build stays deployed."
fi
if [[ "$stopped" == "1" ]] || ! server_pid >/dev/null; then
  start_server
fi
