// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! A search that only moves forward, for the hand-written scanners.
//!
//! A scanner that meets an opener (`[`, `[[`) has to know where the next
//! closer is. Searching from every opener again reads the rest of the note
//! once for each of them, so a note of unclosed openers took time in
//! proportion to the square of its length (#2310). [`NextMatch`] keeps the
//! answer until the scanner has passed it.

/// The next position that matches one fixed test, remembered between calls.
#[derive(Debug, Default)]
pub(crate) struct NextMatch {
    /// `None` before the first search. `usize::MAX` when nothing is left.
    at: Option<usize>,
}

impl NextMatch {
    /// The first position in `from..len` for which `is_match` holds.
    ///
    /// `from` must never go down between calls, and every call must pass the
    /// same test. All calls together then test each position at most once.
    pub(crate) fn at_or_after(
        &mut self,
        from: usize,
        len: usize,
        is_match: impl FnMut(&usize) -> bool,
    ) -> Option<usize> {
        let at = match self.at {
            Some(at) if at >= from => at,
            _ => {
                let at = (from..len).find(is_match).unwrap_or(usize::MAX);
                add_steps(at.min(len).saturating_sub(from) + 1);
                at
            }
        };
        self.at = Some(at);
        (at != usize::MAX).then_some(at)
    }
}

/// Record `n` bytes read, so that a test can count work instead of timing it:
/// a ratio of times fails on a busy runner. Does nothing outside tests.
#[cfg(not(test))]
#[inline(always)]
pub(crate) fn add_steps(_n: usize) {}

#[cfg(test)]
pub(crate) use testing::{add_steps, assert_linear, for_each_text};

#[cfg(test)]
mod testing {
    use std::cell::Cell;

    thread_local!(static STEPS: Cell<usize> = const { Cell::new(0) });

    pub(crate) fn add_steps(n: usize) {
        STEPS.with(|steps| steps.set(steps.get() + n));
    }

    /// Run `scan` on `source` and fail if it read each byte more than a fixed
    /// number of times on average.
    pub(crate) fn assert_linear<R>(name: &str, source: &str, scan: impl FnOnce(&str) -> R) -> R {
        const READS_PER_BYTE: usize = 12;
        STEPS.with(|steps| steps.set(0));
        let result = scan(source);
        let steps = STEPS.with(Cell::get);
        assert!(steps > 0, "{name}: no step was counted");
        assert!(
            steps <= source.len() * READS_PER_BYTE,
            "{name}: {steps} steps for {} bytes",
            source.len()
        );
        result
    }

    /// Call `check` with every text of up to `max_len` characters of
    /// `alphabet`.
    pub(crate) fn for_each_text(alphabet: &str, max_len: usize, mut check: impl FnMut(&str)) {
        fn extend(text: &mut String, alphabet: &str, left: usize, check: &mut impl FnMut(&str)) {
            check(text);
            if left == 0 {
                return;
            }
            for c in alphabet.chars() {
                text.push(c);
                extend(text, alphabet, left - 1, check);
                text.pop();
            }
        }
        extend(&mut String::new(), alphabet, max_len, &mut check);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn next_match_finds_what_a_fresh_search_finds() {
        let bytes = b"..x.xx...x..";
        for stride in 1..=4 {
            let mut next = NextMatch::default();
            for from in (0..=bytes.len()).step_by(stride) {
                let fresh = (from..bytes.len()).find(|&p| bytes[p] == b'x');
                let kept = next.at_or_after(from, bytes.len(), |&p| bytes[p] == b'x');
                assert_eq!(kept, fresh, "from {from}, stride {stride}");
            }
        }
    }
}
