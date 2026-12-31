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
//! alone, not the text under it.
//!
//! ## Blocks in blocks
//!
//! As in Obsidian 1.16.2 (#2360), the outermost block owns the id:
//!
//! - In a quote or a callout, that is the outermost quote, also for an id on a
//!   quote or a list item inside it.
//! - In a list, it is not the outermost item but the **innermost** one that
//!   holds the id. A paragraph, heading or quote in an item gives the item.
//!
//! The block of a list item is the whole item, with the items and paragraphs
//! under it. In a quote or a paragraph, the block ends with the line of the id.
//! The bytes are those of the note, so the lines under a nested item keep
//! their indentation.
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
    // By the start of the block: ids of an outer and an inner item can take
    // turns.
    let mut previews: HashMap<usize, Preview> = HashMap::new();
    let anchors = anchors(body, &excluded, Options::empty());
    let out = anchors.into_iter().enumerate().map(|(ordinal, anchor)| {
        let block = anchor.block;
        let preview = previews
            .entry(block.byte_start)
            .or_insert_with(|| Preview::at(block.byte_start));
        BlockAnchor {
            ordinal: ordinal as u32,
            block_id: anchor.id.to_string(),
            kind: block.kind,
            line_start: body_line + block.line_start,
            line_end: body_line + anchor.line_end,
            byte_start: (body_offset + block.byte_start) as u32,
            byte_end: (body_offset + anchor.byte_end) as u32,
            text_preview: preview.up_to(body, anchor.byte_end),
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
    // The parse tells the block that owns each anchor, and where each run of
    // text ends.
    let BlockScan {
        blocks,
        parts,
        text_ends,
        html,
    } = scan_blocks(body, more);
    let excluded = crate::links::join_ranges([excluded, &html]);
    let mut lines = LineCursor::new(body);
    let mut owners = OwnerCursor::new(&parts);
    let mut ends = TextEnds { ahead: &text_ends };

    // Every id that has a block: enclosing it, or right above it if the id
    // stands on a line of its own.
    let mut found: Vec<FoundAnchor> = Vec::new();
    let mut chosen: HashMap<&str, usize> = HashMap::new();
    for (anchor_byte, id) in find_anchor_candidates(body, &excluded) {
        let line = lines.line_at(anchor_byte);
        let Some(owner) = owners.owner_of(anchor_byte, line) else {
            continue;
        };
        let block = blocks[owner];
        // The bounds take in the rest of the anchor's line, so that the
        // resolver's byte slice includes the `^id`, the whole of a heading, so
        // that it stays one, and the whole of a list item.
        let (byte_end, line_end) = (line.end, line.number).max(block.at_least_to);
        let ends_its_text = ends.has(anchor_byte + 1 + id.len());
        let this = found.len();
        found.push(FoundAnchor {
            at: anchor_byte,
            id,
            block,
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
    /// For a heading or a list item, its end without the space after it, and
    /// that line's number: an underlined heading goes on after the line with
    /// the id, and so do the items under an item. Zero for the other kinds.
    at_least_to: (usize, u32),
}

/// A piece of the body that one block owns. An item with items in it has a
/// piece before, between and after them.
struct Part {
    start: usize,
    end: usize,
    /// The index of the block.
    owner: usize,
}

/// What one parse of a body tells about its blocks.
struct BlockScan {
    /// The blocks that can own an anchor: the outermost ones, and the items in
    /// an outermost item.
    blocks: Vec<BlockRange>,
    /// What each of them owns, in order. No part is empty.
    parts: Vec<Part>,
    /// Where each run of text ends, without the space after it. A run is what
    /// one paragraph, heading or list item says up to the next block.
    text_ends: Vec<usize>,
    html: Vec<(usize, usize)>,
}

fn scan_blocks(body: &str, more: Options) -> BlockScan {
    // A paragraph in a list item or a quote is no block of its own: "embed
    // this" means the item or the quote. An item in an item is one, unless
    // both are in a quote.
    let mut depth: i32 = 0;
    // The owners that are open, outermost first. More than one only if all
    // are list items.
    let mut open: Vec<usize> = Vec::new();
    let mut blocks: Vec<BlockRange> = Vec::new();
    let mut parts = Parts::default();
    let mut ends = TrimmedEnds::default();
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
        let is_in_item = open
            .last()
            .is_some_and(|&owner| blocks[owner].kind == BlockKind::ListItem);
        if let Some(kind) = opens {
            if depth == 0 || is_in_item && kind == BlockKind::ListItem {
                let start = match kind {
                    BlockKind::ListItem => marker_at(body, range.start),
                    _ => range.start,
                };
                parts.end_at(start, open.last());
                open.push(blocks.len());
                blocks.push(BlockRange {
                    kind,
                    line_start: lines.line_at(start),
                    byte_start: start,
                    at_least_to: (0, 0),
                });
            }
            depth += 1;
        }
        if let Event::End(
            tag @ (TagEnd::Paragraph | TagEnd::Item | TagEnd::BlockQuote(_) | TagEnd::Heading(_)),
        ) = event
        {
            depth -= 1;
            if depth == 0 || is_in_item && tag == TagEnd::Item {
                parts.end_at(range.end, open.last());
                if let Some(block) = open.pop().map(|owner| &mut blocks[owner])
                    && matches!(block.kind, BlockKind::Heading | BlockKind::ListItem)
                {
                    let end = ends.of(body, block.byte_start, range.end);
                    block.at_least_to = (end, lines.line_at(end));
                }
            }
        }
    }
    BlockScan {
        blocks,
        parts: parts.list,
        text_ends,
        html,
    }
}

/// The place of the marker (`-`, `1.`) of the list item that the parser starts
/// at `start`. That can be before the marker: the parser counts the indentation
/// in columns, so after a tab it can be the line end before the item, or the `>`
/// of a quote around it.
fn marker_at(body: &str, start: usize) -> usize {
    let before = |b: &u8| matches!(b, b' ' | b'\t' | b'\n' | b'\r' | b'>');
    start
        + body.as_bytes()[start..]
            .iter()
            .take_while(|b| before(b))
            .count()
}

/// Cuts the body into [`Part`]s, from one end to the next.
#[derive(Default)]
struct Parts {
    list: Vec<Part>,
    /// Where the last part ended.
    from: usize,
}

impl Parts {
    /// End a part at `end`, which must never go down between calls. Text
    /// without an `owner` makes none.
    fn end_at(&mut self, end: usize, owner: Option<&usize>) {
        let start = std::mem::replace(&mut self.from, end);
        if let Some(&owner) = owner
            && start < end
        {
            self.list.push(Part { start, end, owner });
        }
    }
}

/// The ends of blocks without the space after them. Items that end together
/// share that space, and it is read once for all of them.
#[derive(Default)]
struct TrimmedEnds {
    /// The last end asked for.
    end: usize,
    /// The same without the space before it.
    trimmed: usize,
}

impl TrimmedEnds {
    /// Where `body[start..end]` ends without the space after it. `end` must
    /// never go down between calls.
    fn of(&mut self, body: &str, start: usize, end: usize) -> usize {
        let new = self.end.clamp(start, end);
        let text = body[new..end].trim_end().len();
        add_steps(end - new - text + 1);
        if text > 0 || new == start {
            self.trimmed = new + text;
        }
        self.end = end;
        self.trimmed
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

/// Finds the block that owns each anchor. The parts are sorted and disjoint,
/// and the anchors are asked for in order: each part is passed once (#2323).
struct OwnerCursor<'a> {
    parts: &'a [Part],
    /// How many parts end at or before the last anchor.
    before_anchor: usize,
    /// How many parts end at or before the last anchor's line starts.
    before_line: usize,
}

impl<'a> OwnerCursor<'a> {
    fn new(parts: &'a [Part]) -> Self {
        debug_assert!(parts.windows(2).all(|w| w[0].end <= w[1].start));
        Self {
            parts,
            before_anchor: 0,
            before_line: 0,
        }
    }

    /// The index of the block. Two cases:
    ///   - The anchor sits inside a block's range → trailing anchor.
    ///   - The anchor sits on a line immediately following a block's
    ///     end → standalone anchor.
    ///
    /// `line` is the anchor's line. `anchor_byte` must go up from call to call.
    fn owner_of(&mut self, anchor_byte: usize, line: &Line) -> Option<usize> {
        // Trailing-anchor case.
        pass_parts(self.parts, &mut self.before_anchor, anchor_byte);
        if let Some(part) = self.parts.get(self.before_anchor)
            && part.start <= anchor_byte
        {
            return Some(part.owner);
        }

        // Standalone-anchor case: the anchor is on its own line; the
        // line immediately above is either blank or the last content
        // line of a preceding block. Find the most recent block whose
        // end is on the same line as the line above the anchor (or one
        // line above, accommodating the trailing `\n` between the
        // block's end and the anchor line).
        let preceding_line_end = line.start.checked_sub(1)?; // the `\n` byte itself
        pass_parts(self.parts, &mut self.before_line, line.start);
        self.parts[..self.before_line]
            .last()
            .filter(|part| part.end >= preceding_line_end)
            .map(|part| part.owner)
    }
}

/// Move `passed` over the parts that end at or before `byte`.
fn pass_parts(parts: &[Part], passed: &mut usize, byte: usize) {
    add_steps(1);
    while parts.get(*passed).is_some_and(|part| part.end <= byte) {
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
    read_to: usize,
    text: String,
    chars: usize,
    /// Whitespace was read after the last character of `text`.
    gap: bool,
    cut: bool,
}

impl Preview {
    const CAP: usize = 120;

    /// The preview of a block that starts at `start`, with nothing read yet.
    fn at(start: usize) -> Self {
        Self {
            read_to: start,
            ..Self::default()
        }
    }

    /// The preview of the block up to `end`, which must never go down between
    /// calls.
    fn up_to(&mut self, source: &str, end: usize) -> String {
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
    use super::{BlockAnchor, BlockKind, BlockScan, Options, is_id_byte, scan_blocks};
    use pulldown_cmark::{Event, Parser, Tag};

    #[derive(Clone, Copy)]
    struct Block {
        kind: BlockKind,
        start: usize,
        end: usize,
    }

    /// Every block of the body, also those in others, in order.
    fn all_blocks(body: &str) -> Vec<Block> {
        let events = Parser::new_ext(body, Options::empty()).into_offset_iter();
        let blocks = events.filter_map(|(event, range)| {
            let kind = match event {
                Event::Start(Tag::Paragraph) => BlockKind::Paragraph,
                Event::Start(Tag::Item) => BlockKind::ListItem,
                Event::Start(Tag::BlockQuote(_)) => BlockKind::BlockQuote,
                Event::Start(Tag::Heading { .. }) => BlockKind::Heading,
                _ => return None,
            };
            let (mut start, end) = (range.start, range.end);
            while kind == BlockKind::ListItem && b"\n\r\t >".contains(&body.as_bytes()[start]) {
                start += 1;
            }
            Some(Block { kind, start, end })
        });
        blocks.collect()
    }

    /// The outermost block that holds `at`, or if that is a list item, the
    /// innermost item.
    fn owner_at(blocks: &[Block], at: usize) -> Option<Block> {
        let holding = || blocks.iter().filter(|b| b.start <= at && at < b.end);
        let outermost = holding().next()?;
        let is_item = |b: &&Block| b.kind == BlockKind::ListItem;
        match outermost.kind {
            BlockKind::ListItem => holding().rfind(is_item).copied(),
            _ => Some(*outermost),
        }
    }

    pub(super) fn extract_blocks(source: &str) -> Vec<BlockAnchor> {
        let body = crate::frontmatter::body_after_frontmatter(source);
        let offset = source.len() - body.len();
        let BlockScan {
            text_ends, html, ..
        } = scan_blocks(body, Options::empty());
        let blocks = all_blocks(body);
        let literal = crate::links::BodyLinks::of(body).literal_ranges();
        let excluded = crate::links::join_ranges([&literal, &html]);
        // In document order, each with its block if it has one.
        let anchors: Vec<(usize, String, Block)> = find_anchor_candidates(body, &excluded)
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
            let (start, end) = (offset + block.start, offset + block.end);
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

    fn find_owning_block(blocks: &[Block], source: &str, anchor_byte: usize) -> Option<Block> {
        // To the end of the anchor's line, and a heading or an item to its own
        // end.
        let with_the_line = |block: Block| {
            let is_whole = matches!(block.kind, BlockKind::Heading | BlockKind::ListItem);
            let own_end = match is_whole {
                true => block.start + source[block.start..block.end].trim_end().len(),
                false => 0,
            };
            let end = end_of_line(source, anchor_byte).max(own_end);
            Block { end, ..block }
        };
        // Trailing-anchor case.
        if let Some(owner) = owner_at(blocks, anchor_byte) {
            return Some(with_the_line(owner));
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
            .find(|b| b.end <= anchor_line_start && b.end >= preceding_line_end)
            .and_then(|b| owner_at(blocks, b.end - 1))
            .map(with_the_line)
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
            (
                "a long run of spaces in an outer item that goes on",
                format!(
                    "- word{}^first\n\n{}",
                    " ".repeat(100_000),
                    (0..50)
                        .map(|n| format!("  - in ^a{n}\n\n  out ^b{n}\n\n"))
                        .collect::<String>()
                ),
                101,
            ),
            (
                "items that end together, before a long run of lines",
                format!("{}w ^i{}", "- ".repeat(50), "\n".repeat(100_000)),
                1,
            ),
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
        let notes: [(&str, &str); 4] = [
            ("code, links and ids", "```\nx\n```\n\n`x` [[a]] ^N\n\n"),
            ("ids on their own line", "word\n^N\n\n"),
            ("ids in one paragraph", "word ^N\n"),
            (
                "an outer item goes on after each inner one",
                "  - in ^aN\n\n  out ^bN\n\n",
            ),
        ];
        for (name, unit) in notes {
            let note = |n: usize| {
                let units = (0..n).map(|i| unit.replace('N', &format!("{i:05}")));
                format!("- item\n\n{}", units.collect::<String>())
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

    /// The same in a list, with tabs. The block of an item begins with a marker.
    #[test]
    fn block_scan_matches_the_old_one_in_every_short_list() {
        crate::forward_scan::for_each_text("a\n\t->1", 6, |text| {
            for text in [format!("- a\n{text}- b ^i"), format!("- a\n{text}. b ^i")] {
                let found = extract_blocks(&text);
                assert_eq!(found, oracle::extract_blocks(&text), "{text:?}");
                for block in found.iter().filter(|b| b.kind == BlockKind::ListItem) {
                    let item = &text[block.byte_start as usize..];
                    let marker = item.trim_start_matches(|c: char| c.is_ascii_digit());
                    assert!(marker.starts_with(['-', '.']), "{text:?} {block:?}");
                }
            }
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
            "\n\t- ",
            "\n\t\t- ",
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

    /// #2360. As in Obsidian 1.16.2: in a list, the innermost item owns the id,
    /// with all that is under it. In a quote, the outermost quote does.
    #[test]
    fn an_id_on_a_nested_item_is_that_items() {
        use BlockKind::{BlockQuote, ListItem};
        for (source, id, kind, text) in [
            (
                "- outer\n  - inner ^i\n- next\n",
                "i",
                ListItem,
                "- inner ^i",
            ),
            (
                "- outer\n  - inner\n    - deep ^i\n",
                "i",
                ListItem,
                "- deep ^i",
            ),
            (
                "1. outer\n   1. inner ^i\n   2. sib\n",
                "i",
                ListItem,
                "1. inner ^i",
            ),
            (
                "- outer\n  - inner ^i\n    - under\n      - deep\n  - sib\n",
                "i",
                ListItem,
                "- inner ^i\n    - under\n      - deep",
            ),
            // The items under an outer item are part of it.
            (
                "- outer ^i\n  - child\n- next\n",
                "i",
                ListItem,
                "- outer ^i\n  - child",
            ),
            (
                "- outer ^i\n\n  second\n\n  - kid\n\n\n- next\n",
                "i",
                ListItem,
                "- outer ^i\n\n  second\n\n  - kid",
            ),
            // After an inner item, the outer one goes on.
            (
                "- outer\n  - inner\n\n  second ^i\n- next\n",
                "i",
                ListItem,
                "- outer\n  - inner\n\n  second ^i",
            ),
            // On its own line, the id still belongs to the item above it.
            ("- one\n- two\n^i\n", "i", ListItem, "- two\n^i"),
            (
                "- outer\n  - inner\n    ^i\n- next\n",
                "i",
                ListItem,
                "- inner\n    ^i",
            ),
            // A paragraph, heading or quote in an item gives the item.
            (
                "- item\n\n  second ^i\n- next\n",
                "i",
                ListItem,
                "- item\n\n  second ^i",
            ),
            (
                "- item\n  > quote ^i\n- next\n",
                "i",
                ListItem,
                "- item\n  > quote ^i",
            ),
            ("- a\n  > - b ^i\n- c\n", "i", ListItem, "- b ^i"),
            // Indented with tabs, which the parser counts as columns.
            ("- o\n\t- b\n\t- c ^i\n", "i", ListItem, "- c ^i"),
            (
                "- o\n\t- b ^i\n\t\t- under\n\t- c\n",
                "i",
                ListItem,
                "- b ^i\n\t\t- under",
            ),
            ("1. o\n\t1. b\n\t2. c ^i\n", "i", ListItem, "2. c ^i"),
            ("-    o\n\t\t- b\n\t\t- c ^i\n", "i", ListItem, "- c ^i"),
            ("- a\n  > - b\n  >\t- c ^i\n", "i", ListItem, "- c ^i"),
            // A quote keeps all ids in it.
            (
                "> quote\n> > inner ^i\n",
                "i",
                BlockQuote,
                "> quote\n> > inner ^i",
            ),
            (
                "> - one\n>   - sub ^i\n> - two\n",
                "i",
                BlockQuote,
                "> - one\n>   - sub ^i",
            ),
        ] {
            let blocks = extract_blocks(source);
            let found = blocks.iter().find(|b| b.block_id == id).unwrap();
            assert_eq!(found.kind, kind, "{source:?}");
            assert_eq!(text_of(source, id), Some(text), "{source:?}");
            let lines = |to: u32| source[..to as usize].matches('\n').count() as u32 + 1;
            assert_eq!(found.line_start, lines(found.byte_start), "{source:?}");
            assert_eq!(found.line_end, lines(found.byte_end), "{source:?}");
        }
        // Each level has its own.
        let source = "- a ^x\n  - b ^y\n    - c ^z\n";
        assert_eq!(ids(source), ["x", "y", "z"]);
        assert_eq!(text_of(source, "y"), Some("- b ^y\n    - c ^z"));
        assert_eq!(text_of(source, "z"), Some("- c ^z"));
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
