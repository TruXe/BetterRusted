#!/usr/bin/env bash
# Creates a BetterRusted plugin from templates/: new-plugin.sh <Name> <native|csharp|oxide> [author] [outdir]
# native: native/plugins/<Name>/ plus a br_add_plugin(<Name>) line in native/plugins/CMakeLists.txt; csharp/oxide: <outdir>/<Name>.cs.
set -euo pipefail
name="${1:?usage: new-plugin.sh <Name> <native|csharp|oxide> [author] [outdir]}"
kind="${2:?usage: new-plugin.sh <Name> <native|csharp|oxide> [author] [outdir]}"
author="${3:-unknown}"
outdir="${4:-$PWD}"
[[ "$name" =~ ^[A-Z][A-Za-z0-9]{1,63}$ ]] || { echo "Name must start with an upper-case letter and contain only letters and digits" >&2; exit 2; }
repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
lower="$(printf '%s' "$name" | tr '[:upper:]' '[:lower:]')"
expand() {
  [[ -e "$2" ]] && { echo "$2 already exists" >&2; exit 1; }
  sed -e "s/__NAME__/$name/g" -e "s/__LOWER__/$lower/g" -e "s/__AUTHOR__/${author//\//\\/}/g" "$1" > "$2"
  echo "Created $2"
}
case "$kind" in
  native)
    dir="$repo/native/plugins/$name"
    [[ -e "$dir" ]] && { echo "$dir already exists" >&2; exit 1; }
    mkdir -p "$dir"
    expand "$repo/templates/native/__NAME__.cpp" "$dir/$name.cpp"
    expand "$repo/templates/native/__NAME__.manifest.json" "$dir/$name.manifest.json"
    printf 'br_add_plugin(%s)\n' "$name" >> "$repo/native/plugins/CMakeLists.txt"
    echo "Added br_add_plugin($name). Build: cmake --build build/plugins --config Release; deploy $name.so and $name.manifest.json to betterrusted/native/."
    ;;
  csharp|oxide)
    mkdir -p "$outdir"
    expand "$repo/templates/$kind/__NAME__.cs" "$outdir/$name.cs"
    ;;
  *) echo "kind must be native, csharp or oxide" >&2; exit 2 ;;
esac
