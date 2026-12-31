// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Prints Slate's syntax in the note given on standard input, one item on a line.
//!
//! `scripts/check-small-programs-link.sh` builds this program and checks that it
//! holds no tree-sitter grammar, so it must call nothing but `note_syntax`.

use std::io::{Read, Write};

fn main() -> std::io::Result<()> {
    let mut note = String::new();
    std::io::stdin().read_to_string(&mut note)?;
    let found = slate_core::note_syntax(&note, 0, slate_core::NoteDialect::default());
    let mut out = std::io::stdout().lock();
    for item in found.items {
        writeln!(out, "{:?} {:?}", item.range, item.kind)?;
    }
    Ok(())
}
