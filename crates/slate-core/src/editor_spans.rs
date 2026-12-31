// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Canonical editor syntax spans (#377).
//!
//! Produces the syntax/semantic spans the editor highlights, in the
//! backend, per `05` §1.1/§1.2 — *"accessibility is owned by the data
//! model and the Rust backend, not the UI layer; the UI consumes
//! artifacts it does not generate."* This replaces the ~21 regex passes
//! that currently live in the Swift layer (`EditorSyntaxSpans.swift`),
//! which both cost ~182 ms/keystroke at 2 MB and violate that doctrine.
//!
//! ## Layered design (composition, not a new parser)
//!
//! 1. **Markdown structure** ([`markdown_spans`]): walk the same
//!    `pulldown-cmark` parse that already feeds the render view and the
//!    link/task/block extractors.
//! 2. **Slate-specific tokens** ([`highlight_spans`] folds these in):
//!    `[[wikilink]]` / `![[embed]]`, `[@cite]`, `#tag` and `%%comment%%`,
//!    all from [`crate::note_syntax`], with their overlaps settled.
//! 3. **Fenced-code internals** ([`highlight_spans`] overlays these):
//!    reuse [`crate::code`]'s tree-sitter tokens, mapped to host offsets
//!    and nested inside the `CodeFence` span.
//! 4. **Ranged `highlights(in: range)`** exposed over FFI — *later*.
//!
//! ## Coordinates
//!
//! All offsets are **UTF-8 byte offsets** into the host source, the same
//! space [`crate::code::SyntaxToken`] and [`crate::code::CodeBlock`] use.
//! The Swift consumer converts to a UTF-16 `NSRange` at the boundary (it
//! already performs byte↔UTF-16 conversion for cursor placement).

use crate::code::{RawCodeBlock, TokenKind, highlight_code};
#[cfg(test)]
use crate::links::LinkKind;
use crate::note_syntax::{BodySyntax, scan_tags};
// extract_links / extract_citations are used only by the #[cfg(test)]
// differential oracles (wikilink_spans / citation_spans); production takes
// both from note_syntax.
#[cfg(test)]
use crate::citations::extract_citations;
#[cfg(test)]
use crate::links::extract_links;
use pulldown_cmark::{CodeBlockKind, Event, HeadingLevel, Options, Parser, Tag};

/// Classifies one editor span. Markdown-structure kinds come from the
/// CommonMark parse; the Slate-specific kinds come from their
/// extractors/scanners; an inner-code kind is added by a later layer.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum EditorSpanKind {
    /// ATX (`#`..`######`) or setext heading. Carries the level 1..=6.
    Heading(u8),
    /// `*italic*` / `_italic_` (whole run, markers included — see note
    /// on [`markdown_spans`]).
    Emphasis,
    /// `**bold**` / `__bold__`.
    Strong,
    /// `~~struck~~` (requires `Options::ENABLE_STRIKETHROUGH`).
    Strikethrough,
    /// `` `inline code` ``.
    InlineCode,
    /// A fenced or indented code block — the container. Highlighting of
    /// the code *inside* is a later layer via [`crate::code`].
    CodeFence,
    /// `[text](url)`, reference links, and autolinks.
    Link,
    /// `![alt](url)`.
    Image,
    /// `> quote`.
    BlockQuote,

    // --- Slate-specific (Obsidian / Pandoc) tokens, not CommonMark ---
    /// `[[target]]` wikilink — full syntax including the `[[` … `]]`.
    Wikilink,
    /// `![[target]]` embed — full syntax including the leading `!`.
    Embed,
    /// Inline `#tag` (not a heading).
    Tag,
    /// `[@key]` / `@key` Pandoc citation — full syntax.
    Citation,
    /// `%% … %%` Obsidian comment (inline or multi-line).
    Comment,
    /// YAML frontmatter block (`---` … `---`) at the start of the note,
    /// emitted as one span over the whole block.
    Frontmatter,
    /// A token *inside* a fenced/indented code block, from `code.rs`'s
    /// tree-sitter highlighting. An overlay that nests within
    /// [`EditorSpanKind::CodeFence`] — an intentional overlay in
    /// [`highlight_spans`].
    Code(TokenKind),
}

/// One classified span over the host source, in UTF-8 byte offsets.
/// Mirrors [`crate::code::SyntaxToken`]'s shape so structure spans and
/// code-internal tokens share one representation across the FFI.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct EditorSpan {
    pub start_byte: u32,
    pub end_byte: u32,
    pub kind: EditorSpanKind,
}

impl EditorSpan {
    fn new(range: std::ops::Range<usize>, kind: EditorSpanKind) -> Self {
        EditorSpan {
            start_byte: range.start as u32,
            end_byte: range.end as u32,
            kind,
        }
    }
}

/// The full editor highlight span set for `source`: CommonMark
/// structure, the Slate-specific tokens, and per-token code-block
/// internals. Overlaps are resolved by priority into a document-ordered
/// list; the result is non-overlapping **except** that
/// [`EditorSpanKind::Code`] tokens nest inside their
/// [`EditorSpanKind::CodeFence`] container (the apply layer stamps the
/// fence's base style, then the token colours on top), and uncoloured
/// structural overlays nest around their contents.
///
/// Overlap policy mirrors the prior Swift `findEditorSyntaxSpans`
/// coverage scheme: higher-priority spans win, and any span that
/// intersects an already-accepted one is dropped — so a `#tag` inside a
/// fenced code block, or any token inside a `%%comment%%`, is not
/// separately highlighted. Slate's own tokens arrive with the overlaps between
/// them settled ([`crate::note_syntax`]); the sweep settles them with the
/// Markdown structure.
///
/// `Link`, `Image`, and `BlockQuote` are semantic overlays (#747). Both
/// native palettes leave them uncoloured. Adding them after the visual
/// sweep preserves their meaning without a container masking its contents.
/// Opaque frontmatter/comment/code regions still suppress inner semantics.
pub fn highlight_spans(source: &str) -> Vec<EditorSpan> {
    // #388: two pulldown passes, not four. One RAW pass yields the markdown
    // structure spans + the per-token code internals; one BODY pass feeds
    // both the wikilink and citation scanners.
    let (structure, code) = raw_structure_and_code(source);
    let (semantic, mut spans): (Vec<_>, Vec<_>) =
        structure.into_iter().partition(is_semantic_overlay);
    // #384: emit one high-priority span over the YAML frontmatter block.
    // `raw_structure_and_code` runs pulldown on the raw source, so it
    // produces spurious structure spans (Heading/CodeFence) over the YAML;
    // the overlap sweep masks them — and any tag/comment the scanners find
    // inside frontmatter — beneath this Frontmatter span.
    spans.extend(frontmatter_span(source));
    let BodySpans {
        wikilinks,
        citations,
        tags,
        comments,
        formulas,
        inline_code,
    } = BodySpans::of(source);
    // The parser alone knows no comments, and pairs a backtick in one with the
    // next one after it.
    spans.retain(|span| span.kind != EditorSpanKind::InlineCode);
    spans.extend(inline_code);
    spans.extend(wikilinks);
    spans.extend(citations);
    spans.extend(tags);
    spans.extend(comments.iter().cloned());
    let mut resolved = resolve_overlaps(source, spans);
    let opaque = SemanticOpaqueRanges::new(&resolved, &comments, &formulas);
    // Slice 3: overlay per-token code-block internals. Added *after* the
    // sweep so the CodeFence span still masks markdown/tags elsewhere in
    // the block, while the tokens themselves nest inside it for the apply layer to stamp
    // on top. Structural overlays are also retained without changing paint.
    append_semantic_overlays(&mut resolved, semantic, &opaque);
    append_code_overlays(&mut resolved, code);
    resolved.sort_by_key(|s| s.start_byte);
    resolved
}

/// The byte ranges of a note's inline `#tag`s, in order, for the tag index.
///
/// These are the [`EditorSpanKind::Tag`]s of [`highlight_spans`], and those in
/// headings: the editor paints a heading as one span, over the tags in it.
pub(crate) fn inline_tags(source: &str) -> Vec<std::ops::Range<usize>> {
    // Only the body: read as Markdown, the properties can open a code block.
    let body = crate::frontmatter::body_after_frontmatter(source);
    let body_start = source.len() - body.len();
    BodySyntax::of(body, Options::empty())
        .tags
        .into_iter()
        .map(|(start, end)| body_start + start..body_start + end)
        .collect()
}

fn frontmatter_span(source: &str) -> Option<EditorSpan> {
    let end = source.len() - crate::frontmatter::body_after_frontmatter(source).len();
    (end > 0).then(|| EditorSpan::new(0..end, EditorSpanKind::Frontmatter))
}

/// Result of a range-scoped re-highlight (#379). `spans` are in
/// **whole-document byte offsets** and authoritatively cover **all** of
/// `applied_range` — the consumer removes its prior temporary attributes
/// over `applied_range` (and any earlier window's leftovers) and re-adds
/// from `spans`. A whole-document **fallback** is signalled by
/// `applied_range == 0..source.len()` (with `spans == highlight_spans`),
/// so the apply path is uniform for ranged and full.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RangedHighlight {
    pub applied_range: std::ops::Range<usize>,
    pub spans: Vec<EditorSpan>,
}

/// Re-highlight only a **window around `dirty`**, falling back to a
/// whole-document parse whenever the window can't be parsed in isolation
/// (#379). The expensive span work (pulldown + tree-sitter + the scanners
/// + overlap resolution) then scales with the window, not the document.
///
/// Correctness rests on **substring-parse equivalence**: for every
/// non-fallback case, `highlight_spans(&source[window])` offset by
/// `window.start` equals the slice of `highlight_spans(source)` that lies
/// in `applied_range`. That holds only when the window is a
/// context-independent unit, because [`highlight_spans`] is **not**
/// context-free in its input — it composes [`crate::links::extract_links`]
/// / [`crate::citations::extract_citations`], which re-derive YAML
/// frontmatter from **byte 0 of their input** and suppress tokens inside
/// it, and it emits a `Frontmatter` span from the same `fm_end`. So the
/// algorithm snaps to whole lines, extends to **blank-line boundaries**
/// (unconditional CommonMark block separators), and **falls back** on any
/// construct whose classification can reach outside such a window: a
/// `---`-shaped line at the window head, the real top-of-document
/// frontmatter region, a `` ``` ``/`~~~` fence touch or a window that
/// opens inside an unclosed fence, or a `%%…%%` comment touch. Fence /
/// comment detection is **one-sided conservative** — it over-falls-back
/// rather than ever window-wrong inside a code block or comment. The
/// `editor_spans` test proptest (random `---`/wikilink/fence sources) is
/// the arbiter of this invariant.
///
/// The fallback structural scan is O(window-prefix) light (a `\n`/marker
/// byte scan, no pulldown/tree-sitter); the heavy parse is O(window).
/// True O(edit) (incremental structure) would need a cached parse and is
/// deferred.
pub fn highlight_spans_in_range(source: &str, dirty: std::ops::Range<usize>) -> RangedHighlight {
    // The free function has no cached structure: parse the raw snapshot per
    // call, and pass `None` for the body so the body check re-derives
    // `from_source(body)` as it always has. The stateful buffer supplies both.
    highlight_spans_in_range_with(source, dirty, &StructureSnapshot::from_source(source), None)
}

/// [`highlight_spans_in_range`] with the raw-source block structure injected
/// — the #404 seam. The free function (and the differential oracle) pass a
/// freshly parsed [`StructureSnapshot`] and `None` for `body_structure`; the
/// stateful `DocumentBuffer` passes its two incrementally maintained snapshots
/// (raw + frontmatter-body). Behaviour is identical for equal snapshots, so the
/// existing invariant proptests gate this refactor.
///
/// `body_structure`, when `Some`, MUST be `StructureSnapshot::from_source(&
/// source[fm_end..])` — the block structure of the frontmatter-stripped body
/// (its offsets are body-local, i.e. relative to `fm_end`). The buffer caches
/// it so the per-keystroke path doesn't re-parse the whole body just to run the
/// CRITICAL #2 un-pairing check; `None` falls back to parsing it here.
pub(crate) fn highlight_spans_in_range_with(
    source: &str,
    dirty: std::ops::Range<usize>,
    raw_structure: &StructureSnapshot,
    body_structure: Option<&StructureSnapshot>,
) -> RangedHighlight {
    let whole = || RangedHighlight {
        applied_range: 0..source.len(),
        spans: highlight_spans(source),
    };

    // 1. Clamp + snap the dirty range to char boundaries.
    let d_start = floor_char_boundary(source, dirty.start);
    let d_end = ceil_char_boundary(source, dirty.end.max(dirty.start));

    // 2. Snap to whole lines, then 3. extend to blank-line boundaries so
    // the window holds only whole CommonMark blocks.
    let win_start = extend_up_to_blank(source, line_start(source, d_start));
    let win_end = extend_down_to_blank(source, line_end(source, d_end));

    // Real top-of-document frontmatter boundary. (Its internal lines can be
    // blank, so blank-extension alone can't bound it; and editing a `---`
    // delimiter reclassifies the boundary.) Any window in/touching it must
    // fall back — handled inside `highlight_window` via `win_start < fm_end`.
    let body = crate::frontmatter::body_after_frontmatter(source);
    let fm_end = source.len() - body.len();

    // The body snapshot is the per-keystroke frontmatter cost (#404 Task B):
    // use the buffer's cached one when supplied, else parse it now. (The
    // window-native `highlight_window` always requires it; here the free
    // oracle parses it on demand so its behaviour is unchanged.)
    let body_owned;
    let body_struct = match body_structure {
        Some(cached) => cached,
        None => {
            body_owned = StructureSnapshot::from_source(body);
            &body_owned
        }
    };

    // `%%…%%` comments: a `%%` typed in the window, or a window that
    // intersects an existing terminated comment. The free oracle scans the
    // whole source for the latter (the stateful buffer maintains an
    // incremental comment index instead — #407 Part 3).
    let comments = CommentIndex::from_source(source);

    let window_text = &source[win_start..win_end];
    highlight_window(
        window_text,
        win_start,
        fm_end,
        raw_structure,
        body_struct,
        &comments,
        || win_start >= fm_end && formula_block_crosses(body, win_start - fm_end, win_end - fm_end),
    )
    .unwrap_or_else(whole)
}

/// Window-native re-highlight (#407): given ONLY the materialised window text
/// `source[win_start..win_end]` (already line-snapped + blank-extended by the
/// caller), the document-space `fm_end` boundary, the cached raw + body block
/// structures, and the cached comment ranges,
/// produce the windowed [`RangedHighlight`] — or `None` when the window can't
/// be parsed in isolation, in which case the **caller must whole-document
/// fall back**. None of the work here touches the whole document: it parses
/// `window_text` in isolation and reads the cached snapshots' document-space
/// ranges. This is what lets [`crate::doc_buffer::DocBufferState`] materialise
/// only the window per keystroke.
///
/// `body_structure` MUST be `StructureSnapshot::from_source(&source[fm_end..])`
/// (body-local offsets), exactly as [`highlight_spans_in_range_with`] requires.
///
/// `formula_block_crosses` tells if a `$$` pair of the body crosses an end of
/// the window ([`formula_block_crosses`]). It reads the whole body, so it is
/// called only if the answer can matter.
pub(crate) fn highlight_window(
    window_text: &str,
    win_start: usize,
    fm_end: usize,
    raw_structure: &StructureSnapshot,
    body_structure: &StructureSnapshot,
    comments: &CommentIndex,
    formula_block_crosses: impl FnOnce() -> bool,
) -> Option<RangedHighlight> {
    let win_end = win_start + window_text.len();

    // --- Conservative fallbacks (any "yes" → None ⇒ caller whole-document) ---

    // Reference-link/image definitions can affect any earlier or later block.
    // The cached lexical marker index is conservative (even a marker inside
    // code falls back), but is maintained over the edit halo rather than
    // scanning the document on every UIA line query. Full parsing remains the
    // authority for whether a marker is actually a reference definition.
    if !raw_structure.reference_markers.is_empty() {
        return None;
    }

    // Real top-of-document frontmatter: any edit in/touching it.
    if fm_end > 0 && win_start < fm_end {
        return None;
    }
    // A `---`-shaped line at the window head would be re-read as a
    // frontmatter open by the composed extractors (byte-0 anchored), or
    // could itself be creating frontmatter at byte 0. The head line is the
    // window's first line, so check it on `window_text` (offset 0).
    if line_is_dashes_delim(window_text, 0) {
        return None;
    }
    // The window can be parsed in isolation only when its opaque-block
    // (code/HTML) structure exactly matches the whole document's within the
    // window — neither CUT (#1 an unclosed HTML block above the window), nor
    // GROW (#4 a ≤3-space list-content fence whose list-dedent close is
    // lost), nor INVENT one (#3 an indented continuation that's top-level
    // code alone) — and (RAW framing only) when an indented window head
    // isn't list/quote content that would reparse top-level and invent a
    // setext `Heading` the document lacks (#5). `markdown_spans` + the
    // tag/comment scanners run on the RAW source, so check both there.
    if window_diverges(raw_structure, window_text, win_start, win_end, true) {
        return None;
    }
    // The link/citation extractors run on the frontmatter-STRIPPED body
    // (byte-0 anchored). When real frontmatter is present the strip can
    // change the body's block structure relative to raw — e.g. it un-pairs a
    // `~~~`/`` ``` ``/`<!--` so a window the raw parse proves block-clean is
    // actually inside an open block in the body framing (#379 review,
    // CRITICAL #2). Only the opaque-block half applies (container nesting
    // doesn't change wikilink/citation suppression). `win_start >= fm_end`
    // here (we returned above otherwise), so the offsets never underflow, and
    // `body[win_start-fm_end .. win_end-fm_end] == window_text`.
    if fm_end > 0
        && window_diverges(
            body_structure,
            window_text,
            win_start - fm_end,
            win_end - fm_end,
            false,
        )
    {
        return None;
    }
    // `%%…%%` comments: a `%%` typed in the window, or a window that
    // intersects an existing comment.
    if window_text.contains("%%") || comments.intersects(win_start, win_end) {
        return None;
    }
    // A comment that hides the start of an HTML block above. The rest of that
    // block is read anew then, and can open a block that reaches the window,
    // which the cached structures do not know.
    let begins_in_html = |&(start, end, kind): &(usize, usize, u8)| {
        kind == HTML_BLOCK
            && start + fm_end < win_start
            && comments.has_marker_in(start + fm_end, end + fm_end)
    };
    if body_structure.blocks.iter().any(begins_in_html) {
        return None;
    }
    // A `$$` block can cross blank lines, as a fence can, and nothing in it is
    // a link, a citation or a tag (#2308, #2313). That matters to a window that
    // has one of their openers, and to one with a `$$`, which can hide the
    // links far below. (The `#` of a heading begins no tag.)
    let can_matter = window_text.contains("$$")
        || window_text.contains(['[', '<', '@'])
        || !scan_tags(window_text, &[]).is_empty();
    if can_matter
        && (raw_structure.formula_marker_on_both_sides(win_start)
            || raw_structure.formula_marker_on_both_sides(win_end))
        && formula_block_crosses()
    {
        return None;
    }

    // 4. Parse the window in isolation and shift into document space.
    let mut spans = highlight_spans(window_text);
    let offset = win_start as u32;
    for s in &mut spans {
        s.start_byte += offset;
        s.end_byte += offset;
    }
    Some(RangedHighlight {
        applied_range: win_start..win_end,
        spans,
    })
}

/// Whether a `$$` pair of `body` crosses an end of the window `start..end`.
///
/// The marks pair up twice. The first time, in the note as it is, tells which
/// `%%` are comments. The second time, without what the comments say, tells
/// which formulas there are: a `$$` or a backtick in a comment pairs with
/// nothing outside it (#2362).
pub(crate) fn formula_block_crosses(body: &str, start: usize, end: usize) -> bool {
    let crosses = |text: &str| crate::math::display_math_crosses(text, start, end);
    crosses(body)
        || crate::note_syntax::body_without_comments(body).is_some_and(|(_, text)| crosses(&text))
}

// --- Range-scope helpers (#379) ---------------------------------------

fn floor_char_boundary(source: &str, byte: usize) -> usize {
    let mut b = byte.min(source.len());
    while b > 0 && !source.is_char_boundary(b) {
        b -= 1;
    }
    b
}

fn ceil_char_boundary(source: &str, byte: usize) -> usize {
    let mut b = byte.min(source.len());
    while b < source.len() && !source.is_char_boundary(b) {
        b += 1;
    }
    b
}

/// Byte offset of the start of the line containing `byte` (just past the
/// previous `\n`, or 0). `byte` must be a char boundary.
fn line_start(source: &str, byte: usize) -> usize {
    source[..byte].rfind('\n').map_or(0, |i| i + 1)
}

/// Byte offset just past the end of the line containing `byte` — the byte
/// after the next `\n`, or `source.len()`. `byte` must be a char boundary.
fn line_end(source: &str, byte: usize) -> usize {
    let byte = byte.min(source.len());
    source[byte..]
        .find('\n')
        .map_or(source.len(), |i| byte + i + 1)
}

/// A blank line is empty or made only of ASCII whitespace (a CommonMark
/// block separator on every EOL flavour). The byte set is exactly pulldown's
/// blank-line alphabet — `is_ascii_whitespace_no_nl` (space / tab / `\x0B` /
/// `\x0C`) plus the EOL bytes — so helper-blank ⟺ pulldown-blank, which the
/// reconvergence walks rely on in BOTH directions (#927): a line pulldown
/// treats as content must not be a cut candidate, and a line pulldown skips
/// as blank must not be mistaken for the "first non-blank below" in the
/// cond-3 column test. Deliberately **stricter** than `trim().is_empty()`: a
/// Unicode-whitespace-only line (NBSP, U+2028, …) is paragraph *content* to
/// pulldown's block parse. `line_start_byte` must be a line start.
fn line_is_blank(source: &str, line_start_byte: usize) -> bool {
    let le = line_end(source, line_start_byte);
    source.as_bytes()[line_start_byte..le]
        .iter()
        .all(|&b| matches!(b, b' ' | b'\t' | 0x0B | 0x0C | b'\r' | b'\n'))
}

/// The document-text operations [`StructureSnapshot::updated`]'s incremental
/// reconvergence walk needs (#407): line navigation, blank-line tests, a
/// single-byte read for the column-0 check, and materialising the bounded
/// re-parse chunk. Abstracting them lets the **same** delicate clean-break /
/// reconvergence / splice logic run two ways with byte-identical results: the
/// oracle / census path over a whole `&str` (`updated`), and the stateful
/// keystroke path over the rope (`updated_with`), where only the bounded chunk
/// is ever materialised — never the whole document. The `&str` impl below is
/// exactly the original free helpers, so the oracle path is unchanged.
pub(crate) trait DocText {
    /// Total byte length of the document.
    fn len(&self) -> usize;
    /// Start of the line containing `byte` (just past the previous `\n`, or 0).
    fn line_start(&self, byte: usize) -> usize;
    /// Just past the end of the line containing `byte` (after the next `\n`, or
    /// `len()`).
    fn line_end(&self, byte: usize) -> usize;
    /// Whether the line starting at `line_start` is blank (empty or ASCII
    /// whitespace only — pulldown's blank-line alphabet; see the free
    /// [`line_is_blank`], which the `&str` impl and the rope impl both match
    /// byte-for-byte).
    fn line_is_blank(&self, line_start: usize) -> bool;
    /// The raw byte at `i` (`i < len()`), for the column-0 indentation test
    /// and the lone-CR bookkeeping's bounded edit-halo rescan (#927).
    fn byte_at(&self, i: usize) -> u8;
    /// Materialise `[start, end)` as an owned `String` — the re-parse chunk.
    fn slice_to_string(&self, start: usize, end: usize) -> String;
}

impl DocText for str {
    fn len(&self) -> usize {
        str::len(self)
    }
    fn line_start(&self, byte: usize) -> usize {
        line_start(self, byte)
    }
    fn line_end(&self, byte: usize) -> usize {
        line_end(self, byte)
    }
    fn line_is_blank(&self, line_start: usize) -> bool {
        line_is_blank(self, line_start)
    }
    fn byte_at(&self, i: usize) -> u8 {
        self.as_bytes()[i]
    }
    fn slice_to_string(&self, start: usize, end: usize) -> String {
        self[start..end].to_string()
    }
}

// `&String` doesn't deref-coerce through a generic `T: DocText` bound, so a
// direct forward lets the censuses keep calling `updated(&new_source, …)` /
// `apply_edit(&new_source, …)` with a `String` unchanged.
impl DocText for String {
    fn len(&self) -> usize {
        str::len(self)
    }
    fn line_start(&self, byte: usize) -> usize {
        line_start(self, byte)
    }
    fn line_end(&self, byte: usize) -> usize {
        line_end(self, byte)
    }
    fn line_is_blank(&self, line_start: usize) -> bool {
        line_is_blank(self, line_start)
    }
    fn byte_at(&self, i: usize) -> u8 {
        self.as_bytes()[i]
    }
    fn slice_to_string(&self, start: usize, end: usize) -> String {
        self[start..end].to_string()
    }
}

impl DocText for crate::text_buffer::TextBuffer {
    fn len(&self) -> usize {
        self.len_bytes()
    }
    fn line_start(&self, byte: usize) -> usize {
        self.line_start_byte(byte)
    }
    fn line_end(&self, byte: usize) -> usize {
        self.line_end_byte(byte)
    }
    fn line_is_blank(&self, line_start: usize) -> bool {
        crate::text_buffer::TextBuffer::line_is_blank(self, line_start)
    }
    fn byte_at(&self, i: usize) -> u8 {
        self.byte(i)
    }
    fn slice_to_string(&self, start: usize, end: usize) -> String {
        self.byte_slice_to_string(start..end)
    }
}

/// Walk `start` (a line start) up to a block boundary — the first line of
/// the contiguous non-blank run, i.e. just after the nearest blank line
/// above (or BOF).
fn extend_up_to_blank(source: &str, start: usize) -> usize {
    let mut ls = start;
    while ls > 0 {
        let prev = line_start(source, ls - 1);
        if line_is_blank(source, prev) {
            break;
        }
        ls = prev;
    }
    ls
}

/// Walk `end` (a line end) down to a block boundary — the start of the
/// nearest blank line below (or EOF).
fn extend_down_to_blank(source: &str, end: usize) -> usize {
    let mut le = end;
    while le < source.len() {
        if line_is_blank(source, le) {
            break;
        }
        le = line_end(source, le);
    }
    le
}

/// Frontmatter-delimiter-shaped line: trims to exactly `---`. Conservative
/// (ignores leading indentation, which real frontmatter forbids) — a
/// false positive only over-falls-back.
fn line_is_dashes_delim(source: &str, line_start_byte: usize) -> bool {
    let le = line_end(source, line_start_byte);
    source[line_start_byte..le].trim() == "---"
}

/// True when the first non-blank line strictly below the blank line at
/// `blank_start` begins at **column 0** (its first byte is not `' '`/`'\t'`),
/// or there is no non-blank line below (EOF). The reconvergence stop (#404)
/// uses this as cond 3: a column-0 line under a blank is a fresh top-level
/// block in BOTH the old and the new parse — no indented-code / list / quote
/// continuation or setext underline from above can reach across the blank into
/// it — so the parses below the blank are byte-for-byte the same structure.
/// That argument reads lines the way pulldown reads lines, which the lone-CR
/// gate in [`StructureSnapshot::updated`] guarantees (#927): on the gated
/// path every `\r` is half of a `\r\n` pair, so the `\n` walk and the
/// first-byte column test see exactly pulldown's lines.
fn first_nonblank_below_is_col0<T: DocText + ?Sized>(source: &T, blank_start: usize) -> bool {
    let mut ls = source.line_end(blank_start);
    while ls < source.len() {
        if !source.line_is_blank(ls) {
            let b = source.byte_at(ls);
            return b != b' ' && b != b'\t';
        }
        ls = source.line_end(ls);
    }
    true
}

/// What [`opaque_block_kind`] says of an HTML block.
const HTML_BLOCK: u8 = 2;

/// A discriminant for the **opaque block** kinds whose presence/extent the
/// window must reproduce: indented code, fenced code, and HTML block. The
/// kind matters, not just the range: an *empty* fenced block emits a
/// `CodeFence` but no inner `Code` token, while an indented block over the
/// same bytes feeds its body to tree-sitter and DOES emit `Code` tokens; an
/// HTML block emits no span at all. So a window that flips Fenced↔Indented
/// (or code↔HTML) over the identical byte range still diverges (#379
/// review, CRITICAL #6 — a `\t`/4-space `` ``` `` that's empty list-content
/// fence whole-doc but top-level indented code in the window).
fn opaque_block_kind(tag: &Tag) -> Option<u8> {
    match tag {
        Tag::CodeBlock(CodeBlockKind::Indented) => Some(0),
        Tag::CodeBlock(CodeBlockKind::Fenced(_)) => Some(1),
        Tag::HtmlBlock => Some(HTML_BLOCK),
        _ => None,
    }
}

/// Every opaque block in `source`'s own CommonMark parse as `(start, end,
/// kind)`, in document order. Both code and HTML blocks make their interior
/// opaque to the inline parse, the scanners' overlap sweep, and the
/// code-internals overlay. HTML blocks are included because CommonMark
/// types 1–5 (`<!--`, `<script>`/`<style>`/`<pre>`, `<?`, `<![CDATA[`)
/// aren't closed by a blank line — only by their specific closer — so an
/// unclosed one above the window changes whether an in-window `` ``` `` is a
/// fence (#379 review, CRITICAL #1). Light (block structure only; no
/// tree-sitter).
fn opaque_blocks(source: &str) -> Vec<(usize, usize, u8)> {
    Parser::new_ext(source, Options::ENABLE_STRIKETHROUGH)
        .into_offset_iter()
        .filter_map(|(event, range)| match event {
            Event::Start(tag) => opaque_block_kind(&tag).map(|k| (range.start, range.end, k)),
            _ => None,
        })
        .collect()
}

/// The whole-document block structure that [`window_diverges`] consumes:
/// every opaque block (kind-tagged, see [`opaque_blocks`]) and every
/// `List`/`Item`/`BlockQuote` container range, in document order. One
/// CommonMark parse builds it. #404 Slice A rebuilds it per call (the
/// behaviour-preserving oracle); Slice B's `DocumentBuffer` will maintain it
/// incrementally so the keystroke path never reparses the whole document.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub(crate) struct StructureSnapshot {
    blocks: Vec<(usize, usize, u8)>,
    containers: Vec<(usize, usize)>,
    /// Length of the source this was built from. A block/container whose end
    /// equals `len` is **open** (an unclosed fence/HTML/list ran to EOF) and
    /// can extend when text is appended — so a clean break can't sit at or
    /// after its start even though its recorded `end` looks like a boundary.
    len: usize,
    /// Byte positions (sorted, ascending) of every **lone CR** in the source
    /// — a `\r` not immediately followed by `\n` (#927). Non-empty gates
    /// [`update`](Self::update) straight to a from-scratch re-parse:
    /// pulldown's scanners disagree with each other about lone CRs
    /// (`scan_eol` treats `\r` as a line ending, `scan_nextline` is
    /// `\n`-only), so what follows one parses differently depending on
    /// arbitrarily distant context (`\r<script>` opens an HTML block after a
    /// paragraph but not after an indented code block) — no clean break or
    /// reconvergence cut is sound anywhere in such a document. When this is
    /// empty, every `\r` is half of a `\r\n` pair, the `\n`-walking line
    /// helpers see exactly pulldown's lines, and the reconvergence soundness
    /// argument holds verbatim — so LF, CRLF, and mixed LF/CRLF documents
    /// all keep the O(edit) path. Maintained incrementally (the edit
    /// neighbourhood is rescanned, the tail shifts); the drift guard and the
    /// censuses cross-check it against `from_source` like every other field.
    lone_crs: Vec<usize>,
    /// Every `]:` pair: a conservative signal for globally scoped Markdown
    /// reference definitions. The index itself does not classify a link.
    reference_markers: Vec<usize>,
    /// Every `$$`: a conservative signal for formula blocks, kept in the same
    /// way. `$$$` counts twice.
    formula_markers: Vec<usize>,
}

impl StructureSnapshot {
    /// Build from a whole-document CommonMark parse (the oracle / fallback
    /// path; also the suffix re-parse in [`update`](Self::update)).
    pub(crate) fn from_source(source: &str) -> Self {
        let mut blocks = Vec::new();
        let mut containers = Vec::new();
        for (event, range) in
            Parser::new_ext(source, Options::ENABLE_STRIKETHROUGH).into_offset_iter()
        {
            if let Event::Start(tag) = &event {
                if let Some(kind) = opaque_block_kind(tag) {
                    blocks.push((range.start, range.end, kind));
                } else if matches!(tag, Tag::List(_) | Tag::Item | Tag::BlockQuote(_)) {
                    containers.push((range.start, range.end));
                }
            }
        }
        let bytes = source.as_bytes();
        let lone_crs = bytes
            .iter()
            .enumerate()
            .filter(|&(i, &b)| b == b'\r' && bytes.get(i + 1) != Some(&b'\n'))
            .map(|(i, _)| i)
            .collect();
        let reference_markers = bytes
            .windows(2)
            .enumerate()
            .filter(|(_, pair)| *pair == b"]:")
            .map(|(index, _)| index)
            .collect();
        let formula_markers = bytes
            .windows(2)
            .enumerate()
            .filter(|(_, pair)| *pair == b"$$")
            .map(|(index, _)| index)
            .collect();
        Self {
            blocks,
            containers,
            len: source.len(),
            lone_crs,
            reference_markers,
            formula_markers,
        }
    }

    /// Whether a `$$` begins before `at`, a line start, and another one at or
    /// after it. Without both, no pair of them crosses `at`.
    fn formula_marker_on_both_sides(&self, at: usize) -> bool {
        self.formula_markers
            .first()
            .is_some_and(|&first| first < at)
            && self.formula_markers.last().is_some_and(|&last| last >= at)
    }

    /// The lone-CR positions of the post-edit source, derived from the
    /// cached pre-edit set in O(edit): positions left of the edit keep,
    /// positions in the removed span drop, tail positions shift by the
    /// length delta, and only the halo `[edit_start - 1, edit_new_end)` is
    /// rescanned — the one prefix byte whose successor changed, plus the
    /// inserted text. A `\r` at `edit_new_end` (the first tail byte) keeps
    /// its old status: its successor is also tail, so it shifts untouched.
    fn lone_crs_updated<T: DocText + ?Sized>(
        &self,
        new_source: &T,
        edit_start: usize,
        edit_old_end: usize,
        new_text_len: usize,
    ) -> Vec<usize> {
        Self::adjacent_positions_updated(
            &self.lone_crs,
            new_source,
            edit_start,
            edit_old_end,
            new_text_len,
            |first, next| first == b'\r' && next != Some(b'\n'),
        )
    }

    fn adjacent_positions_updated<T: DocText + ?Sized>(
        positions: &[usize],
        new_source: &T,
        edit_start: usize,
        edit_old_end: usize,
        new_text_len: usize,
        matches: fn(u8, Option<u8>) -> bool,
    ) -> Vec<usize> {
        let delta = new_text_len as isize - (edit_old_end - edit_start) as isize;
        let edit_new_end = edit_start + new_text_len;
        let lo = edit_start.saturating_sub(1);
        let mut found: Vec<usize> = positions.iter().copied().filter(|&p| p < lo).collect();
        for i in lo..edit_new_end {
            let next = (i + 1 < new_source.len()).then(|| new_source.byte_at(i + 1));
            if matches(new_source.byte_at(i), next) {
                found.push(i);
            }
        }
        found.extend(
            positions
                .iter()
                .filter(|&&p| p >= edit_old_end)
                .map(|&p| (p as isize + delta) as usize),
        );
        found
    }

    /// A blank line at `r` is a **clean break** — a fresh-parser-state point,
    /// so parsing `source[r..]` reproduces the whole-document parse restricted
    /// to `[r..]` even after an edit just below `r` — iff:
    /// - `r` isn't strictly inside a cached block/container (e.g. a blank line
    ///   inside a fence), AND
    /// - the nearest non-blank line above `r` isn't part of an **absorbing**
    ///   construct: indented code (`k == 0`), an open block (`end == len`, ran
    ///   to EOF and can extend), or a list/quote container. Those re-absorb a
    ///   following blank + compatible content, so an edit below `r` could
    ///   extend them across it; a paragraph / heading / thematic break /
    ///   closed fence / HTML block does not. (`%%` comments are a slate
    ///   overlay that doesn't affect pulldown's block parse, so they're
    ///   irrelevant here and aren't cached.)
    fn break_is_clean<T: DocText + ?Sized>(&self, source: &T, r: usize) -> bool {
        if self.blocks.iter().any(|&(s, e, _)| s < r && r < e)
            || self.containers.iter().any(|&(s, e)| s < r && r < e)
        {
            return false;
        }
        let mut ls = r;
        while ls > 0 {
            let prev = source.line_start(ls - 1);
            if !source.line_is_blank(prev) {
                let pe = source.line_end(prev);
                let hits = |s: usize, e: usize| s < pe && prev < e;
                let absorbing_block = self
                    .blocks
                    .iter()
                    .any(|&(s, e, k)| (k == 0 || e == self.len) && hits(s, e));
                let absorbing_container = self.containers.iter().any(|&(s, e)| hits(s, e));
                return !(absorbing_block || absorbing_container);
            }
            ls = prev;
        }
        true
    }

    /// The latest **clean break** at or before `at`: the start of a blank
    /// line that no cached block / container / comment covers — a point
    /// where pulldown's block state is fresh, so parsing `source[r..]`
    /// reproduces the whole-document parse restricted to `[r..]`. Returns 0
    /// (the document start — always a clean break) if none is found above.
    ///
    /// Soundness: blank lines are paragraph boundaries, so a clean break is
    /// never *inside* a paragraph — which is what makes it safe against
    /// setext underlines (the affected paragraph always starts after the
    /// break) and lazy continuation. `source[..at]` must equal the source
    /// `self` was built from (the incremental contract: the prefix above the
    /// edit is unchanged), so an old clean break is a new clean break.
    fn clean_break_before<T: DocText + ?Sized>(&self, source: &T, at: usize) -> usize {
        let mut ls = source.line_start(at.min(source.len()));
        loop {
            if ls == 0 {
                return 0;
            }
            if source.line_is_blank(ls) && self.break_is_clean(source, ls) {
                return ls;
            }
            ls = source.line_start(ls - 1);
        }
    }

    /// Shift every cached range by `by` (suffix re-parse → document space).
    fn shifted(mut self, by: usize) -> Self {
        for b in &mut self.blocks {
            b.0 += by;
            b.1 += by;
        }
        for c in &mut self.containers {
            c.0 += by;
            c.1 += by;
        }
        self
    }

    /// Incrementally produce the structure of `new_source` from `self` (the
    /// pre-edit structure), given the edit replaced `[edit_start, edit_old_end)`
    /// of the old source with `new_text_len` bytes, so `new_source[..edit_start]`
    /// is byte-identical to the old prefix and `new_source[edit_new_end..]` (with
    /// `edit_new_end = edit_start + new_text_len`) is byte-identical to the old
    /// tail `old_source[edit_old_end..]`, merely shifted by
    /// `delta = new_text_len - (edit_old_end - edit_start)`. #404 Slice B.
    ///
    /// Re-parses only a BOUNDED chunk around the edit — from a clean break `r ≤
    /// edit_start` to a **reconvergence point** `P` past the edit where the new
    /// parse and the (shifted) old parse provably agree — and reuses both the
    /// untouched prefix (`< r`) and the untouched, shifted tail (`≥ P`). That
    /// makes the keystroke path O(edit) rather than O(suffix); if no `P` is
    /// found before EOF it falls back to the Phase-1 whole-suffix re-parse.
    ///
    /// **Soundness.** Above `r` the prefix is unchanged. The middle is a real
    /// `from_source` parse of `new_source[r..chunk_end]`; because `P` is a clean
    /// break *in that parse* (cond 1), nothing below `P` affects the structure
    /// in `[r, P)`, so the middle agrees with `from_source(new_source[r..])`
    /// there. For the tail we reuse `self`'s ranges with `start ≥ pd`
    /// (`pd = P - delta`) shifted by `+delta`; that is valid iff `P` is *also* a
    /// clean break in BOTH parses over the identical tail `new_source[P..] ==
    /// old_source[pd..]`. Cond 2 (no OLD range covers `pd`, including an
    /// open-to-EOF one) gives "fresh below `pd`" on the old side; cond 3 (the
    /// first non-blank line below `P` starts at column 0) makes that line a
    /// fresh top-level block in BOTH old and new regardless of what sits above
    /// the blank `P` — no indented-code / list / quote / setext construct can
    /// reach across `P` into it — so the two parses below `P` are byte-for-byte
    /// the same structure. Every step of that argument reads lines the way
    /// pulldown reads them, which only holds when no **lone CR** hides a line
    /// boundary from the `\n`-walking helpers — so a lone CR anywhere in the
    /// document diverts the whole update to `from_source` up front (#927; see
    /// [`lone_crs`](Self::lone_crs)). The buffer `debug_assert!`s
    /// `updated == from_source` on every edit, and the differential census is
    /// the proof.
    pub(crate) fn update<T: DocText + ?Sized>(
        &mut self,
        new_source: &T,
        edit_start: usize,
        edit_old_end: usize,
        new_text_len: usize,
    ) {
        // #927 gate: with a lone CR anywhere in the document, pulldown's
        // parse below it depends on arbitrarily distant context (its
        // scanners split on different EOL sets), so NO clean break or
        // reconvergence point is provably sound — not above the edit, not
        // below it, and not on the old side of the tail splice, whose bytes
        // near `pd` may include deleted content this function never sees.
        // Re-derive from scratch instead. The set is maintained in O(edit),
        // so lone-CR-free documents (LF, CRLF, mixed) pay one bounded scan.
        let lone_crs = self.lone_crs_updated(new_source, edit_start, edit_old_end, new_text_len);
        let reference_markers = Self::adjacent_positions_updated(
            &self.reference_markers,
            new_source,
            edit_start,
            edit_old_end,
            new_text_len,
            |first, next| first == b']' && next == Some(b':'),
        );
        let formula_markers = Self::adjacent_positions_updated(
            &self.formula_markers,
            new_source,
            edit_start,
            edit_old_end,
            new_text_len,
            |first, next| first == b'$' && next == Some(b'$'),
        );
        if !lone_crs.is_empty() {
            *self = Self::from_source(&new_source.slice_to_string(0, new_source.len()));
            return;
        }
        let r = self.clean_break_before(new_source, edit_start);
        if r == 0 {
            *self = Self::from_source(&new_source.slice_to_string(0, new_source.len()));
            return;
        }
        let delta = new_text_len as isize - (edit_old_end - edit_start) as isize;
        let edit_new_end = edit_start + new_text_len;

        // Grow a chunk `[r, chunk_end)` until a reconvergence point P appears or
        // it reaches EOF. The first reach already clears a margin past the edit
        // so a P just below the edit needs no regrowth in the common case.
        let mut chunk = (edit_new_end - r) + 8192;
        loop {
            let chunk_end = (r + chunk).min(new_source.len());
            // `slice_to_string` snaps each bound to a char boundary, matching
            // the old `ceil_char_boundary(new_source, chunk_end)` widen (a
            // mid-scalar `chunk_end` grows to include the whole char).
            let chunk_string = new_source.slice_to_string(r, chunk_end);
            let chunk_end = r + chunk_string.len();
            let chunk_text = chunk_string.as_str();
            let chunk_struct = Self::from_source(chunk_text);

            if let Some(p) = self.reconvergence_point(
                new_source,
                &chunk_struct,
                chunk_text,
                r,
                edit_new_end,
                delta,
            ) {
                self.splice_in_place(chunk_struct, r, p, delta, new_source.len());
                self.reference_markers = reference_markers;
                self.formula_markers = formula_markers;
                return;
            }

            if chunk_end == new_source.len() {
                // Reached EOF with no reconvergence — the chunk IS the whole
                // suffix, so splice it as Phase 1 would (prefix `< r` ++ the
                // shifted suffix), no extra parse.
                self.splice_suffix_in_place(chunk_struct, r, new_source.len());
                self.reference_markers = reference_markers;
                self.formula_markers = formula_markers;
                return;
            }
            chunk = chunk.saturating_mul(2);
        }
    }

    #[cfg(test)]
    fn updated<T: DocText + ?Sized>(
        &self,
        new_source: &T,
        edit_start: usize,
        edit_old_end: usize,
        new_text_len: usize,
    ) -> Self {
        let mut updated = self.clone();
        updated.update(new_source, edit_start, edit_old_end, new_text_len);
        updated
    }

    /// The first **reconvergence point** `P` strictly past `edit_new_end`: the
    /// start of a blank line where the freshly-parsed chunk (`chunk_struct` over
    /// `chunk_text == new_source[r..]`) has a clean break (cond 1), no OLD range
    /// covers `pd = P - delta` (cond 2), and the first non-blank line below `P`
    /// in `new_source` begins at column 0 (cond 3). See [`update`](Self::update)
    /// for why those three imply the new and shifted-old parses agree from `P` on.
    fn reconvergence_point<T: DocText + ?Sized>(
        &self,
        new_source: &T,
        chunk_struct: &Self,
        chunk_text: &str,
        r: usize,
        edit_new_end: usize,
        delta: isize,
    ) -> Option<usize> {
        // Scan blank lines within the chunk, in document order, starting just
        // past the edit. `ls` walks line starts in document (new_source) space;
        // `chunk_text` is `new_source[r..]`, so a chunk-local offset is `ls - r`.
        let chunk_end = r + chunk_text.len();
        let mut ls = new_source.line_start(edit_new_end.min(new_source.len()));
        // Never reconverge at or before the edit — `P > edit_new_end` keeps `P`
        // (and `pd`) inside the identical tail region.
        if ls <= edit_new_end {
            ls = new_source.line_end(ls);
        }
        while ls < chunk_end {
            if new_source.line_is_blank(ls)
                && ls > edit_new_end
                && chunk_struct.break_is_clean(chunk_text, ls - r)
            {
                let pd = ls as isize - delta;
                // Cond 2: pd is in range and no OLD block/container covers it
                // (an open-to-EOF range, `e == self.len`, can still extend, so
                // it "covers" pd even when `pd >= e`).
                let covered = pd < 0
                    || self
                        .blocks
                        .iter()
                        .any(|&(s, e, _)| (s as isize) < pd && (pd < e as isize || e == self.len))
                    || self
                        .containers
                        .iter()
                        .any(|&(s, e)| (s as isize) < pd && (pd < e as isize || e == self.len));
                // Cond 3: the first non-blank line below P starts at column 0.
                if !covered && first_nonblank_below_is_col0(new_source, ls) {
                    return Some(ls);
                }
            }
            ls = new_source.line_end(ls);
        }
        None
    }

    /// Splice prefix (`< r`) ++ middle chunk (shifted to `r`, `start < P`) ++
    /// shifted old tail (`start ≥ pd`, shifted by `+delta`). Block/container
    /// document order is preserved: prefix `< r ≤` middle `< P ≤` shifted tail.
    fn splice_in_place(
        &mut self,
        chunk_struct: Self,
        r: usize,
        p: usize,
        delta: isize,
        new_len: usize,
    ) {
        let pd = (p as isize - delta) as usize;
        let mid = chunk_struct.shifted(r);
        let shift_tail = |v: isize| (v + delta) as usize;

        let block_prefix_end = self.blocks.partition_point(|&(s, ..)| s < r);
        let block_tail_start = self.blocks.partition_point(|&(s, ..)| s < pd);
        for (s, e, _) in &mut self.blocks[block_tail_start..] {
            *s = shift_tail(*s as isize);
            *e = shift_tail(*e as isize);
        }
        self.blocks.splice(
            block_prefix_end..block_tail_start,
            mid.blocks.into_iter().filter(|&(s, ..)| s < p),
        );

        let container_prefix_end = self.containers.partition_point(|&(s, _)| s < r);
        let container_tail_start = self.containers.partition_point(|&(s, _)| s < pd);
        for (s, e) in &mut self.containers[container_tail_start..] {
            *s = shift_tail(*s as isize);
            *e = shift_tail(*e as isize);
        }
        self.containers.splice(
            container_prefix_end..container_tail_start,
            mid.containers.into_iter().filter(|&(s, _)| s < p),
        );

        self.len = new_len;
        // The splice paths run only behind the lone-CR gate, so the post-edit
        // document provably has none — matching what `from_source` computes.
        self.lone_crs.clear();
    }

    /// Phase-1 splice (no reconvergence found): prefix (`< r`) ++ the whole
    /// re-parsed suffix (`chunk_struct` over `new_source[r..EOF]`, shifted to
    /// `r`). A clean break at `r` makes "start < r" keep exactly the prefix.
    fn splice_suffix_in_place(&mut self, suffix: Self, r: usize, new_len: usize) {
        let suffix = suffix.shifted(r);
        let block_prefix_end = self.blocks.partition_point(|&(s, ..)| s < r);
        self.blocks.truncate(block_prefix_end);
        self.blocks.extend(suffix.blocks);
        let container_prefix_end = self.containers.partition_point(|&(s, _)| s < r);
        self.containers.truncate(container_prefix_end);
        self.containers.extend(suffix.containers);

        self.len = new_len;
        // Behind the lone-CR gate — see `splice_in_place`.
        self.lone_crs.clear();
    }
}

/// True when the window `[win_start, win_end)` can't be parsed in isolation
/// — its result would differ from the whole document's spans within the
/// window — so it must fall back. This is the general form of all five
/// #379-review CRITICALs, which split into two divergence families:
///
/// **Opaque-block mismatch.** The window's own opaque-block (code/HTML)
/// ranges, shifted to document space, must EQUAL the whole-doc blocks that
/// intersect the window. A pure straddle test (`intersects && !contained`)
/// catches only a block the window *cuts*; equality also catches a block
/// the window *grows* (CRITICAL #4 — a `≤3`-space list-content fence whose
/// list-dedent close the window loses) or *invents* (CRITICAL #3 — an
/// indented continuation that's top-level code alone), and an HTML block
/// the window reads as a fence (CRITICAL #1). A non-contained whole-doc
/// block can't equal a window block, so equality subsumes the straddle
/// test. Genuine top-level code that fits the window reproduces exactly, so
/// it still windows.
///
/// **Lost container context** (`check_container`). When the window's first
/// non-blank line is an indented continuation that, in the whole-doc parse,
/// sits inside a list item or block quote opened ABOVE the window, that
/// line loses its container in isolation and reparses as a top-level block:
/// a continuation paragraph + a following `===`/`---` becomes an invented
/// setext `Heading` (CRITICAL #5 — invisible to the block check), an
/// indented continuation becomes indented code (#3), a list-content fence
/// grows (#4) or flips Fenced→Indented (#6). It's the window's first
/// *non-blank* line that matters, not `win_start` itself: a loose list puts
/// blank lines between items, so the window can open on a blank line with
/// the indented content just below it (#6). A non-indented first line (a
/// list-marker line, a column-0 paragraph that ends the list) reparses the
/// same alone, so ordinary list edits still window; genuine top-level
/// indented code isn't in a container, so it windows. Only the RAW framing
/// needs this (the setext `Heading` comes from `markdown_spans` on the raw
/// source); the stripped-body framing governs only wikilink/citation
/// suppression, which list/quote nesting doesn't change. Both checks read the
/// same precomputed [`StructureSnapshot`] (#404): Slice A rebuilds it per call
/// (the oracle), Slice B maintains it incrementally across edits.
/// `window_text` MUST be `source[win_start..win_end]` (so `win_end ==
/// win_start + window_text.len()`). All of this check's whole-source work is
/// window-local — `opaque_blocks(window_text)` and the first-nonblank-indent
/// scan — so #407 hands it only the materialised window, never the whole
/// document. The cached `structure` (document-space `blocks`/`containers`)
/// supplies the whole-document side without any materialisation.
fn window_diverges(
    structure: &StructureSnapshot,
    window_text: &str,
    win_start: usize,
    win_end: usize,
    check_container: bool,
) -> bool {
    // Lost container context: the window's first non-blank line is an indented
    // continuation inside a list/quote opened above `win_start`.
    if check_container
        && structure
            .containers
            .iter()
            .any(|&(start, end)| start < win_start && win_start < end)
        && window_first_nonblank_is_indented(window_text)
    {
        return true;
    }
    // Opaque-block mismatch: the window's own (code/HTML) blocks, shifted to
    // document space, must EQUAL the whole-doc blocks intersecting the window.
    let whole_blocks: Vec<(usize, usize, u8)> = structure
        .blocks
        .iter()
        .copied()
        .filter(|&(start, end, _)| start < win_end && win_start < end)
        .collect();
    let win_blocks: Vec<(usize, usize, u8)> = opaque_blocks(window_text)
        .into_iter()
        .map(|(bs, be, k)| (bs + win_start, be + win_start, k))
        .collect();
    win_blocks != whole_blocks
}

/// True when the first non-blank line of `window_text` (the materialised
/// window `source[win_start..win_end]`) begins with whitespace (a space or
/// tab) — an indented continuation, not a list-marker line or column-0 block.
/// Skipping leading blank lines is what makes the container guard catch a
/// window that opens on a loose list's inter-item blank with the indented
/// content just below (#6).
fn window_first_nonblank_is_indented(window_text: &str) -> bool {
    let mut ls = 0;
    while ls < window_text.len() {
        let le = line_end(window_text, ls);
        let line = &window_text[ls..le];
        if !line.trim().is_empty() {
            return line.starts_with(' ') || line.starts_with('\t');
        }
        ls = le;
    }
    false
}

/// Walk the CommonMark structure of `source` and emit syntax spans in
/// document order.
///
/// Uses the same parser options as the rest of the backend
/// (`ENABLE_STRIKETHROUGH`) so the editor highlight agrees with the
/// render view and the existing extractors.
///
/// Notes:
/// - Emphasis / strong / strikethrough spans cover the full run
///   *including* the markers (what `into_offset_iter` reports). The
///   Swift highlight today colours only the markers; reconciling
///   marker-only vs. whole-run is a deliberate follow-up at the apply
///   layer (#377).
/// - Slate-specific tokens (`[[…]]`, `#tag`, `[@cite]`, `%%…%%`) are
///   **not** emitted here; [`highlight_spans`] composes them on top.
pub fn markdown_spans(source: &str) -> Vec<EditorSpan> {
    let mut out: Vec<EditorSpan> = Vec::new();
    for (event, range) in Parser::new_ext(source, Options::ENABLE_STRIKETHROUGH).into_offset_iter()
    {
        if let Some(kind) = structure_span_kind(&event) {
            out.push(EditorSpan::new(trim_trailing_newline(source, range), kind));
        }
    }
    out
}

/// The structure-span kind for one CommonMark event, or `None` if it maps
/// to no editor span. Factored out so [`markdown_spans`] and the fused
/// [`raw_structure_and_code`] share one event→kind mapping and can't drift
/// (#388).
fn structure_span_kind(event: &Event) -> Option<EditorSpanKind> {
    Some(match event {
        Event::Start(Tag::Heading { level, .. }) => EditorSpanKind::Heading(heading_level(*level)),
        Event::Start(Tag::Emphasis) => EditorSpanKind::Emphasis,
        Event::Start(Tag::Strong) => EditorSpanKind::Strong,
        Event::Start(Tag::Strikethrough) => EditorSpanKind::Strikethrough,
        Event::Code(_) => EditorSpanKind::InlineCode,
        Event::Start(Tag::CodeBlock(_)) => EditorSpanKind::CodeFence,
        Event::Start(Tag::Link { .. }) => EditorSpanKind::Link,
        Event::Start(Tag::Image { .. }) => EditorSpanKind::Image,
        Event::Start(Tag::BlockQuote(_)) => EditorSpanKind::BlockQuote,
        _ => return None,
    })
}

/// One raw pulldown pass producing BOTH the markdown structure spans and
/// the per-token code-block internals — fusing what [`markdown_spans`] and
/// `code_internal_spans` did in two separate passes (#388). The structure
/// half shares [`structure_span_kind`] with `markdown_spans`; the
/// code-internal half is the same segment-table token mapping as the
/// standalone version. Both outputs are pinned byte-identical to the
/// originals by the `consolidated_matches_reference` proptest.
fn raw_structure_and_code(source: &str) -> (Vec<EditorSpan>, Vec<EditorSpan>) {
    use pulldown_cmark::{CodeBlockKind, TagEnd};
    let mut structure: Vec<EditorSpan> = Vec::new();
    let mut code: Vec<EditorSpan> = Vec::new();
    let mut in_code = false;
    let mut language: Option<String> = None;
    let mut content = String::new();
    // (content_start, host_start, len) per Text event — a 1:1 run.
    let mut segs: Vec<(usize, usize, usize)> = Vec::new();
    for (event, range) in Parser::new_ext(source, Options::ENABLE_STRIKETHROUGH).into_offset_iter()
    {
        if let Some(kind) = structure_span_kind(&event) {
            structure.push(EditorSpan::new(
                trim_trailing_newline(source, range.clone()),
                kind,
            ));
        }
        match event {
            Event::Start(Tag::CodeBlock(kind)) => {
                in_code = true;
                content.clear();
                segs.clear();
                language = match kind {
                    CodeBlockKind::Fenced(tag) => {
                        let t = tag.into_string().trim().to_string();
                        if t.is_empty() { None } else { Some(t) }
                    }
                    CodeBlockKind::Indented => None,
                };
            }
            Event::Text(s) if in_code => {
                segs.push((content.len(), range.start, s.len()));
                content.push_str(&s);
            }
            Event::End(TagEnd::CodeBlock) if in_code => {
                in_code = false;
                if content.is_empty() {
                    language = None;
                    continue;
                }
                let raw = RawCodeBlock {
                    source: std::mem::take(&mut content),
                    language: language.take(),
                    line: 0,
                    byte_offset: segs.first().map_or(0, |&(_, h, _)| h as u32),
                };
                for tok in highlight_code(&raw).tokens {
                    let (Some(s), Some(e)) = (
                        map_content_to_host(&segs, tok.start_byte as usize),
                        map_content_to_host(&segs, tok.end_byte as usize),
                    ) else {
                        continue;
                    };
                    if s < e && source.is_char_boundary(s) && source.is_char_boundary(e) {
                        code.push(EditorSpan {
                            start_byte: s as u32,
                            end_byte: e as u32,
                            kind: EditorSpanKind::Code(tok.kind),
                        });
                    }
                }
                segs.clear();
            }
            _ => {}
        }
    }
    (structure, code)
}

/// What [`crate::note_syntax`] finds in the body, as spans of the whole source.
/// It is the one reading of Slate's syntax (#2323), so the colors can't differ
/// from what other programs show.
///
/// A link to a place in the same note (`[[#Part]]`) has no color: it is no link
/// to the hosts yet.
struct BodySpans {
    wikilinks: Vec<EditorSpan>,
    citations: Vec<EditorSpan>,
    tags: Vec<EditorSpan>,
    comments: Vec<EditorSpan>,
    inline_code: Vec<EditorSpan>,
    formulas: Vec<(u32, u32)>,
}

impl BodySpans {
    fn of(source: &str) -> Self {
        let body = crate::frontmatter::body_after_frontmatter(source);
        let shift = |at: usize| (at + source.len() - body.len()) as u32;
        let span = |(start, end), kind| EditorSpan {
            start_byte: shift(start),
            end_byte: shift(end),
            kind,
        };
        let spans = |ranges: &[(usize, usize)], kind: EditorSpanKind| {
            let of = |&range: &(usize, usize)| span(range, kind.clone());
            ranges.iter().map(of).collect()
        };
        let found = BodySyntax::of(body, Options::empty());
        let citations = found
            .citations
            .iter()
            .map(|c| {
                span(
                    crate::note_syntax::citation_range(c),
                    EditorSpanKind::Citation,
                )
            })
            .collect();
        let wikilinks = found
            .wikilinks
            .iter()
            .map(|l| {
                let kind = if l.is_embed {
                    EditorSpanKind::Embed
                } else {
                    EditorSpanKind::Wikilink
                };
                span((l.span_start, l.span_end), kind)
            })
            .collect();
        let tags = spans(&found.tags, EditorSpanKind::Tag);
        let comments = spans(&found.comments.ranges, EditorSpanKind::Comment);
        let inline_code = spans(&found.inline_code, EditorSpanKind::InlineCode);
        let formulas = found
            .formulas
            .iter()
            .map(|&(start, end)| (shift(start), shift(end)))
            .collect();
        Self {
            wikilinks,
            citations,
            tags,
            comments,
            inline_code,
            formulas,
        }
    }
}

/// Wikilink / embed spans, reused from the canonical link extractor
/// (which already spans the full `[[` … `]]` syntax and suppresses
/// matches inside code spans). Markdown links/images are skipped here.
///
/// #388: superseded in production by [`BodySpans`] (which
/// shares one body pass with citations); kept as the differential oracle
/// for `consolidated_matches_reference`.
#[cfg(test)]
fn wikilink_spans(source: &str) -> Vec<EditorSpan> {
    extract_links(source)
        .into_iter()
        .filter(|l| l.kind == LinkKind::Wikilink)
        .map(|l| EditorSpan {
            start_byte: l.span_start as u32,
            end_byte: l.span_end as u32,
            kind: if l.is_embed {
                EditorSpanKind::Embed
            } else {
                EditorSpanKind::Wikilink
            },
        })
        .collect()
}

/// Citation spans, reused from the canonical citation extractor (which
/// skips code spans). The span covers the verbatim `raw` slice.
///
/// #388: superseded in production by [`BodySpans`]; kept as
/// the differential oracle for `consolidated_matches_reference`.
#[cfg(test)]
fn citation_spans(source: &str) -> Vec<EditorSpan> {
    extract_citations(source)
        .into_iter()
        .map(|c| EditorSpan {
            start_byte: c.byte_offset,
            end_byte: c.byte_offset + c.raw.len() as u32,
            kind: EditorSpanKind::Citation,
        })
        .collect()
}

/// Every adjacent pair of non-overlapping lexical `%%` tokens, without
/// classifying code/frontmatter. A canonical comment must be one of these
/// candidates, regardless of how many literal openers the classifier skips.
/// Adjacent candidates overlap at their shared marker; this intentionally
/// over-approximates comments for the window guard, never for returned spans.
fn scan_comment_candidates(source: &str) -> Vec<(usize, usize)> {
    let mut previous = None;
    source
        .match_indices("%%")
        .filter_map(|(at, _)| previous.replace(at).map(|start| (start, at + 2)))
        .collect()
}

/// Sorted candidate comment ranges (including overlapping close/open pairs)
/// in the editor document, maintained **incrementally** across edits (#407 Part
/// 3) so the per-keystroke "does the window intersect a comment?" test costs
/// O(comments) instead of an O(document) [`scan_comment_candidates`].
///
/// ## Maintenance contract
///
/// [`CommentIndex::apply_edit`] mirrors one rope edit (replace `[edit_start,
/// edit_old_end)` with `new_text_len` bytes). It **re-scans** (rare, O(n))
/// when a `%` could have entered or left the comment structure near the seam —
/// a `%` in the inserted text, a `%` in the deleted text, or a `%` in the
/// 1-char halo on either side of the edit in the new source — and otherwise
/// **shifts** the cached ranges, which is sound because a non-`%` edit can
/// neither create nor destroy a `%%` token nor change the left-to-right
/// pairing of the tokens that remain (only their positions move). A range
/// entirely after the edit shifts both ends by `delta`; a candidate whose
/// interior straddles the edit shifts only its end. The
/// `DocBufferState` `debug_assert!`s `index == scan_comment_candidates(whole)`
/// after every edit; the differential census is the real guarantee.
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub(crate) struct CommentIndex {
    ranges: Vec<(usize, usize)>,
}

impl CommentIndex {
    /// Build from a whole-document scan (initial load / reset / the re-scan
    /// branch of [`apply_edit`](Self::apply_edit)).
    pub(crate) fn from_source(source: &str) -> Self {
        Self {
            ranges: scan_comment_candidates(source),
        }
    }

    /// True when any conservative comment candidate intersects the window.
    pub(crate) fn intersects(&self, win_start: usize, win_end: usize) -> bool {
        self.ranges
            .iter()
            .any(|&(s, e)| s < win_end && win_start < e)
    }

    /// True when a `%%` that can bound a comment begins in `start..end`.
    fn has_marker_in(&self, start: usize, end: usize) -> bool {
        // Each candidate begins at the marker that ends the one before it.
        let next = self.ranges.partition_point(|&(s, _)| s < start);
        let is_in = |marker: usize| (start..end).contains(&marker);
        self.ranges.get(next).is_some_and(|&(s, _)| is_in(s))
            || self.ranges.last().is_some_and(|&(_, e)| is_in(e - 2))
    }

    /// Maintain the index across one edit, reading the post-edit document
    /// through any [`DocText`] (the rope-native keystroke path passes the live
    /// [`TextBuffer`](crate::text_buffer::TextBuffer); the test oracle passes a
    /// `&str`). The edit replaced `[edit_start, edit_start + deleted.len())` of
    /// the OLD source with `inserted` — so `edit_old_end = edit_start +
    /// deleted.len()` and `edit_new_end = edit_start + inserted.len()`. Only
    /// the re-scan branch materialises the whole document (rare); the common
    /// shift path reads two halo bytes and touches no source.
    pub(crate) fn apply_edit<T: DocText + ?Sized>(
        &mut self,
        new_source: &T,
        edit_start: usize,
        deleted: &str,
        inserted: &str,
    ) {
        let edit_old_end = edit_start + deleted.len();
        let edit_new_end = edit_start + inserted.len();

        // Re-scan when a `%` could perturb the comment structure at the seam:
        // inside the inserted text, inside the deleted text, or in the 1-char
        // halo on either side of the edit in the NEW source (where a `%` could
        // pair with an inserted/tail `%` across the prefix↔tail join). Reading
        // the two halo bytes is O(log n) on the rope.
        let halo_left = edit_start
            .checked_sub(1)
            .map(|i| new_source.byte_at(i) == b'%')
            .unwrap_or(false);
        let halo_right =
            edit_new_end < new_source.len() && new_source.byte_at(edit_new_end) == b'%';
        if inserted.contains('%') || deleted.contains('%') || halo_left || halo_right {
            self.ranges = scan_comment_candidates(&new_source.slice_to_string(0, new_source.len()));
            return;
        }

        // No `%` near the edit: shift. A range entirely before the edit is
        // unchanged; one entirely after shifts both ends by `delta`; each
        // candidate whose interior straddles the edit shifts only its
        // end (the edit grew/shrank the comment body between its delimiters).
        let delta = inserted.len() as isize - deleted.len() as isize;
        let shift = |v: usize| (v as isize + delta) as usize;
        for (s, e) in &mut self.ranges {
            if *e <= edit_start {
                // Entirely before the edit — both delimiters unchanged.
            } else if *s >= edit_old_end {
                // Entirely after — both ends move by delta.
                *s = shift(*s);
                *e = shift(*e);
            } else {
                // Straddles: the edit sits strictly inside the body (the
                // delimiters can't be touched without a `%` in the deleted
                // text / halo, which re-scanned above). Only the end moves.
                *e = shift(*e);
            }
        }
    }
}

/// Per-token spans for the *internals* of fenced / indented code blocks,
/// from `code.rs`'s tree-sitter highlighting. An overlay: each token
/// nests inside its `CodeFence` span (see [`highlight_spans`]).
///
/// `highlight_code` returns token offsets relative to the block's
/// *content* — the concatenation of the block's `Event::Text` payloads.
/// pulldown **normalizes** that content (CRLF→LF, indentation stripped),
/// so it is NOT a contiguous copy of the host bytes: a global
/// `content_start + offset` mapping drifts and can land mid-codepoint on
/// CRLF/indented blocks. Instead we record a per-Text-event segment
/// table — each event is a 1:1 run, with the stripped `\r`/indent as
/// gaps between runs in host space — and translate every token offset
/// through it, dropping any token whose host range isn't a char boundary.
///
/// #388: the same logic now runs inside [`raw_structure_and_code`] (fused
/// with the structure pass); this standalone copy is kept as the
/// differential oracle for `consolidated_matches_reference`.
#[cfg(test)]
fn code_internal_spans(source: &str) -> Vec<EditorSpan> {
    use pulldown_cmark::{CodeBlockKind, TagEnd};
    let mut out = Vec::new();
    let mut in_code = false;
    let mut language: Option<String> = None;
    let mut content = String::new();
    // (content_start, host_start, len) per Text event — a 1:1 run.
    let mut segs: Vec<(usize, usize, usize)> = Vec::new();
    let parser = Parser::new_ext(source, Options::ENABLE_STRIKETHROUGH).into_offset_iter();
    for (event, range) in parser {
        match event {
            Event::Start(Tag::CodeBlock(kind)) => {
                in_code = true;
                content.clear();
                segs.clear();
                language = match kind {
                    CodeBlockKind::Fenced(tag) => {
                        let t = tag.into_string().trim().to_string();
                        if t.is_empty() { None } else { Some(t) }
                    }
                    CodeBlockKind::Indented => None,
                };
            }
            Event::Text(s) if in_code => {
                segs.push((content.len(), range.start, s.len()));
                content.push_str(&s);
            }
            Event::End(TagEnd::CodeBlock) if in_code => {
                in_code = false;
                if content.is_empty() {
                    language = None;
                    continue;
                }
                let raw = RawCodeBlock {
                    source: std::mem::take(&mut content),
                    language: language.take(),
                    line: 0,
                    byte_offset: segs.first().map_or(0, |&(_, h, _)| h as u32),
                };
                for tok in highlight_code(&raw).tokens {
                    let (Some(s), Some(e)) = (
                        map_content_to_host(&segs, tok.start_byte as usize),
                        map_content_to_host(&segs, tok.end_byte as usize),
                    ) else {
                        continue;
                    };
                    // Guard: only emit sliceable, char-boundary ranges so a
                    // mapping edge case can never panic a downstream slice.
                    if s < e && source.is_char_boundary(s) && source.is_char_boundary(e) {
                        out.push(EditorSpan {
                            start_byte: s as u32,
                            end_byte: e as u32,
                            kind: EditorSpanKind::Code(tok.kind),
                        });
                    }
                }
                segs.clear();
            }
            _ => {}
        }
    }
    out
}

/// Translate a content-space byte offset to a host-space byte offset via
/// the per-Text-event segment table (each `(content_start, host_start,
/// len)` is a 1:1 run; gaps between runs are pulldown-stripped bytes).
/// Offsets at the very end of the content map to the last run's host end.
fn map_content_to_host(segs: &[(usize, usize, usize)], off: usize) -> Option<usize> {
    for &(cstart, hstart, len) in segs {
        if off < cstart + len {
            return Some(hstart + off.saturating_sub(cstart));
        }
    }
    segs.last().map(|&(_, hstart, len)| hstart + len)
}

/// The pre-#388 four-pass implementation of [`highlight_spans`], kept as
/// the differential oracle: `consolidated_matches_reference` proptests that
/// [`highlight_spans`] returns byte-identical output.
///
/// The extractors of the index take more for a link or a citation than
/// [`crate::note_syntax`] does (#2323): what stands in HTML or a link's address,
/// and what a backtick or `$` in a comment leaves of the text after it. So they
/// get the note without those marks here, and what begins in HTML or an address
/// is left out.
#[cfg(test)]
fn highlight_spans_reference(source: &str) -> Vec<EditorSpan> {
    let (semantic, mut spans): (Vec<_>, Vec<_>) = markdown_spans(source)
        .into_iter()
        .partition(is_semantic_overlay);
    let fm_end = source.len() - crate::frontmatter::body_after_frontmatter(source).len();
    if fm_end > 0 {
        spans.push(EditorSpan {
            start_byte: 0,
            end_byte: fm_end as u32,
            kind: EditorSpanKind::Frontmatter,
        });
    }
    let BodySpans {
        tags,
        comments,
        formulas,
        ..
    } = BodySpans::of(source);
    let code_blocks = crate::links::BodyLinks::of(&source[fm_end..]).code_blocks;
    let holds = |ranges: &[(usize, usize)], at| ranges.iter().any(|r| r.0 <= at && at < r.1);
    let in_comment = |at: usize| {
        let mut comments = comments.iter();
        comments.any(|c| c.start_byte as usize <= at && at < c.end_byte as usize)
    };
    let is_mark = |(at, c): (usize, char)| {
        "`$<[]()\\'\"".contains(c) && in_comment(at) && !holds(&code_blocks, at - fm_end)
    };
    let plain: String = source
        .char_indices()
        .map(|found| if is_mark(found) { 'x' } else { found.1 })
        .collect();
    let not_text = crate::links::BodyLinks::of(&plain[fm_end..]).not_text();
    // Without those marks, the parser can lose a code block of the note.
    let in_code_block = |span: &EditorSpan| holds(&code_blocks, span.start_byte as usize - fm_end);
    let mut found = wikilink_spans(&plain);
    found.extend(citation_spans(&plain));
    found.retain(|span| !holds(&not_text, span.start_byte as usize - fm_end));
    found.retain(|span| !in_code_block(span));
    let is_code = |span: &EditorSpan| span.kind == EditorSpanKind::InlineCode;
    let mut code = markdown_spans(&plain[fm_end..]);
    code.retain(is_code);
    for span in &mut code {
        span.start_byte += fm_end as u32;
        span.end_byte += fm_end as u32;
    }
    code.retain(|code| {
        let holds_it =
            |item: &EditorSpan| (item.start_byte..item.end_byte).contains(&code.start_byte);
        !in_code_block(code) && !found.iter().any(holds_it)
    });
    spans.retain(|span| !is_code(span));
    spans.extend(code);
    spans.extend(found);
    spans.extend(tags);
    spans.extend(comments.iter().cloned());
    let mut resolved = resolve_overlaps(source, spans);
    let opaque = SemanticOpaqueRanges::new(&resolved, &comments, &formulas);
    append_semantic_overlays(&mut resolved, semantic, &opaque);
    append_code_overlays(&mut resolved, code_internal_spans(source));
    resolved.sort_by_key(|s| s.start_byte);
    resolved
}

/// Structural semantics share the highlight query but do not compete for paint.
fn is_semantic_overlay(span: &EditorSpan) -> bool {
    matches!(
        span.kind,
        EditorSpanKind::Link | EditorSpanKind::Image | EditorSpanKind::BlockQuote
    )
}

/// Retained code supplies code coverage, while full canonical comments retain
/// their coverage across paint fragmentation. Discarded raw structure cannot
/// influence semantic overlays after higher-priority paint rejected it.
///
/// A formula suppresses the links and images that begin in it (#2308), but it
/// is prose otherwise: a quote can hold one.
struct SemanticOpaqueRanges<'a> {
    formulas: &'a [(u32, u32)],
    all: Vec<(u32, u32)>,
    prose: Vec<(u32, u32)>,
}

impl<'a> SemanticOpaqueRanges<'a> {
    // Paint may fragment comments, but their full canonical ranges must
    // still mask overlays. Only code coverage comes from retained paint.
    fn new(
        retained: &[EditorSpan],
        full_comments: &[EditorSpan],
        formulas: &'a [(u32, u32)],
    ) -> Self {
        let code = Self::merge(retained.iter().filter_map(|span| {
            matches!(
                span.kind,
                EditorSpanKind::InlineCode | EditorSpanKind::CodeFence
            )
            .then_some((span.start_byte, span.end_byte))
        }));
        let prose = Self::merge(
            retained
                .iter()
                .filter(|span| span.kind == EditorSpanKind::Frontmatter)
                .chain(full_comments.iter())
                .map(|span| (span.start_byte, span.end_byte)),
        );
        let all = Self::merge(code.into_iter().chain(prose.iter().copied()));
        Self {
            formulas,
            all,
            prose,
        }
    }

    fn merge(ranges: impl Iterator<Item = (u32, u32)>) -> Vec<(u32, u32)> {
        let mut sorted: Vec<_> = ranges.collect();
        sorted.sort_unstable();
        let mut merged: Vec<(u32, u32)> = Vec::new();
        for (start, end) in sorted {
            if let Some(last) = merged.last_mut()
                && start <= last.1
            {
                last.1 = last.1.max(end);
            } else {
                merged.push((start, end));
            }
        }
        merged
    }

    fn contains(ranges: &[(u32, u32)], at: u32) -> bool {
        ranges
            .get(ranges.partition_point(|range| range.1 <= at))
            .is_some_and(|range| range.0 <= at)
    }

    fn suppresses(&self, span: &EditorSpan) -> bool {
        // Quotes can contain code/comments and link labels can contain inline
        // code, but no construct begins in opaque text. Comments/frontmatter
        // additionally mask links whose ranges cross into them.
        Self::contains(&self.all, span.start_byte)
            || !matches!(span.kind, EditorSpanKind::BlockQuote)
                && (Self::contains(self.formulas, span.start_byte)
                    || self
                        .prose
                        .get(
                            self.prose
                                .partition_point(|range| range.1 <= span.start_byte),
                        )
                        .is_some_and(|range| range.0 < span.end_byte))
    }
}

fn append_semantic_overlays(
    resolved: &mut Vec<EditorSpan>,
    semantic: Vec<EditorSpan>,
    opaque: &SemanticOpaqueRanges<'_>,
) {
    resolved.extend(semantic.into_iter().filter(|span| !opaque.suppresses(span)));
}

/// Token paint only decorates a retained CodeFence. Raw parsing can produce
/// fences inside YAML that Frontmatter later discards; their tokens must not
/// survive as orphan semantic/paint overlays.
fn append_code_overlays(resolved: &mut Vec<EditorSpan>, code: Vec<EditorSpan>) {
    if code.is_empty() {
        return;
    }
    let fences = SemanticOpaqueRanges::merge(
        resolved
            .iter()
            .filter(|span| span.kind == EditorSpanKind::CodeFence)
            .map(|span| (span.start_byte, span.end_byte)),
    );
    resolved.extend(code.into_iter().filter(|token| {
        fences
            .get(fences.partition_point(|range| range.1 <= token.start_byte))
            .is_some_and(|range| range.0 <= token.start_byte && token.end_byte <= range.1)
    }));
}

/// Resolve overlaps by priority (Swift `covered`-set parity): accept
/// spans highest-priority first, dropping any that intersect an
/// already-accepted span. Comments retain uncovered fragments around higher-
/// priority code so their remaining bodies stay opaque. Returns survivors in
/// document order.
fn resolve_overlaps(source: &str, mut spans: Vec<EditorSpan>) -> Vec<EditorSpan> {
    spans.sort_by(|a, b| {
        priority(&a.kind)
            .cmp(&priority(&b.kind))
            .then(a.start_byte.cmp(&b.start_byte))
    });
    let mut covered = vec![false; source.len()];
    let mut accepted: Vec<EditorSpan> = Vec::with_capacity(spans.len());
    for span in spans {
        let (s, e) = (span.start_byte as usize, span.end_byte as usize);
        if s >= e || e > source.len() || !source.is_char_boundary(s) || !source.is_char_boundary(e)
        {
            continue; // Only valid canonical boundaries may alter coverage.
        }
        if matches!(span.kind, EditorSpanKind::Comment) {
            // A higher-priority fence can occupy part of a comment without
            // exposing the rest of its body as headings, links or formatting.
            // Split only at existing canonical boundaries, which are UTF-8
            // safe. The complete comment also remains in the overlay mask.
            let mut cursor = s;
            while cursor < e {
                let Some(gap) = covered[cursor..e].iter().position(|&c| !c) else {
                    break;
                };
                let start = cursor + gap;
                let end = covered[start..e]
                    .iter()
                    .position(|&c| c)
                    .map_or(e, |at| start + at);
                covered[start..end].fill(true);
                accepted.push(EditorSpan {
                    start_byte: start as u32,
                    end_byte: end as u32,
                    kind: EditorSpanKind::Comment,
                });
                cursor = end;
            }
            continue;
        }
        if covered[s..e].iter().any(|&c| c) {
            continue; // intersects a higher-priority span
        }
        covered[s..e].fill(true);
        accepted.push(span);
    }
    accepted.sort_by_key(|s| s.start_byte);
    accepted
}

/// Priority for overlap resolution (lower = wins). Mirrors the append
/// order of the prior Swift `findEditorSyntaxSpans`. `Link` / `Image` /
/// `BlockQuote` are filtered before this runs; they get a low priority
/// only for match exhaustiveness.
fn priority(kind: &EditorSpanKind) -> u8 {
    match kind {
        EditorSpanKind::Frontmatter => 0,
        EditorSpanKind::CodeFence => 1,
        EditorSpanKind::Comment => 2,
        EditorSpanKind::InlineCode => 3,
        EditorSpanKind::Wikilink | EditorSpanKind::Embed => 4,
        EditorSpanKind::Heading(_) => 5,
        EditorSpanKind::Citation => 6,
        EditorSpanKind::Tag => 7,
        EditorSpanKind::Emphasis | EditorSpanKind::Strong | EditorSpanKind::Strikethrough => 8,
        EditorSpanKind::Link | EditorSpanKind::Image | EditorSpanKind::BlockQuote => 9,
        // Overlaid after the sweep, so this is never consulted; present
        // only for match exhaustiveness.
        EditorSpanKind::Code(_) => 10,
    }
}

fn heading_level(level: HeadingLevel) -> u8 {
    match level {
        HeadingLevel::H1 => 1,
        HeadingLevel::H2 => 2,
        HeadingLevel::H3 => 3,
        HeadingLevel::H4 => 4,
        HeadingLevel::H5 => 5,
        HeadingLevel::H6 => 6,
    }
}

/// Trim trailing `\r`/`\n` from a span range. `pulldown-cmark` includes
/// the trailing newline in block-level tag ranges (headings, code
/// blocks); the editor highlight wants the visible run only — which
/// also matches the prior Swift behaviour. A no-op for inline spans.
fn trim_trailing_newline(
    source: &str,
    mut range: std::ops::Range<usize>,
) -> std::ops::Range<usize> {
    let bytes = source.as_bytes();
    while range.end > range.start && matches!(bytes[range.end - 1], b'\n' | b'\r') {
        range.end -= 1;
    }
    range
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Convenience: the source slice a span covers.
    fn slice<'a>(source: &'a str, span: &EditorSpan) -> &'a str {
        &source[span.start_byte as usize..span.end_byte as usize]
    }

    fn first(spans: &[EditorSpan], kind: &EditorSpanKind) -> Option<EditorSpan> {
        spans.iter().find(|s| &s.kind == kind).cloned()
    }

    // --- markdown_spans (layer 1) -------------------------------------

    #[test]
    fn atx_heading_carries_level_and_covers_the_line() {
        let src = "# Title\n\nbody\n";
        let spans = markdown_spans(src);
        let h = first(&spans, &EditorSpanKind::Heading(1)).expect("heading span");
        assert_eq!(slice(src, &h), "# Title");
    }

    #[test]
    fn setext_heading_maps_to_level_two() {
        let src = "Title\n-----\n";
        let spans = markdown_spans(src);
        assert!(
            spans.iter().any(|s| s.kind == EditorSpanKind::Heading(2)),
            "expected a setext H2, got {spans:?}"
        );
    }

    #[test]
    fn strong_and_emphasis_are_distinguished() {
        let src = "a **bold** and *italic* here\n";
        let spans = markdown_spans(src);
        assert_eq!(
            slice(
                src,
                &first(&spans, &EditorSpanKind::Strong).expect("strong")
            ),
            "**bold**"
        );
        assert_eq!(
            slice(
                src,
                &first(&spans, &EditorSpanKind::Emphasis).expect("emphasis")
            ),
            "*italic*"
        );
    }

    #[test]
    fn strikethrough_requires_the_option_and_is_emitted() {
        let src = "~~gone~~\n";
        let spans = markdown_spans(src);
        assert_eq!(
            slice(
                src,
                &first(&spans, &EditorSpanKind::Strikethrough).expect("strike")
            ),
            "~~gone~~"
        );
    }

    #[test]
    fn inline_code_and_fenced_block_are_separate_kinds() {
        let src = "use `x` then\n\n```rust\nlet y = 1;\n```\n";
        let spans = markdown_spans(src);
        assert_eq!(
            slice(
                src,
                &first(&spans, &EditorSpanKind::InlineCode).expect("inline")
            ),
            "`x`"
        );
        let fence = first(&spans, &EditorSpanKind::CodeFence).expect("fence");
        assert!(slice(src, &fence).starts_with("```rust"));
    }

    #[test]
    fn links_and_images_are_classified() {
        let src = "[t](u) and ![a](i)\n";
        let spans = markdown_spans(src);
        assert!(first(&spans, &EditorSpanKind::Link).is_some());
        assert!(first(&spans, &EditorSpanKind::Image).is_some());
    }

    #[test]
    fn empty_source_yields_no_spans() {
        assert!(markdown_spans("").is_empty());
        assert!(highlight_spans("").is_empty());
    }

    #[test]
    fn spans_are_in_document_order() {
        let src = "# H\n\ntext `c` more **b**\n";
        let spans = markdown_spans(src);
        let starts: Vec<u32> = spans.iter().map(|s| s.start_byte).collect();
        let mut sorted = starts.clone();
        sorted.sort_unstable();
        assert_eq!(starts, sorted, "spans should be emitted in document order");
    }

    // --- highlight_spans (Slate tokens + overlap resolution) ----------

    #[test]
    fn wikilink_and_embed_are_distinguished() {
        let src = "see [[Note]] and ![[img.png]] here\n";
        let spans = highlight_spans(src);
        assert_eq!(
            slice(
                src,
                &first(&spans, &EditorSpanKind::Wikilink).expect("wikilink")
            ),
            "[[Note]]"
        );
        assert_eq!(
            slice(src, &first(&spans, &EditorSpanKind::Embed).expect("embed")),
            "![[img.png]]"
        );
    }

    #[test]
    fn bare_hash_is_a_tag_but_word_hash_is_not() {
        let src = "#project here, but a#b is not a tag\n";
        let spans = highlight_spans(src);
        let tags: Vec<&EditorSpan> = spans
            .iter()
            .filter(|s| s.kind == EditorSpanKind::Tag)
            .collect();
        assert_eq!(tags.len(), 1, "exactly one tag, got {tags:?}");
        assert_eq!(slice(src, tags[0]), "#project");
    }

    #[test]
    fn citation_span_covers_the_full_bracket() {
        let src = "as shown [@smith2020] elsewhere\n";
        let spans = highlight_spans(src);
        assert_eq!(
            slice(
                src,
                &first(&spans, &EditorSpanKind::Citation).expect("citation")
            ),
            "[@smith2020]"
        );
    }

    #[test]
    fn tag_inside_fenced_code_is_suppressed() {
        let src = "```\n#nottag inside code\n```\n";
        let spans = highlight_spans(src);
        assert!(
            !spans.iter().any(|s| s.kind == EditorSpanKind::Tag),
            "tag inside a code fence must be masked, got {spans:?}"
        );
    }

    #[test]
    fn comment_masks_inner_tokens() {
        let src = "%% a **b** and [[c]] %%\n";
        let spans = highlight_spans(src);
        let comment = first(&spans, &EditorSpanKind::Comment).expect("comment");
        assert_eq!(slice(src, &comment), "%% a **b** and [[c]] %%");
        assert!(
            !spans
                .iter()
                .any(|s| matches!(s.kind, EditorSpanKind::Strong | EditorSpanKind::Wikilink)),
            "tokens inside a comment must be masked, got {spans:?}"
        );
    }

    #[test]
    fn editor_semantic_fixture_contains_every_kind() {
        let source = include_str!("../tests/fixtures/markdown/editor_semantics.md");
        let spans = highlight_spans(source);
        let kinds: std::collections::HashSet<_> = spans
            .iter()
            .map(|span| std::mem::discriminant(&span.kind))
            .collect();
        assert_eq!(kinds.len(), 16, "missing canonical kinds: {spans:?}");
        for span in &spans {
            assert!(span.start_byte < span.end_byte);
            assert!(source.is_char_boundary(span.start_byte as usize));
            assert!(source.is_char_boundary(span.end_byte as usize));
        }
    }

    #[test]
    fn structural_semantics_overlay_without_displacing_paint() {
        let source = "> ## Heading\n>\n> [a `label`](https://example.org) and **strong**\n\n![alt](image.png)\n";
        let spans = highlight_spans(source);
        for kind in [
            EditorSpanKind::BlockQuote,
            EditorSpanKind::Heading(2),
            EditorSpanKind::Link,
            EditorSpanKind::InlineCode,
            EditorSpanKind::Strong,
            EditorSpanKind::Image,
        ] {
            assert!(
                first(&spans, &kind).is_some(),
                "missing {kind:?}: {spans:?}"
            );
        }
        let quote = first(&spans, &EditorSpanKind::BlockQuote).unwrap();
        let heading = first(&spans, &EditorSpanKind::Heading(2)).unwrap();
        assert!(quote.start_byte <= heading.start_byte && quote.end_byte >= heading.end_byte);
        assert_ranged_matches_whole(
            source,
            source.find("label").unwrap()..source.find("label").unwrap() + 1,
        );
    }

    #[test]
    fn structural_semantics_respect_opaque_regions() {
        let source = "---\ntitle: '[yaml](hidden)'\n---\n\n%% [comment](hidden) ![image](hidden)\n> quote\n%%\n\n`[inline](hidden)`\n\n```\n[code](hidden)\n> code quote\n```\n\n[visible](shown)\n";
        let spans = highlight_spans(source);
        let semantics: Vec<_> = spans
            .iter()
            .filter(|span| is_semantic_overlay(span))
            .collect();
        assert_eq!(semantics.len(), 1, "opaque semantics leaked: {semantics:?}");
        assert_eq!(slice(source, semantics[0]), "[visible](shown)");
    }

    #[test]
    fn comments_surrounding_code_keep_opaque_semantic_coverage() {
        let source = "%%\n[hidden](x) ![hidden image](x)\n\n> hidden quote\n\n```\ncode\n```\n%%\n\n[visible](y)\n";
        let spans = highlight_spans(source);
        let semantics: Vec<_> = spans
            .iter()
            .filter(|span| is_semantic_overlay(span))
            .collect();
        assert_eq!(
            semantics.len(),
            1,
            "comment semantics leaked: {semantics:?}"
        );
        assert_eq!(slice(source, semantics[0]), "[visible](y)");
        let at = source.find("hidden").unwrap();
        assert_ranged_matches_whole(source, at..at + 1);

        let literal = "```\n%% literal percent markers\n```\n\n[visible](y)\n\n%%\n";
        let spans = highlight_spans(literal);
        assert_eq!(
            slice(literal, &first(&spans, &EditorSpanKind::Link).unwrap()),
            "[visible](y)"
        );
    }

    #[test]
    fn invalid_candidate_boundaries_cannot_split_comment_fragments() {
        let source = "é📝";
        let spans = resolve_overlaps(
            source,
            vec![
                EditorSpan {
                    start_byte: 1,
                    end_byte: 2,
                    kind: EditorSpanKind::CodeFence,
                },
                EditorSpan {
                    start_byte: 0,
                    end_byte: source.len() as u32,
                    kind: EditorSpanKind::Comment,
                },
            ],
        );
        assert_eq!(spans.len(), 1);
        assert_eq!(spans[0].kind, EditorSpanKind::Comment);
        assert_eq!(slice(source, &spans[0]), source);
    }

    #[test]
    fn frontmatter_discarded_fence_has_no_code_token_overlays() {
        let source = "---\ntitle: |\n  ```rust\n  let hidden = 1;\n  ```\n---\n";
        let spans = highlight_spans(source);
        assert_eq!(spans.len(), 1, "orphan code token: {spans:?}");
        assert_eq!(spans[0].kind, EditorSpanKind::Frontmatter);
    }

    #[test]
    fn real_comment_closes_at_next_lexical_marker_inside_a_fence() {
        let source = "%% [hidden](x)\n\n```\n%%\n```\n\n[visible](y)\n\n%% unclosed\n";
        let spans = highlight_spans(source);
        let semantics: Vec<_> = spans
            .iter()
            .filter(|span| is_semantic_overlay(span))
            .map(|span| slice(source, span))
            .collect();
        assert_eq!(semantics, ["[visible](y)"]);
        for (at, _) in source.char_indices().filter(|(_, ch)| *ch == '[') {
            assert_ranged_matches_whole(source, at..at + 1);
        }
    }

    #[test]
    fn frontmatter_discarded_fence_cannot_steal_body_comment() {
        let source = "---\ntitle: |\n  ```\n---\n%%\n```\n[hidden](x)\n%%\n";
        let spans = highlight_spans(source);
        assert!(
            first(&spans, &EditorSpanKind::Link).is_none(),
            "hidden link: {spans:?}"
        );
    }

    #[test]
    fn comment_coverage_survives_fence_paint_for_every_prose_kind() {
        let source = "%% 📝 é\n## hidden heading\n\n[[wiki]] ![[embed]] #tag [@cite] `inline` **strong** *emphasis* ~~strike~~\n\n[link](x) ![image](x)\n\n> quote\n\n```rust\nlet code = 1;\n```\n%%\n\n## visible heading\n\n[visible](y)\n";
        let spans = highlight_spans(source);
        let close = source.rfind("%%").unwrap() + 2;
        for span in &spans {
            assert!(source.is_char_boundary(span.start_byte as usize));
            assert!(source.is_char_boundary(span.end_byte as usize));
            let _ = slice(source, span);
        }
        for span in spans
            .iter()
            .filter(|span| (span.start_byte as usize) < close)
        {
            assert!(
                matches!(
                    span.kind,
                    EditorSpanKind::Comment | EditorSpanKind::CodeFence | EditorSpanKind::Code(_)
                ),
                "prose leaked through the comment: {span:?}"
            );
        }
        let heading = first(&spans, &EditorSpanKind::Heading(2)).unwrap();
        assert!(slice(source, &heading).contains("visible heading"));
        assert_eq!(
            slice(source, &first(&spans, &EditorSpanKind::Link).unwrap()),
            "[visible](y)"
        );
        assert_eq!(
            spans
                .iter()
                .filter(|span| span.kind == EditorSpanKind::Comment)
                .count(),
            2
        );
        for (at, _) in source
            .char_indices()
            .filter(|(_, ch)| *ch == '#' || *ch == '[')
        {
            assert_ranged_matches_whole(source, at..at + 1);
        }
    }

    #[test]
    fn comment_precedence_and_pairing_share_one_opaque_model() {
        for source in [
            "%% ` %%\n%% ` [hidden](x) %%\n\n[visible](y)\n",
            "```\n%% literal\n```\n\n%%\n\n[hidden](x) ![hidden image](x)\n\n> hidden quote\n\n%%\n\n[visible](y)\n",
            "---\ntitle: '%% literal'\n---\n\n%%\n\n[hidden](x)\n\n%%\n\n[visible](y)\n",
            "~~~\n%% literal\n~~~\n\n%%\n\n[hidden](x)\n\n%%\n\n[visible](y)\n",
            "    %% literal\n\n%%\n\n[hidden](x)\n\n%%\n\n[visible](y)\n",
            "Préface 📝\n\n```\n%% littéral\n```\n\n%%\n\n[hidden](x)\n\n%%\n\n[visible](y)\n",
            "%%\n[hidden](x)\n\n```\ncode\n```\n%%\n\n[visible](y)\n",
        ] {
            for source in [source.to_owned(), source.replace('\n', "\r\n")] {
                let buffer = crate::doc_buffer::DocBufferState::new(&source);
                let spans = highlight_spans(&source);
                let semantics: Vec<_> = spans
                    .iter()
                    .filter(|span| is_semantic_overlay(span))
                    .map(|span| slice(&source, span))
                    .collect();
                assert_eq!(semantics, ["[visible](y)"], "source: {source:?}");
                // Include every line, especially comment interiors separated
                // from both delimiters by blank paragraphs.
                for (at, _) in source
                    .char_indices()
                    .filter(|(_, ch)| *ch == '[' || *ch == '%')
                {
                    assert_ranged_matches_whole(&source, at..at + 1);
                    let utf16 = source[..at].encode_utf16().count();
                    assert_eq!(
                        buffer.highlight_in_range(utf16, utf16 + 1),
                        highlight_spans_in_range(&source, at..at + 1)
                    );
                }
            }
        }
    }

    /// #2313, plan 48 §3.1: what begins first wins. Each `hidden` is in a
    /// comment and no `visible` is, by Obsidian's reading view too, except
    /// where a note says otherwise.
    #[test]
    fn a_comment_and_code_or_a_formula_go_by_what_begins_first() {
        for source in [
            // The two notes of the issue. The second shows what is hidden to
            // the end of the fence: see `unclear_from` in `comments.rs`.
            "Use `%%` here. %%hidden%% visible.",
            "%%\n```mermaid\nhidden\n%% visible\nA-->B\n```\nvisible\n%%\nvisible\n",
            "Take $a %% b$ here. %%hidden%% visible.",
            "`%%` [visible](x) %%\n\n[visible](y)\n",
            "Use `%%` for [[visible]] and `%%` again.\n",
            "`a %%` visible `b` %% hidden %% visible\n",
            "$$\na %% b\n\nc\n$$\n\n%% hidden %% visible\n",
            // Once a comment is open, a backtick or `$` in it means nothing.
            "%% hidden ` %% visible ` visible",
            "%% hidden $a %% visible b$ visible",
            "%% hidden ` %% visible\n%% hidden ` %% visible\n",
            "%% hidden `b` $c$ %% visible `%%` visible %% hidden %% visible\n",
            // So what follows the comment is read afresh.
            "%% hidden ` %% visible `%%` visible %% hidden %% visible\n",
            "%% hidden ` %% visible\nvisible `%%` visible %% hidden %% visible\n",
            "%% hidden ` %% visible\n\nvisible `%%` visible %% hidden %% visible\n",
            "- %% hidden ` %% visible\n- visible `%%` visible %% hidden %% visible\n",
            "%% hidden `` %% visible ``%% ` `` visible %% hidden %% visible\n",
            "%% hidden $x %% visible $%%$ visible %% hidden %% visible\n",
            "%% hidden $x %% visible $%% hidden %%$5 visible\n",
            "%% hidden $$ %% visible $$a %% b$$ visible %% hidden %% visible\n",
            "%% hidden ` %% visible \\` %% hidden ` %% visible\n",
            // A `%%` in a code block opens nothing, and closes a comment.
            "```\n%% visible\n```\n%% hidden %% visible\n",
            "%%\nhidden\n```\nhidden %%\nvisible\n```\nvisible\n",
            // Lines: Obsidian's reading view shows all of the first note.
            "visible %% hidden\nhidden %% visible\n",
            "> %% hidden\n> hidden %% visible\n",
            "- %% hidden\n  hidden %% visible\n",
            "visible\n%%\nhidden\n%%\nvisible\n",
            "---\nkey: '`%%'\n---\n`%%` visible %% hidden %% visible\n",
        ] {
            for source in [source.to_owned(), source.replace('\n', "\r\n")] {
                let spans = highlight_spans(&source);
                let in_comment = |at: usize| {
                    spans.iter().any(|s| {
                        s.kind == EditorSpanKind::Comment
                            && (s.start_byte as usize) <= at
                            && at < s.end_byte as usize
                    })
                };
                // Code keeps its color inside a comment.
                let in_fence = |at: usize| {
                    spans.iter().any(|s| {
                        s.kind == EditorSpanKind::CodeFence
                            && (s.start_byte as usize) <= at
                            && at < s.end_byte as usize
                    })
                };
                for (at, _) in source.match_indices("hidden") {
                    assert!(
                        in_comment(at) || in_fence(at),
                        "byte {at} shows in {source:?}: {spans:?}"
                    );
                }
                for (at, _) in source.match_indices("visible") {
                    assert!(
                        !in_comment(at),
                        "byte {at} is hidden in {source:?}: {spans:?}"
                    );
                }
                let buffer = crate::doc_buffer::DocBufferState::new(&source);
                for (at, _) in source.char_indices() {
                    assert_ranged_matches_whole(&source, at..at + 1);
                    assert_eq!(
                        buffer.highlight_in_range(at, at + 1),
                        highlight_spans_in_range(&source, at..at + 1)
                    );
                }
            }
        }
    }

    /// Plan 48 §2 point 7: the address of a link is no tag. Every `#no` below
    /// was one until now, and Obsidian lists none of them.
    #[test]
    fn a_link_address_html_or_a_formula_holds_no_tag() {
        for source in [
            "[x](#no) #yes\n",
            "[x](a.md#no) [x](<a #no.md>) #yes\n",
            "[x](https://e.org \"#no\") [x](https://e.org 'a #no') #yes\n",
            "[[#no]] [[#no|#no]] [[ #no ]] ![[#no]] [[^id|#no]] #yes\n",
            // `[[#yes ` is text: the link is the one that names a note.
            "[[#yes [[Note]] #yes\n",
            "<https://e.org/#no> #yes\n",
            "https://e.org/#no (https://e.org/a/#no) www.e.org/#no #yes\n",
            "<span title=\"#no\">#yes</span> <!-- #no --> #yes\n",
            "<div class=\"#no\">\n#no\n</div>\n\n#yes\n",
            "<!--\n#no\n\n#no\n-->\n\n#yes\n",
            "$a #no$ #yes $$b #no$$ #yes\n",
            "$$\na #no\n\nb #no\n$$\n\n#yes\n",
            "[x][#no] [#yes][#no]\n\n[#no]: https://e.org/#no \"#no\"\n\n#yes\n",
            "[![#yes](i.png#no)](https://e.org/#no \"#no\") #yes\n",
            "[a #yes](u) [#yes](u) [*#yes* #yes](u) #yes\n",
            "[a https://e.org/#no #yes](https://e.org)#yes\n",
            "[a `#no` #yes](u#no) #yes\n",
            "\\#no \\\\#yes a \\[[#yes]] #yes\n",
            "(#yes) [a #yes] *#yes* https://e.org #yes\n",
            "[x]( #yes\n",
        ] {
            for source in [source.to_owned(), source.replace('\n', "\r\n")] {
                let spans = highlight_spans(&source);
                let tags = spans.iter().filter(|s| s.kind == EditorSpanKind::Tag);
                let found: Vec<_> = tags
                    .map(|s| (s.start_byte as usize, slice(&source, s)))
                    .collect();
                let real: Vec<_> = source.match_indices("#yes").collect();
                assert_eq!(found, real, "source: {source:?}");
                for (at, _) in source.char_indices() {
                    assert_ranged_matches_whole(&source, at..at + 1);
                }
            }
        }
    }

    /// A `$$` block can cross blank lines, so the window needs the whole note
    /// to know that a tag in it is no tag.
    #[test]
    fn a_tag_in_a_formula_block_far_from_its_marks_is_no_tag() {
        let source = "$$\na\n\nb #no c\n\nd\n$$\n\n#yes\n";
        let at = source.find("#no").unwrap();
        let ranged = highlight_spans_in_range(source, at..at + 1);
        assert!(
            !ranged
                .spans
                .iter()
                .any(|s| s.kind == EditorSpanKind::Tag && s.start_byte < 20)
        );
        assert_ranged_matches_whole(source, at..at + 1);
    }

    #[test]
    fn reference_links_and_images_keep_definitions_outside_the_window() {
        for source in [
            "[text][ref] and ![image][ref]\n\nOther paragraph.\n\n[ref]: https://example.org\n",
            "[ref]: https://example.org\n\nOther paragraph.\n\n[text][ref] and ![image][ref]\n",
            "[text] and ![text][]\n\n[text]: https://example.org\n",
        ] {
            let at = source.find("[text]").unwrap();
            assert_ranged_matches_whole(source, at..at + 1);
            let ranged = highlight_spans_in_range(source, at..at + 1);
            assert!(
                ranged
                    .spans
                    .iter()
                    .any(|span| span.kind == EditorSpanKind::Link)
            );
            assert!(
                ranged
                    .spans
                    .iter()
                    .any(|span| span.kind == EditorSpanKind::Image)
            );
        }
    }

    #[test]
    fn reference_marker_index_tracks_insert_remove_and_boundary_edits() {
        let original = "# Prefix\n\nPlain [link][ref].\n\n[ref] https://example.org\n\nTail.\n";
        let mut source = original.to_string();
        let mut structure = StructureSnapshot::from_source(&source);
        let colon = source.find("] https").unwrap() + 1;
        source.insert(colon, ':');
        structure.update(source.as_str(), colon, colon, 1);
        assert_eq!(structure, StructureSnapshot::from_source(&source));
        assert_eq!(structure.reference_markers.len(), 1);
        source.remove(colon);
        structure.update(source.as_str(), colon, colon + 1, 0);
        assert_eq!(structure, StructureSnapshot::from_source(&source));
        assert!(structure.reference_markers.is_empty());
        let at = source.find("Tail").unwrap();
        source.insert_str(at, "]: ");
        structure.update(source.as_str(), at, at, 3);
        assert_eq!(structure, StructureSnapshot::from_source(&source));
    }

    #[test]
    fn highlight_spans_are_non_overlapping_and_ordered() {
        let src = "# Title with [[link]]\n\n`code` and #tag and *i* and [@k]\n";
        let spans = highlight_spans(src);
        for w in spans.windows(2) {
            // Code-internal tokens intentionally nest inside CodeFence;
            // every other span is strictly non-overlapping and ordered.
            if matches!(w[0].kind, EditorSpanKind::Code(_))
                || matches!(w[1].kind, EditorSpanKind::Code(_))
            {
                continue;
            }
            assert!(
                w[0].end_byte <= w[1].start_byte,
                "spans overlap or are unordered: {:?} then {:?}",
                w[0],
                w[1]
            );
        }
    }

    // --- code-block internals (#377 slice 3) -------------------------

    #[test]
    fn code_block_internals_get_token_spans_at_host_offsets() {
        let src = "intro\n\n```rust\nlet x = 1;\n```\n";
        let spans = highlight_spans(src);
        // The CodeFence container is present...
        assert!(spans.iter().any(|s| s.kind == EditorSpanKind::CodeFence));
        // ...and per-token Code spans overlay it at correct host offsets.
        let code: Vec<&EditorSpan> = spans
            .iter()
            .filter(|s| matches!(s.kind, EditorSpanKind::Code(_)))
            .collect();
        assert!(
            !code.is_empty(),
            "expected code-internal tokens, got {spans:?}"
        );
        let slices: Vec<&str> = code.iter().map(|s| slice(src, s)).collect();
        assert!(
            slices.contains(&"let"),
            "expected a `let` token at its host offset, got {slices:?}"
        );
    }

    #[test]
    fn code_tokens_nest_inside_the_fence_span() {
        let src = "```rust\nfn f() {}\n```\n";
        let spans = highlight_spans(src);
        let fence = spans
            .iter()
            .find(|s| s.kind == EditorSpanKind::CodeFence)
            .expect("fence");
        for s in spans
            .iter()
            .filter(|s| matches!(s.kind, EditorSpanKind::Code(_)))
        {
            assert!(
                s.start_byte >= fence.start_byte && s.end_byte <= fence.end_byte,
                "code token {s:?} should nest inside fence {fence:?}"
            );
        }
    }

    /// #2313, #2323: a backtick in a comment pairs with nothing after it.
    #[test]
    fn inline_code_is_read_afresh_after_a_comment() {
        for src in [
            "%% ` %% [[N]] `b` #t",
            "%% ` %%\n\n- [[N]] `b` #t",
            "---\nk: `\n---\n%% ` %% [[N]] `b` #t",
        ] {
            let spans = highlight_spans(src);
            let found = spans.iter().map(|s| slice(src, s)).collect::<Vec<_>>();
            assert_eq!(
                found[found.len() - 4..],
                ["%% ` %%", "[[N]]", "`b`", "#t"],
                "{src:?}"
            );
        }
    }

    /// #2323: such a link or citation is one item, as in the index, whatever
    /// inline code it holds.
    #[test]
    fn a_link_or_citation_keeps_the_code_in_it() {
        for (src, expected) in [
            (
                "[[N|the `b` #t]] `c`",
                vec![
                    ("[[N|the `b` #t]]", EditorSpanKind::Wikilink),
                    ("`c`", EditorSpanKind::InlineCode),
                ],
            ),
            (
                "![[N `x]] y` #t",
                vec![
                    ("![[N `x]]", EditorSpanKind::Embed),
                    ("#t", EditorSpanKind::Tag),
                ],
            ),
            (
                "[see `x` #t @k]",
                vec![("[see `x` #t @k]", EditorSpanKind::Citation)],
            ),
            // The editor colors no link to a part of the note.
            ("[[#the `b` #t]]", vec![("`b`", EditorSpanKind::InlineCode)]),
            (
                "`[[N]]` `[@k]`",
                vec![
                    ("`[[N]]`", EditorSpanKind::InlineCode),
                    ("`[@k]`", EditorSpanKind::InlineCode),
                ],
            ),
        ] {
            let spans = highlight_spans(src);
            let found: Vec<_> = spans
                .iter()
                .map(|s| (slice(src, s), s.kind.clone()))
                .collect();
            assert_eq!(found, expected, "{src:?}");
        }
    }

    #[test]
    fn code_tokens_handle_crlf_and_non_ascii_without_panicking() {
        // Red-team #377: pulldown normalizes CRLF→LF, so token offsets
        // must map through per-line segments, not one global base.
        let src = "```rust\r\nlet a = 1;\r\nlet café = 2;\r\n```\r\n";
        let spans = highlight_spans(src);
        let slices: Vec<&str> = spans
            .iter()
            .filter(|s| matches!(s.kind, EditorSpanKind::Code(_)))
            .map(|s| slice(src, s)) // panics if a span isn't a char boundary
            .collect();
        assert!(
            slices.contains(&"café"),
            "the café identifier should map to its real host bytes, got {slices:?}"
        );
    }

    #[test]
    fn indented_code_block_tokens_are_char_boundary_safe() {
        let src = "intro\n\n    let x = \"中\";\n    let y = 2;\n";
        let spans = highlight_spans(src);
        for s in spans
            .iter()
            .filter(|s| matches!(s.kind, EditorSpanKind::Code(_)))
        {
            let _ = slice(src, s); // must be sliceable — no panic
            assert!(
                src.is_char_boundary(s.start_byte as usize)
                    && src.is_char_boundary(s.end_byte as usize),
                "code span {s:?} is not on char boundaries"
            );
        }
    }

    #[test]
    fn unterminated_comment_is_not_emitted() {
        let src = "text %% open but never closed\n";
        let spans = highlight_spans(src);
        assert!(!spans.iter().any(|s| s.kind == EditorSpanKind::Comment));
    }

    // --- frontmatter (#384) ------------------------------------------

    #[test]
    fn frontmatter_emits_one_span_and_masks_internals() {
        // Red-team #384: `title: Hello` + the closing `---` were mis-read
        // as a setext heading by the raw-source pulldown pass.
        let src = "---\ntitle: Hello\nstatus: draft\n---\n\nbody text\n";
        let spans = highlight_spans(src);
        let fm: Vec<&EditorSpan> = spans
            .iter()
            .filter(|s| s.kind == EditorSpanKind::Frontmatter)
            .collect();
        assert_eq!(fm.len(), 1, "exactly one frontmatter span, got {spans:?}");
        assert_eq!(fm[0].start_byte, 0);
        let fm_end = fm[0].end_byte;
        assert!(
            !spans
                .iter()
                .any(|s| s.kind != EditorSpanKind::Frontmatter && s.start_byte < fm_end),
            "no non-frontmatter span may start inside the frontmatter block, got {spans:?}"
        );
    }

    #[test]
    fn frontmatter_does_not_mask_body_tokens() {
        let src = "---\ntitle: T\n---\n\nbody [[Link]] and **bold**\n";
        let spans = highlight_spans(src);
        let fm_end = spans
            .iter()
            .find(|s| s.kind == EditorSpanKind::Frontmatter)
            .expect("fm")
            .end_byte;
        let wl = spans
            .iter()
            .find(|s| s.kind == EditorSpanKind::Wikilink)
            .expect("body wikilink");
        let strong = spans
            .iter()
            .find(|s| s.kind == EditorSpanKind::Strong)
            .expect("body bold");
        assert!(
            wl.start_byte >= fm_end && strong.start_byte >= fm_end,
            "body tokens must survive outside frontmatter, got {spans:?}"
        );
    }

    // --- Unicode-aware tag scanner (#385) -----------------------------

    #[test]
    fn unicode_tag_body_is_not_truncated() {
        let src = "a #café and #naïve here\n";
        let tags: Vec<String> = highlight_spans(src)
            .iter()
            .filter(|s| s.kind == EditorSpanKind::Tag)
            .map(|s| slice(src, s).to_string())
            .collect();
        assert!(tags.contains(&"#café".to_string()), "got {tags:?}");
        assert!(tags.contains(&"#naïve".to_string()), "got {tags:?}");
    }

    #[test]
    fn tag_after_non_ascii_word_is_suppressed() {
        // `café#x`: the `#` is preceded by `é` (a word char), so — like
        // Swift's Unicode `(?<!\w)` — it is not a tag.
        let src = "café#x is not a tag\n";
        let spans = highlight_spans(src);
        assert!(
            !spans.iter().any(|s| s.kind == EditorSpanKind::Tag),
            "tag after a non-ASCII word must be suppressed, got {spans:?}"
        );
    }

    /// The code blocks stay those of the note, whatever a comment holds. Here
    /// the comment hides the start of an HTML block, and without that start the
    /// last fence would close one. The `~~~` in the properties keeps the paint
    /// of the code block from covering the link.
    #[test]
    fn a_code_block_stays_one_when_a_comment_hides_html_above_it() {
        let source = "---\n~~~\n---\n%%\n<!-- comment\n%% a comment %%\n  ```\n-->\n\
                      ```\n> [[Q]] [@k] `x`\n";
        for text in ["[[Q]]", "[@k]", "`x`"] {
            assert_eq!(kinds_at(source, text), [], "{text}");
        }
        assert_eq!(highlight_spans(source), highlight_spans_reference(source));
    }

    #[test]
    fn consolidated_matches_reference_exhaustive() {
        // #388 differential arbiter, deterministic: the fused two-pass
        // `highlight_spans` must equal the four-pass `highlight_spans_reference`
        // on every 1–3 line doc over an alphabet that stresses both fused
        // passes — the code-internal segment mapping (fenced / indented /
        // CRLF / multibyte) and the shared body code-ranges (inline code +
        // strikethrough next to wikilinks/citations), plus list nesting.
        let alphabet = [
            "",
            "# H",
            "```rust",
            "let x = 1;",
            "```",
            "    indented code",
            "\tlet y = 2;",
            "prose [[L]] and [@k]",
            "`inline [[no]]` and ~~x [@no]~~",
            "- a",
            "中 café 😀 [[Ω]]",
            "text\r", // becomes CRLF when joined with '\n'
            "~~~",
            "%% c %%",
            "$$",
            "$[[no]] [@no] [f](x)$ and [`@no`; @k]",
            "a #tag `#no` [[N|#no]] %% #no `",
        ];
        let mut docs = 0usize;
        for &a in &alphabet {
            for &b in &alphabet {
                for &c in &alphabet {
                    let doc = format!("{a}\n{b}\n{c}\n");
                    assert_eq!(
                        highlight_spans(&doc),
                        highlight_spans_reference(&doc),
                        "fused != reference for {doc:?}"
                    );
                    let spans = highlight_spans(&doc);
                    let mut tags = inline_tags(&doc);
                    tags.retain(|tag| {
                        !spans.iter().any(|span| {
                            matches!(span.kind, EditorSpanKind::Heading(_))
                                && span.start_byte as usize <= tag.start
                                && tag.end <= span.end_byte as usize
                        })
                    });
                    let painted: Vec<_> = spans
                        .iter()
                        .filter(|span| span.kind == EditorSpanKind::Tag)
                        .map(|span| span.start_byte as usize..span.end_byte as usize)
                        .collect();
                    assert_eq!(tags, painted, "tags of {doc:?}");
                    docs += 1;
                }
            }
        }
        assert_eq!(docs, alphabet.len().pow(3));
    }

    // --- Range-scoped highlighting (#379) -----------------------------

    /// Sort key giving a total order over spans (Code(_) tokens nest in
    /// CodeFence, so (start,end) can tie — break ties on the kind's debug
    /// form so the comparison is deterministic).
    fn span_sort_key(s: &EditorSpan) -> (u32, u32, String) {
        (s.start_byte, s.end_byte, format!("{:?}", s.kind))
    }

    /// The load-bearing invariant: `highlight_spans_in_range`'s spans
    /// equal exactly the whole-document spans that fall within its
    /// `applied_range` (a fallback is the whole document, so the same
    /// assertion covers it).
    fn assert_ranged_matches_whole(source: &str, dirty: std::ops::Range<usize>) {
        let ranged = highlight_spans_in_range(source, dirty.clone());
        let (a, b) = (ranged.applied_range.start, ranged.applied_range.end);
        let mut expected: Vec<EditorSpan> = highlight_spans(source)
            .into_iter()
            .filter(|s| (s.start_byte as usize) >= a && (s.end_byte as usize) <= b)
            .collect();
        let mut got = ranged.spans.clone();
        expected.sort_by_key(span_sort_key);
        got.sort_by_key(span_sort_key);
        assert_eq!(
            got, expected,
            "ranged != whole-doc slice; dirty={dirty:?} applied={:?}\nsource={source:?}",
            ranged.applied_range
        );
    }

    fn is_fallback(source: &str, dirty: std::ops::Range<usize>) -> bool {
        highlight_spans_in_range(source, dirty).applied_range == (0..source.len())
    }

    #[test]
    fn ordinary_prose_edit_windows_and_matches() {
        let src = "# Title\n\nFirst para with [[Link]] and #tag.\n\nSecond para with **bold** word.\n\nThird para here.\n";
        // Edit in the second paragraph (well away from any construct).
        let at = src.find("bold").unwrap();
        let r = highlight_spans_in_range(src, at..at + 4);
        assert!(
            r.applied_range != (0..src.len()),
            "an ordinary prose edit should window, not fall back: {:?}",
            r.applied_range
        );
        assert_ranged_matches_whole(src, at..at + 4);
    }

    #[test]
    fn dashes_line_at_window_head_falls_back() {
        // A `---` block mid-document with a wikilink inside it: a window
        // starting on the `---` would be re-read as frontmatter and DROP
        // the wikilink. Must fall back. (The CRITICAL the plan red-team
        // found.)
        let src = "intro paragraph\n\n---\nnot: yaml [[Trap]]\n---\n\noutro\n";
        let trap = src.find("Trap").unwrap();
        assert!(
            is_fallback(src, trap..trap + 4),
            "edit inside a mid-doc --- block must fall back"
        );
        assert_ranged_matches_whole(src, trap..trap + 4);
    }

    #[test]
    fn edit_inside_a_blank_bounded_fence_matches() {
        // The whole fence is blank-bounded, so the window captures it and
        // parses it correctly — a win, no fallback needed.
        let src = "prose\n\n```rust\nlet x = 1;\nlet y = 2;\n```\n\nmore prose\n";
        let inside = src.find("y = 2").unwrap();
        assert_ranged_matches_whole(src, inside..inside + 1);
    }

    #[test]
    fn edit_in_a_fence_with_an_internal_blank_falls_back() {
        // An internal blank line stops blank-extension inside the fence,
        // so the window would cut the code block → fall back.
        let src = "prose\n\n```rust\nfn a() {}\n\nfn b() {}\n```\n\ntail\n";
        let inside = src.find("fn b").unwrap();
        assert!(
            is_fallback(src, inside..inside + 1),
            "a window cutting a code block must fall back"
        );
        assert_ranged_matches_whole(src, inside..inside + 1);
    }

    #[test]
    fn typing_a_fence_delimiter_recolors_correctly() {
        // Acceptance (b): typing/editing a ``` must recolor correctly,
        // whether the new fence is captured by the window or straddles it
        // (→ whole-doc fallback). The invariant holds either way.
        for src in [
            "alpha\n\n```\ncode\n```\n\nbeta\n", // blank-bounded → window
            "alpha\n\n```\nnow fenced [[L]] #tag\nmore\n", // unclosed → window to EOF
            "a\n\n```\nx\n\ny\n```\n\nb\n",      // internal blank → straddle → fallback
        ] {
            let fence = src.find("```").unwrap();
            assert_ranged_matches_whole(src, fence..fence + 3);
        }
    }

    #[test]
    fn fence_inside_blockquote_or_indented_never_windows_wrong() {
        // A `> ```` fence (blockquote-nested) and a 4-space-indented ```:
        // whichever the conservative scan does, the result must still
        // match the whole document.
        let bq = "para\n\n> ```\n> code here\n> ```\n\nafter [[L]] text\n";
        let at = bq.find("after").unwrap();
        assert_ranged_matches_whole(bq, at..at + 1);
        let indented = "para\n\n    ```\n    literal\n\ntail [[L]] here\n";
        let at2 = indented.find("tail").unwrap();
        assert_ranged_matches_whole(indented, at2..at2 + 1);
    }

    #[test]
    fn frontmatter_content_and_delimiter_edits_match() {
        let src = "---\ntitle: Hello\nstatus: draft\n---\n\nbody [[Link]] here\n";
        // Edit YAML content.
        let val = src.find("Hello").unwrap();
        assert!(
            is_fallback(src, val..val + 5),
            "frontmatter region edit falls back (conservative V1)"
        );
        assert_ranged_matches_whole(src, val..val + 5);
        // Edit the closing delimiter.
        let close = src.rfind("---").unwrap();
        assert_ranged_matches_whole(src, close..close + 3);
        // An edit in the body still windows + matches.
        let body = src.find("here").unwrap();
        assert_ranged_matches_whole(src, body..body + 4);
    }

    #[test]
    fn comment_open_close_and_inside_match() {
        let src = "before\n\n%% a note with [[L]] %%\n\nafter\n";
        let inside = src.find("note").unwrap();
        assert!(is_fallback(src, inside..inside + 4));
        assert_ranged_matches_whole(src, inside..inside + 4);
    }

    #[test]
    fn blank_line_delete_merging_paragraphs_matches() {
        // The window is computed on the post-edit source; merging two
        // paragraphs must still reconstruct correctly.
        let merged = "one para line\nNOW MERGED second line with [[L]]\n\ntail\n";
        let at = merged.find("MERGED").unwrap();
        assert_ranged_matches_whole(merged, at..at + 6);
    }

    #[test]
    fn setext_under_multiline_paragraph_matches() {
        let src = "intro\n\nHeading line one\ncontinued line two\n=====\n\nbody\n";
        let at = src.find("=====").unwrap();
        assert_ranged_matches_whole(src, at..at + 5);
    }

    #[test]
    fn multibyte_and_crlf_window_edges_match_without_panic() {
        let mb = "a中b\n\n😀 para with é and [[Lïnk]]\n\nend\n";
        for i in 0..mb.len() {
            // dirty at every byte (incl. mid-scalar) must clamp + match.
            assert_ranged_matches_whole(mb, i..i + 1);
        }
        let crlf = "para one\r\n\r\nsecond [[L]] para\r\n\r\nthird\r\n";
        let at = crlf.find("second").unwrap();
        assert_ranged_matches_whole(crlf, at..at + 1);
    }

    #[test]
    fn edge_cases_clamp_and_match() {
        for (src, dirty) in [
            ("", 0..0),
            ("hello\n", 0..0),
            ("hello\n", 5..5),
            ("hello\n", 3..999), // past EOF
            ("a\n\nb\n", 0..5),  // whole tiny doc
        ] {
            assert_ranged_matches_whole(src, dirty);
        }
    }

    #[test]
    fn unclosed_html_block_above_window_falls_back() {
        // #379 review, CRITICAL #1. `<!--` opens a CommonMark HTML block
        // (type 2) that a blank line does NOT close, so in the whole-doc
        // parse the `` ``` `` and `#tag` below are inert HTML text (no
        // CodeFence; the tag scanner still fires). Parsed alone the window
        // would read `` ``` `` as a real fence that masks the tag. The
        // opaque-block guard must see the HTML block straddle and fall back.
        let src = "<!-- x\n\n```\n#tag\n";
        let dirty = src.find("#tag").unwrap();
        assert!(
            is_fallback(src, dirty..dirty),
            "a window straddling an unclosed HTML block must fall back"
        );
        assert_ranged_matches_whole(src, dirty..dirty);
        // The whole HTML-block opener family, each with an edit below it.
        for opener in [
            "<!-- c",
            "<script>",
            "<style>",
            "<pre>",
            "<?php",
            "<![CDATA[",
        ] {
            let src = format!("{opener}\n\n```\n#tag here\n");
            let dirty = src.find("#tag").unwrap();
            assert_ranged_matches_whole(&src, dirty..dirty);
        }
    }

    #[test]
    fn exhaustive_small_docs_over_breaker_alphabet_match() {
        // Deterministic, COMPLETE coverage of the small-doc space where the
        // #379-review CRITICALs lived: every 1–3 line document over a
        // curated alphabet of the breakers (blank lines, `---`, both fence
        // kinds, an HTML-block opener + closer, a wikilink/blockquote line,
        // a list marker + an indented continuation, `#tag`, `%%`), checked
        // at every dirty byte. This is the red-team's own finding
        // methodology, frozen as a regression guard — all three CRITICALs
        // (HTML block, frontmatter fence parity, list-continuation indented
        // code) would have failed it.
        let alphabet = [
            "",
            "---",
            "```",
            "~~~",
            "<!--",
            "-->",
            "x [[L]]",
            "#t",
            "%% c %%",
            "> [[Q]]",
            "- a",
            "    [[L]]",
            "  ```",
            "  x\n===", // 2-col list-content line + setext underline (#5)
            "\n\t```",  // a blank + a tab fence → loose-list double-blank head (#6)
            "$$",       // a formula block that crosses blank lines (#2308)
            "$[[M]]$",
            "a$ [f](x)",
        ];
        let mut checked = 0usize;
        let mut docs = Vec::new();
        for &a in &alphabet {
            docs.push(format!("{a}\n"));
            for &b in &alphabet {
                docs.push(format!("{a}\n{b}\n"));
                for &c in &alphabet {
                    docs.push(format!("{a}\n{b}\n{c}\n"));
                }
            }
        }
        for doc in &docs {
            for d in 0..=doc.len() {
                assert_ranged_matches_whole(doc, d..d);
                checked += 1;
            }
        }
        // 18 + 324 + 5832 = 6174 docs; guard the loop actually ran.
        assert_eq!(docs.len(), 6174);
        assert!(
            checked > 25_000,
            "expected a full per-byte sweep, ran {checked}"
        );
    }

    fn kinds_at(source: &str, text: &str) -> Vec<EditorSpanKind> {
        let at = source.find(text).unwrap() as u32;
        highlight_spans(source)
            .into_iter()
            .filter(|s| s.start_byte == at)
            .map(|s| s.kind)
            .collect()
    }

    /// #2308: neither paint nor the link a screen reader is told about.
    #[test]
    fn a_formula_holds_no_link_or_citation_span() {
        let source = "$[f](x) ![i](y) [[M]] [@m]$ [r](x) [[L]] [@k]\n";
        for text in ["[f](x)", "![i](y)", "[[M]]", "[@m]"] {
            assert_eq!(kinds_at(source, text), [], "{text}");
        }
        assert_eq!(kinds_at(source, "[r](x)"), [EditorSpanKind::Link]);
        assert_eq!(kinds_at(source, "[[L]]"), [EditorSpanKind::Wikilink]);
        assert_eq!(kinds_at(source, "[@k]"), [EditorSpanKind::Citation]);
    }

    /// A `$$` block crosses blank lines, so a window inside one, or one that
    /// opens or closes one, can't be read alone (#2308).
    #[test]
    fn a_window_cut_by_a_formula_block_falls_back() {
        let source = "a [[A]]\n\n$$\nx\n\n[[M]]\n\ny\n$$\n\nb [[B]]\n";
        for text in ["x\n", "[[M]]", "y\n$$"] {
            let at = source.find(text).unwrap();
            assert!(is_fallback(source, at..at), "{text:?}");
            assert_ranged_matches_whole(source, at..at);
        }
        // Next to it, and between two of them, the window is enough.
        let source = format!("{source}\n{source}");
        for (at, _) in source
            .match_indices("[[A]]")
            .chain(source.match_indices("[[B]]"))
        {
            assert!(!is_fallback(&source, at..at), "{at}");
            assert_ranged_matches_whole(&source, at..at);
        }
    }

    /// Without a link or citation there is nothing a formula could hide.
    #[test]
    fn a_window_of_prose_in_a_formula_block_does_not_fall_back() {
        let source = "$$\nx\n\nplain\n\ny\n$$\n";
        let at = source.find("plain").unwrap();
        assert!(!is_fallback(source, at..at));
        assert_ranged_matches_whole(source, at..at);
    }

    #[test]
    fn frontmatter_unpairs_a_body_fence_and_window_falls_back() {
        // #379 review, CRITICAL #2. `---\n~~~\n---` is frontmatter, so the
        // link/citation extractors parse the body `~~~\n\n> q [[Q]]\n`,
        // where `~~~` is an UNCLOSED fence that swallows the wikilink. The
        // raw parse instead sees `~~~…~~~` as a *closed* fence and the
        // blockquote as top-level (wikilink present). The body-framing
        // opaque-block check must catch the straddle the raw check misses.
        let src = "---\n~~~\n---\n~~~\n\n> q [[Q]]\n";
        let dirty = src.find("[[Q]]").unwrap();
        assert!(
            is_fallback(src, dirty..dirty),
            "a window inside a body fence the frontmatter strip un-paired must fall back"
        );
        assert_ranged_matches_whole(src, dirty..dirty);
    }

    #[test]
    fn list_continuation_indented_line_does_not_invent_code() {
        // #379 review, CRITICAL #3. An indented line under a loose list is
        // a list-item continuation in context (a blank line doesn't close
        // the list), so the whole-doc parse has NO code block there; parsed
        // alone the window would read it as a top-level indented code block
        // and fabricate a CodeFence + tree-sitter tokens. Must fall back.
        for src in [
            "- a\n\n    code\n",
            "1. a\n\n    code [[L]]\n",
            "- a\n\n    ```\n    body\n    ```\n",
            "- a\n  - b\n\n        code\n", // nested list, 8-indent
            "- a\n\n    <div>x</div>\n",
            "# Setup\n\n1. Install.\n2. Build:\n\n        cargo build\n\n3. Done.\n",
        ] {
            let dirty = src.rfind("    ").unwrap() + 4; // inside the indented line
            assert!(
                is_fallback(src, dirty..dirty),
                "a list-continuation indented line must fall back, not invent code: {src:?}"
            );
            assert_ranged_matches_whole(src, dirty..dirty);
        }
        // Genuine *top-level* indented code (no list/quote container) is NOT
        // container content, so it windows — its block reproduces exactly in
        // isolation (the structure check confirms), no over-fallback.
        let genuine = "para text here\n\n    real_code()\n\nmore prose follows\n";
        let at = genuine.find("real_code").unwrap();
        assert!(
            !is_fallback(genuine, at..at),
            "genuine top-level indented code should window"
        );
        assert_ranged_matches_whole(genuine, at..at);
        // A 2-space indent is NOT indent-code-shaped, so an ordinary
        // lightly-indented prose line still windows (no over-fallback creep).
        let shallow = "intro line\n\n  two-space [[L]] line\n\ntail line\n";
        let at = shallow.find("two-space").unwrap();
        assert!(
            !is_fallback(shallow, at..at),
            "2-space indent must still window"
        );
        assert_ranged_matches_whole(shallow, at..at);
    }

    #[test]
    fn list_content_paragraph_window_does_not_invent_setext_heading() {
        // #379 review, CRITICAL #5 — the setext analogue of #3. A 2–3-column
        // line under a loose list is list-item content, so a following
        // `===`/`---` is also list content, NOT a setext underline → no
        // heading. The isolated window loses the list opener, so the line
        // becomes a top-level paragraph and the underline invents a Heading.
        // Invisible to the opaque-block check (a Heading is not a code/HTML
        // block); caught by the lost-container guard.
        for src in [
            "- a\n\n  x\n===\n",
            "- a\n\n  x\n-----\n",
            "1. a\n\n   x\n===\n",
            "* a\n\n  hi [[L]]\n===\n",
            "---\nt: x\n---\n\n- a\n\n  y\n===\n", // body framing carries the list too
        ] {
            let at = src.rfind("\n=").or_else(|| src.rfind("\n-")).unwrap();
            assert_ranged_matches_whole(src, at..at);
        }
    }

    #[test]
    fn list_content_fence_window_does_not_grow_past_the_list() {
        // #379 review, CRITICAL #4 — the GROW dual of #3. A 2–3-column
        // indented fence is list-item content; the dedented line below ends
        // the list (and the unclosed fence) in the whole document, but the
        // window — which loses the list opener above the blank — lets the
        // fence swallow that line (a heading/wikilink gets recolored as code
        // and dropped). Sub-4 indent dodges any head-indent gate, and the
        // whole-doc block is window-CONTAINED so a straddle test stays
        // silent; only structure equality catches the grow.
        for src in [
            "- a\n\n  ```\n- b\n",
            "- a\n\n  ```\n# h\n", // heading masked
            "1. a\n\n   ```\n2. b\n",
            "- Step one.\n\n  ```\n  cargo build\n## Done [[Wrap]]\n", // wikilink dropped
            "> q\n\n  ~~~\n# h\n",                                     // blockquote content fence
        ] {
            let at = src.find("```").or_else(|| src.find("~~~")).unwrap() + 3;
            assert_ranged_matches_whole(src, at..at);
        }
    }

    #[test]
    fn window_opening_on_a_loose_list_blank_does_not_invent_code_or_heading() {
        // #379 review, CRITICAL #6 (+ its setext sibling). A loose list puts
        // blank lines between items, so an edit on the blank makes the window
        // OPEN on a blank line with the indented list content just below it —
        // `win_start` is the blank, so a head check at `win_start` alone is
        // blind to the indented continuation. A tab/4-space `` ``` `` there is
        // an empty Fenced block (no inner token) in the document but a
        // top-level Indented block (invented tree-sitter `Code`) in the
        // window — same byte range, so only a KIND-aware block compare or the
        // first-non-blank container check catches it. The `===` variant
        // invents a setext heading the same way.
        for src in [
            "- a\n\n\n\t```\n",          // tab fence after a double blank
            "- a\n\n\n    ```\n",        // 4-space fence after a double blank
            "- a\n\n\n\t```\ncode\n",    // non-empty: tree-sitter content also flips
            "- a\n\n\n  x\n===\n",       // setext sibling: invented Heading via blank head
            "1. a\n\n\n    fn x() {}\n", // ordered list, invented indented code
        ] {
            for d in 0..src.len() {
                assert_ranged_matches_whole(src, d..d);
            }
        }
    }
}

#[cfg(test)]
mod range_proptests {
    use super::*;
    use proptest::prelude::*;

    /// Generate `source` rich in the shapes that break naive windowing —
    /// `---` lines, `[[wikilinks]]` / `[@cites]` mid-document, `` ``` ``
    /// fences, `%%` comments, headings, blanks — then assert
    /// `highlight_spans_in_range` for an arbitrary dirty range always
    /// equals the whole-document spans within its `applied_range`. This is
    /// the arbiter of the substring-parse-equivalence invariant.
    fn liney_source() -> impl Strategy<Value = String> {
        let line = prop_oneof![
            Just("".to_string()),
            Just("---".to_string()),
            Just("```".to_string()),
            Just("```rust".to_string()),
            Just("~~~".to_string()),
            Just("# Heading".to_string()),
            Just("prose with [[Link]] here".to_string()),
            Just("cite [@key2020] inline".to_string()),
            Just("bare @key2020 cite".to_string()),
            Just("%% a comment %%".to_string()),
            Just("%%".to_string()),
            Just("a #tag and **bold**".to_string()),
            // Formulas: a `$$` block crosses blank lines, a stray `$$` pairs
            // with one far away, and a `$` ends with its line (#2308).
            Just("$$".to_string()),
            Just("$$ [[M]] [@m] $$".to_string()),
            Just("stray $$ here [[K]]".to_string()),
            Just("$[[M]]$ and $x$ [f](y) $".to_string()),
            Just("[[a$b]] [@k] c$".to_string()),
            Just("> $$".to_string()),
            Just("    indented line".to_string()),
            Just("    [[L]] indented".to_string()),
            Just("\ttab indented".to_string()),
            // A 2-space-indented prose line — list-item content that, paired
            // with a list marker + blank + a `===`/`---` underline, forms the
            // "invent a setext heading" shape (#379 review, CRITICAL #5).
            Just("  two col [[L]]".to_string()),
            // Inline code + strikethrough next to a wikilink/citation — the
            // #388 body fusion shares one `collect_code_ranges` (default
            // opts) between wikilinks and citations, where the link
            // extractor previously used strikethrough-enabled parsing; this
            // stresses that the code-range suppression agrees regardless.
            Just("`code [[L]]` and ~~struck [@k]~~".to_string()),
            // Indented fence lines — under a list marker these are empty
            // Fenced blocks whole-doc but top-level Indented code in a window,
            // flipping the block kind at the same range (#379 review,
            // CRITICAL #6).
            Just("    ```".to_string()),
            Just("\t```".to_string()),
            // A 2-space-indented fence — list-item content that, paired with
            // a list marker + blank, forms the "grow" shape (#379 review,
            // CRITICAL #4): the window loses the list opener and lets the
            // fence swallow the dedented line.
            Just("  ```".to_string()),
            Just("> quoted [[Q]]".to_string()),
            // List markers — paired with the indented lines above, these
            // generate the loose-list + indented-continuation shape whose
            // window would invent an indented code block (#379 review,
            // CRITICAL #3).
            Just("- item".to_string()),
            Just("1. step".to_string()),
            Just("=====".to_string()),
            Just("===".to_string()),
            Just("plain text line".to_string()),
            // HTML-block openers (CommonMark types 1–5 aren't closed by a
            // blank line) + a closer, so the generator can both open an
            // opaque HTML block above an edit and close one (#379 review).
            Just("<!-- comment".to_string()),
            Just("-->".to_string()),
            Just("<script>".to_string()),
            Just("<style>".to_string()),
            Just("<pre>".to_string()),
            Just("<div>".to_string()),
        ];
        proptest::collection::vec(line, 0..16).prop_map(|lines| {
            let mut s = lines.join("\n");
            s.push('\n');
            s
        })
    }

    /// Prepend a YAML frontmatter block to a body. The frontmatter strip
    /// re-anchors the body parse at byte 0 of the body, which can flip the
    /// fence/HTML parity of everything below it relative to the raw parse
    /// — the CRITICAL #2 shape (#379 review). The interior lines include a
    /// lone `~~~`/`` ``` `` so a body fence can be left unclosed.
    fn frontmatter_prefixed_source() -> impl Strategy<Value = String> {
        let fm_line = prop_oneof![
            Just("title: x".to_string()),
            Just("~~~".to_string()),
            Just("```".to_string()),
            Just("tags: [a, b]".to_string()),
            Just("".to_string()),
        ];
        (proptest::collection::vec(fm_line, 0..4), liney_source()).prop_map(|(fm, body)| {
            match fm.as_slice() {
                [] => format!("---\n---\n{body}"),
                lines => format!("---\n{}\n---\n{body}", lines.join("\n")),
            }
        })
    }

    /// A comment can hide the start of an HTML block. What follows in that
    /// block is then read anew, and can open one that runs to the end.
    #[test]
    fn a_comment_that_hides_html_reaches_a_window_far_below() {
        for (html, opens) in [
            ("%%\n<div>\n%% a comment %%", "<script>"),
            ("%%\n<div>\n%%", "<!--"),
            ("%%\n<div>\n%%", "```"),
            ("---\ntitle: x\n---\n\n%%\n<div>\n%%", "<pre>"),
        ] {
            let src = format!("{html}\n{opens}\n\nprose with [[Link]] here\n");
            let at = src.find("prose").unwrap();
            assert_ranged_invariant(&src, at, at).unwrap();
            let buffer = crate::doc_buffer::DocBufferState::new(&src);
            let got = buffer.highlight_in_range(at, at);
            assert_eq!(got, highlight_spans_in_range(&src, at..at), "{src:?}");
        }
    }

    /// Other notes with a comment and HTML above keep the fast way.
    #[test]
    fn html_beside_a_comment_costs_no_whole_note() {
        for above in [
            "%% a %%\n\n<div>\nx\n</div>\n\n%% b %%",
            "%%\n<!-- x -->\n%%",
        ] {
            let src = format!("{above}\n\nprose with [[Link]] here\n");
            let at = src.find("prose").unwrap();
            assert_ranged_invariant(&src, at, at).unwrap();
            let applied = highlight_spans_in_range(&src, at..at).applied_range;
            assert_ne!(applied, 0..src.len(), "{src:?}");
        }
    }

    /// What a comment holds pairs with nothing outside it. So a `$$` or a
    /// backtick in one changes which `$$` pair up below it (#2362).
    #[test]
    fn a_comment_that_hides_a_formula_mark_reaches_a_window_far_below() {
        for (above, line) in [
            ("%%\n> $$\n%% a comment %%\n$$", "$$ [[M]] [@m] $$\n"),
            ("%% ` %% $$ ` x", "$$ [[M]] [@m] $$\n"),
            ("%%\n$$\n%%\n\n$$\nx", "[[M]] #tag\n\ny\n$$\n"),
            (
                "---\ntitle: x\n---\n\n%%\n$$\n%%\n\n$$\nx",
                "[[M]] #tag\n\ny\n$$\n",
            ),
        ] {
            let src = format!("{above}\n\n{line}");
            let at = src.len() - line.len();
            assert_ranged_invariant(&src, at, at).unwrap();
            let buffer = crate::doc_buffer::DocBufferState::new(&src);
            let got = buffer.highlight_in_range(at, at);
            assert_eq!(got, highlight_spans_in_range(&src, at..at), "{src:?}");
        }
    }

    /// Other notes with a comment and formulas keep the fast way.
    #[test]
    fn formulas_beside_a_comment_cost_no_whole_note() {
        for above in [
            "%% a %%\n\n$$\nx\n$$",
            "%%\n$$\nhidden\n$$\n%%\n\n$$\nx\n$$",
            "%% costs $5 %%\n\n$$\nx\n$$",
        ] {
            let src = format!("{above}\n\nprose with [[Link]] here\n\n$$\ny\n$$\n");
            let at = src.find("prose").unwrap();
            assert_ranged_invariant(&src, at, at).unwrap();
            let applied = highlight_spans_in_range(&src, at..at).applied_range;
            assert_ne!(applied, 0..src.len(), "{src:?}");
            let buffer = crate::doc_buffer::DocBufferState::new(&src);
            assert_eq!(buffer.highlight_in_range(at, at).applied_range, applied);
        }
    }

    proptest! {
        #![proptest_config(ProptestConfig::with_cases(600))]

        #[test]
        fn ranged_always_matches_whole_doc_slice(src in liney_source(), a in 0usize..400, b in 0usize..400) {
            assert_ranged_invariant(&src, a, b)?;
        }

        #[test]
        fn ranged_matches_with_frontmatter_prefix(src in frontmatter_prefixed_source(), a in 0usize..400, b in 0usize..400) {
            assert_ranged_invariant(&src, a, b)?;
        }

        /// #388, #2323: `highlight_spans` must return byte-identical output to
        /// `highlight_spans_reference`, which asks each extractor on its own.
        #[test]
        fn consolidated_matches_reference(src in liney_source()) {
            prop_assert_eq!(highlight_spans(&src), highlight_spans_reference(&src), "src={:?}", src);
        }

        #[test]
        fn consolidated_matches_reference_with_frontmatter(src in frontmatter_prefixed_source()) {
            prop_assert_eq!(highlight_spans(&src), highlight_spans_reference(&src), "src={:?}", src);
        }
    }

    /// A keystroke-shaped insertion/deletion, biased toward the structural
    /// breakers (fences, `---`/`===`, `%%`, HTML openers/closers, blanks,
    /// indents) that flip block classification.
    fn edit_insert() -> impl Strategy<Value = String> {
        prop_oneof![
            Just(String::new()),
            Just("x".to_string()),
            Just("\n".to_string()),
            Just("\n\n".to_string()),
            Just("```\n".to_string()),
            Just("```rust\n".to_string()),
            Just("~~~\n".to_string()),
            Just("---\n".to_string()),
            Just("===\n".to_string()),
            Just("%%".to_string()),
            Just("%% c %%".to_string()),
            Just("<!-- ".to_string()),
            Just("-->\n".to_string()),
            Just("<div>\n".to_string()),
            Just("# H\n".to_string()),
            Just("- item\n".to_string()),
            Just("    indented\n".to_string()),
            Just("> quote\n".to_string()),
            Just("$".to_string()),
            Just("$$".to_string()),
            Just("$$\n".to_string()),
            Just("[[L]] and [@k]".to_string()),
        ]
    }

    /// Snap `byte` up to the next char boundary of `s` (clamped to the end).
    fn snap_up(s: &str, byte: usize) -> usize {
        let mut b = byte.min(s.len());
        while b < s.len() && !s.is_char_boundary(b) {
            b += 1;
        }
        b
    }

    /// #404 Task A: deterministic, COMPLETE coverage of the single-edit
    /// reconvergence-stop space. Mirrors `exhaustive_small_docs_over_breaker_
    /// alphabet_match` (the #379 windowing census) but for `updated`: take a
    /// curated set of small docs, insert every breaker at every line-start, and
    /// assert the incremental `updated` equals a from-scratch `from_source`.
    /// The proptest samples this space; this nails the single-edit corners it
    /// might miss (a `P` chosen one line too high, an open-block / list /
    /// indented-continuation that straddles a candidate `P`, a column-0 vs
    /// indented line below `P`). A divergence here is a reconvergence-splice bug.
    #[test]
    fn exhaustive_single_edit_reconvergence_matches_from_source() {
        // Breaker lines whose interaction across a blank line is what makes a
        // reconvergence point sound-or-not: fences (open + close), HTML block
        // open/close, list markers + indented continuations, setext underline,
        // `---`, headings, blanks, a `%%`-comment (overlay; must not perturb
        // pulldown's block parse), prose.
        let lines = [
            "",
            "para",
            "# H",
            "```",
            "```rust",
            "~~~",
            "---",
            "===",
            "<!--",
            "-->",
            "<div>",
            "- a",
            "1. b",
            "    indented",
            "\ttabbed",
            "  two",
            "> q",
            "%% c %%",
            "x [[L]]",
        ];
        // Curated small docs (1–4 lines) over those breakers, plus a few hand-
        // built shapes that put an absorbing construct (open fence, loose list,
        // indented continuation) right where a reconvergence point would land.
        let mut docs: Vec<String> = Vec::new();
        for &a in &lines {
            docs.push(format!("{a}\n"));
            for &b in &lines {
                docs.push(format!("{a}\n{b}\n"));
                for &c in &lines {
                    docs.push(format!("{a}\n{b}\n{c}\n"));
                }
            }
        }
        for shape in [
            "p\n\n```\nopen fence to eof\n",
            "- a\n\n    list-cont code\n\ntail\n",
            "- a\n\n\n    loose blank head\n",
            "p\n\n```\ncode\n```\n\nq\n\n```\ncode2\n```\n\nr\n",
            "<!--\n\n```\nhtml-masked fence\n",
            "para one\ncont two\n=====\n\nbody\n",
            "> q\n\n  ~~~\n# h\n",
        ] {
            docs.push(shape.to_string());
        }

        // Breakers to insert (the edit). A blank, a fence open/close, an HTML
        // open/close, a list marker, an indented line, `---`/`===`, a heading,
        // a `%%`, a deletion-ish empty string, and plain text.
        let inserts = [
            "",
            "x",
            "\n",
            "\n\n",
            "```\n",
            "~~~\n",
            "<!--\n",
            "-->\n",
            "---\n",
            "===\n",
            "# H\n",
            "- i\n",
            "    indent\n",
            "> q\n",
            "%% c %%",
            "[[L]]",
        ];

        let mut checked = 0usize;
        for doc in &docs {
            // Insert at every line-start (a clean break, if any, sits at or
            // above the edit; a reconvergence point, if any, sits below it).
            let mut line_starts = vec![0usize];
            for (i, b) in doc.bytes().enumerate() {
                // The byte after each `\n` is a line start (== doc.len() when the
                // doc ends in `\n`; `updated`/`from_source` both accept EOF).
                if b == b'\n' {
                    line_starts.push(i + 1);
                }
            }
            for &pos in &line_starts {
                let structure = StructureSnapshot::from_source(doc);
                for &ins in &inserts {
                    // Pure insertion (del_end == pos): the reconvergence path's
                    // primary shape, and what keystrokes are.
                    let new_source = format!("{}{}{}", &doc[..pos], ins, &doc[pos..]);
                    let incremental = structure.updated(&new_source, pos, pos, ins.len());
                    assert_eq!(
                        incremental,
                        StructureSnapshot::from_source(&new_source),
                        "insert: doc={doc:?} pos={pos} ins={ins:?}"
                    );
                    checked += 1;
                    // A deletion of one line below `pos`, if present — exercises
                    // a non-zero positive delta (tail shifts the other way).
                    let del_end = snap_up(doc, line_end_after(doc, pos));
                    if del_end > pos {
                        let new_source = format!("{}{}{}", &doc[..pos], ins, &doc[del_end..]);
                        let incremental = structure.updated(&new_source, pos, del_end, ins.len());
                        assert_eq!(
                            incremental,
                            StructureSnapshot::from_source(&new_source),
                            "replace: doc={doc:?} pos={pos}..{del_end} ins={ins:?}"
                        );
                        checked += 1;
                    }
                }
            }
        }
        assert!(checked > 200_000, "expected a full sweep, ran {checked}");
    }

    /// Byte just past the end of the line containing `pos` in `s` (the byte
    /// after the next `\n`, or `s.len()`). A line-granular delete end for the
    /// exhaustive single-edit census.
    fn line_end_after(s: &str, pos: usize) -> usize {
        s[pos..].find('\n').map_or(s.len(), |i| pos + i + 1)
    }

    proptest! {
        #![proptest_config(ProptestConfig::with_cases(500))]

        /// #404 Slice B census: maintain a `StructureSnapshot` incrementally
        /// across a SEQUENCE of edits (carrying the incremental result
        /// forward, so errors compound) and assert it stays byte-identical to
        /// a from-scratch `from_source` after every edit. This is the gate on
        /// the clean-break / suffix-reparse / splice machinery — a divergence
        /// is a structure bug that would mis-window a keystroke.
        #[test]
        fn incremental_structure_matches_from_source_over_a_sequence(
            seed in liney_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, edit_insert()), 1..10),
        ) {
            let mut source = seed;
            let mut structure = StructureSnapshot::from_source(&source);
            for (pct, del, ins) in edits {
                let pos = snap_up(&source, source.len() * pct / 100);
                let del_end = snap_up(&source, pos + del);
                let new_source = format!("{}{}{}", &source[..pos], ins, &source[del_end..]);
                let incremental = structure.updated(&new_source, pos, del_end, ins.len());
                let from_scratch = StructureSnapshot::from_source(&new_source);
                prop_assert_eq!(
                    &incremental, &from_scratch,
                    "incremental != from_source\n edit: pos={} del={}..{} ins={:?}\n old={:?}\n new={:?}",
                    pos, pos, del_end, ins, source, new_source
                );
                source = new_source;
                structure = incremental;
            }
        }

        /// The same census seeded with frontmatter — the raw structure must
        /// still match (the buffer keeps a separate body-framing snapshot;
        /// this gates the raw one through frontmatter-bearing edits).
        #[test]
        fn incremental_structure_matches_with_frontmatter(
            seed in frontmatter_prefixed_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, edit_insert()), 1..10),
        ) {
            let mut source = seed;
            let mut structure = StructureSnapshot::from_source(&source);
            for (pct, del, ins) in edits {
                let pos = snap_up(&source, source.len() * pct / 100);
                let del_end = snap_up(&source, pos + del);
                let new_source = format!("{}{}{}", &source[..pos], ins, &source[del_end..]);
                let incremental = structure.updated(&new_source, pos, del_end, ins.len());
                prop_assert_eq!(
                    &incremental, &StructureSnapshot::from_source(&new_source),
                    "incremental != from_source (fm)\n edit: pos={} del={}..{} ins={:?}\n old={:?}\n new={:?}",
                    pos, pos, del_end, ins, source, new_source
                );
                source = new_source;
                structure = incremental;
            }
        }
    }

    /// The invariant both proptests assert: `highlight_spans_in_range` for
    /// an arbitrary dirty range equals the whole-document spans within its
    /// `applied_range` (a Code-kind-aware sort makes the comparison stable
    /// across the one intentional CodeFence/Code overlap).
    fn assert_ranged_invariant(src: &str, a: usize, b: usize) -> Result<(), TestCaseError> {
        let dirty = a.min(b)..a.max(b);
        let ranged = highlight_spans_in_range(src, dirty);
        let (lo, hi) = (ranged.applied_range.start, ranged.applied_range.end);
        let mut expected: Vec<EditorSpan> = highlight_spans(src)
            .into_iter()
            .filter(|s| (s.start_byte as usize) >= lo && (s.end_byte as usize) <= hi)
            .collect();
        let mut got = ranged.spans;
        expected.sort_by_key(|s| (s.start_byte, s.end_byte, format!("{:?}", s.kind)));
        got.sort_by_key(|s| (s.start_byte, s.end_byte, format!("{:?}", s.kind)));
        prop_assert_eq!(got, expected, "applied={}..{} src={:?}", lo, hi, src);
        Ok(())
    }
}

/// #404 Slice B red-team (caveats 1–3 of the reconvergence stop). These
/// generators deliberately over-sample the three soundness corners the design
/// flags: (1) open-to-EOF blocks (`e == self.len`) hit by append-near-EOF
/// edits, (2) blocks whose pulldown end-offset lands exactly on a likely
/// reconvergence blank `P` with a col-0 line just below, and (3) edits
/// concentrated at the frontmatter/body boundary and on `---`-shaped lines.
/// Every test is the same differential: the incremental `updated` (carried
/// forward across a sequence) must stay byte-identical to a from-scratch
/// `from_source`, and the body-cache buffer path must match the stateless
/// ranged highlight end-to-end.
#[cfg(test)]
mod redteam_reconvergence {
    use super::*;
    use crate::doc_buffer::DocBufferState;
    use proptest::prelude::*;

    /// Snap `byte` up to the next char boundary of `s` (clamped to the end).
    fn snap_up(s: &str, byte: usize) -> usize {
        let mut b = byte.min(s.len());
        while b < s.len() && !s.is_char_boundary(b) {
            b += 1;
        }
        b
    }

    /// Apply a byte-range edit (`[start, del_end)` → `ins`) to a `String`.
    fn splice_str(s: &str, start: usize, del_end: usize, ins: &str) -> String {
        format!("{}{}{}", &s[..start], ins, &s[del_end..])
    }

    // ---- Caveat 1 & 2: raw `updated == from_source` over biased sequences ----

    /// Lines that build documents where an unclosed fence / HTML type-1-5 / list
    /// runs to EOF (caveat 1), and where a closed fence / indented code / list
    /// can end immediately before a blank that is a prime reconvergence `P`
    /// followed by a column-0 line (caveat 2). The mix is intentionally
    /// fence/HTML/list-heavy and blank-heavy so reconvergence points land right
    /// on block end-offsets.
    fn caveat12_line() -> impl Strategy<Value = String> {
        prop_oneof![
            // Blanks: the only reconvergence candidates — over-weighted.
            6 => Just("".to_string()),
            // Column-0 plain line: the col-0 "fresh block below P" of cond 3.
            3 => Just("col0 text".to_string()),
            3 => Just("# col0 head".to_string()),
            // Fence open/close — an odd number leaves one open to EOF.
            3 => Just("```".to_string()),
            2 => Just("```rust".to_string()),
            2 => Just("~~~".to_string()),
            // Indented code / list-content fences that flip kind under a list.
            2 => Just("    indented".to_string()),
            1 => Just("\tindented".to_string()),
            2 => Just("    ```".to_string()),
            // List markers + indented continuations: open-to-EOF lists + loose
            // lists whose dedent close can land on a blank P.
            3 => Just("- item".to_string()),
            2 => Just("1. step".to_string()),
            2 => Just("  cont".to_string()),
            // HTML type-1-5 openers (NOT blank-closed) + closers.
            2 => Just("<!--".to_string()),
            1 => Just("-->".to_string()),
            2 => Just("<script>".to_string()),
            1 => Just("</script>".to_string()),
            1 => Just("<pre>".to_string()),
            1 => Just("<style>".to_string()),
            // Setext-ish underline + thematic break.
            1 => Just("===".to_string()),
            1 => Just("- - -".to_string()),
            1 => Just("> quote".to_string()),
            1 => Just("para".to_string()),
            // CR shapes (#927). A trailing `\r` makes a CRLF pair once the
            // lines are joined with `\n`; an embedded `\r` is a LONE CR —
            // pulldown's scanners disagree about those, so the lone-CR gate
            // must divert every edit on such a document to `from_source`.
            2 => Just("\r".to_string()),          // CRLF blank line
            1 => Just("col0\r".to_string()),      // CRLF-terminated text
            1 => Just("    ind\r".to_string()),   // CRLF-terminated indent
            1 => Just("```\r".to_string()),       // CRLF-terminated fence
            2 => Just("\rcol0".to_string()),      // lone CR before col-0 text
            2 => Just("\r    ind".to_string()),   // lone CR before indent (#927 col0 trap)
            1 => Just("mid\rline".to_string()),   // lone CR mid-line
            1 => Just("<script>\r".to_string()),  // CRLF-terminated HTML opener
            1 => Just("\r<script>".to_string()),  // lone CR before HTML opener (#927)
        ]
    }

    fn caveat12_source() -> impl Strategy<Value = String> {
        proptest::collection::vec(caveat12_line(), 0..18).prop_map(|lines| {
            let mut s = lines.join("\n");
            s.push('\n');
            s
        })
    }

    /// Edits biased to land **near EOF** and to insert/close opaque blocks — the
    /// shape that makes an open-to-EOF block stop running to EOF (or start), so
    /// `e == self.len` flips across the edit (caveat 1). `pct` is weighted to
    /// the tail of the document.
    fn caveat1_edit() -> impl Strategy<Value = (usize, usize, String)> {
        let ins = prop_oneof![
            Just(String::new()),
            Just("\n".to_string()),
            Just("\n\n".to_string()),
            Just("x".to_string()),
            Just("```\n".to_string()),
            Just("~~~\n".to_string()),
            Just("-->\n".to_string()),
            Just("</script>\n".to_string()),
            Just("text\n".to_string()),
            Just("# H\n".to_string()),
            Just("\n\ncol0\n".to_string()),
            Just("- i\n".to_string()),
            Just("    indent\n".to_string()),
            // CR inserts (#927): a bare `\r` splits/creates CRLF pairs at the
            // seam; the others plant lone CRs and CRLF lines near EOF.
            Just("\r".to_string()),
            Just("\r\n".to_string()),
            Just("x\r".to_string()),
            Just("\r<script>\n".to_string()),
        ];
        // pct: 60–100, so the edit concentrates in the last ~40% (the EOF
        // region where open-to-EOF blocks live); del: 0..8 bytes.
        (60usize..=100, 0usize..8, ins)
    }

    proptest! {
        // Default keeps a normal `cargo test` fast; the red-team census runs
        // this at `PROPTEST_CASES=50000`+ (validated clean to 80k).
        #![proptest_config(ProptestConfig::with_cases(800))]

        /// Caveat 1 + 2 raw census: carry the incremental structure forward
        /// across an EOF-biased edit sequence and assert it equals from_source
        /// after every edit. Over-samples open-to-EOF blocks and end-offset-on-P
        /// reconvergence shapes the stock `liney_source`/`edit_insert` mix hits
        /// only rarely.
        #[test]
        fn caveat12_incremental_structure_matches_from_source(
            seed in caveat12_source(),
            edits in prop::collection::vec(caveat1_edit(), 1..12),
        ) {
            let mut source = seed;
            let mut structure = StructureSnapshot::from_source(&source);
            for (pct, del, ins) in edits {
                let pos = snap_up(&source, source.len() * pct / 100);
                let del_end = snap_up(&source, pos + del);
                let new_source = splice_str(&source, pos, del_end, &ins);
                let incremental = structure.updated(&new_source, pos, del_end, ins.len());
                let from_scratch = StructureSnapshot::from_source(&new_source);
                prop_assert_eq!(
                    &incremental, &from_scratch,
                    "caveat1/2: incremental != from_source\n edit: pos={} del={}..{} ins={:?}\n old={:?}\n new={:?}",
                    pos, pos, del_end, ins, source, new_source
                );
                source = new_source;
                structure = incremental;
            }
        }
    }

    /// Exhaustive caveat-2 sweep: documents where a fenced / indented / list
    /// block ends right before a blank, with a col-0 line below — so a
    /// reconvergence `P` lands exactly on a block end-offset — and an insert at
    /// every line start. The end-offset-equals-`pd` boundary (`pd == e`, kept by
    /// the `s >= pd` tail filter but not "covered" by cond 2) is the off-by-one
    /// the splice could get wrong. A divergence here is a CRITICAL splice bug.
    #[test]
    fn caveat2_block_end_on_reconvergence_blank_exhaustive() {
        // Shapes deliberately ending a block one line above a blank + col-0
        // line: a closed fence, indented code, a list, an HTML block — each
        // immediately followed by `\n\n<col0>` so the post-edit reconvergence
        // blank coincides with the block's end-offset.
        let shapes = [
            "p\n\n```\ncode\n```\n\ncol0\n",
            "p\n\n```\ncode\n```\ncol0\n",
            "p\n\n    indented\n\ncol0\n",
            "p\n\n    indented\ncol0\n",
            "p\n\n- a\n- b\n\ncol0\n",
            "p\n\n- a\n\n  cont\n\ncol0\n",
            "p\n\n<!--\nhtml\n-->\n\ncol0\n",
            "p\n\n<div>\nhtml\n</div>\n\ncol0\n",
            "p\n\n> quote\n> more\n\ncol0\n",
            "head\n===\n\n```\nc\n```\n\ncol0\n",
            // Two consecutive blocks each ending before a blank — P can land on
            // either end-offset depending on the edit.
            "a\n\n```\nx\n```\n\nb\n\n```\ny\n```\n\nc\n",
            // Open-to-EOF block right after a clean break (caveat 1 ∩ 2).
            "p\n\n```\nopen to eof\n",
            "p\n\n- a\n  open list to eof\n",
            "p\n\n<!--\nopen html to eof\n",
        ];
        let inserts = [
            "",
            "x",
            "\n",
            "\n\n",
            "```\n",
            "~~~\n",
            "-->\n",
            "# H\n",
            "- i\n",
            "    indent\n",
            "\n\ncol0\n",
            "text",
            "\ncol0\n",
        ];
        let mut checked = 0usize;
        for doc in shapes {
            let mut line_starts = vec![0usize];
            for (i, b) in doc.bytes().enumerate() {
                if b == b'\n' {
                    line_starts.push(i + 1);
                }
            }
            for &pos in &line_starts {
                let structure = StructureSnapshot::from_source(doc);
                for &ins in &inserts {
                    // Pure insert.
                    let new_source = splice_str(doc, pos, pos, ins);
                    assert_eq!(
                        structure.updated(&new_source, pos, pos, ins.len()),
                        StructureSnapshot::from_source(&new_source),
                        "caveat2 insert: doc={doc:?} pos={pos} ins={ins:?}"
                    );
                    checked += 1;
                    // Replace one line below pos (positive delta, tail shifts).
                    let del_end = snap_up(
                        doc,
                        doc[pos..].find('\n').map_or(doc.len(), |i| pos + i + 1),
                    );
                    if del_end > pos {
                        let new_source = splice_str(doc, pos, del_end, ins);
                        assert_eq!(
                            structure.updated(&new_source, pos, del_end, ins.len()),
                            StructureSnapshot::from_source(&new_source),
                            "caveat2 replace: doc={doc:?} pos={pos}..{del_end} ins={ins:?}"
                        );
                        checked += 1;
                    }
                }
            }
        }
        assert!(checked > 2_000, "expected a full sweep, ran {checked}");
    }

    // ---- Caveat 3: frontmatter boundary + `---` body lines ----

    /// A frontmatter-seeded source whose body is `caveat12`-rich. Edits will be
    /// aimed at `fm_end` (the first body byte) and at `---`-shaped lines. Each
    /// delimiter's EOL is drawn independently from `\n` / `\r\n` / lone `\r`
    /// (#927): the shrunken #927 seed was exactly an LF-opened, CRLF-closed
    /// frontmatter (`"---\n\n---\r\n\n"`), and an edit that splits the closing
    /// pair strands a lone CR at the frontmatter/body boundary.
    fn fm_seeded_source() -> impl Strategy<Value = String> {
        let fm_line = prop_oneof![
            Just("title: x".to_string()),
            Just("tags: [a, b]".to_string()),
            Just("~~~".to_string()),
            Just("```".to_string()),
            Just("".to_string()),
        ];
        let eol = || {
            prop_oneof![
                4 => Just("\n".to_string()),
                1 => Just("\r\n".to_string()),
                1 => Just("\r".to_string()),
            ]
        };
        (
            proptest::collection::vec(fm_line, 0..4),
            caveat12_source(),
            eol(),
            eol(),
            eol(),
        )
            .prop_map(|(fm, body, e1, e2, e3)| format!("---{e1}{}{e2}---{e3}{body}", fm.join("\n")))
    }

    /// Edits that concentrate on the frontmatter/body boundary and `---`-shaped
    /// content: inserting/deleting a `---` line, typing at the boundary, turning
    /// a body line into a closing delimiter. `anchor` selects which interesting
    /// offset to edit at; `ins` biases to `---` and blank shapes.
    fn caveat3_edit() -> impl Strategy<Value = (usize, String, String)> {
        // anchor kind: 0=fm_end (first body byte), 1=just before fm_end (inside
        // the closing ---), 2=byte 0, 3=a "---"/"~~~"/"```" occurrence, 4=EOF.
        let anchor = 0usize..5;
        let del = prop_oneof![
            Just(String::new()),
            Just("---".to_string()),
            Just("-".to_string()),
            Just("\n".to_string()),
            // Deleting one half of a `\r\n` pair strands the other (#927).
            Just("\r".to_string()),
            Just("\r\n".to_string()),
        ];
        let ins = prop_oneof![
            Just(String::new()),
            Just("-".to_string()),
            Just("---".to_string()),
            Just("---\n".to_string()),
            Just("\n---\n".to_string()),
            Just("x".to_string()),
            Just("\n".to_string()),
            Just("title: y\n".to_string()),
            Just("```\n".to_string()),
            Just("text\n".to_string()),
            // CR shapes at the boundary (#927): a CRLF-closed delimiter, a
            // bare CR (splits an existing CRLF or strands a lone one), and a
            // CRLF that re-pairs a stranded CR.
            Just("---\r\n".to_string()),
            Just("\r".to_string()),
            Just("\r\n".to_string()),
        ];
        (anchor, del, ins)
    }

    /// Resolve a `caveat3_edit` anchor to a concrete byte `(start, del_end)` on
    /// `source`, snapped to char boundaries.
    fn resolve_caveat3(
        source: &str,
        anchor: usize,
        del: &str,
        ins_len_hint: usize,
    ) -> (usize, usize) {
        let _ = ins_len_hint;
        let fm_end = source.len() - crate::frontmatter::body_after_frontmatter(source).len();
        let start = match anchor {
            0 => fm_end,
            1 => fm_end.saturating_sub(4).min(source.len()), // inside closing `---\n`
            2 => 0,
            3 => source
                .find("---")
                .or_else(|| source.find("~~~"))
                .or_else(|| source.find("```"))
                .unwrap_or(0),
            _ => source.len(),
        };
        let start = snap_up(source, start);
        // Delete `del.len()` bytes if the slice there matches `del` (so we delete
        // a real `---`/`-`/`\n` when present), else a pure insert.
        let want = del.len();
        let del_end =
            if want > 0 && start + want <= source.len() && &source[start..start + want] == del {
                start + want
            } else {
                start
            };
        (start, snap_up(source, del_end))
    }

    proptest! {
        // Default keeps a normal `cargo test` fast; crank via `PROPTEST_CASES`.
        #![proptest_config(ProptestConfig::with_cases(800))]

        /// Caveat 3 raw census: frontmatter-seeded, edits aimed at the boundary
        /// and `---` lines, carried forward. The RAW `updated` must still equal
        /// from_source (the raw snapshot doesn't strip frontmatter, but the
        /// reconvergence stop must survive edits that move `fm_end` / reshape
        /// `---` delimiters).
        #[test]
        fn caveat3_raw_incremental_matches_from_source(
            seed in fm_seeded_source(),
            edits in prop::collection::vec(caveat3_edit(), 1..10),
        ) {
            let mut source = seed;
            let mut structure = StructureSnapshot::from_source(&source);
            for (anchor, del, ins) in edits {
                let (pos, del_end) = resolve_caveat3(&source, anchor, &del, ins.len());
                let new_source = splice_str(&source, pos, del_end, &ins);
                let incremental = structure.updated(&new_source, pos, del_end, ins.len());
                prop_assert_eq!(
                    &incremental, &StructureSnapshot::from_source(&new_source),
                    "caveat3 raw: incremental != from_source\n edit: pos={} del={}..{} ins={:?}\n old={:?}\n new={:?}",
                    pos, pos, del_end, ins, source, new_source
                );
                source = new_source;
                structure = incremental;
            }
        }
    }

    /// #927 regression: the incremental structure reparse must not diverge
    /// from `from_source` on CR-bearing input. pulldown-cmark treats a lone
    /// `\r` as a line ending (`scan_eol`: `\n` / `\r` / `\r\n`), so an edit
    /// that strands a `\r` (here: inserting `<script>` between a `\r` and its
    /// `\n`) creates line boundaries the `\n`-only line helpers can't see —
    /// the reconvergence walk then reasons about the wrong lines and the
    /// splice drops (or keeps) tail blocks it shouldn't. Exact shrunken seed +
    /// edit sequence from the first Windows differential run (Milestone W rule
    /// 0, #714), replayed with the buffer-census edit semantics
    /// (percent-anchored position, `\n`-appended insert).
    #[test]
    fn cr_bearing_incremental_structure_matches_from_source_issue_927() {
        let seed = "---\n\n---\r\n\n";
        let edits: &[(usize, usize, &str)] = &[
            (37, 0, "    ```"),
            (69, 3, ""),
            (18, 0, "```"),
            (91, 0, "<script>"),
            (30, 4, "    indented"),
            (0, 0, ""),
        ];
        let mut source = seed.to_string();
        let mut structure = StructureSnapshot::from_source(&source);
        for &(pct, del, ins) in edits {
            let ins = format!("{ins}\n");
            let pos = snap_up(&source, source.len() * pct / 100);
            let del_end = snap_up(&source, pos + del);
            let new_source = splice_str(&source, pos, del_end, &ins);
            let incremental = structure.updated(&new_source, pos, del_end, ins.len());
            assert_eq!(
                incremental,
                StructureSnapshot::from_source(&new_source),
                "#927: incremental != from_source\n edit: pos={pos} del={pos}..{del_end} \
                 ins={ins:?}\n old={source:?}\n new={new_source:?}"
            );
            source = new_source;
            structure = incremental;
        }
    }

    // ---- Buffer-level end-to-end census (raw + body cache, through FFI shape) ----

    /// Convert a byte offset on `source` to a UTF-16 code-unit offset (the
    /// coordinate `DocBufferState::apply_edit`/`highlight_in_range` take).
    fn byte_to_utf16(source: &str, byte: usize) -> usize {
        source[..byte].encode_utf16().count()
    }

    /// Drive `DocBufferState::apply_edit` (which maintains BOTH the raw and the
    /// frontmatter-body structure incrementally) over a sequence, then assert
    /// its `highlight_in_range` for a dirty range equals the **stateless**
    /// `highlight_spans_in_range` on the same final text + byte range. This is
    /// the end-to-end check the design rests on: the cached snapshots must yield
    /// identical ranged output to a fresh whole-document parse — through the
    /// Task-B body cache and the CRITICAL #2 body-framing decision that consumes
    /// it. The `apply_edit` `debug_assert!` independently guards each step's
    /// structure against from_source.
    fn assert_buffer_matches_stateless(
        seed: &str,
        edits: &[(usize, usize, String)], // (start_byte_pct, del_bytes, ins) on the live text
        probes: &[usize],                 // dirty-range byte percents to check
    ) -> Result<(), TestCaseError> {
        let mut text = seed.to_string();
        let mut buf = DocBufferState::new(seed);
        for (pct, del, ins) in edits {
            let start = snap_up(&text, text.len() * pct / 100);
            let del_end = snap_up(&text, start + del);
            // Feed the buffer in UTF-16 (its FFI contract); apply the same edit
            // to the reference text in bytes.
            let start_u16 = byte_to_utf16(&text, start);
            let old_len_u16 = byte_to_utf16(&text, del_end) - start_u16;
            let new_text = splice_str(&text, start, del_end, ins);
            buf.apply_edit(start_u16, old_len_u16, ins);
            text = new_text;
            prop_assert_eq!(buf.byte_to_utf16(text.len()), text.encode_utf16().count());

            // After every edit, sweep dirty ranges and compare the cached buffer
            // path to the stateless one on the identical (text, dirty bytes).
            for &p in probes {
                let d = snap_up(&text, text.len() * p / 100);
                let d_u16 = byte_to_utf16(&text, d);
                let cached = buf.highlight_in_range(d_u16, d_u16);
                let stateless = highlight_spans_in_range(&text, d..d);
                prop_assert_eq!(
                    &cached,
                    &stateless,
                    "buffer cached != stateless ranged\n at byte {} (u16 {})\n text={:?}",
                    d,
                    d_u16,
                    text
                );
            }
        }
        Ok(())
    }

    proptest! {
        // Heavier per case (full buffer + stateless ranged highlight each step);
        // default modest, crank via `PROPTEST_CASES` for the census.
        #![proptest_config(ProptestConfig::with_cases(400))]

        /// End-to-end buffer census on plain (no-frontmatter) bodies rich in
        /// caveat-1/2 shapes.
        #[test]
        fn buffer_matches_stateless_plain(
            seed in caveat12_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, caveat12_line()), 1..8),
        ) {
            let edits: Vec<(usize, usize, String)> =
                edits.into_iter().map(|(p, d, mut s)| { s.push('\n'); (p, d, s) }).collect();
            assert_buffer_matches_stateless(&seed, &edits, &[0, 30, 60, 100])?;
        }

        /// End-to-end buffer census on frontmatter-seeded docs — this is the one
        /// that exercises the Task-B body cache and its `start_byte >= old_fm_end
        /// && new_fm_end == old_fm_end` stability guard (caveat 3) against the
        /// stateless `from_source(body)` framing. Edits at varied offsets,
        /// including the boundary, are produced by the percent anchor.
        #[test]
        fn buffer_matches_stateless_frontmatter(
            seed in fm_seeded_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, caveat12_line()), 1..8),
        ) {
            let edits: Vec<(usize, usize, String)> =
                edits.into_iter().map(|(p, d, mut s)| { s.push('\n'); (p, d, s) }).collect();
            assert_buffer_matches_stateless(&seed, &edits, &[0, 30, 60, 100])?;
        }
    }

    // ---- #407: `%%`-comment-heavy census (window-inside-comment + index) ----

    /// Lines rich in `%%` comment shapes — including multi-line comments whose
    /// `%%` delimiters sit on their own lines *spanning blank lines*, so the
    /// highlight window can open strictly INSIDE a comment whose delimiters are
    /// outside it (the residual whole-doc comment search that #407 Part 3
    /// replaced with the incremental index). Mixed with prose / fences / blanks
    /// so some windows land inside a comment and some outside.
    fn comment_heavy_line() -> impl Strategy<Value = String> {
        prop_oneof![
            4 => Just("".to_string()),
            3 => Just("%%".to_string()),                 // lone delimiter (own line)
            2 => Just("%% inline comment %%".to_string()),
            2 => Just("%% open".to_string()),            // opener, body on next lines
            2 => Just("close %%".to_string()),           // closer
            2 => Just("comment body line".to_string()),  // interior of a multiline comment
            1 => Just("a %% mid %% b".to_string()),
            1 => Just("trailing %%".to_string()),
            1 => Just("%% leading".to_string()),
            2 => Just("prose with [[L]] and #tag".to_string()),
            2 => Just("plain prose paragraph".to_string()),
            1 => Just("# heading".to_string()),
            1 => Just("```".to_string()),
            1 => Just("```rust".to_string()),
            1 => Just("> quote %% q %%".to_string()),
            // #2313: what begins first wins, between a comment and these.
            2 => Just("`%%` [[L]] #tag `%%`".to_string()),
            1 => Just("%% a ` %% [[L]] ` #tag".to_string()),
            1 => Just("$a %% b$ #tag".to_string()),
            1 => Just("%% $a %% b$ [@k]".to_string()),
            1 => Just("a ` b".to_string()),
            1 => Just("$$".to_string()),
            1 => Just("[x](#no) [[#no]] <b id=\"#no\"> #tag".to_string()),
        ]
    }

    /// A `%%`-comment-heavy document. The multi-line shapes (a `%% open` /
    /// `comment body line` / blank / `close %%` run) put real terminated
    /// comments across blank lines, where the window-extension stops.
    fn comment_heavy_source() -> impl Strategy<Value = String> {
        proptest::collection::vec(comment_heavy_line(), 0..18).prop_map(|lines| {
            let mut s = lines.join("\n");
            s.push('\n');
            s
        })
    }

    /// Comment-mutating edit text: `%`, `%%`, whole inline comments, a `%%` on a
    /// fresh line, and plain text — the inserts that flip a `%%` token in/out of
    /// existence or grow/shrink a comment body (so the index's re-scan-vs-shift
    /// decision is exercised in both directions).
    fn comment_edit_ins() -> impl Strategy<Value = String> {
        prop_oneof![
            Just(String::new()),
            Just("%".to_string()),
            Just("%%".to_string()),
            Just("%% c %%".to_string()),
            Just("`".to_string()),
            Just("$".to_string()),
            Just("$$".to_string()),
            Just("`%%`".to_string()),
            Just("#t".to_string()),
            Just("\n%%\n".to_string()),
            Just("%%\n\nbody\n\n%%".to_string()),
            Just("x".to_string()),
            Just("\n".to_string()),
            Just("text\n".to_string()),
            Just("[[L]]".to_string()),
        ]
    }

    proptest! {
        // Heavier per case; default modest, crank via `PROPTEST_CASES`.
        #![proptest_config(ProptestConfig::with_cases(400))]

        /// #407 end-to-end census on `%%`-comment-heavy docs with comment-biased
        /// edits: the buffer's window-native `highlight_in_range` (which decides
        /// the window-inside-comment fallback from the INCREMENTAL comment index)
        /// must stay byte-identical to the stateless oracle (which re-scans the
        /// whole source for comments) after every edit. This is the gate on the
        /// comment-index half of the window-native refactor.
        #[test]
        fn buffer_matches_stateless_comments(
            seed in comment_heavy_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, comment_edit_ins()), 1..8),
        ) {
            let edits: Vec<(usize, usize, String)> =
                edits.into_iter().collect();
            assert_buffer_matches_stateless(&seed, &edits, &[0, 20, 40, 60, 80, 100])?;
        }

        /// #407 dedicated comment-index census: maintain a `CommentIndex`
        /// incrementally across a SEQUENCE of comment-mutating edits (carrying it
        /// forward, so a shift/re-scan error compounds) and assert it stays
        /// byte-identical to a from-scratch `scan_comment_candidates` after every
        /// edit. Independent of the buffer's debug-assert (this is a release-mode
        /// hard gate), and it directly hammers the halo rule: typing and deleting
        /// `%` / `%%` at and around comment delimiters.
        #[test]
        fn comment_index_matches_scan_over_a_sequence(
            seed in comment_heavy_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, comment_edit_ins()), 1..12),
        ) {
            let mut source = seed;
            let mut index = CommentIndex::from_source(&source);
            for (pct, del, ins) in edits {
                let start = snap_up(&source, source.len() * pct / 100);
                let del_end = snap_up(&source, start + del);
                let deleted = source[start..del_end].to_string();
                let new_source = splice_str(&source, start, del_end, &ins);
                index.apply_edit(&new_source, start, &deleted, &ins);
                prop_assert_eq!(
                    &index,
                    &CommentIndex::from_source(&new_source),
                    "comment index != scan\n edit: pos={}..{} ins={:?}\n old={:?}\n new={:?}",
                    start, del_end, ins, source, new_source
                );
                source = new_source;
            }
        }
    }

    /// #407 exhaustive comment-index sweep: small `%%`-shaped docs, insert/delete
    /// every comment-mutating token at every line start, asserting the
    /// incremental `CommentIndex::apply_edit` equals a from-scratch scan. Nails
    /// the halo-rule corners the proptest samples: a `%` typed directly before a
    /// `%`, deleting one `%` of a `%%`, splitting/joining delimiters across the
    /// edit seam.
    #[test]
    fn comment_index_exhaustive_halo_sweep() {
        let docs = [
            "%% a %%\n",
            "%%\n\nbody\n\n%%\n",
            "x %% a %% y %% b %%\n",
            "%% open\nbody\nclose %%\ntail\n",
            "a %%b%% c\n",
            "%%%%\n", // empty comment
            "%%%\n",  // odd run of percents
            "no comments here\n",
            "trailing %%\n", // unterminated
            "%% one %%\n%% two %%\n",
            "pre %\n% post\n", // split `%%` across a line break
        ];
        // Tokens whose insertion/deletion flips comment structure.
        let toks = ["", "%", "%%", "%% c %%", "x", "\n", "%\n", "\n%"];
        let mut checked = 0usize;
        for doc in docs {
            let mut starts = vec![0usize];
            for (i, b) in doc.bytes().enumerate() {
                if b == b'\n' {
                    starts.push(i + 1);
                }
            }
            // Also probe every byte offset (not just line starts) so a `%` lands
            // immediately adjacent to an existing `%`.
            let offsets: Vec<usize> = (0..=doc.len())
                .filter(|&o| doc.is_char_boundary(o))
                .collect();
            for &pos in &offsets {
                let index = CommentIndex::from_source(doc);
                for &ins in &toks {
                    // Pure insert.
                    let new_source = splice_str(doc, pos, pos, ins);
                    let mut got = index.clone();
                    got.apply_edit(&new_source, pos, "", ins);
                    assert_eq!(
                        got,
                        CommentIndex::from_source(&new_source),
                        "comment insert: doc={doc:?} pos={pos} ins={ins:?}"
                    );
                    checked += 1;
                    // Delete 1..=2 bytes at pos (snapped), then insert.
                    for dlen in 1..=2usize {
                        let del_end = snap_up(doc, (pos + dlen).min(doc.len()));
                        if del_end > pos {
                            let deleted = &doc[pos..del_end];
                            let new_source = splice_str(doc, pos, del_end, ins);
                            let mut got = index.clone();
                            got.apply_edit(&new_source, pos, deleted, ins);
                            assert_eq!(
                                got,
                                CommentIndex::from_source(&new_source),
                                "comment replace: doc={doc:?} pos={pos}..{del_end} ins={ins:?}"
                            );
                            checked += 1;
                        }
                    }
                }
            }
            let _ = &starts;
        }
        assert!(checked > 2_000, "expected a full sweep, ran {checked}");
    }

    /// Assert `updated` matches `from_source` for one concrete edit, with a
    /// readable panic. The shared driver for the hand-built attack cases below.
    fn check_edit(old: &str, start: usize, del_end: usize, ins: &str) {
        let new_source = splice_str(old, start, del_end, ins);
        let structure = StructureSnapshot::from_source(old);
        let incremental = structure.updated(&new_source, start, del_end, ins.len());
        let from_scratch = StructureSnapshot::from_source(&new_source);
        assert_eq!(
            incremental, from_scratch,
            "updated != from_source\n old={old:?}\n edit: [{start}..{del_end}) += {ins:?}\n new={new_source:?}"
        );
    }

    /// Caveat 1, hand-built: an unclosed fence runs to OLD EOF; an append below
    /// it closes the fence and adds a fresh col-0 block past a blank — the exact
    /// "open-to-EOF block, then reconverge past it" shape. The OLD `e ==
    /// self.len` cover rule must not let reconvergence reuse a stale tail.
    #[test]
    fn caveat1_unclosed_fence_to_eof_then_append_past_it() {
        // `\n` is the seam between the existing open fence and the appended
        // close+blank+col0. Insert at EOF.
        let old = "intro\n\n```\nstill open\n";
        check_edit(old, old.len(), old.len(), "more code\n```\n\ncol0 tail\n");
        // Same, but the append re-opens a *new* fence to EOF after closing the
        // first — two opaque blocks, the second open-to-new-EOF.
        check_edit(old, old.len(), old.len(), "x\n```\n\n```\nreopened\n");
        // Unclosed HTML type-1 (comment) to EOF, then close + col0.
        let html = "p\n\n<!--\nopen comment\n";
        check_edit(html, html.len(), html.len(), "more\n-->\n\ncol0\n");
        // Unclosed <script> (type-1) to EOF, then close + col0.
        let script = "p\n\n<script>\nopen\n";
        check_edit(script, script.len(), script.len(), "x\n</script>\n\ncol0\n");
        // Open list to EOF, append a dedented col-0 block past a blank.
        let list = "p\n\n- a\n  cont\n";
        check_edit(list, list.len(), list.len(), "  more\n\ncol0\n");
    }

    /// Caveat 1, mid-document: an open-to-EOF fence exists, and the edit is
    /// *above* it (so the tail including the open fence shifts). `e ==
    /// self.len` on the OLD side still refers to OLD EOF; the splice shifts it
    /// by delta. Reconvergence must not fire into the open fence.
    #[test]
    fn caveat1_edit_above_an_open_to_eof_block() {
        let old = "one\n\ntwo\n\n```\nopen to eof\n";
        // Insert a fresh paragraph high up; the open fence shifts down.
        check_edit(old, 0, 0, "zero\n\n");
        // Insert a blank line inside the first paragraph region.
        check_edit(old, 4, 4, "inserted\n\n");
        // Delete the blank between para one and two (merges them), open fence
        // still to EOF, shifted.
        check_edit(old, 3, 5, "");
    }

    /// Caveat 2, hand-built: a closed fence / indented block / list ends exactly
    /// where a reconvergence blank P would sit (`pd == e`), with a col-0 line
    /// below. Cond 2 treats `pd == e` (closed, `e != len`) as NOT covering, so
    /// reconvergence fires right at the block end — the off-by-one boundary.
    #[test]
    fn caveat2_block_end_exactly_on_reconvergence_blank() {
        // Closed fence, blank, col0 — insert at the very top so the whole tail
        // shifts and P must re-land on the (shifted) fence end.
        check_edit("a\n\n```\nc\n```\n\ncol0\n", 0, 0, "PRE\n\n");
        // Indented code ending right before blank+col0.
        check_edit("a\n\n    indented\n\ncol0\n", 0, 0, "PRE\n\n");
        // A list ending right before blank+col0.
        check_edit("a\n\n- x\n- y\n\ncol0\n", 0, 0, "PRE\n\n");
        // HTML block ending right before blank+col0.
        check_edit("a\n\n<!--\nh\n-->\n\ncol0\n", 0, 0, "PRE\n\n");
        // Insert *inside* the first paragraph (the edit region is the block just
        // above the fence), so reconvergence must fire at the fence-end blank.
        check_edit("aaaa\n\n```\nc\n```\n\ncol0\n", 2, 2, "X");
        // Delete spanning into the blank just after a closed fence (del_end on
        // the blank line) — stresses pd at the block-end boundary under deletion.
        check_edit("top\n\n```\nc\n```\n\ncol0 tail\n", 0, 5, "");
    }

    /// Caveat 2, deletion that lands `pd` one byte off a block end. A deletion
    /// makes delta negative, so `pd = P - delta > P`; the tail-reuse boundary
    /// is the most error-prone direction. Sweep small deletions around a closed
    /// fence followed by a blank + col0.
    #[test]
    fn caveat2_deletion_pd_around_block_end() {
        let base = "head\n\n```\ncode\n```\n\ncol0 body here\n";
        // Delete 1..=6 bytes at several offsets inside the leading paragraph,
        // so the fence + its trailing blank shift left by the deletion size and
        // a reconvergence P must re-land exactly on the shifted fence end.
        for start in [0usize, 2, 4] {
            for len in 1..=4usize {
                let del_end = (start + len).min(base.len());
                check_edit(base, start, del_end, "");
                check_edit(base, start, del_end, "z");
            }
        }
    }

    /// Caveat 3, hand-built: edits exactly at the frontmatter/body boundary and
    /// on `---` lines. The RAW snapshot doesn't strip frontmatter, but `updated`
    /// must survive a `---` reshape and a boundary insert. (The body-cache path
    /// is exercised by the buffer tests; this nails the raw `updated`.)
    #[test]
    fn caveat3_frontmatter_boundary_and_dashes() {
        let doc = "---\ntitle: x\n---\n\nbody para\n\nmore\n";
        let fm_end = doc.len() - crate::frontmatter::body_after_frontmatter(doc).len();
        // Insert at the first body byte.
        check_edit(doc, fm_end, fm_end, "new first body\n\n");
        // Insert just before the closing `---` (inside frontmatter region).
        check_edit(doc, fm_end - 4, fm_end - 4, "extra: y\n");
        // Turn the opening `---` into `----` (no longer a delimiter) — fm_end
        // collapses; the raw structure must re-derive correctly.
        check_edit(doc, 3, 3, "-");
        // Insert a `---`-shaped line in the body (a thematic break / setext-ish).
        let body_para = doc.find("body para").unwrap();
        check_edit(doc, body_para, body_para, "---\n\n");
        // Delete the blank between the closing `---` and the body (lazy-merge
        // risk at the boundary).
        let blank = doc.find("---\n\n").unwrap() + 3; // the `\n` after closing ---
        check_edit(doc, blank, blank + 1, "");
        // A body that itself becomes frontmatter-shaped: doc with no fm, insert
        // `---\n...\n---\n` at the very top (creates frontmatter at byte 0).
        let nofm = "hello\n\nworld\n";
        check_edit(nofm, 0, 0, "---\nt: 1\n---\n");
    }

    /// Large-tail attack: the chunk starts at `(edit_new_end - r) + 8192` bytes,
    /// so EVERY small-doc test reaches EOF in the first iteration and the chunk
    /// is never truncated. This builds docs with a >8 KiB tail past the edit so
    /// the chunk is genuinely truncated and must regrow — and plants
    /// reconvergence-relevant structure (open fences, setext underlines, blanks)
    /// straddling the ~8 KiB truncation boundary, where a truncated `chunk_struct`
    /// could misclassify a break as clean. Asserts `updated == from_source`.
    #[test]
    fn large_tail_truncated_chunk_regrowth() {
        // A filler line and a paragraph+setext shape, repeated to exceed the
        // 8 KiB first-chunk size many times over. We vary the gap so the
        // truncation boundary lands at different points relative to a fence /
        // setext / blank. With a >8 KiB tail past the edit, the chunk starts
        // truncated and the doubling loop in `updated` must regrow it before a
        // far reconvergence point is reachable — the path every small-doc test
        // skips (verified during red-team: ~4 regrowth iterations per doc).
        let para_setext = "paragraph line that is reasonably long to eat bytes\n===\n\n";
        let open_fence_run = "```\nfence body line one that is also fairly long indeed\n```\n\n";
        for filler_kind in 0..3u8 {
            let unit = match filler_kind {
                0 => para_setext,
                1 => open_fence_run,
                // Alternating, to mix setext + fence across the boundary.
                _ => "x [[Link]] and `code` and a #tag here, prose prose\n\n",
            };
            // Build a tail well over 8 KiB (so 2–3 chunk doublings happen).
            let mut tail = String::new();
            while tail.len() < 20_000 {
                tail.push_str(unit);
            }
            // Put a real reconvergence target (blank + col0) at the very end,
            // and an open-to-EOF fence just before it in one variant.
            tail.push_str("\nFINAL col0 block\n");

            for head in ["head\n\n", "a\n\n```\nclosed\n```\n\n"] {
                let old = format!("{head}{tail}");
                // Edit near the TOP (so the whole 20 KB tail shifts and the
                // chunk must cover/ regrow toward a far reconvergence point).
                check_edit(&old, 0, 0, "PREPENDED PARAGRAPH\n\n");
                check_edit(&old, head.len(), head.len(), "inserted near head\n\n");
                // An edit that itself opens a fence to (near) EOF mid-tail.
                let mid = head.len() + 5_000;
                let mid = snap_up(&old, mid);
                check_edit(&old, mid, mid, "```\nnewly opened fence\n");
                // A deletion near the top (negative delta, big tail shift).
                check_edit(&old, head.len(), head.len() + 10, "");
            }
        }
    }

    /// Caveat 3 correctness: drive a frontmatter buffer through a sequence of
    /// BODY edits (each strictly past the frontmatter, so `apply_edit` takes the
    /// incremental body-cache branch with frontmatter present) and assert
    /// `highlight_in_range` stays equal to the stateless path throughout. The
    /// `apply_edit` `debug_assert!` independently cross-checks `body_updated ==
    /// from_source(new_body)` on every step — so in a debug build this is also a
    /// hard body-cache structure check.
    #[test]
    fn caveat3_body_cache_incremental_branch_exercised() {
        use crate::doc_buffer::DocBufferState;
        let mut text =
            "---\ntitle: T\ntags: [a]\n---\n\n# Head\n\nProse [[L]] and `c`.\n\n```\nfn x(){}\n```\n\n> q [@k]\n\ntail prose here\n"
                .to_string();
        let mut buf = DocBufferState::new(&text);
        // Body-only edits at named anchors (all strictly past the frontmatter).
        let steps: &[(&str, usize, &str)] = &[
            ("tail prose", 0, "X "),                    // insert before a word
            ("# Head", 6, "\n\nnew para after head\n"), // insert a block
            ("Prose", 0, "the "),                       // before a wikilink
            ("```\nfn", 3, "rust"),                     // add a fence language
        ];
        for &(needle, off, ins) in steps {
            let at = text.find(needle).expect("anchor") + off;
            let start_u16 = text[..at].encode_utf16().count();
            buf.apply_edit(start_u16, 0, ins);
            text = format!("{}{}{}", &text[..at], ins, &text[at..]);
            assert_eq!(buf.byte_to_utf16(text.len()), text.encode_utf16().count());
            // Sweep dirty ranges; cached buffer must equal stateless.
            for frac in [0usize, 25, 50, 75, 100] {
                let d = snap_up(&text, text.len() * frac / 100);
                let d_u16 = text[..d].encode_utf16().count();
                assert_eq!(
                    buf.highlight_in_range(d_u16, d_u16),
                    highlight_spans_in_range(&text, d..d),
                    "caveat3 body-cache: cached != stateless at byte {d}\n text={text:?}"
                );
            }
        }
    }

    /// Nested-container straddle: deeply nested lists / block quotes produce
    /// `containers` entries (List, Item, BlockQuote — parent-before-child in
    /// document order) whose ranges nest. The splice keeps prefix (`s < r`), mid
    /// (`s < p`), tail (`s >= pd`) container entries; a clean break `r`/`P` must
    /// never fall *between* a parent container and its child such that the
    /// incremental `containers` Vec differs from a fresh parse. Stress nested
    /// containers with edits at every line start. `from_source` equality (which
    /// compares the full `containers` Vec) is the arbiter.
    #[test]
    fn nested_container_straddle_exhaustive() {
        let shapes = [
            // Nested bullet lists (loose, with inter-item blanks where P lands).
            "- a\n  - b\n    - c\n\ntail\n",
            "- a\n\n  - b\n\n    - c\n\ncol0\n",
            // Block quote nesting a list nesting a fence.
            "> - x\n>   ```\n>   code\n>   ```\n\nafter\n",
            "> > deep\n> > quote\n\ncol0\n",
            // Ordered list with indented continuation paragraphs.
            "1. one\n\n   cont\n\n2. two\n\n   cont2\n\ndone\n",
            // List item containing a blank-separated sub-paragraph then a col0.
            "- item\n\n  para in item\n\ntop level\n",
            // Quote then list then quote — multiple containers across blanks.
            "> q1\n\n- l1\n\n> q2\n\nend\n",
            // A list that runs to EOF (open container, e == len) with nesting.
            "- a\n  - b\n    deep to eof\n",
        ];
        let inserts = [
            "",
            "x",
            "\n\n",
            "  - nested\n",
            "> q\n",
            "```\n",
            "\n\ncol0\n",
            "    indent\n",
            "- i\n",
            "text\n",
        ];
        let mut checked = 0usize;
        for doc in shapes {
            let mut line_starts = vec![0usize];
            for (i, b) in doc.bytes().enumerate() {
                if b == b'\n' {
                    line_starts.push(i + 1);
                }
            }
            for &pos in &line_starts {
                let structure = StructureSnapshot::from_source(doc);
                for &ins in &inserts {
                    let new_source = splice_str(doc, pos, pos, ins);
                    assert_eq!(
                        structure.updated(&new_source, pos, pos, ins.len()),
                        StructureSnapshot::from_source(&new_source),
                        "nested insert: doc={doc:?} pos={pos} ins={ins:?}"
                    );
                    checked += 1;
                    let del_end = snap_up(
                        doc,
                        doc[pos..].find('\n').map_or(doc.len(), |i| pos + i + 1),
                    );
                    if del_end > pos {
                        let new_source = splice_str(doc, pos, del_end, ins);
                        assert_eq!(
                            structure.updated(&new_source, pos, del_end, ins.len()),
                            StructureSnapshot::from_source(&new_source),
                            "nested replace: doc={doc:?} pos={pos}..{del_end} ins={ins:?}"
                        );
                        checked += 1;
                    }
                }
            }
        }
        assert!(checked >= 800, "expected a full sweep, ran {checked}");
    }

    // ======================================================================
    // #407 adversarial red-team (caveats 1–3): kept. These bias harder than
    // the shipping generators toward the three self-flagged corners — the
    // CommentIndex halo rule (incl. CRLF / multibyte near `%`, long `%` runs,
    // body-straddle shifts, deletion-joins across a gap), the window-native
    // fallback identity at a mid-line / CRLF / EOF `fm_end`, and `rope_fm_end`
    // grow/clamp. A `buffer_matches_stateless` / comment-index divergence here
    // is CRITICAL.
    // ======================================================================

    use crate::text_buffer::TextBuffer;

    /// `rope_fm_end` is `pub(super)`? No — it's a private fn in `doc_buffer`.
    /// Re-derive the oracle boundary here so the frontmatter proptests can pin
    /// the buffer end-to-end without reaching into `doc_buffer` internals.
    fn oracle_fm_end(s: &str) -> usize {
        s.len() - crate::frontmatter::body_after_frontmatter(s).len()
    }

    /// A `%`-dense line generator: lone `%`, `%%`, `%%%`, `%\n%`-forming
    /// shapes, multi-line comment bodies, and CRLF/​multibyte content next to
    /// `%` — the exact neighbours the halo rule reasons about.
    fn pct_dense_line() -> impl Strategy<Value = String> {
        prop_oneof![
            5 => Just("".to_string()),
            4 => Just("%".to_string()),         // lone percent (halo bait)
            4 => Just("%%".to_string()),
            2 => Just("%%%".to_string()),       // odd run
            2 => Just("%%%%".to_string()),      // even run / empty comment
            3 => Just("%% c %%".to_string()),
            2 => Just("a%b".to_string()),       // percent-free but '%'-adjacent bait
            2 => Just("x%".to_string()),        // trailing lone %
            2 => Just("%y".to_string()),        // leading lone %
            2 => Just("café%%".to_string()),    // multibyte immediately left of %%
            2 => Just("%%café".to_string()),    // multibyte immediately right of %%
            2 => Just("a\r".to_string()),       // bare CR (content) before a join
            1 => Just("%%\r".to_string()),      // CR right after %%
            2 => Just("plain prose".to_string()),
            1 => Just("# head".to_string()),
            1 => Just("```".to_string()),
        ]
    }

    fn pct_dense_source() -> impl Strategy<Value = String> {
        proptest::collection::vec(pct_dense_line(), 0..16).prop_map(|lines| {
            let mut s = lines.join("\n");
            s.push('\n');
            s
        })
    }

    /// Comment-mutating insert text incl. multibyte + CRLF the shipping
    /// `comment_edit_ins` omits — a `%` glued to a multibyte char, a CR, an
    /// astral scalar adjacent to `%`.
    fn pct_dense_ins() -> impl Strategy<Value = String> {
        prop_oneof![
            Just(String::new()),
            Just("%".to_string()),
            Just("%%".to_string()),
            Just("%%%".to_string()),
            Just("é%".to_string()),     // multibyte then %
            Just("%é".to_string()),     // % then multibyte
            Just("😀%".to_string()),    // astral then %
            Just("\r".to_string()),     // bare CR
            Just("\r\n%%".to_string()), // CRLF then %%
            Just("%% x %%".to_string()),
            Just("x".to_string()),
            Just("\n".to_string()),
        ]
    }

    proptest! {
        // Crank via PROPTEST_CASES; default modest.
        #![proptest_config(ProptestConfig::with_cases(2000))]

        /// CRITICAL gate, harder generator: a `%`-dense doc + `%`-dense edits
        /// (multibyte / CRLF near `%`, odd `%` runs) driven through BOTH the
        /// `&str` `CommentIndex::apply_edit` AND the live-rope path (a
        /// `TextBuffer` fed the identical edit), each asserted byte-identical to
        /// a from-scratch `scan_comment_candidates`. Carries the index forward so a
        /// shift/re-scan error compounds. The rope arm exercises `byte_at` /
        /// `slice_to_string` on the rope — the halo reads the shipping `&str`
        /// census never touches.
        #[test]
        fn pct_dense_comment_index_str_and_rope_match_scan(
            seed in pct_dense_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..5, pct_dense_ins()), 1..14),
        ) {
            let mut source = seed;
            let mut idx_str = CommentIndex::from_source(&source);
            let mut idx_rope = CommentIndex::from_source(&source);
            let mut buf = TextBuffer::from_str(&source);
            for (pct, del, ins) in edits {
                let start = snap_up(&source, source.len() * pct / 100);
                let del_end = snap_up(&source, start + del);
                let deleted = source[start..del_end].to_string();
                let new_source = splice_str(&source, start, del_end, &ins);

                // `&str` arm.
                idx_str.apply_edit(&new_source, start, &deleted, &ins);
                // Rope arm: mutate a real rope, then maintain the index off it.
                buf.replace(start..del_end, &ins);
                idx_rope.apply_edit(&buf, start, &deleted, &ins);

                let scan = CommentIndex::from_source(&new_source);
                prop_assert_eq!(
                    &idx_str, &scan,
                    "str CommentIndex != scan\n edit [{}..{}) ins={:?}\n old={:?}\n new={:?}",
                    start, del_end, ins, source, new_source
                );
                prop_assert_eq!(
                    &idx_rope, &scan,
                    "rope CommentIndex != scan\n edit [{}..{}) ins={:?}\n old={:?}\n new={:?}",
                    start, del_end, ins, source, new_source
                );
                prop_assert_eq!(buf.to_string(), new_source.clone(), "rope text drift");
                source = new_source;
            }
        }

        /// CRITICAL end-to-end gate on `%`-dense docs: the buffer's
        /// window-native `highlight_in_range` (consuming the incremental,
        /// rope-fed comment index) must stay byte-identical to the stateless
        /// oracle after every `%`-dense edit. This is the path the index feeds.
        #[test]
        fn pct_dense_buffer_matches_stateless(
            seed in pct_dense_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..5, pct_dense_ins()), 1..10),
        ) {
            let edits: Vec<(usize, usize, String)> = edits.into_iter().collect();
            assert_buffer_matches_stateless(&seed, &edits, &[0, 20, 40, 60, 80, 100])?;
        }
    }

    /// A `$`-dense line: single and double marks, alone, in links and in code,
    /// next to blank lines that a formula block can cross (#2308).
    fn dollar_dense_line() -> impl Strategy<Value = String> {
        prop_oneof![
            5 => Just("".to_string()),
            4 => Just("$$".to_string()),
            2 => Just("$$$".to_string()),
            2 => Just("$$ x $$ [[A]]".to_string()),
            2 => Just("stray $$ [[B]]".to_string()),
            2 => Just("$[[C]]$ [f](x) $".to_string()),
            2 => Just("[[a$b]] and [c](d$e)".to_string()),
            2 => Just("`$$` [@k] \\$$".to_string()),
            2 => Just("#tag %% $ %% #tag".to_string()),
            1 => Just("#tag".to_string()),
            3 => Just("prose [[L]] and [@k]".to_string()),
            2 => Just("<https://e.org/a> plain".to_string()),
            2 => Just("plain".to_string()),
            1 => Just("```".to_string()),
            1 => Just("- item".to_string()),
            1 => Just("  $$".to_string()),
            1 => Just("---".to_string()),
        ]
    }

    fn dollar_dense_source() -> impl Strategy<Value = String> {
        proptest::collection::vec(dollar_dense_line(), 0..16).prop_map(|lines| {
            let mut s = lines.join("\n");
            s.push('\n');
            s
        })
    }

    fn dollar_dense_ins() -> impl Strategy<Value = String> {
        prop_oneof![
            Just(String::new()),
            Just("$".to_string()),
            Just("$$".to_string()),
            Just("\n\n$$\n".to_string()),
            Just("é$".to_string()),
            Just("[[N]]".to_string()),
            Just("x".to_string()),
            Just("\n".to_string()),
        ]
    }

    proptest! {
        #![proptest_config(ProptestConfig::with_cases(200))]

        /// #2308: the cached `$$` positions keep up with every edit, and a
        /// window next to a formula block shows what the whole note shows.
        #[test]
        fn dollar_dense_buffer_matches_the_whole_note(
            seed in dollar_dense_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..4, dollar_dense_ins()), 1..8),
        ) {
            assert_buffer_matches_stateless(&seed, &edits, &[0, 20, 40, 60, 80, 100])?;
            for at in (0..=seed.len()).filter(|&at| seed.is_char_boundary(at)) {
                let ranged = highlight_spans_in_range(&seed, at..at);
                let (from, to) = (ranged.applied_range.start, ranged.applied_range.end);
                let whole: Vec<_> = highlight_spans(&seed)
                    .into_iter()
                    .filter(|s| s.start_byte as usize >= from && s.end_byte as usize <= to)
                    .collect();
                prop_assert_eq!(ranged.spans, whole, "at {} in {:?}", at, seed);
            }
        }
    }

    /// CRITICAL exhaustive: every `%`-mutating token inserted/deleted at EVERY
    /// char-boundary offset of small `%`-shaped docs, on BOTH the `&str` and the
    /// rope index, each vs a from-scratch scan. Directly nails the halo seam:
    /// a `%` typed against a `%`, deleting one `%` of a `%%`, a body-straddle
    /// shrink/grow, a deletion that joins two `%` across a gap.
    #[test]
    fn pct_index_exhaustive_str_and_rope() {
        let docs = [
            "%% a %%\n",
            "%%%%\n",
            "%%%\n",
            "a%b%c\n",   // lone %s with gaps — deletion can join them
            "%a%b%c%\n", // alternating
            "x %% mid %% y\n",
            "%% open\nbody\nclose %%\n",
            "pre %\n% post\n",  // split %% across a newline
            "café %% x %% ☃\n", // multibyte around a comment
            "%\n%\n%\n",        // lone %s on their own lines
            "%%a%%b%%\n",       // back-to-back comments, then trailing %%
        ];
        let toks = ["", "%", "%%", "%%%", "x", "é", "😀", "\r", "\n"];
        let mut checked = 0usize;
        for doc in docs {
            let offsets: Vec<usize> = (0..=doc.len())
                .filter(|&o| doc.is_char_boundary(o))
                .collect();
            for &pos in &offsets {
                for &ins in &toks {
                    // Pure insert + delete-1..=3 then insert, snapped.
                    let plans: Vec<(usize, usize)> = std::iter::once((pos, pos))
                        .chain((1..=3usize).map(|d| (pos, snap_up(doc, (pos + d).min(doc.len())))))
                        .collect();
                    for (start, del_end) in plans {
                        if del_end < start {
                            continue;
                        }
                        let deleted = &doc[start..del_end];
                        let new_source = splice_str(doc, start, del_end, ins);
                        let scan = CommentIndex::from_source(&new_source);

                        let mut s = CommentIndex::from_source(doc);
                        s.apply_edit(&new_source, start, deleted, ins);
                        assert_eq!(s, scan, "str: doc={doc:?} [{start}..{del_end}) ins={ins:?}");

                        let mut buf = TextBuffer::from_str(doc);
                        buf.replace(start..del_end, ins);
                        let mut r = CommentIndex::from_source(doc);
                        r.apply_edit(&buf, start, deleted, ins);
                        assert_eq!(
                            r, scan,
                            "rope: doc={doc:?} [{start}..{del_end}) ins={ins:?}"
                        );
                        checked += 1;
                    }
                }
            }
        }
        assert!(checked > 4_000, "expected a full sweep, ran {checked}");
    }

    /// CRITICAL: a body-straddle shift sweep — insert/delete non-`%` text
    /// STRICTLY inside a comment body (so the index takes the `straddle ⇒ shift
    /// only the end` branch, not a re-scan) and confirm the cached index still
    /// equals a fresh scan. The branch the halo rule's correctness most depends
    /// on, isolated.
    #[test]
    fn comment_body_straddle_shift_is_exact() {
        // One comment with a multi-char body; edits land strictly between the
        // delimiters and contain no `%`, so neither halo fires.
        let docs = [
            "%% abcdef %%\n",
            "lead %% body here %% trail\n",
            "%% one %%\n%% two has a longer body %%\n", // two comments; edit the 2nd body
            "x %% αβγ multibyte body δεζ %% y\n",
        ];
        for doc in docs {
            // Find a comment body interior offset (3 bytes past the first `%%`).
            let open = doc.find("%%").expect("open");
            let body0 = open + 2; // first body byte
            // Insert non-% text at several interior offsets and delete a byte.
            for step in 1..6usize {
                let at = snap_up(doc, (body0 + step).min(doc.len()));
                // Don't let the offset reach the close delimiter region; clamp
                // to a few bytes before the end.
                if at + 2 >= doc.len() {
                    continue;
                }
                for ins in ["Z", "longer insert", "", "中"] {
                    // Pure insert (grows body).
                    let new1 = splice_str(doc, at, at, ins);
                    let mut i1 = CommentIndex::from_source(doc);
                    i1.apply_edit(&new1, at, "", ins);
                    assert_eq!(
                        i1,
                        CommentIndex::from_source(&new1),
                        "straddle insert: doc={doc:?} at={at} ins={ins:?}"
                    );
                    // Delete one interior byte (shrinks body) — only if non-%.
                    let del_end = snap_up(doc, at + 1);
                    if del_end > at && !doc[at..del_end].contains('%') {
                        let new2 = splice_str(doc, at, del_end, ins);
                        let mut i2 = CommentIndex::from_source(doc);
                        i2.apply_edit(&new2, at, &doc[at..del_end], ins);
                        assert_eq!(
                            i2,
                            CommentIndex::from_source(&new2),
                            "straddle replace: doc={doc:?} [{at}..{del_end}) ins={ins:?}"
                        );
                    }
                }
            }
        }
    }

    // ---- Caveat 2: window-native fallback identity at awkward fm_end ----

    /// Frontmatter generator whose CLOSING (and sometimes opening) delimiter is
    /// awkward: trailing whitespace (`--- \n`, `---\t\n`), CRLF (`---\r\n`),
    /// `---` at EOF with no newline, unclosed frontmatter, plus a caveat-rich
    /// body. These are exactly the shapes that put `fm_end` mid-line or make the
    /// body offset (`win_start - fm_end`) subtle.
    fn awkward_frontmatter_source() -> impl Strategy<Value = String> {
        let open = prop_oneof![
            Just("---\n".to_string()),
            Just("--- \n".to_string()),
            Just("---\t\n".to_string()),
            Just("---\r\n".to_string()),
        ];
        let fm_body = prop_oneof![
            Just("title: x".to_string()),
            Just("tags: [a, b]".to_string()),
            Just("~~~".to_string()),
            Just("```".to_string()),
            Just("".to_string()),
            Just("k: \"v\"".to_string()),
        ];
        let close = prop_oneof![
            Just("---\n".to_string()),
            Just("--- \n".to_string()),
            Just("---\t\n".to_string()),
            Just("---\r\n".to_string()),
            Just("---".to_string()), // EOF, no newline (body becomes empty)
        ];
        (
            open,
            proptest::collection::vec(fm_body, 0..3),
            close,
            caveat12_source(),
        )
            .prop_map(|(open, fm, close, body)| format!("{open}{}\n{close}{body}", fm.join("\n")))
    }

    proptest! {
        #![proptest_config(ProptestConfig::with_cases(2000))]

        /// CRITICAL: an awkward-frontmatter doc (mid-line / CRLF / EOF closing
        /// delimiter) driven through a body-edit sequence; after every edit the
        /// buffer's window-native `highlight_in_range` must equal the stateless
        /// `highlight_spans_in_range` at probes across the doc. Exercises the
        /// `fm_end`-mid-line `RopeWindow` clamp, the `win_start - fm_end` body
        /// offset, and the `win_start == fm_end` boundary, end-to-end.
        #[test]
        fn awkward_frontmatter_buffer_matches_stateless(
            seed in awkward_frontmatter_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, caveat12_line()), 1..9),
        ) {
            let edits: Vec<(usize, usize, String)> =
                edits.into_iter().map(|(p, d, mut s)| { s.push('\n'); (p, d, s) }).collect();
            assert_buffer_matches_stateless(&seed, &edits, &[0, 20, 40, 60, 80, 100])?;
        }

        /// CRITICAL: `rope_fm_end` (via the buffer) must agree with the oracle
        /// boundary on awkward-frontmatter docs AND after a body-edit sequence —
        /// i.e. the buffer's cached `fm_end` never drifts from
        /// `len - body_after_frontmatter(text).len()`. Checked indirectly: if
        /// `fm_end` drifted, the body framing would mis-offset and the windowed
        /// highlight would diverge — but assert the boundary explicitly too via a
        /// fresh `DocBufferState` whose highlight must match the carried one.
        #[test]
        fn awkward_frontmatter_cached_equals_fresh(
            seed in awkward_frontmatter_source(),
            edits in prop::collection::vec((0usize..=100, 0usize..6, caveat12_line()), 1..9),
        ) {
            let mut text = seed;
            let mut buf = DocBufferState::new(&text);
            for (pct, del, mut ins) in edits {
                ins.push('\n');
                let start = snap_up(&text, text.len() * pct / 100);
                let del_end = snap_up(&text, start + del);
                let start_u16 = text[..start].encode_utf16().count();
                let old_len_u16 = text[..del_end].encode_utf16().count() - start_u16;
                buf.apply_edit(start_u16, old_len_u16, &ins);
                text = splice_str(&text, start, del_end, &ins);
                let fresh = DocBufferState::new(&text);
                for p in [0usize, 25, 50, 75, 100] {
                    let d = snap_up(&text, text.len() * p / 100);
                    let d_u16 = text[..d].encode_utf16().count();
                    prop_assert_eq!(
                        buf.highlight_in_range(d_u16, d_u16),
                        fresh.highlight_in_range(d_u16, d_u16),
                        "cached != fresh after awkward-fm edit; text={:?}", text
                    );
                }
            }
        }
    }

    /// CRITICAL hand-built: `highlight_window` fallback identity at a mid-line /
    /// CRLF / EOF `fm_end`, plus a `%%` whose delimiters straddle the window
    /// edge. Compares the buffer's windowed highlight to the stateless oracle at
    /// every char-boundary probe — the most direct test of the window-native
    /// fallback order + body offset.
    #[test]
    fn window_native_fallback_identity_hand_built() {
        let docs = [
            // Trailing-space close → fm_end mid-line.
            "---\ntitle: t\n--- \n\n# H\n\nprose [[L]] and `c`\n\ntail\n",
            // Tab-space close.
            "---\na: 1\n---\t\n\nbody para\n\nmore para\n",
            // CRLF close.
            "---\r\nk: v\r\n---\r\n\r\nbody\r\n\r\nmore\r\n",
            // `---` at EOF with no newline (body empty, fm_end == len).
            "---\nk: v\n---",
            // Unclosed frontmatter (no close) → fm_end == 0, whole doc is body.
            "---\nunclosed: yes\n\nbody-ish line\n\nmore\n",
            // A multi-line `%%` comment whose delimiters sit OUTSIDE a blank-
            // bounded window the cursor lands in.
            "---\nt: x\n---\n\n%%\n\ncomment body in its own block\n\n%%\n\nafter\n",
            // Frontmatter + a fence in the body that the strip could un-pair.
            "---\nf: ~~~\n---\n\n~~~\ncode\n~~~\n\ntail\n",
        ];
        for text in docs {
            let buf = DocBufferState::new(text);
            let probes: Vec<usize> = (0..=text.len())
                .filter(|&o| text.is_char_boundary(o))
                .collect();
            for &d in &probes {
                let d_u16 = text[..d].encode_utf16().count();
                assert_eq!(
                    buf.highlight_in_range(d_u16, d_u16),
                    highlight_spans_in_range(text, d..d),
                    "window-native != stateless at byte {d}\n text={text:?}"
                );
            }
        }
    }

    // ---- Caveat 3: rope_fm_end grow/clamp vs the oracle ----

    proptest! {
        #![proptest_config(ProptestConfig::with_cases(3000))]

        /// CRITICAL: the buffer's frontmatter boundary (observed through
        /// `highlight_in_range`'s correctness, and asserted directly by
        /// re-deriving the oracle) must equal `len - body_after_frontmatter`
        /// for ANY frontmatter shape — incl. unclosed, EOF-no-newline, CRLF,
        /// trailing-ws delimiters. Build a `DocBufferState`, then assert that
        /// for a no-op edit its highlight matches a fresh buffer's and that the
        /// oracle boundary is what the body framing assumes (probed via a window
        /// that opens exactly at `fm_end`).
        #[test]
        fn rope_fm_end_equals_oracle_for_any_frontmatter(
            seed in awkward_frontmatter_source(),
        ) {
            let text = seed;
            let buf = DocBufferState::new(&text);
            let fm_end = oracle_fm_end(&text);
            // A window opening exactly at fm_end is the tightest probe of the
            // body offset; its windowed highlight must match the oracle.
            let d_u16 = text[..fm_end].encode_utf16().count();
            prop_assert_eq!(
                buf.highlight_in_range(d_u16, d_u16),
                highlight_spans_in_range(&text, fm_end..fm_end),
                "fm_end probe diverged; fm_end={} text={:?}", fm_end, text
            );
        }
    }

    /// CRITICAL: `rope_fm_end` (reached through `DocBufferState`) must resolve a
    /// closing delimiter that lands exactly on / straddling the 8 KiB head-chunk
    /// boundary, and frontmatter larger than the first head chunk, byte-for-byte
    /// with the oracle. Builds frontmatter whose close sits at offsets sweeping
    /// across 8192, then asserts the windowed highlight at `fm_end` matches the
    /// stateless oracle (which would diverge if the boundary were wrong).
    #[test]
    fn rope_fm_end_chunk_boundary_sweep() {
        for target in [
            8180usize, 8189, 8190, 8191, 8192, 8193, 8200, 16380, 16384, 16390,
        ] {
            // Pad the frontmatter body to push the closing `---` near `target`.
            let mut src = String::from("---\n");
            while src.len() < target.saturating_sub(4) {
                src.push_str("k: vvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvvv\n");
            }
            src.push_str("---\n\nbody starts here\n\nsecond para\n");
            let buf = DocBufferState::new(&src);
            let fm_end = oracle_fm_end(&src);
            assert!(
                fm_end > 0,
                "frontmatter must be detected for target={target}"
            );
            let d_u16 = src[..fm_end].encode_utf16().count();
            assert_eq!(
                buf.highlight_in_range(d_u16, d_u16),
                highlight_spans_in_range(&src, fm_end..fm_end),
                "8KiB-boundary fm_end diverged at target={target} fm_end={fm_end}"
            );
        }
    }
}
