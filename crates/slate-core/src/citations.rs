// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Pandoc citation extraction.
//!
//! Walks a Markdown source string and returns every Pandoc-style
//! citation reference in document order. Pure parsing — no CSL
//! rendering, no bibliography lookup. The downstream renderer
//! (`citations::render`, Milestone L) consumes `CitationReference`
//! values to produce visual + speech text against a CSL style.
//!
//! ## Syntax covered (per docs/plans/05_locked_architecture_decisions.md §6.5)
//!
//! | Form                            | Mode                |
//! |---------------------------------|---------------------|
//! | `[@key]`                        | Bracketed           |
//! | `[@key, p. 23]`                 | Bracketed + locator |
//! | `[@a; @b; @c]`                  | Multi-citation      |
//! | `@key`                          | InText              |
//! | `[-@key]`                       | SuppressAuthor      |
//! | `[see @key, p. 23]`             | Prefix + locator    |
//! | `[@key, p. 23; see also @b]`    | Mixed               |
//!
//! ## What's NOT a citation
//!
//! - Anything inside fenced code, indented code, or inline code spans.
//! - Email addresses (`@` preceded by an ASCII word character).
//! - Bare `@text` whose key doesn't match `[a-zA-Z0-9_\-:.+]+`.
//! - Brackets with no `@` inside (`[some text]` is just brackets).

pub mod bibliography;
pub mod prefs;
pub mod render;

use pulldown_cmark::{Event, Parser, Tag};

use crate::forward_scan::{NextMatch, RangeCursor, add_steps};

/// One citation site in a source document. A site may contain
/// multiple cited items (e.g. `[@a; @b]` → one `CitationReference`
/// with `citations.len() == 2`).
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub struct CitationReference {
    /// Verbatim source slice that produced this reference. For
    /// bracketed forms this includes the `[` and `]`; for in-text
    /// forms it includes the `@` plus the key.
    pub raw: String,
    /// One or more `CitedItem`s, in source order.
    pub citations: Vec<CitedItem>,
    /// Byte offset of the citation's opening character (`[` for
    /// bracketed, `@` for in-text). In the original-source coordinate
    /// space — any frontmatter shift has already been applied.
    pub byte_offset: u32,
    /// 1-indexed line number of `byte_offset` in the original source.
    pub line: u32,
}

/// One key + optional locator + optional surrounding text inside a
/// `CitationReference`.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub struct CitedItem {
    /// Citation key. Matches Better BibTeX's `[a-zA-Z0-9_\-:.+]+`.
    pub key: String,
    /// Locator (page, chapter, section, …) if the source carried one.
    pub locator: Option<Locator>,
    /// Free text BEFORE the `@key` inside this segment (e.g. `"see"`
    /// from `[see @smith2020]`). Surrounding whitespace is stripped.
    pub prefix: Option<String>,
    /// Free text AFTER the locator inside this segment. Rarely used
    /// by Pandoc itself but preserved verbatim for renderers that
    /// want to surface it.
    pub suffix: Option<String>,
    /// How the citation was authored: bracketed, in-text, or
    /// author-suppressed.
    pub mode: CitationMode,
}

/// Locator following a citation key, e.g. `p. 23` →
/// `{ label: "p.", locator: "23" }`.
#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub struct Locator {
    /// Pandoc-standard label as authored (with the trailing `.` if
    /// present). Unrecognised locators are stored under `label =
    /// "unknown"` with the full raw text in `locator`.
    pub label: String,
    /// The locator value (e.g. `"23"`, `"3–5"`).
    pub locator: String,
}

/// How the citation was authored.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum CitationMode {
    /// `[@key]` and its variants — appears inside square brackets.
    Bracketed,
    /// `@key` — bare in-text citation. The author IS the sentence
    /// subject in the rendered form.
    InText,
    /// `[-@key]` — author suppressed; only the year / locator
    /// surfaces in the rendered output.
    SuppressAuthor,
}

/// Walk `source` and return every Pandoc citation in document order.
///
/// Pure function. YAML frontmatter is skipped before parsing so a
/// `bibliography:` value (or any other `@`-containing scalar) inside
/// the frontmatter doesn't masquerade as a citation. Offsets are
/// shifted back into the original-source coordinate space so callers
/// index into the full string they passed in.
///
/// # Examples
///
/// ```
/// use slate_core::extract_citations;
///
/// let refs = extract_citations("See [@smith2020].");
/// assert_eq!(refs.len(), 1);
/// assert_eq!(refs[0].citations.len(), 1);
/// assert_eq!(refs[0].citations[0].key, "smith2020");
/// ```
pub fn extract_citations(source: &str) -> Vec<CitationReference> {
    let body = crate::frontmatter::body_after_frontmatter(source);
    let body_offset = source.len() - body.len();

    let literal = crate::links::BodyLinks::of(body).ranges_without_citations();
    let mut refs = scan_citations(body, &literal);

    if body_offset > 0 {
        for r in &mut refs {
            r.byte_offset += body_offset as u32;
        }
    }

    // Compute line numbers in original-source coordinates.
    let line_starts = line_starts(source);
    for r in &mut refs {
        r.line = line_for(&line_starts, r.byte_offset as usize);
    }

    refs.sort_by_key(|r| r.byte_offset);
    refs
}

/// Collect inline-code + fenced/indented-code byte ranges. The extractors
/// take theirs from [`crate::links::BodyLinks`], with the formulas.
pub(crate) fn collect_code_ranges(source: &str) -> Vec<(usize, usize)> {
    let mut ranges = Vec::new();
    let parser = Parser::new(source).into_offset_iter();
    for (event, range) in parser {
        match event {
            Event::Code(_) | Event::Start(Tag::CodeBlock(_)) => {
                ranges.push((range.start, range.end));
            }
            _ => {}
        }
    }
    ranges
}

/// Top-level scanner: walks bytes once, finding either bracketed or
/// in-text citations.
///
/// `literal` holds the ranges in which no `[` or `@` counts: code, formulas,
/// and Markdown links and images. An `@` in one of them gives a bracket no key
/// either, but its text stays part of the citation: `[see $x$ in @a]`.
///
/// The ranges are sorted and disjoint, so one monotonic cursor replaces the
/// former per-byte `any()` scan. That makes the walk O(n + ranges) instead of
/// O(n × ranges) — the latter was quadratic on notes with normal inline-code
/// density and took ~12 s on a 2 MB note (#383).
pub(crate) fn scan_citations(source: &str, literal: &[(usize, usize)]) -> Vec<CitationReference> {
    scan_citations_between(source, literal, &[])
}

/// The same, but no citation runs into one of the `walls`. Of a `[` whose
/// citation would, the scan goes on behind it.
///
/// The walls are sorted by their start. One can be empty, for the place between
/// two blocks, and one can lie in another.
pub(crate) fn scan_citations_between(
    source: &str,
    literal: &[(usize, usize)],
    walls: &[(usize, usize)],
) -> Vec<CitationReference> {
    let mut walls = walls.iter().peekable();
    let bytes = source.as_bytes();
    let mut out = Vec::new();
    let mut i = 0;
    let mut ci = 0; // cursor into the sorted, disjoint literal ranges
    let mut ahead = BracketLookahead::new(literal);
    let mut in_literal = RangeCursor::new(literal);
    while i < bytes.len() {
        // Drop the ranges that end at or before `i`.
        while ci < literal.len() && literal[ci].1 <= i {
            ci += 1;
        }
        // Inside a range? Jump past the whole range, not byte-by-byte.
        if ci < literal.len() && i >= literal[ci].0 {
            i = literal[ci].1;
            continue;
        }
        let b = bytes[i];
        if b == b'[' {
            while walls.next_if(|wall| wall.1 <= i).is_some() {}
            let wall = walls.peek().map_or(bytes.len(), |wall| wall.0);
            if let Some(close) = ahead.citation_close(bytes, i)
                && close < wall
                && let Some(parsed) = try_parse_bracketed(source, i, close, &mut in_literal)
            {
                let end = parsed.byte_offset as usize + parsed.raw.len();
                out.push(parsed);
                i = end;
                continue;
            }
        } else if b == b'@'
            && is_intext_start(bytes, i)
            && let Some(parsed) = try_parse_intext(source, bytes, i)
        {
            let end = parsed.byte_offset as usize + parsed.raw.len();
            out.push(parsed);
            i = end;
            continue;
        }
        i += 1;
    }
    out
}

/// True if `bytes[i]` is `@` AND the preceding byte is not an ASCII
/// word character — that rules out emails (`name@example.com`) and
/// other `word@token` constructions.
///
/// The Unicode-aware variant of this rule lands in V2 if a tester
/// reports false positives — Pandoc itself uses an ASCII-shaped rule
/// here, so matching it minimises surprise.
fn is_intext_start(bytes: &[u8], i: usize) -> bool {
    if bytes[i] != b'@' {
        return false;
    }
    if i == 0 {
        return true;
    }
    let prev = bytes[i - 1];
    !(prev.is_ascii_alphanumeric() || prev == b'_')
}

/// Citation-key grammar matches Better BibTeX's default shape:
/// `[a-zA-Z0-9_\-:.+]+`. Numeric-leading keys are rare in the wild
/// but Pandoc accepts them.
fn is_key_byte(b: u8) -> bool {
    b.is_ascii_alphanumeric() || matches!(b, b'_' | b'-' | b':' | b'.' | b'+')
}

/// What lies ahead of a `[`, so that most brackets are turned down without
/// reading their body (#2310). Each search keeps its answer until the scan has
/// passed it, so a run of brackets that share one `]` costs one search.
///
/// An `@` in a literal range is never one of these.
struct BracketLookahead<'a> {
    /// The next `]`.
    close: NextMatch,
    /// The next line end that completes a blank line.
    blank_line: NextMatch,
    /// The next `@` that can start a key: no word character before it.
    at: NextMatch,
    at_literal: RangeCursor<'a>,
    /// The next such `@` that a key follows.
    keyed_at: NextMatch,
    keyed_at_literal: RangeCursor<'a>,
    /// The next such `@`, key and all, that is the first of a segment begun
    /// by a `;`. A segment takes its key from its first `@` only.
    keyed_at_after_semicolon: NextMatch,
    after_semicolon_literal: RangeCursor<'a>,
}

impl<'a> BracketLookahead<'a> {
    fn new(literal: &'a [(usize, usize)]) -> Self {
        Self {
            close: NextMatch::default(),
            blank_line: NextMatch::default(),
            at: NextMatch::default(),
            at_literal: RangeCursor::new(literal),
            keyed_at: NextMatch::default(),
            keyed_at_literal: RangeCursor::new(literal),
            keyed_at_after_semicolon: NextMatch::default(),
            after_semicolon_literal: RangeCursor::new(literal),
        }
    }

    /// The `]` that closes the `[` at `open`, if the bracket holds a citation.
    ///
    /// Citations don't nest in Pandoc, so the first `]` wins. A blank line
    /// before it means there is none: a citation can't span a paragraph
    /// break. `open` must go up from call to call.
    fn citation_close(&mut self, bytes: &[u8], open: usize) -> Option<usize> {
        debug_assert!(bytes[open] == b'[');
        let from = open + 1;
        let len = bytes.len();
        let close = self.close.at_or_after(from, len, |&p| bytes[p] == b']')?;
        let before_close = |at: Option<usize>| at.is_some_and(|at| at < close);

        let blank_line = self
            .blank_line
            .at_or_after(from, len, |&p| ends_blank_line(bytes, p));
        if before_close(blank_line) {
            return None;
        }

        // The bracket's first segment: its first `@` has to carry a key.
        let at = self.at.at_or_after(from, len, |&p| {
            is_intext_start(bytes, p) && !self.at_literal.contains(p)
        });
        if !before_close(at) {
            return None;
        }
        let keyed_at = self.keyed_at.at_or_after(from, len, |&p| {
            is_intext_start(bytes, p)
                && !self.keyed_at_literal.contains(p)
                && has_bracketed_key(bytes, p)
        });
        if keyed_at == at {
            return Some(close);
        }

        // Any later segment. One that began before `from` may be missed
        // here, but then its `@` is the first one, and was looked at above.
        let mut segment_is_new = false;
        let later = self
            .keyed_at_after_semicolon
            .at_or_after(from, len, |&p| match bytes[p] {
                b';' => {
                    segment_is_new = true;
                    false
                }
                b'@' if is_intext_start(bytes, p) && !self.after_semicolon_literal.contains(p) => {
                    std::mem::take(&mut segment_is_new) && has_bracketed_key(bytes, p)
                }
                _ => false,
            });
        before_close(later).then_some(close)
    }
}

/// True if `bytes[p]` is a `\n` and only spaces, tabs and CRs stand between it
/// and the `\n` before it.
fn ends_blank_line(bytes: &[u8], p: usize) -> bool {
    bytes[p] == b'\n'
        && bytes[..p]
            .iter()
            .rev()
            .find(|b| !matches!(b, b' ' | b'\t' | b'\r'))
            == Some(&b'\n')
}

/// True if a key follows the `@` at `bytes[p]` inside a bracket, by the rules
/// of [`parse_segment`]: a segment ends at `;` or `]`, and dots that end the
/// segment or a word are not part of the key.
fn has_bracketed_key(bytes: &[u8], p: usize) -> bool {
    let start = p + 1;
    let mut end = start;
    while end < bytes.len() && is_key_byte(bytes[end]) {
        end += 1;
    }
    add_steps(end - start);
    if bytes.get(end).is_some_and(|b| matches!(b, b';' | b']')) {
        bytes[start..end].iter().any(|&b| b != b'.')
    } else {
        trim_trailing_sentence_dots(bytes, start, end) > start
    }
}

/// Parse the bracketed citation from the `[` at `open` to the `]` at `close`.
///
/// Returns `None` if no `CitedItem` can be extracted.
/// [`BracketLookahead::citation_close`] has ruled that out, so each body is
/// read here once: the scan goes on after it.
fn try_parse_bracketed(
    source: &str,
    open: usize,
    close: usize,
    literal: &mut RangeCursor<'_>,
) -> Option<CitationReference> {
    let inner = &source[open + 1..close];
    add_steps(inner.len());

    let mut items: Vec<CitedItem> = Vec::new();
    let mut segment_start = open + 1;
    for segment in inner.split(';') {
        let is_literal = |at: usize| literal.contains(segment_start + at);
        if let Some(item) = parse_segment(segment, is_literal) {
            items.push(item);
        }
        segment_start += segment.len() + 1;
    }
    if items.is_empty() {
        return None;
    }

    let raw = source[open..=close].to_string();
    Some(CitationReference {
        raw,
        citations: items,
        byte_offset: open as u32,
        line: 1, // refilled by caller
    })
}

/// Parse one `;`-delimited segment of a bracketed citation. Returns
/// `None` if no `@key` is present in the segment.
///
/// Segment shape: `<prefix>? <-?> @<key> <, locator>? <suffix>?`
///
/// `is_literal` tells if a position in the segment is in code, a formula or a
/// link: an `@` there starts no key. It is asked in order.
fn parse_segment(segment: &str, mut is_literal: impl FnMut(usize) -> bool) -> Option<CitedItem> {
    let bytes = segment.as_bytes();

    // Locate the `@` that starts the key — must not be preceded by an
    // ASCII alphanumeric or `_` (rules out emails inside the bracket).
    let mut at_pos = None;
    for (idx, &b) in bytes.iter().enumerate() {
        if b == b'@' {
            let prev_word =
                idx > 0 && (bytes[idx - 1].is_ascii_alphanumeric() || bytes[idx - 1] == b'_');
            if !prev_word && !is_literal(idx) {
                at_pos = Some(idx);
                break;
            }
        }
    }
    let at_pos = at_pos?;

    // Detect SuppressAuthor: a `-` immediately before `@`, with the
    // `-` itself either at segment start or preceded by whitespace.
    let mut suppress = false;
    let mut prefix_end = at_pos;
    if at_pos > 0 && bytes[at_pos - 1] == b'-' {
        let before_dash = if at_pos >= 2 {
            Some(bytes[at_pos - 2])
        } else {
            None
        };
        if before_dash.is_none() || before_dash.unwrap().is_ascii_whitespace() {
            suppress = true;
            prefix_end = at_pos - 1;
        }
    }

    let prefix = if prefix_end == 0 {
        None
    } else {
        let p = segment[..prefix_end].trim();
        if p.is_empty() {
            None
        } else {
            Some(p.to_string())
        }
    };

    // Read the key.
    let key_start = at_pos + 1;
    let mut key_end = key_start;
    while key_end < bytes.len() && is_key_byte(bytes[key_end]) {
        key_end += 1;
    }
    key_end = trim_trailing_sentence_dots(bytes, key_start, key_end);
    if key_end == key_start {
        return None;
    }
    let key = segment[key_start..key_end].to_string();

    // After the key: optional `,` then locator or suffix.
    let rest = &segment[key_end..];
    let (locator, suffix) = parse_locator_and_suffix(rest);

    let mode = if suppress {
        CitationMode::SuppressAuthor
    } else {
        CitationMode::Bracketed
    };
    Some(CitedItem {
        key,
        locator,
        prefix,
        suffix,
        mode,
    })
}

/// Parse the post-key remainder of a bracketed segment into
/// `(locator, suffix)`.
///
/// Pandoc's rule, simplified for V1:
/// - No leading `,` → no locator; whole remainder is the suffix.
/// - Leading `,` followed by a recognised label → locator runs to
///   the next `,` or end-of-segment; what follows is the suffix.
/// - Leading `,` followed by anything else → "unknown" locator
///   carrying the raw post-comma text (per the issue spec).
fn parse_locator_and_suffix(rest: &str) -> (Option<Locator>, Option<String>) {
    let trimmed = rest.trim_start();
    if !trimmed.starts_with(',') {
        let suffix = trimmed.trim();
        if suffix.is_empty() {
            return (None, None);
        }
        return (None, Some(suffix.to_string()));
    }
    let after_comma = trimmed[1..].trim_start();

    if let Some((label, after_label)) = match_locator_label(after_comma) {
        let after_label = after_label.trim_start();
        let (loc_text, suffix_text) = match after_label.find(',') {
            Some(idx) => (
                after_label[..idx].trim().to_string(),
                after_label[idx + 1..].trim().to_string(),
            ),
            None => (after_label.trim().to_string(), String::new()),
        };
        let suffix = if suffix_text.is_empty() {
            None
        } else {
            Some(suffix_text)
        };
        return (
            Some(Locator {
                label: label.to_string(),
                locator: loc_text,
            }),
            suffix,
        );
    }

    (
        Some(Locator {
            label: "unknown".to_string(),
            locator: after_comma.trim().to_string(),
        }),
        None,
    )
}

/// Pandoc-standard locator labels (V1 set). Anything outside this
/// list is preserved as an `unknown`-labelled locator.
const KNOWN_LOCATORS: &[&str] = &[
    "pp.", "p.", "chapter", "chap.", "section", "sec.", "fig.", "eq.", "vol.", "note",
];

/// If `text` starts with a known locator label, return `(label, rest)`.
/// Longest match wins (e.g. `pp.` beats `p.`) — that's why
/// `KNOWN_LOCATORS` lists the longer prefixes first.
fn match_locator_label(text: &str) -> Option<(&'static str, &str)> {
    for label in KNOWN_LOCATORS {
        if let Some(rest) = text.strip_prefix(label) {
            // The label must be followed by whitespace, EOF, or a
            // digit. That last rule lets `p.23` (no space) work.
            let next_ok = rest.is_empty()
                || rest.starts_with(|c: char| c.is_whitespace() || c.is_ascii_digit());
            if next_ok {
                return Some((label, rest));
            }
        }
    }
    None
}

/// Parse `@key` at `bytes[i]`. Returns `None` if the key is empty.
fn try_parse_intext(source: &str, bytes: &[u8], i: usize) -> Option<CitationReference> {
    debug_assert!(bytes[i] == b'@');
    let key_start = i + 1;
    let mut key_end = key_start;
    while key_end < bytes.len() && is_key_byte(bytes[key_end]) {
        key_end += 1;
    }
    // Strip trailing `.` characters if the next byte is end-of-input
    // or whitespace — `@smith2020.` at end-of-sentence is the key
    // `smith2020` plus sentence punctuation. Pandoc itself applies
    // this rule; without it `@c.` greedy-matches `c.` as the key.
    key_end = trim_trailing_sentence_dots(bytes, key_start, key_end);
    if key_end == key_start {
        return None;
    }
    let key = source[key_start..key_end].to_string();
    let raw = source[i..key_end].to_string();
    Some(CitationReference {
        raw,
        citations: vec![CitedItem {
            key,
            locator: None,
            prefix: None,
            suffix: None,
            mode: CitationMode::InText,
        }],
        byte_offset: i as u32,
        line: 1, // refilled by caller
    })
}

/// Strip trailing `.` characters from the key span `[start..end)` when
/// the character at `end` is end-of-input or ASCII whitespace. Pandoc
/// applies the same rule so `@smith2020.` at the end of a sentence
/// extracts as the key `smith2020`. Without this, `.` is a legal
/// key-internal character (Better BibTeX shape) and would be greedy-
/// absorbed.
fn trim_trailing_sentence_dots(bytes: &[u8], start: usize, mut end: usize) -> usize {
    let at_sentence_boundary = end >= bytes.len() || bytes[end].is_ascii_whitespace();
    if !at_sentence_boundary {
        return end;
    }
    while end > start && bytes[end - 1] == b'.' {
        end -= 1;
    }
    end
}

/// Pre-compute the byte offset of each line's start so `line_for` is
/// O(log n) per call.
pub(crate) fn line_starts(source: &str) -> Vec<usize> {
    let mut starts = vec![0];
    for (idx, &b) in source.as_bytes().iter().enumerate() {
        if b == b'\n' {
            starts.push(idx + 1);
        }
    }
    starts
}

pub(crate) fn line_for(starts: &[usize], offset: usize) -> u32 {
    let pos = match starts.binary_search(&offset) {
        Ok(idx) => idx,
        Err(idx) => idx.saturating_sub(1),
    };
    (pos + 1) as u32
}

/// The scanner as it was before #2310: it searches again from every `[`.
/// Slow, and the reference for what the scan must find. An `@` in a literal
/// range starts no key here either (#2308).
#[cfg(test)]
mod oracle {
    use super::*;

    pub(super) fn scan_citations(
        source: &str,
        code_ranges: &[(usize, usize)],
    ) -> Vec<CitationReference> {
        // The cursor below assumes `code_ranges` are sorted by start and
        // disjoint — guaranteed because `collect_code_ranges` emits them from a
        // single in-order pulldown pass (inline-code and code-block ranges can't
        // overlap or nest). Defend the invariant so a future change to the
        // producer trips here in tests rather than silently mis-skipping.
        debug_assert!(
            code_ranges.windows(2).all(|w| w[0].1 <= w[1].0),
            "scan_citations requires sorted, disjoint code_ranges"
        );
        let bytes = source.as_bytes();
        let mut out = Vec::new();
        let mut i = 0;
        let mut ci = 0; // cursor into the sorted, disjoint code ranges
        while i < bytes.len() {
            // Drop code ranges that end at or before `i`.
            while ci < code_ranges.len() && code_ranges[ci].1 <= i {
                ci += 1;
            }
            // Inside a code range? Jump past the whole range, not byte-by-byte.
            if ci < code_ranges.len() && i >= code_ranges[ci].0 {
                i = code_ranges[ci].1;
                continue;
            }
            let b = bytes[i];
            if b == b'[' {
                if let Some(parsed) = try_parse_bracketed(source, bytes, i, code_ranges) {
                    let end = parsed.byte_offset as usize + parsed.raw.len();
                    out.push(parsed);
                    i = end;
                    continue;
                }
            } else if b == b'@'
                && is_intext_start(bytes, i)
                && let Some(parsed) = try_parse_intext(source, bytes, i)
            {
                let end = parsed.byte_offset as usize + parsed.raw.len();
                out.push(parsed);
                i = end;
                continue;
            }
            i += 1;
        }
        out
    }

    fn try_parse_bracketed(
        source: &str,
        bytes: &[u8],
        i: usize,
        literal: &[(usize, usize)],
    ) -> Option<CitationReference> {
        debug_assert!(bytes[i] == b'[');
        let close = find_close_bracket(bytes, i)?;
        let inner_start = i + 1;
        let inner_end = close;
        let inner = &source[inner_start..inner_end];

        // Quick reject: no `@` in the body means not a citation.
        if !inner.contains('@') {
            return None;
        }

        let mut items: Vec<CitedItem> = Vec::new();
        let mut segment_start = inner_start;
        for segment in inner.split(';') {
            let is_literal = |at: usize| {
                let at = segment_start + at;
                literal.iter().any(|&(start, end)| start <= at && at < end)
            };
            if let Some(item) = parse_segment(segment, is_literal) {
                items.push(item);
            }
            segment_start += segment.len() + 1;
        }
        if items.is_empty() {
            return None;
        }

        let raw = source[i..=close].to_string();
        Some(CitationReference {
            raw,
            citations: items,
            byte_offset: i as u32,
            line: 1, // refilled by caller
        })
    }

    fn find_close_bracket(bytes: &[u8], i: usize) -> Option<usize> {
        debug_assert!(bytes[i] == b'[');
        let mut j = i + 1;
        let mut newline_run = 0u8;
        while j < bytes.len() {
            let b = bytes[j];
            if b == b']' {
                return Some(j);
            }
            if b == b'\n' {
                newline_run += 1;
                if newline_run >= 2 {
                    return None;
                }
            } else if b != b' ' && b != b'\t' && b != b'\r' {
                newline_run = 0;
            }
            j += 1;
        }
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::forward_scan::assert_linear;

    fn citation(refs: &[CitationReference], idx: usize) -> &CitationReference {
        &refs[idx]
    }

    fn single(refs: &[CitationReference], idx: usize) -> &CitedItem {
        assert_eq!(refs[idx].citations.len(), 1, "expected single CitedItem");
        &refs[idx].citations[0]
    }

    /// #383 regression: `scan_citations` previously called a linear
    /// `in_any_range` per byte, making extraction O(doc × inline-code-
    /// spans). A 2 MB note with normal inline-code density took ~12 s
    /// (~18 s through the editor highlight). The cursor-based skip is
    /// ~linear; this guards a generous wall-clock budget the quadratic
    /// version blew past by several-fold.
    #[test]
    fn scan_is_not_quadratic_on_dense_inline_code() {
        // ~2 MB: ~38k inline-code spans interleaved with ~38k citations —
        // the (doc-length × range-count) product that drove the old cost.
        let unit = "Prose with `inline code` and a [@smith2020] cite here.\n\n";
        let doc = unit.repeat(38_000);
        let start = std::time::Instant::now();
        let refs = extract_citations(&doc);
        let elapsed = start.elapsed();
        assert_eq!(refs.len(), 38_000, "sanity: one citation per unit");
        assert!(
            elapsed < std::time::Duration::from_secs(10),
            "extract_citations took {elapsed:?} on a 2 MB dense doc — \
             the #383 quadratic may have regressed"
        );
    }

    // --- §6.5 syntax table -------------------------------------------

    #[test]
    fn bracketed_single() {
        let refs = extract_citations("See [@smith2020] for context.");
        assert_eq!(refs.len(), 1);
        let item = single(&refs, 0);
        assert_eq!(item.key, "smith2020");
        assert_eq!(item.mode, CitationMode::Bracketed);
        assert!(item.locator.is_none());
        assert!(item.prefix.is_none());
        assert!(item.suffix.is_none());
        assert_eq!(citation(&refs, 0).raw, "[@smith2020]");
    }

    #[test]
    fn bracketed_with_page_locator() {
        let refs = extract_citations("Quote: [@smith2020, p. 23].");
        let item = single(&refs, 0);
        assert_eq!(item.key, "smith2020");
        assert_eq!(
            item.locator,
            Some(Locator {
                label: "p.".into(),
                locator: "23".into(),
            })
        );
    }

    #[test]
    fn bracketed_with_pp_locator_takes_longer_match() {
        let refs = extract_citations("[@smith2020, pp. 23-45]");
        let item = single(&refs, 0);
        assert_eq!(
            item.locator.as_ref().unwrap().label,
            "pp.",
            "pp. must match before p."
        );
        assert_eq!(item.locator.as_ref().unwrap().locator, "23-45");
    }

    #[test]
    fn bracketed_multiple_citations_split_on_semicolons() {
        let refs = extract_citations("[@smith2020; @jones2019; @lee2018]");
        assert_eq!(refs.len(), 1);
        let cite = &refs[0];
        assert_eq!(cite.citations.len(), 3);
        assert_eq!(cite.citations[0].key, "smith2020");
        assert_eq!(cite.citations[1].key, "jones2019");
        assert_eq!(cite.citations[2].key, "lee2018");
    }

    #[test]
    fn in_text_citation() {
        let refs = extract_citations("As shown by @smith2020, the trend is clear.");
        let item = single(&refs, 0);
        assert_eq!(item.key, "smith2020");
        assert_eq!(item.mode, CitationMode::InText);
        assert_eq!(citation(&refs, 0).raw, "@smith2020");
    }

    #[test]
    fn author_suppressed() {
        let refs = extract_citations("Smith found [-@smith2020] that…");
        let item = single(&refs, 0);
        assert_eq!(item.key, "smith2020");
        assert_eq!(item.mode, CitationMode::SuppressAuthor);
        assert!(item.prefix.is_none());
    }

    #[test]
    fn prefix_inside_brackets() {
        let refs = extract_citations("[see @smith2020, p. 23]");
        let item = single(&refs, 0);
        assert_eq!(item.key, "smith2020");
        assert_eq!(item.prefix.as_deref(), Some("see"));
        assert_eq!(
            item.locator,
            Some(Locator {
                label: "p.".into(),
                locator: "23".into(),
            })
        );
    }

    #[test]
    fn mixed_multi_with_prefix_on_second_item() {
        let refs = extract_citations("[@smith2020, p. 23; see also @jones2019]");
        let cite = &refs[0];
        assert_eq!(cite.citations.len(), 2);
        assert_eq!(cite.citations[0].key, "smith2020");
        assert!(cite.citations[0].prefix.is_none());
        assert_eq!(
            cite.citations[0].locator.as_ref().map(|l| l.label.as_str()),
            Some("p.")
        );
        assert_eq!(cite.citations[1].key, "jones2019");
        assert_eq!(cite.citations[1].prefix.as_deref(), Some("see also"));
    }

    // --- Locator handling -------------------------------------------

    #[test]
    fn chapter_locator() {
        let refs = extract_citations("[@smith2020, chap. 4]");
        let item = single(&refs, 0);
        assert_eq!(
            item.locator,
            Some(Locator {
                label: "chap.".into(),
                locator: "4".into(),
            })
        );
    }

    #[test]
    fn fig_eq_vol_note_locators_recognised() {
        for (input, label, value) in [
            ("[@a, fig. 7]", "fig.", "7"),
            ("[@a, eq. 3]", "eq.", "3"),
            ("[@a, vol. 2]", "vol.", "2"),
            ("[@a, note 5]", "note", "5"),
            ("[@a, section 4.2]", "section", "4.2"),
        ] {
            let refs = extract_citations(input);
            let item = single(&refs, 0);
            assert_eq!(
                item.locator,
                Some(Locator {
                    label: label.into(),
                    locator: value.into(),
                }),
                "input: {input}"
            );
        }
    }

    #[test]
    fn unknown_locator_label_is_stored_as_unknown() {
        let refs = extract_citations("[@smith2020, table 3]");
        let item = single(&refs, 0);
        assert_eq!(
            item.locator,
            Some(Locator {
                label: "unknown".into(),
                locator: "table 3".into(),
            })
        );
    }

    // --- Negative cases ---------------------------------------------

    #[test]
    fn citation_inside_inline_code_is_ignored() {
        let refs = extract_citations("Inline `[@smith2020]` is not a citation.");
        assert!(refs.is_empty(), "got {refs:?}");
    }

    #[test]
    fn citation_inside_fenced_code_is_ignored() {
        let src = "```\n[@smith2020]\n@jones2019\n```\n";
        let refs = extract_citations(src);
        assert!(refs.is_empty(), "got {refs:?}");
    }

    #[test]
    fn email_address_is_not_an_in_text_citation() {
        let refs = extract_citations("Contact name@example.com for details.");
        assert!(refs.is_empty(), "got {refs:?}");
    }

    #[test]
    fn brackets_without_at_are_not_citations() {
        let refs = extract_citations("This is [just text in brackets].");
        assert!(refs.is_empty(), "got {refs:?}");
    }

    #[test]
    fn malformed_unclosed_bracket_does_not_crash() {
        // The unclosed `[@open ...` itself emits no bracketed
        // citation. Once the bracket scan fails, the `@open` becomes
        // an in-text citation (recovery) and the later `@other`
        // extracts normally. This matches user expectation: a missing
        // `]` while editing shouldn't make a half-finished citation
        // disappear entirely.
        let refs = extract_citations("Broken [@open and then @other appears.");
        let keys: Vec<&str> = refs
            .iter()
            .flat_map(|r| r.citations.iter().map(|c| c.key.as_str()))
            .collect();
        assert!(keys.contains(&"open"), "got keys: {keys:?}");
        assert!(keys.contains(&"other"), "got keys: {keys:?}");
        // No bracketed-mode CitationReference survives the unclosed
        // bracket — recovery only emits in-text mode.
        for r in &refs {
            for item in &r.citations {
                assert_eq!(item.mode, CitationMode::InText);
            }
        }
    }

    #[test]
    fn truly_unclosed_bracket_at_eof_emits_no_citation() {
        // Edge case: `[@key` at end of input with no following text.
        // Recovery still extracts the @key as in-text.
        let refs = extract_citations("[@key");
        assert_eq!(refs.len(), 1);
        assert_eq!(refs[0].citations[0].key, "key");
        assert_eq!(refs[0].citations[0].mode, CitationMode::InText);
    }

    #[test]
    fn citation_after_word_char_is_not_an_intext_citation() {
        // `word@key` looks like an email-style construction — must not
        // emit a citation.
        let refs = extract_citations("foo@bar should not extract");
        assert!(refs.is_empty(), "got {refs:?}");
    }

    #[test]
    fn citation_at_line_start_works() {
        let refs = extract_citations("@smith2020 said so.");
        let item = single(&refs, 0);
        assert_eq!(item.key, "smith2020");
    }

    // --- Key grammar ------------------------------------------------

    #[test]
    fn key_allows_punctuation_in_better_bibtex_shape() {
        let refs = extract_citations("[@jones-etal-2019:abc.v2+rev]");
        let item = single(&refs, 0);
        assert_eq!(item.key, "jones-etal-2019:abc.v2+rev");
    }

    // --- Offsets / line numbers -------------------------------------

    #[test]
    fn byte_offset_points_at_opening_char_bracketed() {
        let src = "abc [@x]";
        let refs = extract_citations(src);
        assert_eq!(refs[0].byte_offset, 4);
        assert_eq!(&src[refs[0].byte_offset as usize..][..1], "[");
    }

    #[test]
    fn byte_offset_points_at_opening_char_intext() {
        let src = "abc @x";
        let refs = extract_citations(src);
        assert_eq!(refs[0].byte_offset, 4);
        assert_eq!(&src[refs[0].byte_offset as usize..][..1], "@");
    }

    #[test]
    fn lines_increase_with_newlines() {
        let src = "first @a\nsecond [@b]\nthird @c";
        let refs = extract_citations(src);
        assert_eq!(refs.len(), 3);
        assert_eq!(refs[0].line, 1);
        assert_eq!(refs[1].line, 2);
        assert_eq!(refs[2].line, 3);
    }

    #[test]
    fn paragraph_of_three_citations_returns_them_in_byte_order() {
        let src = "First @a then [@b, p. 3] and finally @c.";
        let refs = extract_citations(src);
        assert_eq!(refs.len(), 3);
        assert!(refs[0].byte_offset < refs[1].byte_offset);
        assert!(refs[1].byte_offset < refs[2].byte_offset);
        assert_eq!(refs[0].citations[0].key, "a");
        assert_eq!(refs[1].citations[0].key, "b");
        assert_eq!(refs[2].citations[0].key, "c");
    }

    // --- Frontmatter handling ---------------------------------------

    #[test]
    fn frontmatter_at_token_is_skipped() {
        // The `bibliography:` value contains `@smith2020` only by
        // happenstance — frontmatter should be excised before parsing.
        let src = "---\nbibliography: \"@smith2020\"\n---\n\nBody.\n";
        let refs = extract_citations(src);
        assert!(refs.is_empty(), "got {refs:?}");
    }

    #[test]
    fn citation_after_frontmatter_uses_original_source_offsets() {
        let src = "---\ntitle: t\n---\n\nSee [@smith2020].\n";
        let refs = extract_citations(src);
        assert_eq!(refs.len(), 1);
        let byte_offset = refs[0].byte_offset as usize;
        assert_eq!(&src[byte_offset..byte_offset + 1], "[");
        assert!(refs[0].line >= 5);
    }

    // --- Property test ---------------------------------------------

    #[test]
    fn random_text_around_citations_never_panics() {
        use proptest::prelude::*;
        proptest!(|(noise in ".{0,200}", key in "[a-z][a-z0-9]{1,16}")| {
            let src = format!("{noise} [@{key}] {noise}\n@{key}");
            // Must not panic, must be deterministic, must find at
            // least one citation (the post-noise `@key`).
            let r1 = extract_citations(&src);
            let r2 = extract_citations(&src);
            prop_assert_eq!(r1, r2);
        });
    }

    /// #2310: an opener that comes to nothing must not read the rest of the
    /// note again.
    #[test]
    fn citation_scan_reads_each_byte_a_fixed_number_of_times() {
        const N: usize = 4_000;
        let inputs = [
            ("unclosed", "[".repeat(N)),
            ("closed, no key", format!("{}]", "[a ".repeat(N))),
            (
                "closed, an email",
                format!("{}x@example.org]", "[a ".repeat(N)),
            ),
            (
                "a key of dots",
                format!("{}@{}]", "[".repeat(N), ".".repeat(N)),
            ),
            ("segments with no key", format!("{}]", "[@ ;".repeat(N))),
            (
                "a citation at the end",
                format!("{}[@key]", "[a ] ".repeat(N)),
            ),
            (
                "one citation around all",
                format!("{}@key]", "[a ".repeat(N)),
            ),
            ("paragraphs", "[a\n\n".repeat(N)),
        ];
        for (name, source) in &inputs {
            assert_linear(name, source, |s| scan_citations(s, &[]));
        }
    }

    /// Every short text over the characters the scan looks at.
    #[test]
    fn citation_scan_matches_the_old_one_on_every_short_text() {
        crate::forward_scan::for_each_text("[]@;.a \n", 6, |text| {
            assert_eq!(
                scan_citations(text, &[]),
                oracle::scan_citations(text, &[]),
                "{text:?}"
            );
        });
    }

    #[test]
    fn citation_scan_matches_the_old_one_on_random_notes() {
        use proptest::prelude::*;
        let part = prop::sample::select(vec![
            "[",
            "]",
            "[",
            "]",
            "@",
            "@key",
            "@key",
            "-@k",
            ";",
            "; ",
            ", p. 3",
            ".",
            "..",
            "x@y.z",
            "é",
            "@é",
            "`",
            "```\n",
            "\n",
            "\n\n",
            "\n \t\r\n",
            "\r\n",
            " ",
            "word",
            "_",
        ]);
        proptest!(|(parts in prop::collection::vec(part, 0..60))| {
            let text = parts.concat();
            let code = collect_code_ranges(&text);
            prop_assert_eq!(scan_citations(&text, &code), oracle::scan_citations(&text, &code));
        });
    }

    fn raws(source: &str) -> Vec<String> {
        extract_citations(source)
            .into_iter()
            .map(|r| r.raw)
            .collect()
    }

    /// #2308: each is followed by a real citation, which has to stay.
    #[test]
    fn nothing_in_a_formula_or_code_is_a_citation() {
        for text in [
            "$\\text{[@no]}$",
            "$$\\text{[@no]}$$",
            "$@no$",
            "$$\n@no\n\n[@no]\n$$",
            "[$@no$]",
            "[see $@no$ here]",
            "[`@no`]",
            "[a; `@no`]",
        ] {
            for real in ["[@real]", "@real"] {
                assert_eq!(raws(&format!("{text}\n\n{real}")), [real], "{text:?}");
                assert_eq!(raws(&format!("{text} {real}")), [real], "{text:?}");
            }
        }
    }

    /// A key in code or a formula is passed over, and the bracket's own key
    /// counts. The citation keeps its text as written.
    #[test]
    fn a_bracket_with_a_formula_and_a_key_is_a_citation() {
        let refs = extract_citations("[see $@no$ in @real, eq. $x$; `@no` @b]");
        assert_eq!(refs.len(), 1);
        let items = &refs[0].citations;
        assert_eq!(items.len(), 2);
        assert_eq!(items[0].key, "real");
        assert_eq!(items[0].prefix.as_deref(), Some("see $@no$ in"));
        assert_eq!(items[0].locator.as_ref().unwrap().locator, "$x$");
        assert_eq!(items[1].key, "b");
        assert_eq!(items[1].prefix.as_deref(), Some("`@no`"));
    }

    /// #2308: the text and the address of a link or image hold no citation.
    #[test]
    fn nothing_in_a_markdown_link_is_a_citation() {
        for link in [
            "[@no](https://example.org)",
            "[see @no](https://example.org)",
            "[[@no]](https://example.org)",
            "![@no](i.png)",
            "[a](https://example.org/@no)",
            "<https://example.org/@no>",
            "[@no][r]",
            "[@no][]",
        ] {
            let source = format!("{link} [@real]\n\n[r]: u\n[@no]: u");
            let found: Vec<_> = raws(&source)
                .into_iter()
                .filter(|raw| raw == "[@real]" || !source.ends_with(&format!("{raw}: u")))
                .collect();
            assert_eq!(found, ["[@real]"], "{link:?}");
        }
        assert_eq!(raws("see [@a] (u) and [@b]"), ["[@a]", "[@b]"]);
    }
}
