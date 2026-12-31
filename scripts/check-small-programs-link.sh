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

# For each symbol on standard input, the crate that defines it, such as
# `libmathcat`: the first one in a Rust name. A later one is only a type or
# the crate that asked for the code, as in the standard library's code to drop
# a list of MathCAT's items, which can stay behind without MathCAT. A name that
# is not Rust's, as in a grammar, is printed whole.
defined_in() {
    awk '{
        name = $NF
        # `Cs<hash>_10libmathcat`: the number is the length of the name.
        if (match(name, /Cs[0-9A-Za-z]+_[0-9]+/)) {
            size = substr(name, RSTART, RLENGTH)
            sub(/^.*_/, "", size)
            name = substr(name, RSTART + RLENGTH, size + 0)
        }
        print name
    }' | sort -u
}

# check <example> <its input> <how its output starts> <what it must not have>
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
    symbols=$(nm "$program" | defined_in)
    if ! grep -qx 'slate_core' <<<"$symbols"; then
        echo "check-small-programs-link: $program has no symbols to check" >&2
        exit 1
    fi

    if linked=$(grep -E "$unwanted" <<<"$symbols"); then
        echo "check-small-programs-link: $example links:" >&2
        echo "$linked" >&2
        exit 1
    fi
    echo "$example links none of $unwanted ($(wc -c <"$program" | tr -d ' ') bytes, profile $profile)"
}

check note_syntax 'A [[Note]]' '2..10 Wikilink' 'tree_sitter'
check latex_to_mathml 'x^2' '<math' '^libmathcat$|tree_sitter'
