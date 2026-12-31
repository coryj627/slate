#!/usr/bin/env bash
# Copyright (C) 2026 Cory Joseph
# SPDX-License-Identifier: AGPL-3.0-or-later
#
# Fails if a program that needs only a small part of slate-core links a large
# one, for a program such as Stylus, which must stay small to download:
#
# - `slate_core::note_syntax` must link no tree-sitter grammar (#2323). They
#   take about 18 MB.
# - `slate_core::math::latex_to_mathml` must link nothing of MathCAT, whose
#   rules for every language and braille code come with it.
#
# Wired into .github/workflows/rust.yml and `make ci`.
#
# Usage: scripts/check-small-programs-link.sh [cargo profile, default: ci]

set -euo pipefail

cd "$(git rev-parse --show-toplevel)"
profile="${1:-ci}"

# check <example> <its input> <how its output starts> <symbols it must not have>
check() {
    local example=$1 input=$2 expected=$3 unwanted=$4 program found symbols linked
    program=$(cargo build --locked --quiet --workspace --example "$example" \
        --profile "$profile" --message-format=json |
        sed -n 's/.*"executable":"\([^"]*'"$example"'[^"]*\)".*/\1/p')

    # The program works, and its symbols are there to look at.
    found=$(printf '%s' "$input" | "$program")
    if [[ "$found" != "$expected"* ]]; then
        echo "check-small-programs-link: $example printed: $found" >&2
        exit 1
    fi
    symbols=$(nm "$program")
    if ! grep -q "$example" <<<"$symbols"; then
        echo "check-small-programs-link: $program has no symbols to check" >&2
        exit 1
    fi

    if linked=$(grep -oE "$unwanted" <<<"$symbols" | sort -u); then
        echo "check-small-programs-link: $example links:" >&2
        echo "$linked" >&2
        exit 1
    fi
    echo "$example links none of $unwanted ($(wc -c <"$program" | tr -d ' ') bytes, profile $profile)"
}

check note_syntax 'A [[Note]]' '2..10 Wikilink' 'tree_sitter[a-z_]*'
# A symbol that ends in `libmathcat` is code of the standard library that was
# compiled there and is shared; MathCAT's own have their path after the name.
check latex_to_mathml 'x^2' '<math' 'libmathcat[0-9A-Za-z_]+|tree_sitter[a-z_]*'
