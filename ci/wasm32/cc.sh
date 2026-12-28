#!/bin/sh
# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# The C compiler .github/workflows/wasm.yml hands the cc crate for
# wasm32-unknown-unknown (CC_wasm32_unknown_unknown, #2155). It exists for
# two reasons:
#
# - gcc has no WebAssembly back end, so every C build in slate-core's graph
#   needs clang. This names the image's clang-18, so a new default clang on
#   the runner cannot change the build unseen. SQLite (sqlite-wasm-rs) and
#   tree-sitter itself bring their own libc for the target, so their builds
#   reach clang unchanged.
# - Twelve of the 15 tree-sitter grammar crates were published before their
#   build scripts supported wasm32-unknown-unknown, and add none of the libc
#   headers tree-sitter-language exports for it
#   (DEP_TREE_SITTER_LANGUAGE_WASM_HEADERS). The other three (tree-sitter-c,
#   tree-sitter-css and tree-sitter-md) come from tree-sitter 0.26's
#   template: they add those headers, but compile 0.26's libc stubs, which
#   tree-sitter-language 0.1.9 turns into a compile error. Those stubs become
#   empty.c, because tree-sitter 0.27 supplies that libc itself. Some
#   grammars also call ctype functions, exit or static_assert the headers
#   leave out (include/slate_wasm_shim.h gives them).
#
# Remove it when the grammars publish releases built from tree-sitter 0.27's
# crate template. With SLATE_WASM_SWAP_LOG set, each swap appends the
# grammar's package name to that file, and wasm.yml fails unless the set is
# exactly tree-sitter-c, tree-sitter-css and tree-sitter-md, so a grammar
# that leaves the 0.26 template or joins it changes this comment and that
# list.
#
# Stylus keeps its own wrapper (scripts/wasm-c/), and it is Stylus's that
# builds the module: where the two disagree, Stylus's CI decides, and this
# helper follows it. This helper's facts are tests/test_cc.py.
set -eu
clang=${SLATE_WASM_CLANG:-clang-18}
case "${CARGO_PKG_NAME:-}" in
  tree-sitter-*) ;;
  *) exec "$clang" "$@" ;;
esac
here=$(cd "$(dirname "$0")" && pwd)
headers=${DEP_TREE_SITTER_LANGUAGE_WASM_HEADERS:?a grammar build needs the wasm headers tree-sitter-language exports}
left=$#
while [ "$left" -gt 0 ]; do
  arg=$1
  shift
  left=$((left - 1))
  case "$arg" in
    */wasm/unsupported/tree-sitter-0.26/*.c)
      arg="$here/empty.c"
      [ -z "${SLATE_WASM_SWAP_LOG:-}" ] || printf '%s\n' "$CARGO_PKG_NAME" >> "$SLATE_WASM_SWAP_LOG"
      ;;
  esac
  set -- "$@" "$arg"
done
exec "$clang" -isystem "$headers" -isystem "$here/include" -include slate_wasm_shim.h "$@"
