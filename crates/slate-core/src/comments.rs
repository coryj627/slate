// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Which `%%` marks of a note's body make a comment (#2313, plan 48 §3.1).
//!
//! **What begins first wins,** between a comment and inline code or a
//! formula:
//!
//! - A `%%` in inline code or a formula that begins outside a comment is no
//!   mark.
//! - Once a comment is open, a backtick or `$` in it means nothing, and the
//!   next `%%` closes it. What follows the comment is read afresh.
//! - A `%%` in a code block opens nothing, but it closes a comment.
//!
//! So a comment always runs from one `%%` to the very next one.
//! `editor_spans::CommentIndex` relies on that.

use crate::forward_scan::{RangeCursor, add_steps};
use pulldown_cmark::{Event, Options, Parser, Tag};
use std::collections::HashMap;

/// The comments of a body, in order.
#[derive(Debug, Default, PartialEq, Eq)]
pub(crate) struct Comments {
    /// From the first `%` to past the last one.
    pub(crate) ranges: Vec<(usize, usize)>,
    /// From here on, it is not clear where a comment ends, so whatever leaves
    /// comments out must hide everything from here to the last `%%`. Two
    /// things set it, and the first one counts:
    ///
    /// - A `%%` in a code block closed a comment. It may as well belong to the
    ///   code (a Mermaid comment). Then this is the end of that comment.
    /// - A comment opened after text on its line and closed on a later line.
    ///   Obsidian's reading view takes such a `%%` for text, so that the marks
    ///   after it pair up differently. Then this is its opening `%%`.
    ///
    /// The editor has no use for it. Leaving comments out is #2323.
    pub(crate) unclear_from: Option<usize>,
}

impl Comments {
    /// `code_blocks` and `inline` (inline code and formulas) are each sorted
    /// and disjoint. It does no harm if `inline` holds the blocks too. `more`
    /// are the parser options that found them, beside Slate's own.
    pub(crate) fn of(
        body: &str,
        code_blocks: &[(usize, usize)],
        inline: &[(usize, usize)],
        more: Options,
    ) -> Self {
        let mut comments = Self::default();
        let mut marks = body.match_indices("%%").map(|(at, _)| at).peekable();
        let mut code = RangeCursor::new(code_blocks);
        let mut literal = RangeCursor::new(inline);
        let mut dollars = RangeCursor::new(inline);
        let mut rest = RestOfBlock::new(body, more);
        let mut last_end = 0;
        while let Some(open) = marks.next() {
            // A range that began in the last comment means nothing here.
            let in_literal = if rest.covers(open) {
                rest.is_literal(open)
            } else {
                literal.holding(open).is_some_and(|r| r.0 >= last_end)
            };
            if in_literal || code.contains(open) {
                continue;
            }
            let Some(close) = marks.next() else {
                break;
            };
            let end = close + 2;
            comments.ranges.push((open, end));
            let since_last = std::mem::replace(&mut last_end, end)..end;

            let closed_in_code = code.contains(close);
            if comments.unclear_from.is_none() {
                add_steps(end - open);
                if body[open..close].contains(['\n', '\r']) && begins_after_text(body, open) {
                    comments.unclear_from = Some(open);
                } else if closed_in_code && marks.peek().is_some() {
                    comments.unclear_from = Some(end);
                }
            }

            // The parser knows no comments. A backtick or `$` in one can have
            // changed what it made of the text after it. So can a single `$`
            // before it.
            if closed_in_code {
                continue;
            }
            let runs_on = literal.holding(end).is_some_and(|r| r.0 < end);
            add_steps(since_last.len());
            let has_stray_dollar = memchr::memchr_iter(b'$', &body.as_bytes()[since_last.clone()])
                .map(|at| since_last.start + at)
                .any(|at| dollars.holding(at).is_none_or(|r| r.1 > end));
            if runs_on || has_stray_dollar || rest.covers(end) {
                rest.begin(end);
            }
        }
        comments
    }
}

/// Whether text comes before `at` on its line: anything but space, `>` and
/// list marks with their checkbox. Obsidian's reading view lets a comment that
/// opens after those close on a later line.
fn begins_after_text(body: &str, at: usize) -> bool {
    let line_start = body[..at].rfind(['\n', '\r']).map_or(0, |i| i + 1);
    let mut before = body[line_start..at].trim_start();
    add_steps(at - line_start);
    while !before.is_empty() {
        let rest = before.strip_prefix('>').or_else(|| after_list_mark(before));
        let Some(rest) = rest else {
            return true;
        };
        before = rest.trim_start();
    }
    false
}

fn after_list_mark(text: &str) -> Option<&str> {
    let digits = text.bytes().take_while(u8::is_ascii_digit).count();
    let mark = if digits == 0 {
        text.strip_prefix(['-', '*', '+'])
    } else {
        text[digits..].strip_prefix(['.', ')'])
    };
    let item = mark?.strip_prefix([' ', '\t'])?.trim_start();
    let mut chars = item.chars();
    let is_box = chars.next() == Some('[') && chars.next().is_some() && chars.next() == Some(']');
    let after_box = chars.as_str();
    Some(if is_box && after_box.starts_with([' ', '\t']) {
        after_box
    } else {
        item
    })
}

/// Inline code and formulas from the end of a comment to the end of its
/// paragraph, read afresh, by the rules of CommonMark and of
/// [`crate::math::formula_ranges`].
struct RestOfBlock<'a> {
    body: &'a str,
    more: Options,
    /// Read up to here.
    at: usize,
    end: usize,
    /// The last literal range found.
    literal: (usize, usize),
    /// Up to here, each `$` is in a pair that is no formula, or closes it.
    no_dollar_to: usize,
    /// Where blocks begin, and the runs of backticks by their length. Most
    /// notes need neither.
    block_starts: Option<Vec<usize>>,
    backticks: Option<HashMap<usize, Vec<usize>>>,
}

impl<'a> RestOfBlock<'a> {
    fn new(body: &'a str, more: Options) -> Self {
        Self {
            body,
            more,
            at: 0,
            end: 0,
            literal: (0, 0),
            no_dollar_to: 0,
            block_starts: None,
            backticks: None,
        }
    }

    /// Whether `at` is in the paragraph that is being read afresh.
    fn covers(&self, at: usize) -> bool {
        at < self.end
    }

    fn begin(&mut self, at: usize) {
        self.at = at;
        self.literal = (at, at);
        self.no_dollar_to = at;
        if at < self.end {
            return;
        }
        let starts = self
            .block_starts
            .get_or_insert_with(|| block_starts(self.body, self.more));
        let next = starts.partition_point(|&start| start < at);
        self.end = starts.get(next).copied().unwrap_or(self.body.len());
    }

    /// `at` must not go down between calls.
    fn is_literal(&mut self, at: usize) -> bool {
        while self.at <= at && self.at < self.end {
            self.step();
        }
        self.literal.0 <= at && at < self.literal.1
    }

    /// Read on past the next backtick, `$` or backslash.
    fn step(&mut self) {
        let bytes = &self.body.as_bytes()[..self.end];
        let Some(next) = memchr::memchr3(b'`', b'$', b'\\', &bytes[self.at..]) else {
            self.at = self.end;
            return;
        };
        let start = self.at + next;
        add_steps(next + 1);
        let (length, pair) = match bytes[start] {
            b'\\' => (2, None),
            b'`' => {
                let run = bytes[start..].iter().take_while(|&&b| b == b'`').count();
                let end = self.closing_backticks(start + run, run);
                (run, end.map(|end| (end, true)))
            }
            _ if start < self.no_dollar_to => (1, None),
            _ if bytes.get(start + 1) == Some(&b'$') => (2, dollars(bytes, start + 2)),
            _ => (1, dollar(bytes, start + 1)),
        };
        self.at = match pair {
            Some((end, true)) => {
                self.literal = (start, end);
                end
            }
            // Code in it is still code.
            Some((end, false)) => {
                self.no_dollar_to = end;
                start + length
            }
            None => (start + length).min(self.end),
        };
    }

    /// The end of the next run of exactly `length` backticks.
    fn closing_backticks(&mut self, from: usize, length: usize) -> Option<usize> {
        let runs = self
            .backticks
            .get_or_insert_with(|| backtick_runs(self.body));
        let starts = runs.get(&length)?;
        let next = *starts.get(starts.partition_point(|&start| start < from))?;
        (next < self.end).then_some(next + length)
    }
}

/// The end of the `$` pair whose text begins at `from`, and whether it is a
/// formula. One that is none still uses up both marks, as in `math.rs`.
fn dollar(text: &[u8], from: usize) -> Option<(usize, bool)> {
    let first = *text.get(from)?;
    if first.is_ascii_whitespace() || first.is_ascii_digit() {
        return None;
    }
    let mut at = from;
    loop {
        let next = memchr::memchr3(b'$', b'\\', b'\n', &text[at..])?;
        add_steps(next + 1);
        at += next;
        match text[at] {
            b'\\' if text.get(at + 1) != Some(&b'\n') => at = (at + 2).min(text.len()),
            b'\\' => return None,
            b'$' => {
                let is_money = text.get(at + 1).is_some_and(u8::is_ascii_digit);
                let is_formula = !text[at - 1].is_ascii_whitespace() && !is_money;
                return Some((at + 1, is_formula));
            }
            _ => return None,
        }
    }
}

/// The same for a pair of `$$`. A formula in it has no `$` of its own.
fn dollars(text: &[u8], from: usize) -> Option<(usize, bool)> {
    let mut at = from;
    let mut has_dollar = false;
    loop {
        let next = memchr::memchr2(b'$', b'\\', &text[at..])?;
        add_steps(next + 1);
        at += next;
        if text[at] == b'\\' {
            at = (at + 2).min(text.len());
        } else if text[at..].starts_with(b"$$") {
            let is_blank = text[from..at].iter().all(u8::is_ascii_whitespace);
            return Some((at + 2, !has_dollar && !is_blank));
        } else {
            has_dollar = true;
            at += 1;
        }
    }
}

/// Where a paragraph, a list item or any other block begins or ends.
pub(crate) fn block_starts(body: &str, more: Options) -> Vec<usize> {
    add_steps(body.len());
    let mut starts = Vec::new();
    let options = Options::ENABLE_STRIKETHROUGH | more;
    for (event, range) in Parser::new_ext(body, options).into_offset_iter() {
        if let Event::Start(tag) = event
            && !matches!(
                tag,
                Tag::Emphasis
                    | Tag::Strong
                    | Tag::Strikethrough
                    | Tag::Link { .. }
                    | Tag::Image { .. }
            )
        {
            starts.extend([range.start, range.end]);
        }
    }
    starts.sort_unstable();
    starts.dedup();
    starts
}

fn backtick_runs(body: &str) -> HashMap<usize, Vec<usize>> {
    add_steps(body.len());
    let mut runs: HashMap<usize, Vec<usize>> = HashMap::new();
    let bytes = body.as_bytes();
    let mut at = 0;
    while let Some(next) = memchr::memchr(b'`', &bytes[at..]) {
        let start = at + next;
        let length = bytes[start..].iter().take_while(|&&b| b == b'`').count();
        runs.entry(length).or_default().push(start);
        at = start + length;
    }
    runs
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::forward_scan::{assert_steady, for_each_text};
    use crate::links::BodyLinks;

    fn comments(body: &str) -> Comments {
        BodyLinks::of(body).comments(body)
    }

    /// Plan 48 §3.1. The second column is the text from the unclear place on.
    #[test]
    fn the_unclear_place_is_reported() {
        for (body, unclear) in [
            // A code block closed the comment.
            (
                "%%\n```mermaid\nhidden\n%% note\n```\nhidden\n%%\nx\n",
                Some(" note\n```\nhidden\n%%\nx\n"),
            ),
            ("%%\n\n    a %%\n\nhidden %%\n", Some("\n\nhidden %%\n")),
            // Nothing is left to hide after the last `%%`.
            ("%%\n```\n%%\n```\nx\n", None),
            // Text before the opening mark, and a later line.
            ("a %% b\nc %% d\n", Some("%% b\nc %% d\n")),
            (
                "Growth: 100 %% a.\n\n%%hidden%% b\n",
                Some("%% a.\n\n%%hidden%% b\n"),
            ),
            ("# %% a\nb %% c\n", Some("%% a\nb %% c\n")),
            ("%%a%% b %% c\nd %% e\n", Some("%% c\nd %% e\n")),
            ("1.%% a\nb %%\n", Some("%% a\nb %%\n")),
            ("-%% a\nb %%\n", Some("%% a\nb %%\n")),
            // The first of two counts.
            (
                "a %% b\nc %%\n\nd %% e\nf %%\n",
                Some("%% b\nc %%\n\nd %% e\nf %%\n"),
            ),
            (
                "a %%\n```\n%%\n```\nb %%\n",
                Some("%%\n```\n%%\n```\nb %%\n"),
            ),
            // Clear: on one line, or after a quote or list mark.
            ("a %% b %% c\n", None),
            ("%% a\n\nb %% c\n", None),
            ("  %% a\n\nb %% c\n", None),
            ("> %% a\n> b %% c\n", None),
            ("> - %% a\n>   b %% c\n", None),
            ("- %% a\n  b %% c\n", None),
            ("12. %% a\n    b %% c\n", None),
            ("1) %% a\n   b %% c\n", None),
            ("- [ ] %% a\n  b %% c\n", None),
            ("* [x] %% a\n  b %% c\n", None),
            ("a\n%%\nb\n%%\nc\n", None),
            ("a %% b\n", None),
            ("`%%` a\n`%%` b\n", None),
            ("```\n%% a\n```\n%% b %%\n", None),
        ] {
            for (body, unclear) in [
                (body.to_string(), unclear.map(str::to_string)),
                (
                    body.replace('\n', "\r\n"),
                    unclear.map(|text| text.replace('\n', "\r\n")),
                ),
            ] {
                let from = comments(&body).unclear_from;
                assert_eq!(from.map(|at| body[at..].to_string()), unclear, "{body:?}");
            }
        }
    }

    /// The pairing with nothing kept from one mark to the next: for each mark,
    /// the parser reads the whole note again, without the backticks, `$` and
    /// backslashes up to the end of the last comment.
    ///
    /// `None` if that makes other code blocks of the note, as it can where a
    /// line begins with three backticks.
    fn naive(body: &str) -> Option<Vec<(usize, usize)>> {
        let holds = |ranges: &[(usize, usize)], at| ranges.iter().any(|r| r.0 <= at && at < r.1);
        let code_blocks = BodyLinks::of(body).code_blocks;
        let mut found: Vec<(usize, usize)> = Vec::new();
        let mut marks = body.match_indices("%%").map(|(at, _)| at);
        while let Some(open) = marks.next() {
            let read = found.last().map_or(0, |comment| comment.1);
            let bare: String = body
                .char_indices()
                .map(|(at, c)| match c {
                    '`' | '$' | '\\' if at < read && !holds(&code_blocks, at) => 'x',
                    _ => c,
                })
                .collect();
            let bare = BodyLinks::of(&bare);
            if bare.code_blocks != code_blocks {
                return None;
            }
            if holds(&code_blocks, open) || holds(&bare.literal_ranges(), open) {
                continue;
            }
            let Some(close) = marks.next() else {
                break;
            };
            found.push((open, close + 2));
        }
        Some(found)
    }

    /// Each text of up to `max_len` of the `parts`, but only from two marks on.
    fn check_against_naive(parts: &[&str], max_len: usize) {
        let letters: String = ('a'..).take(parts.len()).collect();
        for_each_text(&letters, max_len, |letters| {
            let body: String = letters
                .bytes()
                .map(|letter| parts[usize::from(letter - b'a')])
                .collect();
            // In `$$a$ b`, the two scans behind `formula_ranges` disagree on
            // which `$` is left over. No reading of the rest can match that.
            if !body.contains("$$")
                && body.matches("%%").nth(1).is_some()
                && let Some(expected) = naive(&body)
            {
                assert_eq!(comments(&body).ranges, expected, "{body:?}");
            }
        });
    }

    #[test]
    fn backticks_after_a_comment_are_read_as_if_it_were_plain() {
        check_against_naive(&["%%", "`", " a", "\n", "\n\n- "], 7);
    }

    #[test]
    fn longer_runs_and_escapes_after_a_comment_are_read_as_if_it_were_plain() {
        check_against_naive(&["%%", "`", "`%%` ", "``", "\\", "\n```\n"], 6);
    }

    #[test]
    fn dollars_after_a_comment_are_read_as_if_it_were_plain() {
        check_against_naive(&["%%", "$", "$%%$", " ", "a"], 6);
        check_against_naive(&["%%", "$", "a", "\n"], 8);
    }

    /// `$a$5` is no formula, so code in it is code.
    #[test]
    fn code_between_dollars_after_a_comment_is_read_as_if_it_were_plain() {
        let found = comments("$a %% %%\n$`%%%% #s `$5");
        assert_eq!(found.ranges, [(3, 8)]);
        check_against_naive(&["%%", "`", "$", "5", "a"], 7);
    }

    #[test]
    fn time_grows_with_the_note() {
        for unit in [
            "%% $ %% $`a`$5",
            "%% ` %% ",
            "%% $x %% ",
            "%% $a %%$",
            "%% ` %% `%%` ",
            "%% `` %% ` ",
            "%% $$ %% $",
            "a %%\nb %%\n",
            "%% ` %%\n\n",
            "%%",
            "- %% $ %% `\n",
            "%% \\` %% \\$",
        ] {
            let note = |units| unit.repeat(units);
            assert_steady(unit, 500, note, |body| BodyLinks::of(body).comments(body));
        }
    }
}
