// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Prints the MathML of the formula given on standard input.
//!
//! `scripts/check-small-programs-link.sh` builds this program and checks that
//! it holds nothing of MathCAT, so it must call nothing but `latex_to_mathml`.

use std::io::{Read, Write};

fn main() -> std::io::Result<()> {
    let mut formula = String::new();
    std::io::stdin().read_to_string(&mut formula)?;
    let mathml = slate_core::math::latex_to_mathml(formula.trim());
    writeln!(std::io::stdout().lock(), "{mathml}")
}
