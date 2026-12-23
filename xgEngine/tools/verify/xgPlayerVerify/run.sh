#!/bin/bash
# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Checks that a built game behaves like the editor's build: builds a copy of SampleGame with PlayerProbe.cs both ways, runs
# both and compares what they report. The built game runs from another folder without .NET on its PATH, and must not load
# anything from the repository. Linux; needs a display and an engine build.
#   run.sh [--keep]    --keep leaves the working folder and prints its path
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../../../.." && pwd)"
bin="$root/gameroot/bin"
work="$(mktemp -d)"
game="$work/samples/SampleGame"
if [ "${1:-}" = "--keep" ]; then echo "Working folder: $work"; else trap 'rm -rf "$work"' EXIT; fi
fail() { echo "FAIL: $1" >&2; [ -z "${2:-}" ] || tail -n 30 "$2" >&2; exit 1; }

cp -r "$root/samples" "$work/"
cp "$here/PlayerProbe.cs" "$game/Assets/Scripts/"

echo "Building the editor's version"
# The editor generates the project files, builds the scripts and the data, and starts the game once.
(cd "$bin" && XG_UI_TEST_PLAY_STANDALONE=1 timeout 60 ./xge --config linux.config --project "$game" > "$work/editor.log" 2>&1) || true
config="$(ls -d "$game"/Library/Play/Standalone/run-*/standalone.config 2>/dev/null | tail -n 1)" || true
[ -n "$config" ] || fail "the editor didn't build a standalone game" "$work/editor.log"
pkill -f "$config" || true

echo "Building the game"
(cd "$bin" && timeout 300 ./xge --config linux.config --project "$game" --build-game "$work/built/SampleGame" > "$work/build.log" 2>&1) || fail "xge --build-game" "$work/build.log"
! grep -E 'warning IL' "$work/build.log" || fail "the NativeAOT build has warnings"
mv "$work/built/SampleGame" "$work/moved"

check() { # <name>
    grep -a '^PROBE' "$work/$1.log" > "$work/$1.txt" || true
    grep -aq '^PROBE done' "$work/$1.log" || fail "$1: the game's scripts didn't run" "$work/$1.log"
}
# Waits until the game in <name>.log has reported, up to a minute: without a GPU, frames can take a while.
reported() { for _ in $(seq 120); do grep -aq '^RUNTIME' "$work/$1.log" && return; sleep 0.5; done; }
# Both with the built game's renderer, so only the script runtime differs.
renderer="$(grep -m 1 '"RendererModule"' "$work/moved/gameconfig.json")"
sed -i "s|^.*\"RendererModule\".*|$renderer|" "$config"
(cd "$bin" && exec ./xge --config "$config" > "$work/coreclr.log" 2>&1) &
game_pid=$!
reported coreclr
kill "$game_pid" 2>/dev/null || true
wait "$game_pid" 2>/dev/null || true
check coreclr
(cd / && exec env -i DISPLAY="${DISPLAY:-}" WAYLAND_DISPLAY="${WAYLAND_DISPLAY:-}" XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-}" HOME="$work/home" PATH=/nonexistent \
    "$work/moved/SampleGame" > "$work/nativeaot.log" 2>&1) &
game_pid=$!
reported nativeaot
grep -q "$work/moved/bin/xgCore.so" "/proc/$game_pid/maps" || fail "the built game isn't running" "$work/nativeaot.log"
foreign="$(grep -oE "($root|[^ ]*(dotnet|coreclr|hostfxr))[^ ]*" "/proc/$game_pid/maps" | sort -u || true)"
kill "$game_pid" 2>/dev/null || true
wait "$game_pid" 2>/dev/null || true
check nativeaot
[ -z "$foreign" ] || fail "the built game loads files from outside its folder: $foreign"
grep -q 'Loaded' "$work/moved/player.log" || fail "the built game wrote no player.log"
grep -aq '^RUNTIME NativeAOT' "$work/nativeaot.log" || fail "the NativeAOT run used another runtime"
diff "$work/coreclr.txt" "$work/nativeaot.txt" > "$work/diff.txt" || { cat "$work/diff.txt"; fail "the two versions differ (< editor's build, > NativeAOT)"; }
# The shortcut starts the game in the folder it was built into, and after the folder moved (with the shortcut's path).
started() { sleep 4; pgrep -f "^\./SampleGame$" | while read -r pid; do [ "$(readlink "/proc/$pid/cwd")" = "$1" ] && kill "$pid" && echo yes; done; }
shortcut="$(sed -n 's/^Exec=sh -c //p' "$work/moved/Play SampleGame.desktop" | sed 's/ %k$//; s/\\\\/\\/g')"
(eval "sh -c $shortcut \"$work/moved/Play SampleGame.desktop\"" > /dev/null 2>&1 &)
[ "$(started "$work/moved")" = yes ] || fail "the shortcut didn't start the moved game"
mv "$work/moved" "$work/built/SampleGame"
if command -v gio > /dev/null; then
    gio launch "$work/built/SampleGame/Play SampleGame.desktop" > /dev/null 2>&1 || true
    [ "$(started "$work/built/SampleGame")" = yes ] || fail "the shortcut didn't start the game where it was built"
fi
echo "$(wc -l < "$work/coreclr.txt") facts, 0 differences"
