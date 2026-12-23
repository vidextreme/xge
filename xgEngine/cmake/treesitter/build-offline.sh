#!/usr/bin/env bash
# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Builds libtree-sitter and libtree-sitter-cpp into xgEngine/tools where github.com can't be reached but crates.io can.
# The crates hold the same C sources as the tags CMakeLists.txt pins. Once both libraries exist, XGEReflect.cmake uses
# them and doesn't clone. Run it before the first configure; delete the libraries to go back to the git build.
#
#   bash xgEngine/cmake/treesitter/build-offline.sh
#
# Keep the versions in step with CMakeLists.txt. The hashes are the crates.io index checksums.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
engine="$(cd "$here/../.." && pwd)"
work="$engine/../build/_treesitter-offline"

fetch() { # <crate> <version> <sha256> <destination>
    local archive="$work/$1-$2.crate"
    curl -fsSL --retry 3 -o "$archive" "https://static.crates.io/crates/$1/$1-$2.crate"
    echo "$3  $archive" | sha256sum --check --quiet
    rm -rf "$4"
    mkdir -p "$4"
    tar -xzf "$archive" -C "$4" --strip-components=1
}

mkdir -p "$work"
# The tree-sitter crate is the repository's lib folder; CMakeLists.txt expects lib/src/lib.c.
fetch tree-sitter 0.25.10 78f873475d258561b06f1c595d93308a7ed124d9977cb26b148c2084a4a3cc87 "$work/treesitter/lib"
fetch tree-sitter-cpp 0.23.4 df2196ea9d47b4ab4a31b9297eaa5a5d19a0b121dceb9f118f6790ad0ab94743 "$work/treesitter_cpp"

cmake -S "$here" -B "$work/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DXGE_TOOLS_DIR="$engine/tools" \
    -DFETCHCONTENT_SOURCE_DIR_TREESITTER="$work/treesitter" \
    -DFETCHCONTENT_SOURCE_DIR_TREESITTER_CPP="$work/treesitter_cpp"
cmake --build "$work/build"
