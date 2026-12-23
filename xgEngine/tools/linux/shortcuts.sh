#!/bin/sh
# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Lets file managers that never run programs open "XGE Editor.desktop", "XGE Hub.desktop" and the shortcut in a built
# game's folder with a double click.
#   shortcuts.sh install     register this script for .desktop files, for the current user
#   shortcuts.sh uninstall   undo it
#   shortcuts.sh open <file> what the file manager calls
# Only shortcuts of an xge checkout or a built game run; every other .desktop file opens in the text editor.
set -eu

name=xge-shortcut.desktop
type=application/x-desktop
apps="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
list="${XDG_CONFIG_HOME:-$HOME/.config}/mimeapps.list"
self="$(realpath "$0")"

case "${1:-}" in
install)
    mkdir -p "$apps"
    cat > "$apps/$name" <<ENTRY
[Desktop Entry]
Type=Application
Name=XGE Shortcut
Exec="$self" open %f
MimeType=$type;
NoDisplay=true
ENTRY
    xdg-mime default "$name" "$type"
    echo "Double-clicking an XGE shortcut now runs it. Undo with: $self uninstall"
    ;;
uninstall)
    rm -f "$apps/$name"
    [ ! -f "$list" ] || sed -i "\\#^$type=$name;*\$#d" "$list"
    echo "XGE shortcuts are no longer registered."
    ;;
open)
    file="$(realpath "$2")"
    root="$(dirname "$file")"
    if [ -x "$file" ] && grep -qF "Exec=\"$root/gameroot/bin/xge\"" "$file"; then
        exec gio launch "$file"
    fi
    game="$(basename "$file" .desktop)"
    game="${game#Play }"
    if [ -x "$file" ] && [ -x "$root/$game" ] && [ -f "$root/gameconfig.json" ] && [ -f "$root/data/GameSettings.xgs" ]; then
        cd "$root"
        exec "./$game"
    fi
    editor="$(xdg-mime query default text/plain)"
    IFS=:
    for data in "${XDG_DATA_HOME:-$HOME/.local/share}" ${XDG_DATA_DIRS:-/usr/local/share:/usr/share}; do
        [ ! -f "$data/applications/$editor" ] || exec gio launch "$data/applications/$editor" "$file"
    done
    echo "No text editor is registered for $file" >&2
    exit 1
    ;;
*)
    echo "usage: $0 install | uninstall | open <file>" >&2
    exit 2
    ;;
esac
