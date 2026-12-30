// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Block-anchor (`^block-id`) extraction.
//!
//! Obsidian's convention for "embed this specific paragraph / list
//! item / blockquote / heading" is to mark the source with `^block-id`. Two
//! shapes:
//!
//! - **Trailing on the last line of a block**:
//!   ```text
//!   paragraph text spans multiple
//!   lines and ends with the anchor ^my-block
//!   ```
//!   The block is the paragraph; the anchor lives in the trailing
//!   whitespace of its last line.
//!
//! - **Standalone on a line of its own** immediately after a block:
//!   ```text
//!   paragraph text
//!   ^my-block
//!   ```
//!   The block is the paragraph above; the anchor line is consumed
//!   into the block's byte range so the `resolve_embed` reader
//!   re-emits the anchor when it returns the block's text.
//!
//! ## Block kinds
//!
//! `paragraph` / `list_item` / `blockquote` / `heading`. Classified via
//! `pulldown-cmark`'s offset iterator. A heading's block is the heading
//! alone, not the text under it. In a list item or a blockquote, the item
//! or the quote is the block. List items + blockquotes get
//! the same anchor handling as paragraphs — the resolver re-applies
//! the bullet / quote prefix when it renders the embed.
//!
//! ## What's NOT a block anchor
//!
//! - Anchors inside code blocks, inline code and formulas (`^id` is just
//!   text in a code example, and a superscript in a formula).
//! - Anchors inside HTML blocks.
//! - Anchors inside YAML frontmatter (where `^` is sometimes used
//!   as a YAML anchor marker — different concept).
//!
//! ## Equal ids in one file
//!
//! The last one wins, as in Obsidian 1.14.4. Obsidian takes an id only at
//! the end of its text. Slate also finds one in the middle (`See ^id for
//! more.`), but such an id never wins over one at the end, and an id with
//! no block never wins over one that has a block.
//!
//! ## Block ID grammar
//!
//! `^` followed by 1+ `[a-zA-Z0-9_-]` characters. Underscore and
//! hyphen allowed for stable hand-authored IDs; everything else
//! (including Unicode letters) is rejected to match Obsidian's
//! auto-generated ID shape.

use std::collections::HashMap;

use pulldown_cmark::{Event, Options, Parser, Tag, TagEnd};

use crate::forward_scan::{RangeCursor, add_steps};
use crate::line_index::LineTracker;

/// One block anchor discovered in a source file. `ordinal` is the
/// 0-based document-order index, stable across saves for a given
/// parser version. `byte_start..byte_end` covers the block's
/// bytes including the trailing or standalone `^id` text — the
/// resolver returns the byte slice directly.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct BlockAnchor {
    pub ordinal: u32,
    pub block_id: String,
    pub kind: BlockKind,
    /// 1-based line number where the block's first character sits.
    pub line_start: u32,
    /// 1-based line number where the block's last character sits
    /// (inclusive). For an anchor on a standalone line this is the
    /// anchor's line; for a trailing anchor this is the same line
    /// as the block's last content.
    pub line_end: u32,
    pub byte_start: u32,
    /// Exclusive.
    pub byte_end: u32,
    /// First ~120 chars of the block, trimmed and space-normalised.
    /// Stored alongside the bounds so the embed UI's AT label
    /// doesn't have to re-read the source slice.
    pub text_preview: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum BlockKind {
    Paragraph,
    ListItem,
    BlockQuote,
    Heading,
}

impl BlockKind {
    pub fn as_str(self) -> &'static str {
        match self {
            BlockKind::Paragraph => "paragraph",
            BlockKind::ListItem => "list_item",
            BlockKind::BlockQuote => "blockquote",
            BlockKind::Heading => "heading",
        }
    }
}

/// Extract block anchors from a Markdown source string in document
/// order. Empty Vec for sources with no anchor markers.
pub fn extract_blocks(source: &str) -> Vec<BlockAnchor> {
    // Cheap prefilter: zero-anchor documents short-circuit before
    // the full pulldown-cmark walk. `^` followed by ASCII alphanum
    // / `_` / `-` covers every valid anchor; if no such pair
    // exists, there can't be any anchors.
    if !might_contain_anchor(source) {
        return Vec::new();
    }

    // The properties are no Markdown: parsed as such, their closing `---`
    // makes a heading of the line above it.
    let body = crate::frontmatter::body_after_frontmatter(source);
    let body_offset = source.len() - body.len();
    let body_line = LineTracker::new(source).line_at(body_offset) - 1;

    let excluded = crate::note_syntax::IndexSyntax::of(body).where_no_id_is;
    let mut preview = Preview::default();
    let anchors = anchors(body, &excluded, Options::empty());
    let out = anchors.into_iter().enumerate().map(|(ordinal, anchor)| {
        let block = anchor.block;
        BlockAnchor {
            ordinal: ordinal as u32,
            block_id: anchor.id.to_string(),
            kind: block.kind,
            line_start: body_line + block.line_start,
            line_end: body_line + anchor.line_end,
            byte_start: (body_offset + block.byte_start) as u32,
            byte_end: (body_offset + anchor.byte_end) as u32,
            text_preview: preview.of(body, block.byte_start, anchor.byte_end),
        }
    });
    out.collect()
}

/// The ids of `body` that name a block, in order, one for each name. No `^` in
/// `excluded` (sorted and disjoint) or in an HTML block is one. `more` are
/// parser options that the caller adds.
pub(crate) fn anchors<'a>(
    body: &'a str,
    excluded: &[(usize, usize)],
    more: Options,
) -> Vec<FoundAnchor<'a>> {
    if !might_contain_anchor(body) {
        return Vec::new();
    }
    // The parse tells the outermost block that holds each anchor, and where
    // each run of text ends.
    let BlockScan {
        blocks,
        text_ends,
        html,
    } = scan_blocks(body, more);
    let excluded = crate::links::join_ranges([excluded, &html]);
    let mut lines = LineCursor::new(body);
    let mut owners = OwnerCursor::new(&blocks);
    let mut ends = TextEnds { ahead: &text_ends };

    // Every id that has a block: enclosing it, or right above it if the id
    // stands on a line of its own.
    let mut found: Vec<FoundAnchor> = Vec::new();
    let mut chosen: HashMap<&str, usize> = HashMap::new();
    for (anchor_byte, id) in find_anchor_candidates(body, &excluded) {
        let line = lines.line_at(anchor_byte);
        let Some(block) = owners.owner_of(anchor_byte, line) else {
            continue;
        };
        // The bounds take in the rest of the anchor's line, so that the
        // resolver's byte slice includes the `^id`, and the whole of a
        // heading, so that it stays one.
        let (byte_end, line_end) = (line.end, line.number).max(block.at_least_to);
        let ends_its_text = ends.has(anchor_byte + 1 + id.len());
        let this = found.len();
        found.push(FoundAnchor {
            at: anchor_byte,
            id,
            block: *block,
            byte_end,
            line_end,
            ends_its_text,
        });
        chosen
            .entry(id)
            .and_modify(|best| {
                if ends_its_text || !found[*best].ends_its_text {
                    *best = this;
                }
            })
            .or_insert(this);
    }

    let mut n = 0..;
    found.retain(|anchor| Some(chosen[anchor.id]) == n.next());
    found
}

/// An id that has a block, and what decides between equal ones.
pub(crate) struct FoundAnchor<'a> {
    /// The place of its `^`.
    pub(crate) at: usize,
    pub(crate) id: &'a str,
    pub(crate) block: BlockRange,
    /// Where the block ends, with the line of the id.
    pub(crate) byte_end: usize,
    line_end: u32,
    /// Nothing but space follows it in its paragraph, item or heading.
    ends_its_text: bool,
}

#[derive(Debug, Clone, Copy)]
pub(crate) struct BlockRange {
    kind: BlockKind,
    /// 1-based line number of `byte_start`.
    line_start: u32,
    pub(crate) byte_start: usize,
    byte_end: usize,
    /// For a heading, its end without the line end, and that line's number:
    /// an underlined heading goes on after the line with the id. Zero for the
    /// other kinds.
    at_least_to: (usize, u32),
}

/// What one parse of a body tells about its blocks.
struct BlockScan {
    /// The outermost blocks that can own an anchor.
    blocks: Vec<BlockRange>,
    /// Where each run of text ends, without the space after it. A run is what
    /// one paragraph, heading or list item says up to the next block.
    text_ends: Vec<usize>,
    html: Vec<(usize, usize)>,
}

fn scan_blocks(body: &str, more: Options) -> BlockScan {
    // Track only the OUTERMOST block of each kind so a paragraph
    // nested in a list item doesn't show up as both kinds. The
    // outer kind (list_item) wins because it's what the user
    // typically means when they say "embed this".
    let mut depth: i32 = 0;
    let mut current: Option<(BlockKind, usize)> = None;
    let mut blocks: Vec<BlockRange> = Vec::new();
    let mut text_ends = Vec::new();
    let mut html = Vec::new();
    let mut run: Option<(usize, usize)> = None;
    let mut lines = LineTracker::new(body);
    for (event, range) in Parser::new_ext(body, more).into_offset_iter() {
        if is_inline(&event) {
            let (start, end) = run.unwrap_or((range.start, range.end));
            run = Some((start, end.max(range.end)));
            continue;
        }
        if let Some((start, end)) = run.take() {
            text_ends.push(start + body[start..end].trim_end().len());
        }
        let opens = match event {
            Event::Start(Tag::Paragraph) => Some(BlockKind::Paragraph),
            Event::Start(Tag::Item) => Some(BlockKind::ListItem),
            Event::Start(Tag::BlockQuote(_)) => Some(BlockKind::BlockQuote),
            Event::Start(Tag::Heading { .. }) => Some(BlockKind::Heading),
            Event::Start(Tag::HtmlBlock) => {
                html.push((range.start, range.end));
                None
            }
            _ => None,
        };
        if let Some(kind) = opens {
            if depth == 0 {
                current = Some((kind, range.start));
            }
            depth += 1;
        }
        if matches!(
            event,
            Event::End(
                TagEnd::Paragraph | TagEnd::Item | TagEnd::BlockQuote(_) | TagEnd::Heading(_)
            )
        ) {
            depth -= 1;
            if depth == 0
                && let Some((kind, start)) = current.take()
            {
                let line_start = lines.line_at(start);
                let at_least_to = if kind == BlockKind::Heading {
                    let end = start + body[start..range.end].trim_end().len();
                    (end, lines.line_at(end))
                } else {
                    (0, 0)
                };
                blocks.push(BlockRange {
                    kind,
                    line_start,
                    byte_start: start,
                    byte_end: range.end,
                    at_least_to,
                });
            }
        }
    }
    BlockScan {
        blocks,
        text_ends,
        html,
    }
}

/// Whether the event is part of a run of text, not a block.
fn is_inline(event: &Event<'_>) -> bool {
    match event {
        Event::Start(tag) => is_inline_tag(&tag.to_end()),
        Event::End(tag) => is_inline_tag(tag),
        Event::Rule | Event::Html(_) => false,
        _ => true,
    }
}

fn is_inline_tag(tag: &TagEnd) -> bool {
    matches!(
        tag,
        TagEnd::Emphasis
            | TagEnd::Strong
            | TagEnd::Strikethrough
            | TagEnd::Superscript
            | TagEnd::Subscript
            | TagEnd::Link
            | TagEnd::Image
    )
}

/// The ends of the runs of text, asked for in order: each is passed once.
struct TextEnds<'a> {
    ahead: &'a [usize],
}

impl TextEnds<'_> {
    /// Whether a run ends at `at`, which must never go down between calls.
    fn has(&mut self, at: usize) -> bool {
        add_steps(1);
        while let [end, rest @ ..] = self.ahead
            && *end < at
        {
            add_steps(1);
            self.ahead = rest;
        }
        self.ahead.first() == Some(&at)
    }
}

/// Finds the block that owns each anchor. The blocks are outermost blocks in
/// document order, so they are sorted and disjoint, and the anchors are asked
/// for in order: each block is passed once (#2323).
struct OwnerCursor<'a> {
    blocks: &'a [BlockRange],
    /// How many blocks end at or before the last anchor.
    before_anchor: usize,
    /// How many blocks end at or before the last anchor's line starts.
    before_line: usize,
}

impl<'a> OwnerCursor<'a> {
    fn new(blocks: &'a [BlockRange]) -> Self {
        debug_assert!(blocks.windows(2).all(|w| w[0].byte_end <= w[1].byte_start));
        Self {
            blocks,
            before_anchor: 0,
            before_line: 0,
        }
    }

    /// Two cases:
    ///   - The anchor sits inside a block's range → trailing anchor.
    ///   - The anchor sits on a line immediately following a block's
    ///     end → standalone anchor.
    ///
    /// `line` is the anchor's line. `anchor_byte` must go up from call to call.
    fn owner_of(&mut self, anchor_byte: usize, line: &Line) -> Option<&'a BlockRange> {
        // Trailing-anchor case.
        pass_blocks(self.blocks, &mut self.before_anchor, anchor_byte);
        if let Some(inner) = self.blocks.get(self.before_anchor)
            && inner.byte_start <= anchor_byte
        {
            return Some(inner);
        }

        // Standalone-anchor case: the anchor is on its own line; the
        // line immediately above is either blank or the last content
        // line of a preceding block. Find the most recent block whose
        // end is on the same line as the line above the anchor (or one
        // line above, accommodating the trailing `\n` between the
        // block's end and the anchor line).
        let preceding_line_end = line.start.checked_sub(1)?; // the `\n` byte itself
        pass_blocks(self.blocks, &mut self.before_line, line.start);
        self.blocks[..self.before_line]
            .last()
            .filter(|b| b.byte_end >= preceding_line_end)
    }
}

/// Move `passed` over the blocks that end at or before `byte`.
fn pass_blocks(blocks: &[BlockRange], passed: &mut usize, byte: usize) {
    add_steps(1);
    while blocks.get(*passed).is_some_and(|b| b.byte_end <= byte) {
        add_steps(1);
        *passed += 1;
    }
}

/// Byte-walk over `source` looking for `^[A-Za-z0-9_-]+` candidates
/// outside excluded ranges. Returns `(byte_position_of_caret, id)`
/// pairs.
fn find_anchor_candidates<'a>(
    source: &'a str,
    excluded: &[(usize, usize)],
) -> Vec<(usize, &'a str)> {
    let mut excluded = RangeCursor::new(excluded);
    let bytes = source.as_bytes();
    let mut out: Vec<(usize, &str)> = Vec::new();
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i] != b'^' {
            i += 1;
            continue;
        }
        // Must be at start of a token: preceded by start-of-file,
        // whitespace, or the line-leading position. This rules out
        // `42^17` (a stray `^` in arithmetic) but accepts both
        // trailing-on-block (`text ^id`) and standalone-line (`^id`)
        // shapes.
        let preceded_ok = i == 0 || matches!(bytes[i - 1], b' ' | b'\t' | b'\n' | b'\r');
        if !preceded_ok {
            i += 1;
            continue;
        }
        if excluded.contains(i) {
            i += 1;
            continue;
        }
        // Consume the id.
        let id_start = i + 1;
        let mut id_end = id_start;
        while id_end < bytes.len() && is_id_byte(bytes[id_end]) {
            id_end += 1;
        }
        if id_end == id_start {
            i += 1;
            continue;
        }
        // Must be followed by end-of-line or whitespace — `^foo!`
        // isn't a clean anchor token.
        if id_end < bytes.len() {
            let next = bytes[id_end];
            if !matches!(next, b'\n' | b'\r' | b' ' | b'\t') {
                i = id_end;
                continue;
            }
        }
        out.push((i, &source[id_start..id_end]));
        i = id_end;
    }
    out
}

fn might_contain_anchor(source: &str) -> bool {
    // Two bytes minimum (`^x`); fast scan for `^` followed by an
    // id byte.
    let bytes = source.as_bytes();
    let mut i = 0;
    while i + 1 < bytes.len() {
        if bytes[i] == b'^' && is_id_byte(bytes[i + 1]) {
            return true;
        }
        i += 1;
    }
    false
}

#[inline]
fn is_id_byte(b: u8) -> bool {
    b.is_ascii_alphanumeric() || b == b'_' || b == b'-'
}

/// One line of a source.
struct Line {
    /// 1-based.
    number: u32,
    start: usize,
    /// The position of the `\n` that ends the line, or the source's end.
    end: usize,
}

/// Finds the line of each byte asked for, in order: each line is read once.
struct LineCursor<'a> {
    bytes: &'a [u8],
    line: Line,
}

impl<'a> LineCursor<'a> {
    fn new(source: &'a str) -> Self {
        let bytes = source.as_bytes();
        let line = Line {
            number: 1,
            start: 0,
            end: line_end(bytes, 0),
        };
        Self { bytes, line }
    }

    /// The line that holds `byte`, which must be in the source and must never
    /// go down between calls.
    fn line_at(&mut self, byte: usize) -> &Line {
        debug_assert!(self.line.start <= byte && byte < self.bytes.len());
        while self.line.end < byte {
            let start = self.line.end + 1;
            self.line = Line {
                number: self.line.number + 1,
                start,
                end: line_end(self.bytes, start),
            };
        }
        &self.line
    }
}

fn line_end(bytes: &[u8], start: usize) -> usize {
    let end = memchr::memchr(b'\n', &bytes[start..]).map_or(bytes.len(), |at| start + at);
    add_steps(end - start + 1);
    end
}

/// The first 120 characters of a block, with each run of whitespace as one
/// space, and `…` if there was more. The next anchor of the same block goes on
/// where the last one stopped, so a block is read once at most.
#[derive(Default)]
struct Preview {
    block_start: usize,
    read_to: usize,
    text: String,
    chars: usize,
    /// Whitespace was read after the last character of `text`.
    gap: bool,
    cut: bool,
}

impl Preview {
    const CAP: usize = 120;

    /// The preview of `source[start..end]`. For one block, `end` must never go
    /// down between calls.
    fn of(&mut self, source: &str, start: usize, end: usize) -> String {
        if self.block_start != start {
            *self = Self {
                block_start: start,
                read_to: start,
                ..Self::default()
            };
        }
        if !self.cut {
            for c in source[self.read_to..end].chars() {
                add_steps(1);
                self.push(c);
                if self.cut {
                    break;
                }
            }
            self.read_to = end;
        }
        self.text.clone()
    }

    fn push(&mut self, c: char) {
        if c.is_whitespace() {
            self.gap = self.chars > 0;
            return;
        }
        let space = std::mem::take(&mut self.gap).then_some(' ');
        for next in space.into_iter().chain([c]) {
            if self.chars == Self::CAP {
                self.text.push('…');
                self.cut = true;
                return;
            }
            self.text.push(next);
            self.chars += 1;
        }
    }
}

/// The same rules in the plainest form, as before #2323: it reads the note, the
/// line and the block again for every id. Slow, and the reference for what must
/// be found.
#[cfg(test)]
mod oracle {
    use super::{BlockAnchor, BlockRange, BlockScan, Options, is_id_byte, scan_blocks};

    pub(super) fn extract_blocks(source: &str) -> Vec<BlockAnchor> {
        let body = crate::frontmatter::body_after_frontmatter(source);
        let offset = source.len() - body.len();
        let BlockScan {
            blocks,
            text_ends,
            html,
        } = scan_blocks(body, Options::empty());
        let literal = crate::links::BodyLinks::of(body).literal_ranges();
        let excluded = crate::links::join_ranges([&literal, &html]);
        // In document order, each with its block if it has one.
        let anchors: Vec<(usize, String, BlockRange)> = find_anchor_candidates(body, &excluded)
            .into_iter()
            .filter_map(|(at, id)| {
                let block = find_owning_block(&blocks, body, at)?;
                Some((at, id, block))
            })
            .collect();
        let ends_its_text = |at: usize, id: &str| {
            text_ends
                .iter()
                .any(|&end| at < end && body[at + 1 + id.len()..].as_ptr() == body[end..].as_ptr())
        };

        let mut out: Vec<BlockAnchor> = Vec::new();
        for (at, id, block) in &anchors {
            let equal = || anchors.iter().filter(|(_, other, _)| other == id);
            let winner = equal()
                .rfind(|(at, ..)| ends_its_text(*at, id))
                .or_else(|| equal().next_back())
                .expect("the id itself");
            if winner.0 != *at {
                continue;
            }
            let (start, end) = (offset + block.byte_start, offset + block.byte_end);
            let (line_start, line_end) = line_range(source, start, end);
            out.push(BlockAnchor {
                ordinal: out.len() as u32,
                block_id: id.clone(),
                kind: block.kind,
                line_start,
                line_end,
                byte_start: start as u32,
                byte_end: end as u32,
                text_preview: preview_for(&source[start..end]),
            });
        }
        out
    }

    fn find_owning_block(
        blocks: &[BlockRange],
        source: &str,
        anchor_byte: usize,
    ) -> Option<BlockRange> {
        // Trailing-anchor case: linear scan; the per-file block count
        // is small enough not to need a btree.
        if let Some(inner) = blocks
            .iter()
            .find(|b| anchor_byte >= b.byte_start && anchor_byte < b.byte_end)
        {
            // Extend the block to include the rest of the line so the
            // anchor's text falls inside the returned bounds — the
            // resolver's byte slice should include the `^id`.
            let mut extended = *inner;
            extended.byte_end = end_of_line(source, anchor_byte).max(inner.at_least_to.0);
            return Some(extended);
        }

        // Standalone-anchor case: the anchor is on its own line; the
        // line immediately above is either blank or the last content
        // line of a preceding block. Find the most recent block whose
        // end is on the same line as the line above the anchor (or one
        // line above, accommodating the trailing `\n` between the
        // block's end and the anchor line).
        let anchor_line_start = start_of_line(source, anchor_byte);
        if anchor_line_start == 0 {
            return None;
        }
        let preceding_line_end = anchor_line_start - 1; // the `\n` byte itself
        blocks
            .iter()
            .rev()
            .find(|b| b.byte_end <= anchor_line_start && b.byte_end >= preceding_line_end)
            .map(|b| {
                let mut extended = *b;
                extended.byte_end = end_of_line(source, anchor_byte);
                extended
            })
    }

    fn find_anchor_candidates(source: &str, excluded: &[(usize, usize)]) -> Vec<(usize, String)> {
        let bytes = source.as_bytes();
        let mut out: Vec<(usize, String)> = Vec::new();
        let mut i = 0;
        while i < bytes.len() {
            if bytes[i] != b'^' {
                i += 1;
                continue;
            }
            // Must be at start of a token: preceded by start-of-file,
            // whitespace, or the line-leading position. This rules out
            // `42^17` (a stray `^` in arithmetic) but accepts both
            // trailing-on-block (`text ^id`) and standalone-line (`^id`)
            // shapes.
            let preceded_ok = i == 0 || matches!(bytes[i - 1], b' ' | b'\t' | b'\n' | b'\r');
            if !preceded_ok {
                i += 1;
                continue;
            }
            if byte_in_excluded_range(i, excluded) {
                i += 1;
                continue;
            }
            // Consume the id.
            let id_start = i + 1;
            let mut id_end = id_start;
            while id_end < bytes.len() && is_id_byte(bytes[id_end]) {
                id_end += 1;
            }
            if id_end == id_start {
                i += 1;
                continue;
            }
            // Must be followed by end-of-line or whitespace — `^foo!`
            // isn't a clean anchor token.
            if id_end < bytes.len() {
                let next = bytes[id_end];
                if !matches!(next, b'\n' | b'\r' | b' ' | b'\t') {
                    i = id_end;
                    continue;
                }
            }
            let id = std::str::from_utf8(&bytes[id_start..id_end])
                .expect("ASCII id bytes")
                .to_string();
            out.push((i, id));
            i = id_end;
        }
        out
    }

    fn start_of_line(source: &str, byte: usize) -> usize {
        let bytes = source.as_bytes();
        let mut i = byte;
        while i > 0 && bytes[i - 1] != b'\n' {
            i -= 1;
        }
        i
    }

    fn end_of_line(source: &str, byte: usize) -> usize {
        let bytes = source.as_bytes();
        let mut i = byte;
        while i < bytes.len() && bytes[i] != b'\n' {
            i += 1;
        }
        i
    }

    fn line_range(source: &str, byte_start: usize, byte_end: usize) -> (u32, u32) {
        let bytes = source.as_bytes();
        let mut line: u32 = 1;
        let mut start_line: u32 = 1;
        for (idx, b) in bytes.iter().enumerate() {
            if idx == byte_start {
                start_line = line;
            }
            if idx == byte_end.saturating_sub(1) {
                return (start_line, line);
            }
            if *b == b'\n' {
                line += 1;
            }
        }
        (start_line, line)
    }

    fn preview_for(text: &str) -> String {
        const CAP: usize = 120;
        let trimmed = text.trim();
        let normalised: String = trimmed.split_whitespace().collect::<Vec<_>>().join(" ");
        if normalised.chars().count() <= CAP {
            normalised
        } else {
            let mut out: String = normalised.chars().take(CAP).collect();
            out.push('…');
            out
        }
    }

    fn byte_in_excluded_range(byte: usize, ranges: &[(usize, usize)]) -> bool {
        ranges.iter().any(|(s, e)| byte >= *s && byte < *e)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::forward_scan::{assert_linear, assert_steady};

    fn ids(source: &str) -> Vec<String> {
        extract_blocks(source)
            .into_iter()
            .map(|b| b.block_id)
            .collect()
    }

    #[test]
    fn empty_source_returns_no_blocks() {
        assert!(extract_blocks("").is_empty());
    }

    #[test]
    fn plain_text_with_no_anchors_short_circuits() {
        let src = "Just a paragraph.\n\nAnother paragraph.\n";
        assert!(extract_blocks(src).is_empty());
    }

    #[test]
    fn trailing_anchor_on_paragraph_is_extracted() {
        let src = "Hello world ^my-block\n";
        let blocks = extract_blocks(src);
        assert_eq!(blocks.len(), 1);
        assert_eq!(blocks[0].block_id, "my-block");
        assert_eq!(blocks[0].kind, BlockKind::Paragraph);
        assert_eq!(blocks[0].line_start, 1);
    }

    #[test]
    fn standalone_anchor_below_paragraph_is_extracted() {
        let src = "Hello world\n^standalone-id\n";
        let blocks = extract_blocks(src);
        assert_eq!(blocks.len(), 1);
        assert_eq!(blocks[0].block_id, "standalone-id");
        assert_eq!(blocks[0].kind, BlockKind::Paragraph);
    }

    #[test]
    fn anchor_inside_code_fence_is_ignored() {
        let src = "```\nfn main() { ^not-a-block; }\n```\n\nReal ^real-id\n";
        assert_eq!(ids(src), vec!["real-id"]);
    }

    #[test]
    fn anchor_inside_frontmatter_is_ignored() {
        let src = "---\nfoo: bar\nanchor: ^ignored\n---\n\nBody ^kept\n";
        assert_eq!(ids(src), vec!["kept"]);
    }

    #[test]
    fn list_item_anchor_kind_is_list_item() {
        let src = "- alpha\n- beta ^bee\n- gamma\n";
        let blocks = extract_blocks(src);
        let bee = blocks.iter().find(|b| b.block_id == "bee").unwrap();
        assert_eq!(bee.kind, BlockKind::ListItem);
    }

    #[test]
    fn blockquote_anchor_kind_is_blockquote() {
        let src = "> quoted line one\n> quoted line two ^bq\n";
        let blocks = extract_blocks(src);
        assert_eq!(blocks.len(), 1);
        assert_eq!(blocks[0].block_id, "bq");
        assert_eq!(blocks[0].kind, BlockKind::BlockQuote);
    }

    #[test]
    fn anchor_at_eof_without_trailing_newline_parses() {
        let src = "Hello ^trailing";
        assert_eq!(ids(src), vec!["trailing"]);
    }

    #[test]
    fn caret_in_middle_of_word_is_ignored() {
        let src = "x42^17 is not a block.\n";
        assert!(extract_blocks(src).is_empty());
    }

    #[test]
    fn byte_range_includes_trailing_anchor() {
        let src = "Hello world ^my-block\n\nNext para.\n";
        let blocks = extract_blocks(src);
        let b = &blocks[0];
        let slice = &src[b.byte_start as usize..b.byte_end as usize];
        assert!(slice.contains("^my-block"), "got: {slice:?}");
    }

    #[test]
    fn preview_truncates_at_120_chars() {
        let long_text = "x".repeat(200);
        let src = format!("{long_text} ^id\n");
        let blocks = extract_blocks(&src);
        assert_eq!(blocks.len(), 1);
        let preview = &blocks[0].text_preview;
        // 120 chars + the ellipsis.
        assert_eq!(preview.chars().count(), 121);
        assert!(preview.ends_with('…'));
    }

    /// #2323: an id must not read the note, its line or its block again.
    #[test]
    fn block_scan_reads_each_byte_a_fixed_number_of_times() {
        const N: usize = 1_500;
        let ids = |unit: &dyn Fn(usize) -> String| (0..N).map(unit).collect::<String>();
        let inputs = [
            ("one paragraph", ids(&|n| format!("word ^i{n} ")), N),
            (
                "one paragraph, many lines",
                ids(&|n| format!("word ^i{n}\n")),
                N,
            ),
            ("short paragraphs", ids(&|n| format!("word ^i{n}\n\n")), N),
            (
                "300 KB of short paragraphs",
                (0..22_000).map(|n| format!("word ^i{n}\n\n")).collect(),
                22_000,
            ),
            // Fewer characters than a preview holds, so none is cut short.
            (
                "a long run of spaces",
                format!(
                    "word{}{}",
                    " ".repeat(100_000),
                    "^a ^b ^c ^d ^e ^f ^g ^h ^i ^j ^k ^l ^m ^n ^o ^p ^q ^r ^s ^t ^u ^v ^w ^x ^y ^z"
                ),
                26,
            ),
            (
                "a long run of spaces, many lines",
                format!(
                    "word{}{}",
                    " ".repeat(100_000),
                    "^a\n^b\n^c\n^d\n^e\n^f\n^g\n^h\n^i\n^j\n^k\n^l\n^m\n^n\n^o\n^p\n^q\n^r\n^s\n^t"
                ),
                20,
            ),
            (
                "a heading",
                format!("Text.\n\n\n# {}", ids(&|n| format!("^i{n} "))),
                N,
            ),
            ("one id again and again", ids(&|_| "word ^i\n\n".into()), 1),
            ("formulas", ids(&|n| format!("$x ^no y$ w ^i{n}\n\n")), N),
            (
                "between code blocks",
                ids(&|n| format!("```\nx\n```\n\nw ^i{n}\n\n")),
                N,
            ),
        ];
        for (name, source, found) in &inputs {
            let blocks = assert_linear(name, source, extract_blocks);
            assert_eq!(blocks.len(), *found, "{name}");
        }
    }

    /// The code blocks, the blocks and the lines are passed once, not searched
    /// for every id.
    #[test]
    fn block_scan_takes_the_same_steps_for_each_byte() {
        let notes: [(&str, &str); 3] = [
            ("code, links and ids", "```\nx\n```\n\n`x` [[a]] ^N\n\n"),
            ("ids on their own line", "word\n^N\n\n"),
            ("ids in one paragraph", "word ^N\n"),
        ];
        for (name, unit) in notes {
            let note = |n: usize| {
                (0..n)
                    .map(|i| unit.replace('N', &format!("{i:05}")))
                    .collect()
            };
            assert_steady(name, 500, note, extract_blocks);
        }
    }

    /// Every short text over the characters that make blocks and ids.
    #[test]
    fn block_scan_matches_the_old_one_on_every_short_text() {
        crate::forward_scan::for_each_text("^a \n>-#", 6, |text| {
            assert_eq!(
                extract_blocks(text),
                oracle::extract_blocks(text),
                "{text:?}"
            );
        });
    }

    #[test]
    fn block_scan_matches_the_old_one_on_random_notes() {
        use proptest::prelude::*;
        const LONG: &str = "a run of words that is longer than one preview, so that the preview of the block \
            that holds it is cut short and then kept for the ids that follow it ";
        let part = prop::sample::select(vec![
            LONG,
            LONG,
            "^a",
            " ^b",
            " ^c1",
            "\n^d",
            " ^e\n",
            "^",
            "word ",
            "a long run of words, ",
            "é\u{3000}",
            "   ",
            "\t",
            "\n",
            "\n\n",
            "\r\n",
            "\r\n\r\n",
            "- ",
            "  - ",
            "1. ",
            "> ",
            "# ",
            "===\n",
            "---\n",
            "```\n",
            "`",
            "<div>\n",
            "</div>\n\n",
            "$",
            "$$\n",
            "**",
            "[a](b)",
            "---\na: ^p\n---\n",
        ]);
        proptest!(|(parts in prop::collection::vec(part, 0..80))| {
            let text = parts.concat();
            prop_assert_eq!(extract_blocks(&text), oracle::extract_blocks(&text));
        });
    }

    fn text_of<'a>(source: &'a str, id: &str) -> Option<&'a str> {
        extract_blocks(source)
            .iter()
            .find(|b| b.block_id == id)
            .map(|b| &source[b.byte_start as usize..b.byte_end as usize])
    }

    /// #2309: the id in code or a formula is no id, on either side of the
    /// real one.
    #[test]
    fn an_id_in_code_or_a_formula_does_not_take_the_real_ones_place() {
        for text in [
            "Use `git log ^base HEAD` first.",
            "Use `git log ^base `",
            "Take $x ^base y$ first.",
            "$$x ^base y$$",
            "$$\nx ^base\n$$",
            "$$\nx\n\ny ^base\n$$",
            "```\nx ^base\n```",
        ] {
            let real = "Actual answer ^base";
            for source in [format!("{text}\n\n{real}\n"), format!("{real}\n\n{text}\n")] {
                assert_eq!(text_of(&source, "base"), Some(real), "{source:?}");
            }
            assert_eq!(text_of(&format!("{text}\n"), "base"), None, "{text:?}");
        }
    }

    /// As in Obsidian 1.14.4: an id on a heading is the heading's.
    #[test]
    fn an_id_on_a_heading_is_the_headings() {
        for (source, heading) in [
            ("# Title ^hid\n\nUnder it.\n", "# Title ^hid"),
            ("Before.\n\n# Title ^hid\n\nUnder it.\n", "# Title ^hid"),
            ("Before.\n# Title ^hid\nUnder it.\n", "# Title ^hid"),
            ("# Title ^hid #\n\nUnder.\n", "# Title ^hid #"),
            ("Title ^hid\n===\n\nUnder.\n", "Title ^hid\n==="),
        ] {
            let blocks = extract_blocks(source);
            assert_eq!(blocks.len(), 1, "{source:?}");
            assert_eq!(blocks[0].kind, BlockKind::Heading, "{source:?}");
            assert_eq!(text_of(source, "hid"), Some(heading), "{source:?}");
        }
        // In a list or a quote, the item or the quote stays the block.
        assert_eq!(extract_blocks("- # T ^hid\n")[0].kind, BlockKind::ListItem);
        assert_eq!(
            extract_blocks("> # T ^hid\n")[0].kind,
            BlockKind::BlockQuote
        );
    }

    /// As in Obsidian 1.14.4: the last of two equal ids counts.
    #[test]
    fn duplicate_anchor_keeps_the_last() {
        for (source, text) in [
            ("First ^dup\n\nSecond ^dup\n", "Second ^dup"),
            ("# Title ^dup\n\nUnder ^dup\n\n## Later\n", "Under ^dup"),
            ("First ^dup\n\n# Title ^dup\n\nUnder.\n", "# Title ^dup"),
            ("- one ^dup\n- two ^dup\n- three\n", "- two ^dup"),
        ] {
            assert_eq!(ids(source), ["dup"], "{source:?}");
            assert_eq!(text_of(source, "dup"), Some(text), "{source:?}");
        }
    }

    /// Obsidian takes an id only at the end of its block. Slate finds one in
    /// the middle of a text too, but it must not hide a real one.
    #[test]
    fn an_id_in_the_middle_of_a_text_does_not_hide_one_at_its_end() {
        for middle in [
            "See ^mid for more.",
            "one ^mid\ntwo",
            "- one ^mid\n  two",
            "# About ^mid here",
            "> one ^mid\n> two",
        ] {
            let real = "Real ^mid";
            for source in [
                format!("{middle}\n\n{real}\n"),
                format!("{real}\n\n{middle}\n"),
            ] {
                assert_eq!(text_of(&source, "mid"), Some(real), "{source:?}");
            }
            assert!(text_of(middle, "mid").is_some(), "{middle:?}");
        }
    }

    #[test]
    fn the_blocks_stay_in_document_order_with_their_own_ordinals() {
        let source = "a ^x\n\nb ^y\n\nc ^x\n\nd ^z\n";
        assert_eq!(ids(source), ["y", "x", "z"]);
        let ordinals: Vec<_> = extract_blocks(source).iter().map(|b| b.ordinal).collect();
        assert_eq!(ordinals, [0, 1, 2]);
    }
}
