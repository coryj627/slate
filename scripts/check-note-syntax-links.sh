#!/usr/bin/env bash
# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Fails if a program that calls only `slate_core::note_syntax` links a
# tree-sitter grammar (#2323). The grammars take about 18 MB, and a program
# such as Stylus uses the function to stay without them. Wired into
# .github/workflows/rust.yml and `make ci`.
#
# Usage: scripts/check-note-syntax-links.sh [cargo profile, default: ci]

set -euo pipefail

cd "$(git rev-parse --show-toplevel)"
profile="${1:-ci}"

program=$(cargo build --locked --quiet --workspace --example note_syntax \
    --profile "$profile" --message-format=json |
    sed -n 's/.*"executable":"\([^"]*note_syntax[^"]*\)".*/\1/p')

# The program works, and its symbols are there to look at.
found=$(printf 'A [[Note]]' | "$program")
if [[ "$found" != "2..10 Wikilink"* ]]; then
    echo "check-note-syntax-links: the program printed: $found" >&2
    exit 1
fi
symbols=$(nm "$program")
if ! grep -q 'note_syntax' <<<"$symbols"; then
    echo "check-note-syntax-links: $program has no symbols to check" >&2
    exit 1
fi

if grammars=$(grep -o 'tree_sitter[a-z_]*' <<<"$symbols" | sort -u); then
    echo "check-note-syntax-links: note_syntax links tree-sitter:" >&2
    echo "$grammars" >&2
    exit 1
fi
echo "note_syntax links no tree-sitter grammar ($(wc -c <"$program" | tr -d ' ') bytes, profile $profile)"
