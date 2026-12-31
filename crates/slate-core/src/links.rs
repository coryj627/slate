// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Link extraction for note content.
//!
//! Pulls every link out of a Markdown source string and normalizes
//! them into a single `ParsedLink` shape so downstream resolution
//! (issue #49) and storage (issue #50) can work uniformly across
//! Obsidian wikilinks and CommonMark/GFM Markdown links.
//!
//! ## What's a "link" here
//!
//! Two syntactic families:
//!
//! - **Wikilink** (Obsidian): `[[target]]`, `[[target|display]]`,
//!   `[[target#heading]]`, `[[target^block]]`, embed variant
//!   `![[target]]`. Targets are vault-relative file references (no
//!   path-resolution at this layer; that's #49).
//! - **Markdown** (pulldown-cmark): `[text](relative.md)` and
//!   `[text](https://example.com)`. We flag the latter as external so
//!   the link table never builds a phantom backlink to a URL. An
//!   internal destination's `#fragment` splits into `anchor` exactly
//!   like a wikilink anchor (`note.md#sec`, `note.md#^blk`), so the
//!   base resolves and the anchor rides the shared `LinkAnchor`
//!   plumbing (#509).
//!
//! ## What's NOT a link
//!
//! - Anything inside fenced code blocks, indented code blocks, or
//!   inline code spans (pulldown-cmark surfaces those as their own
//!   events; we suppress wikilink scanning inside their byte ranges).
//! - Backslash-escaped brackets (`\[\[not-a-link\]\]`). The wikilink
//!   scanner counts preceding backslashes and only opens a link when
//!   the count is even.
//! - Unbalanced brackets that don't close before a hard line break.
//!
//! ## Why a custom wikilink scanner
//!
//! pulldown-cmark doesn't recognize wikilink syntax — it would emit
//! `[[foo]]` as Markdown reference-link soup. We scan the raw source
//! ourselves and use pulldown-cmark only for code-span ranges and for
//! native Markdown links / images.

use pulldown_cmark::{Event, LinkType, Options, Parser, Tag, TagEnd};

use crate::forward_scan::{NextMatch, RangeCursor, add_steps};
use crate::note_syntax::{FILLER, without_filler};

/// Categorical kind of a parsed link.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LinkKind {
    /// Obsidian-style wikilink (`[[target]]` family).
    Wikilink,
    /// CommonMark / GFM link (`[text](url)`) — also covers images
    /// when `is_embed` is set.
    Markdown,
}

/// Anchor suffix on a link target.
///
/// Held separately from `target_raw` so #49's resolver can match the
/// target's note independently from the anchor (which is checked
/// against the resolved file's parsed headings or block IDs). Carried
/// by both wikilinks (`[[note#sec]]`) and internal Markdown links
/// (`[t](note.md#sec)`, #509).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LinkAnchor {
    /// `[[target#heading]]` — heading text as authored, pre-slugify.
    Heading(String),
    /// `[[target^block]]` — block-ref ID (Obsidian convention).
    Block(String),
}

/// Single extracted link reference.
///
/// `span_start` / `span_end` are byte offsets into the original source
/// so renderers and editors can map back to the on-disk text exactly.
/// They span the full link syntax including delimiters (e.g. the `[[`
/// through the `]]`, or the `[` through the closing `)`).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ParsedLink {
    pub kind: LinkKind,
    /// Raw target as authored, with anchor stripped. For wikilinks
    /// this is the part before `|`, `#`, or `^`. For internal Markdown
    /// links it's the destination before the first `#`, verbatim
    /// otherwise (no URL-decoding); external destinations keep any
    /// `#fragment`.
    pub target_raw: String,
    /// Optional display text:
    /// - Wikilink: the segment after `|`, if any.
    /// - Markdown: the bracketed text (always present for Markdown
    ///   links, but we mirror the wikilink convention of `None` when
    ///   the display matches `target_raw` so callers don't have to
    ///   special-case).
    pub display_text: Option<String>,
    /// Anchor suffix when present, for wikilinks and internal Markdown
    /// links alike (#509).
    pub anchor: Option<LinkAnchor>,
    /// Inclusive start byte offset of the link in source.
    pub span_start: usize,
    /// Exclusive end byte offset of the link in source.
    pub span_end: usize,
    /// True for `![[target]]` (wikilink embed) or Markdown image
    /// syntax `![alt](src)`. Embeds aren't navigation links; the
    /// backlinks table (issue #50) excludes them.
    pub is_embed: bool,
    /// True when the target is an absolute URL (`http`, `https`,
    /// `mailto:`, etc.) rather than a vault-relative path. Set only
    /// for Markdown links — wikilinks are always vault-internal.
    pub is_external: bool,
}

impl ParsedLink {
    /// For a Markdown link: read its parts again without the filler.
    fn leave_out_filler(&mut self, body: &str) {
        let clean = without_filler(&body[self.span_start..self.span_end]);
        let anchor = match &self.anchor {
            None => String::new(),
            Some(LinkAnchor::Heading(name)) => format!("#{}", clean(name)),
            Some(LinkAnchor::Block(id)) => format!("#^{}", clean(id)),
        };
        let address = clean(&self.target_raw) + &anchor;
        let text = self.display_text.take().map(|text| clean(&text));
        self.display_text = text.filter(|text| !text.is_empty() && *text != address);
        self.is_external = looks_external(&address);
        (self.target_raw, self.anchor) = if self.is_external {
            (address, None)
        } else {
            split_markdown_target(&address)
        };
    }
}

/// Internal observer for callers that can reuse the authoritative Markdown
/// event walk. The public extraction surface remains allocation-compatible by
/// installing a no-op observer.
pub(crate) trait MarkdownEventSink {
    fn observe_event(&mut self, event: &Event<'_>);

    /// The links of the body, in order. Those of Markdown are among them.
    fn observe_links(&mut self, _links: &[ParsedLink]) {}

    fn is_satisfied(&self) -> bool {
        false
    }
}

pub(crate) struct NoopMarkdownEventSink;

impl MarkdownEventSink for NoopMarkdownEventSink {
    fn observe_event(&mut self, _event: &Event<'_>) {}

    fn is_satisfied(&self) -> bool {
        true
    }
}

/// Walk `source` and return every link reference in document order.
///
/// Pure function — no IO, no allocation beyond the returned vec and
/// per-link owned strings. Safe to call on huge inputs (sizing is
/// driven by the number of links, not the source length).
///
/// YAML frontmatter is skipped before parsing (#235): wikilink values
/// inside YAML scalars (`related: "[[Other Note]]"`) reach the link
/// graph through the property mechanism (`PropertyValue::Wikilink`
/// in `frontmatter::extract_frontmatter`), and Markdown links inside
/// YAML strings are pure noise. Emitted `span_start` / `span_end`
/// are shifted back into the original-source coordinate space so
/// callers can keep indexing into the full source they passed in.
pub fn extract_links(source: &str) -> Vec<ParsedLink> {
    extract_links_with_event_sink(source, &mut NoopMarkdownEventSink)
}

/// Internal extraction entry point that exposes the one authoritative
/// pulldown-cmark event stream and validated wikilinks to a caller-owned sink.
pub(crate) fn extract_links_with_event_sink<S: MarkdownEventSink>(
    source: &str,
    sink: &mut S,
) -> Vec<ParsedLink> {
    extract_links_impl(source, sink, true)
}

#[cfg(test)]
fn extract_links_forced_full(source: &str) -> Vec<ParsedLink> {
    extract_links_impl(source, &mut NoopMarkdownEventSink, false)
}

#[cfg(test)]
pub(crate) fn extract_links_with_event_sink_forced_full<S: MarkdownEventSink>(
    source: &str,
    sink: &mut S,
) -> Vec<ParsedLink> {
    extract_links_impl(source, sink, false)
}

fn extract_links_impl<S: MarkdownEventSink>(
    source: &str,
    sink: &mut S,
    allow_proven_linkless_shortcut: bool,
) -> Vec<ParsedLink> {
    let body = crate::frontmatter::body_after_frontmatter(source);
    let body_offset = source.len() - body.len();

    // This proof is coupled to the ENABLE_STRIKETHROUGH-only parser options in
    // `walk_markdown`: every inline/reference/collapsed/shortcut/image and
    // wikilink family needs `[`, CommonMark URI/email autolinks need `<`, and
    // bare GFM autolinks are not enabled. Revisit the guard before adding any
    // parser option that recognizes another opener.
    let proven_linkless = memchr::memchr2(b'[', b'<', body.as_bytes()).is_none();
    if allow_proven_linkless_shortcut && proven_linkless {
        if sink.is_satisfied() {
            return Vec::new();
        }
        // Metadata still consumes this same links-owned parser, but it may stop
        // once its bounded projection is complete. No link/code-range result is
        // needed because the opener proof makes the link set exactly empty.
        let _ = walk_markdown(body, PARSE_OPTIONS, sink, true);
        return Vec::new();
    }

    // Any possible link opener requires a complete walk even when a secondary
    // observer has already collected everything it needs.
    let mut out = crate::note_syntax::IndexSyntax::read(body, sink).links;
    // Report the links before their spans shift into full-source
    // coordinates. Metadata preview rewriting operates on this same body.
    sink.observe_links(&out);
    if body_offset > 0 {
        // Shift offsets back into the original-source coordinate
        // space. No-op for the common no-frontmatter path because
        // `body_offset == 0`.
        for link in &mut out {
            link.span_start += body_offset;
            link.span_end += body_offset;
        }
    }
    out
}

/// The links of a note's body, and the text in which nothing is a link, a
/// citation or a block id (#2308, #2309). Every extractor and the highlighter
/// take both from here, so they can't disagree about what is literal.
///
/// The body is parsed once, and twice more only if it can hold a formula.
pub(crate) struct BodyLinks {
    /// Markdown links and images, the outermost ones only.
    pub(crate) markdown: Vec<ParsedLink>,
    pub(crate) wikilinks: Vec<ParsedLink>,
    /// `[[#Part]]`: the links with a place but no note, unless a wikilink
    /// begins in one. The index has no use for them.
    pub(crate) links_to_a_part: Vec<(usize, usize)>,
    /// Code blocks and inline code.
    code: Vec<(usize, usize)>,
    #[cfg(test)]
    pub(crate) code_blocks: Vec<(usize, usize)>,
    /// What [`crate::math::formula_ranges`] gives, without the formulas that
    /// begin inside a link and end after it.
    pub(crate) formulas: Vec<(usize, usize)>,
    /// What the parser takes for a Markdown link or image in a formula. It is
    /// none (#2308).
    pub(crate) no_links: Vec<(usize, usize)>,
    /// Link addresses and titles, HTML, and links to a place in the same note
    /// (`[[#Part]]`), in no order.
    addresses: Vec<(usize, usize)>,
}

/// One parse of a body: what the wikilink scan needs to know.
pub(crate) struct ParsedBody {
    walk: MarkdownWalk,
    /// Formulas, unless a link turns them down.
    candidates: Vec<(usize, usize)>,
}

impl ParsedBody {
    /// `more` parser options than Slate's own (`Options::empty()` for none).
    pub(crate) fn of(body: &str, more: Options) -> Self {
        Self::read(body, more, &mut NoopMarkdownEventSink)
    }

    /// The same for a body in which [`crate::note_syntax`] has put a filler for
    /// what the comments say. The strings of the links leave the filler out.
    pub(crate) fn of_filled(body: &str, more: Options) -> Self {
        let mut parsed = Self::of(body, more);
        for link in &mut parsed.walk.links {
            if body[link.span_start..link.span_end].contains(FILLER) {
                link.leave_out_filler(body);
            }
        }
        parsed
    }

    pub(crate) fn read<S: MarkdownEventSink>(body: &str, more: Options, sink: &mut S) -> Self {
        Self {
            walk: walk_markdown(body, PARSE_OPTIONS | more, sink, false),
            candidates: crate::math::formula_ranges(body, more),
        }
    }

    /// What this parse says of the `comments` (sorted and disjoint), each read
    /// by itself: nothing in one pairs with anything outside it.
    pub(crate) fn in_comments(&self, body: &str, comments: &[(usize, usize)]) -> Self {
        // Mostly this parse has read a comment like that. If something in it
        // has paired with something outside, the comment is parsed alone. A `$`
        // outside can also keep two in it from making a formula.
        let has_two_dollars = |c: &(usize, usize)| {
            memchr::memchr_iter(b'$', &body.as_bytes()[c.0..c.1])
                .nth(1)
                .is_some()
        };
        let mut is_misread: Vec<bool> = comments.iter().map(has_two_dollars).collect();
        let first_after = |at: usize| comments.partition_point(|c| c.1 <= at);
        let holder = |range: &(usize, usize)| {
            let at = first_after(range.0);
            let comment = comments.get(at)?;
            (comment.0 <= range.0 && range.1 <= comment.1).then_some(at)
        };
        let mut inside = |ranges: &[(usize, usize)]| -> Vec<(usize, usize)> {
            let is_inside = |range: &(usize, usize)| {
                if holder(range).is_some() {
                    return true;
                }
                let held = comments.iter().enumerate().skip(first_after(range.0));
                for (at, _) in held.take_while(|(_, c)| c.0 < range.1) {
                    is_misread[at] = true;
                }
                false
            };
            ranges.iter().copied().filter(is_inside).collect()
        };
        let mut code = inside(&self.inline_code());
        let mut found = inside(&self.walk.addresses.found);
        let mut candidates = inside(&self.candidates);
        // Only the outermost link is known, so one over a comment hides those
        // in it.
        inside(&spans_of(&self.walk.links));
        let is_well_read = |range: &(usize, usize)| holder(range).is_some_and(|at| !is_misread[at]);
        code.retain(is_well_read);
        found.retain(is_well_read);
        candidates.retain(is_well_read);
        let mut links = self.links_where(|link| is_well_read(&(link.span_start, link.span_end)));

        for (_, comment) in is_misread
            .iter()
            .zip(comments)
            .filter(|(misread, _)| **misread)
        {
            // With its first mark, so that no block begins right after it.
            let start = comment.0;
            let alone = Self::of(&body[start..comment.1 - "%%".len()], Options::empty());
            let placed = |range: &(usize, usize)| (start + range.0, start + range.1);
            code.extend(alone.walk.code.iter().map(placed));
            found.extend(alone.walk.addresses.found.iter().map(placed));
            candidates.extend(alone.candidates.iter().map(placed));
            links.extend(alone.walk.links.into_iter().map(|link| ParsedLink {
                span_start: start + link.span_start,
                span_end: start + link.span_end,
                ..link
            }));
        }
        candidates.sort_unstable();
        links.sort_by_key(|link| link.span_start);
        code.extend_from_slice(&self.walk.code_blocks);
        Self {
            walk: MarkdownWalk {
                links,
                code,
                code_blocks: self.walk.code_blocks.clone(),
                addresses: Addresses {
                    found,
                    ..Addresses::default()
                },
            },
            candidates,
        }
    }

    /// Where the text of the body's Markdown link ends, if the body is nothing
    /// else.
    pub(crate) fn text_end_of_link(&self, body: &str) -> Option<usize> {
        let link = self.walk.links.first()?;
        if (link.span_start, link.span_end) != (0, body.len()) {
            return None;
        }
        let mut addresses = self.walk.addresses.found.iter();
        addresses
            .rfind(|range| range.1 == body.len())
            .map(|range| range.0)
    }

    /// The Markdown links that `is_wanted`.
    pub(crate) fn links_where(&self, is_wanted: impl Fn(&ParsedLink) -> bool) -> Vec<ParsedLink> {
        let links = self.walk.links.iter();
        links.filter(|link| is_wanted(link)).cloned().collect()
    }

    pub(crate) fn code_blocks(&self) -> &[(usize, usize)] {
        &self.walk.code_blocks
    }

    pub(crate) fn inline_code(&self) -> Vec<(usize, usize)> {
        let mut blocks = RangeCursor::new(&self.walk.code_blocks);
        let code = self.walk.code.iter().copied();
        code.filter(|range| !blocks.contains(range.0)).collect()
    }

    /// Inline code and code blocks, with the `formulas` of a scan.
    pub(crate) fn literal_ranges(&self, formulas: &[(usize, usize)]) -> Vec<(usize, usize)> {
        join_ranges([&self.walk.code, formulas])
    }

    /// Whether a Markdown link holds a part of one of the `ranges`.
    pub(crate) fn has_link_over(&self, ranges: &[(usize, usize)]) -> bool {
        let mut ranges = RangeCursor::new(ranges);
        self.walk.links.iter().any(|link| {
            ranges
                .next_after(link.span_start)
                .is_some_and(|r| r.0 < link.span_end)
        })
    }

    /// Where no wikilink begins: code, the addresses and titles of links, and
    /// HTML, with `more` such ranges. Sorted and disjoint.
    pub(crate) fn not_text(&self, more: &[(usize, usize)]) -> Vec<(usize, usize)> {
        join_ranges([&self.walk.code, &self.walk.addresses.found, more])
    }

    /// The wikilinks of `text`, which is the parsed body or as long as it.
    /// None begins in `not_text`.
    pub(crate) fn scan(&self, text: &str, not_text: &[(usize, usize)]) -> WikilinkScan {
        scan_wikilinks_and_formulas(
            text,
            not_text,
            &self.candidates,
            &spans_of(&self.walk.links),
        )
    }
}

impl BodyLinks {
    pub(crate) fn of(body: &str) -> Self {
        let parsed = ParsedBody::of(body, Options::empty());
        let scan = parsed.scan(body, &parsed.walk.code);
        Self::new(parsed, scan)
    }

    pub(crate) fn new(parsed: ParsedBody, scan: WikilinkScan) -> Self {
        let MarkdownWalk {
            links: mut markdown,
            code,
            #[cfg(test)]
            code_blocks,
            mut addresses,
            ..
        } = parsed.walk;
        let WikilinkScan {
            links: wikilinks,
            links_to_a_part,
            formulas,
        } = scan;
        addresses.found.extend_from_slice(&links_to_a_part);
        let mut in_formula = RangeCursor::new(&formulas);
        let mut no_links = Vec::new();
        markdown.retain(|link| {
            let is_link = !in_formula.contains(link.span_start);
            if !is_link {
                no_links.push((link.span_start, link.span_end));
            }
            is_link
        });
        Self {
            markdown,
            wikilinks,
            links_to_a_part,
            code,
            #[cfg(test)]
            code_blocks,
            formulas,
            no_links,
            addresses: addresses.found,
        }
    }

    #[cfg(test)]
    pub(crate) fn comments(&self, body: &str) -> crate::comments::Comments {
        let inline = self.literal_ranges();
        crate::comments::Comments::of(body, &self.code_blocks, &inline, Options::empty())
    }

    /// Where no tag can begin, code aside: formulas, the addresses and titles
    /// of links, HTML, and `[[#Part]]`. Sorted and disjoint.
    pub(crate) fn ranges_without_tags(&self) -> Vec<(usize, usize)> {
        join_ranges([&self.formulas, &self.addresses])
    }

    /// Code and formulas: sorted and disjoint.
    #[cfg(test)]
    pub(crate) fn literal_ranges(&self) -> Vec<(usize, usize)> {
        join_ranges([&self.code, &self.formulas])
    }

    /// Where no item but a comment begins: code, and
    /// [`Self::ranges_without_tags`]. Sorted and disjoint.
    pub(crate) fn not_text(&self) -> Vec<(usize, usize)> {
        join_ranges([&self.code, &self.formulas, &self.addresses])
    }
}

pub(crate) fn spans_of(links: &[ParsedLink]) -> Vec<(usize, usize)> {
    links.iter().map(|l| (l.span_start, l.span_end)).collect()
}

pub(crate) fn join_ranges<const N: usize>(lists: [&[(usize, usize)]; N]) -> Vec<(usize, usize)> {
    let mut ranges = lists.concat();
    ranges.sort_unstable();
    crate::tasks::coalesce_ranges(ranges)
}

/// How the links of a note are parsed. The guard in `extract_links_impl`
/// depends on it.
const PARSE_OPTIONS: Options = Options::ENABLE_STRIKETHROUGH;

/// What one pass over the Markdown events gives.
#[derive(Default)]
struct MarkdownWalk {
    links: Vec<ParsedLink>,
    /// Code blocks and inline code.
    code: Vec<(usize, usize)>,
    code_blocks: Vec<(usize, usize)>,
    addresses: Addresses,
}

/// Collects what belongs to a link but not to its text, and HTML: a `#` there
/// begins no tag.
#[derive(Default)]
struct Addresses {
    /// The links and images around the current event.
    open: Vec<OpenLink>,
    found: Vec<(usize, usize)>,
}

struct OpenLink {
    range: (usize, usize),
    /// What has been read of its text.
    text: Option<(usize, usize)>,
}

impl Addresses {
    fn observe(&mut self, event: &Event<'_>, range: &std::ops::Range<usize>) {
        if let Event::End(end) = event {
            if matches!(end, TagEnd::Link | TagEnd::Image)
                && let Some(OpenLink { range, text }) = self.open.pop()
            {
                match text {
                    Some(text) => self.found.extend([(range.0, text.0), (text.1, range.1)]),
                    None => self.found.push(range),
                }
            }
            return;
        }
        if let Some(link) = self.open.last_mut() {
            let start = link.text.map_or(range.start, |text| text.0);
            link.text = Some((start, range.end));
        }
        match event {
            // The text of `<https://e.org/#part>` is its address.
            Event::Start(Tag::Link {
                link_type: LinkType::Autolink | LinkType::Email,
                ..
            })
            | Event::Start(Tag::HtmlBlock)
            | Event::InlineHtml(_) => self.found.push((range.start, range.end)),
            _ => {}
        }
        if let Event::Start(Tag::Link { .. } | Tag::Image { .. }) = event {
            self.open.push(OpenLink {
                range: (range.start, range.end),
                text: None,
            });
        }
    }
}

/// Walks the pulldown-cmark event stream once to:
/// - Emit `ParsedLink`s for Markdown link / image events.
/// - Collect byte ranges of code blocks + inline code so the wikilink
///   scanner can skip them, and those that hold no tag.
fn walk_markdown<S: MarkdownEventSink>(
    source: &str,
    options: Options,
    sink: &mut S,
    stop_when_sink_satisfied: bool,
) -> MarkdownWalk {
    let mut walk = MarkdownWalk::default();

    let mut parser = Parser::new_ext(source, options).into_offset_iter();
    // `[label]: address "title"` gives no event.
    let definitions = parser.reference_definitions().iter();
    let definitions = definitions.map(|(_, definition)| &definition.span);
    walk.addresses
        .found
        .extend(definitions.map(|span| (span.start, span.end)));
    while let Some((event, range)) = parser.next() {
        sink.observe_event(&event);
        walk.addresses.observe(&event, &range);
        if stop_when_sink_satisfied && sink.is_satisfied() {
            break;
        }
        match event {
            Event::Start(Tag::Link { dest_url, .. }) => {
                let display = collect_inline_text(&mut parser, sink, &mut walk);
                let url_string = dest_url.into_string();
                let is_external = looks_external(&url_string);
                let display_text = if display.is_empty() || display == url_string {
                    None
                } else {
                    Some(display)
                };
                // Fragment splits into `anchor` only for internal
                // destinations; external URLs keep their `#y` verbatim.
                let (target_raw, anchor) = if is_external {
                    (url_string, None)
                } else {
                    split_markdown_target(&url_string)
                };
                walk.links.push(ParsedLink {
                    kind: LinkKind::Markdown,
                    target_raw,
                    display_text,
                    anchor,
                    span_start: range.start,
                    span_end: range.end,
                    is_embed: false,
                    is_external,
                });
            }
            Event::Start(Tag::Image { dest_url, .. }) => {
                let display = collect_inline_text(&mut parser, sink, &mut walk);
                let url_string = dest_url.into_string();
                let is_external = looks_external(&url_string);
                let display_text = if display.is_empty() {
                    None
                } else {
                    Some(display)
                };
                let (target_raw, anchor) = if is_external {
                    (url_string, None)
                } else {
                    split_markdown_target(&url_string)
                };
                walk.links.push(ParsedLink {
                    kind: LinkKind::Markdown,
                    target_raw,
                    display_text,
                    anchor,
                    span_start: range.start,
                    span_end: range.end,
                    is_embed: true,
                    is_external,
                });
            }
            Event::Code(_) => {
                // Inline code: `foo bar`. Range covers the backticks +
                // body, so a wikilink in `[[foo]]` (inline code) won't
                // be picked up.
                walk.code.push((range.start, range.end));
            }
            Event::Start(Tag::CodeBlock(_)) => {
                // CodeBlock event covers the fenced or indented block.
                // pulldown-cmark emits Text events for the body
                // separately, but the outer range covers everything;
                // collect that single range.
                walk.code.push((range.start, range.end));
                walk.code_blocks.push((range.start, range.end));
            }
            _ => {}
        }
    }
    walk
}

/// Drain inline events up to the matching closing `End`, joining the
/// textual content into a single string. Used to recover the bracketed
/// display text of `[display](url)` or `![alt](src)`.
///
/// Tracks nesting depth because inline emphasis / code / nested links
/// can also emit their own End events; we stop at the End that
/// matches the outer Start the caller already consumed.
///
/// Code in the text goes to `walk`: it is as literal there as it is
/// elsewhere. So do the addresses of images in it.
fn collect_inline_text<'a, I, S>(parser: &mut I, sink: &mut S, walk: &mut MarkdownWalk) -> String
where
    I: Iterator<Item = (Event<'a>, std::ops::Range<usize>)>,
    S: MarkdownEventSink,
{
    let mut out = String::new();
    let mut depth = 1usize;
    for (event, range) in parser.by_ref() {
        sink.observe_event(&event);
        walk.addresses.observe(&event, &range);
        if matches!(event, Event::Code(_)) {
            walk.code.push((range.start, range.end));
        }
        match &event {
            Event::Start(_) => depth += 1,
            Event::End(_) => {
                depth -= 1;
                if depth == 0 {
                    break;
                }
            }
            Event::Text(s) | Event::Code(s) => out.push_str(s),
            Event::SoftBreak | Event::HardBreak => out.push(' '),
            _ => {}
        }
    }
    out
}

/// Split a non-external Markdown destination into `(base, anchor)` by
/// the FIRST `#`, mirroring the wikilink anchor rules so anchored
/// destinations (`note.md#sec`) resolve on their base and carry the
/// fragment through `LinkAnchor` (#509).
///
/// The full destination is otherwise verbatim — no percent-decoding,
/// no trimming (the resolver reads destination bytes as authored).
/// Unlike wikilinks, `^` is a legal path character in a Markdown
/// destination, so a bare `^` (no `#`) is NOT an anchor.
///
/// Callers must have already ruled the destination internal:
/// `looks_external` runs on the FULL authored destination so a
/// fragment-only `#intro` or a `https://x#y` URL stays external and
/// untouched.
pub(crate) fn split_markdown_target(url: &str) -> (String, Option<LinkAnchor>) {
    match url.find('#') {
        Some(idx) => (
            url[..idx].to_string(),
            parse_anchor_after_hash(&url[idx + 1..]),
        ),
        None => (url.to_string(), None),
    }
}

/// `pub(crate)` alias so the link resolver (#49) can short-circuit
/// to `External` without reimplementing the same heuristic. Kept
/// out of the public API because the rule is an implementation
/// detail of the link layer, not a stable contract.
///
/// Schema state since migration 041 (#1426): `link_resolver::selector_target`
/// reads it, and its answers are stored in two indexes over `links`. A change
/// to this rule needs a migration that rebuilds them. Otherwise stored keys
/// disagree with recomputed ones, and SQLite reports the index corrupt when
/// an UPDATE or DELETE cannot find its entry.
pub(crate) fn looks_external_for_resolver(url: &str) -> bool {
    looks_external(url)
}

/// Heuristic: treat URLs with a scheme (or `mailto:` / `tel:` /
/// fragment-only / `//host` references) as external. Bare relative
/// paths fall through as internal so #49 can resolve them against
/// the vault index.
///
/// "External" here means "not a note-to-note link" — URLs, mailto,
/// tel, and in-document fragments (`#intro`) all qualify, because
/// none of them should produce backlinks against another vault file.
fn looks_external(url: &str) -> bool {
    // In-document anchors (`#section`) aren't note-to-note links.
    if url.starts_with('#') {
        return true;
    }
    // Protocol-relative URLs.
    if url.starts_with("//") {
        return true;
    }
    if let Some(colon_idx) = url.find(':') {
        let scheme = &url[..colon_idx];
        // RFC 3986: scheme = ALPHA *( ALPHA / DIGIT / "+" / "-" / "." )
        // We also require length >= 2 so Windows drive letters
        // (`C:\notes\foo.md`, `D:/projects/...`) stay internal. The
        // ALPHA-first rule additionally rules out filenames whose
        // pre-colon segment is digit-leading like `2024:report.md`.
        let mut scheme_chars = scheme.chars();
        if let Some(first) = scheme_chars.next()
            && scheme.len() >= 2
            && first.is_ascii_alphabetic()
            && scheme_chars.all(|c| c.is_ascii_alphanumeric() || c == '+' || c == '-' || c == '.')
        {
            return true;
        }
    }
    false
}

/// Scan the raw source for `[[…]]` wikilinks, skipping any whose
/// opening `[[` falls inside `code_ranges` (or whatever else the caller has
/// put there) or a formula. Returns the formulas
/// too, because the two depend on each other: whichever begins first wins.
///
/// `formulas` are candidates and `markdown` the spans of the Markdown links,
/// both sorted and disjoint. A candidate that begins inside a link and ends
/// after it is no formula, so both links of `[[a$b]] and [[c$d]]` stay. One
/// that lies inside a link as a whole stays a formula in that link.
///
/// A link with a place but no note (`[[#Part]]`) is no link to the index. Its
/// range is given apart.
fn scan_wikilinks_and_formulas(
    source: &str,
    code_ranges: &[(usize, usize)],
    formulas: &[(usize, usize)],
    markdown: &[(usize, usize)],
) -> WikilinkScan {
    let bytes = source.as_bytes();
    let mut links = Vec::new();
    let mut links_to_a_part: Vec<(usize, usize)> = Vec::new();
    let mut code = RangeCursor::new(code_ranges);
    let mut formulas = FormulaSweep::new(formulas, markdown);
    let mut ahead = WikilinkLookahead::default();
    let mut i = 0;
    while i + 1 < bytes.len() {
        if bytes[i] == b'['
            && bytes[i + 1] == b'['
            && !is_escaped_at(bytes, i)
            && !code.contains(i)
            && !formulas.contains(i)
            && let Some((body_end, has_target)) = ahead.body_end(source, i + 2)
        {
            if has_target && let Some(parsed) = try_parse_wikilink(source, bytes, i, body_end) {
                let span_end = parsed.span_end;
                formulas.last_wikilink = (i, span_end);
                links.push(parsed);
                i = span_end;
                continue;
            }
            if !has_target {
                links_to_a_part.push((i, body_end + 2));
            }
        }
        i += 1;
    }
    WikilinkScan {
        links,
        links_to_a_part,
        formulas: formulas.finish(),
    }
}

/// The wikilinks that begin in none of the `excluded` ranges (sorted and
/// disjoint).
pub(crate) fn scan_wikilinks(source: &str, excluded: &[(usize, usize)]) -> Vec<ParsedLink> {
    scan_wikilinks_and_formulas(source, excluded, &[], &[]).links
}

pub(crate) struct WikilinkScan {
    links: Vec<ParsedLink>,
    links_to_a_part: Vec<(usize, usize)>,
    pub(crate) formulas: Vec<(usize, usize)>,
}

/// Decides which candidates are formulas, in the order of the text. A link
/// that begins before a candidate has been decided by then.
struct FormulaSweep<'a> {
    ahead: &'a [(usize, usize)],
    /// The Markdown links that end after the last candidate's start.
    markdown: &'a [(usize, usize)],
    /// The last wikilink the scan accepted.
    last_wikilink: (usize, usize),
    kept: Vec<(usize, usize)>,
}

impl<'a> FormulaSweep<'a> {
    fn new(candidates: &'a [(usize, usize)], markdown: &'a [(usize, usize)]) -> Self {
        let sorted = |ranges: &[(usize, usize)]| ranges.windows(2).all(|w| w[0].1 <= w[1].0);
        debug_assert!(sorted(candidates) && sorted(markdown));
        Self {
            ahead: candidates,
            markdown,
            last_wikilink: (0, 0),
            kept: Vec::new(),
        }
    }

    /// Whether a formula holds `at`, which must never go down between calls.
    /// The wikilinks that begin before `at` must be known.
    fn contains(&mut self, at: usize) -> bool {
        self.decide_up_to(at);
        self.kept.last().is_some_and(|&(_, end)| at < end)
    }

    fn finish(mut self) -> Vec<(usize, usize)> {
        self.decide_up_to(usize::MAX);
        self.kept
    }

    fn decide_up_to(&mut self, at: usize) {
        add_steps(1);
        while let [(start, end), rest @ ..] = self.ahead
            && *start <= at
        {
            add_steps(1);
            self.ahead = rest;
            while let [(_, link_end), rest @ ..] = self.markdown
                && link_end <= start
            {
                add_steps(1);
                self.markdown = rest;
            }
            let ends_first =
                |link: (usize, usize)| link.0 < *start && *start < link.1 && link.1 < *end;
            let markdown = self.markdown.first().copied();
            let void = ends_first(self.last_wikilink)
                || markdown.is_some_and(|link| ends_first(link) && !self.is_in_kept(link.0));
            if !void {
                self.kept.push((*start, *end));
            }
        }
    }

    fn is_in_kept(&self, at: usize) -> bool {
        let next = self.kept.partition_point(|&(_, end)| end <= at);
        self.kept.get(next).is_some_and(|&(start, _)| start <= at)
    }
}

/// `true` when offset `pos` is preceded by an odd number of `\`
/// backslashes (so the bracket is CommonMark-escaped).
pub(crate) fn is_escaped_at(bytes: &[u8], pos: usize) -> bool {
    let mut count = 0usize;
    let mut j = pos;
    while j > 0 && bytes[j - 1] == b'\\' {
        count += 1;
        j -= 1;
    }
    count % 2 == 1
}

/// What lies ahead of a `[[`, so that one with no end or no target is turned
/// down without reading its body (#2310). Each search keeps its answer until
/// the scan has passed it.
#[derive(Default)]
struct WikilinkLookahead {
    close: NextMatch,
    /// A line end or another `[[`: either ends an open link.
    cut: NextMatch,
    pipe: NextMatch,
    hash: NextMatch,
}

impl WikilinkLookahead {
    /// The `]]` that ends the wikilink whose body begins at `body_start`, and
    /// whether the link names a note. `[[#Part]]` doesn't.
    ///
    /// `None` when there's no `]]` before the next hard line break or
    /// end-of-source: unbalanced brackets are deliberately left as plain text
    /// rather than swallowing the rest of the file, which matches the way
    /// Obsidian's renderer + index treat them. `None` too when another `[[`
    /// comes first, also after a `|`: whoever leaves a link open and types
    /// `[[b]]` after it means the second one (#2361). Also `None` for a link to
    /// nothing, `[[]]` or `[[|text]]`. `body_start` must go up from call to
    /// call.
    fn body_end(&mut self, source: &str, body_start: usize) -> Option<(usize, bool)> {
        let bytes = source.as_bytes();
        let len = bytes.len();
        let close = self
            .close
            .at_or_after(body_start, len, |&p| bytes[p..].starts_with(b"]]"))?;
        let cut = self.cut.at_or_after(body_start, len, |&p| {
            bytes[p] == b'\n' || bytes[p..].starts_with(b"[[")
        });
        if cut.is_some_and(|at| at < close) {
            return None;
        }

        // An empty target, by the rules of `split_wikilink_body`: nothing but
        // space before the `|`, or before the anchor. `^` starts an anchor
        // only when the segment has no `#`.
        let segment_end = self
            .pipe
            .at_or_after(body_start, len, |&p| bytes[p] == b'|')
            .map_or(close, |pipe| pipe.min(close));
        let (segment, _) = split_at_bar(&source[body_start..close], segment_end - body_start);
        let first = segment
            .chars()
            .inspect(|_| add_steps(1))
            .find(|c| !c.is_whitespace())?;
        let has_target = match first {
            '#' => false,
            '^' => self
                .hash
                .at_or_after(body_start, len, |&p| bytes[p] == b'#')
                .is_some_and(|hash| hash < segment_end),
            _ => true,
        };
        Some((close, has_target))
    }
}

/// Parse the wikilink whose `[[` is at `start` and whose `]]` is at
/// `body_end`. [`WikilinkLookahead::body_end`] has ruled out an empty target,
/// so each body is read here once: the scan goes on after it.
fn try_parse_wikilink(
    source: &str,
    bytes: &[u8],
    start: usize,
    body_end: usize,
) -> Option<ParsedLink> {
    // Embed prefix: an UNESCAPED `!` immediately before the opening `[[`.
    let is_embed = start > 0 && bytes[start - 1] == b'!' && !is_escaped_at(bytes, start - 1);
    let span_start = if is_embed { start - 1 } else { start };

    let body = &source[start + 2..body_end];
    add_steps(body.len());
    let (target, display, anchor) = split_wikilink_body(body);
    if target.is_empty() {
        return None;
    }
    Some(ParsedLink {
        kind: LinkKind::Wikilink,
        target_raw: target,
        display_text: display,
        anchor,
        span_start,
        span_end: body_end + 2,
        is_embed,
        is_external: false,
    })
}

/// A link without a note, whose `[[` is at `start` and which ends at `end`.
/// `None` if it names no place either (`[[#]]`).
pub(crate) fn parse_link_to_a_part(source: &str, start: usize, end: usize) -> Option<ParsedLink> {
    let bytes = source.as_bytes();
    let is_embed = start > 0 && bytes[start - 1] == b'!' && !is_escaped_at(bytes, start - 1);
    let (target_raw, display_text, anchor) = split_wikilink_body(&source[start + 2..end - 2]);
    anchor.is_some().then_some(ParsedLink {
        kind: LinkKind::Wikilink,
        target_raw,
        display_text,
        anchor,
        span_start: start - usize::from(is_embed),
        span_end: end,
        is_embed,
        is_external: false,
    })
}

/// The body of a wikilink before its bar, and the text after it.
///
/// The bar is the first `|`. In a table cell it has to be typed as `\|`, so a
/// backslash right before it belongs to the bar, not to the target (#2359).
/// That holds outside tables too, as in Obsidian, so that the scan needs no
/// tables. A later `\|` is part of the text.
fn split_body(body: &str) -> (&str, Option<&str>) {
    split_at_bar(body, body.find('|').unwrap_or(body.len()))
}

/// [`split_body`] when the place of the bar is known: `bar` is the end of
/// `body` if it has none.
fn split_at_bar(body: &str, bar: usize) -> (&str, Option<&str>) {
    let before = &body[..bar];
    match body[bar..].strip_prefix('|') {
        Some(text) => (before.strip_suffix('\\').unwrap_or(before), Some(text)),
        None => (before, None),
    }
}

/// The wikilink body's TARGET SEGMENT with its anchor still attached —
/// everything before the bar, trimmed.
///
/// [`split_wikilink_body`] returns the anchor-CUT target (what the
/// resolver matches on); the reading pipeline additionally needs the
/// authored anchor-attached form (`Note#Sec`) because that is what the
/// activation router carries. Both come from [`split_body`] so the
/// two forms can never disagree about where the alias starts (#967).
pub(crate) fn wikilink_target_segment(body: &str) -> String {
    split_body(body).0.trim().to_string()
}

/// Split a wikilink body (text between `[[` and `]]`) into
/// `(target, display, anchor)`.
///
/// Order of split: [`split_body`] separates display from target; then `#`
/// or `^` on the target side separates the anchor. Anchor `#`/`^` on
/// the display side stays as literal display text.
pub(crate) fn split_wikilink_body(body: &str) -> (String, Option<String>, Option<LinkAnchor>) {
    let (target_segment, display) = split_body(body);
    let target_segment = target_segment.trim().to_string();
    let display = display.map(|text| text.trim().to_string());

    // Heading-style anchor takes priority over block-ref because
    // Obsidian treats `[[note#heading^block]]` as a heading anchor
    // with a literal `^block` suffix — we mirror that by checking
    // `#` first. The one exception: `#` immediately followed by `^`
    // is Obsidian's canonical block-ref syntax (`[[note#^block]]`,
    // #413) and parses as a Block anchor, same as the bare
    // `[[note^block]]` legacy form.
    let (target, anchor) = if let Some(idx) = target_segment.find('#') {
        let target = target_segment[..idx].trim().to_string();
        let anchor = parse_anchor_after_hash(&target_segment[idx + 1..]);
        (target, anchor)
    } else if let Some(idx) = target_segment.find('^') {
        let target = target_segment[..idx].trim().to_string();
        let anchor_raw = target_segment[idx + 1..].trim().to_string();
        let anchor = if anchor_raw.is_empty() {
            None
        } else {
            Some(LinkAnchor::Block(anchor_raw))
        };
        (target, anchor)
    } else {
        (target_segment, None)
    };

    // Normalize empty display to None so downstream callers don't have
    // to distinguish "no pipe" from "empty after pipe".
    let display = display.filter(|d| !d.is_empty());
    (target, display, anchor)
}

/// Parse the anchor text that follows a `#` into a `LinkAnchor`.
///
/// `anchor_raw` is everything after the `#` (the `#` itself already
/// stripped). Shared by wikilink and Markdown extraction so both
/// families split fragments identically:
/// - `sec` → `Heading("sec")`
/// - `^blk` → `Block("blk")` (Obsidian's canonical block-ref syntax,
///   #413)
/// - empty (`#`) or bare `^` (`#^`) → `None`
fn parse_anchor_after_hash(anchor_raw: &str) -> Option<LinkAnchor> {
    let anchor_raw = anchor_raw.trim();
    if anchor_raw.is_empty() {
        None
    } else if let Some(block_raw) = anchor_raw.strip_prefix('^') {
        let block = block_raw.trim();
        if block.is_empty() {
            None
        } else {
            Some(LinkAnchor::Block(block.to_string()))
        }
    } else {
        Some(LinkAnchor::Heading(anchor_raw.to_string()))
    }
}

/// The scanner as it was before #2310: it searches again from every `[[`.
/// Slow, and the reference for what the scan must find.
#[cfg(test)]
mod oracle {
    use super::*;

    pub(super) fn scan_wikilinks(source: &str, code_ranges: &[(usize, usize)]) -> Vec<ParsedLink> {
        let bytes = source.as_bytes();
        let mut links = Vec::new();
        let mut i = 0;
        while i + 1 < bytes.len() {
            if bytes[i] == b'['
                && bytes[i + 1] == b'['
                && !is_escaped_at(bytes, i)
                && !in_any_range(i, code_ranges)
                && let Some(parsed) = try_parse_wikilink(source, bytes, i)
            {
                let span_end = parsed.span_end;
                links.push(parsed);
                i = span_end;
                continue;
            }
            i += 1;
        }
        links
    }

    fn in_any_range(pos: usize, ranges: &[(usize, usize)]) -> bool {
        ranges.iter().any(|(s, e)| pos >= *s && pos < *e)
    }

    fn try_parse_wikilink(source: &str, bytes: &[u8], start: usize) -> Option<ParsedLink> {
        // `start` points at the first `[`. The second `[` is `start + 1`.
        let body_start = start + 2;
        let mut i = body_start;
        while i + 1 < bytes.len() {
            // Hard line break interrupts an open wikilink. This matches
            // the way Obsidian's renderer + index treat unclosed brackets.
            if bytes[i] == b'\n' {
                return None;
            }
            // So does a second `[[` (#2361).
            if bytes[i] == b'[' && bytes[i + 1] == b'[' {
                return None;
            }
            if bytes[i] == b']' && bytes[i + 1] == b']' {
                let body_end = i;
                let span_end = i + 2;
                // Embed prefix: an UNESCAPED `!` immediately before the
                // opening `[[`.
                let is_embed =
                    start > 0 && bytes[start - 1] == b'!' && !is_escaped_at(bytes, start - 1);
                let span_start = if is_embed { start - 1 } else { start };

                let body = &source[body_start..body_end];
                let (target, display, anchor) = split_wikilink_body(body);
                // Empty target is treated as "not a real wikilink" — `[[]]`
                // shouldn't show up in the link graph. The text stays in
                // the source unchanged because we just skip emitting it.
                if target.is_empty() {
                    return None;
                }
                return Some(ParsedLink {
                    kind: LinkKind::Wikilink,
                    target_raw: target,
                    display_text: display,
                    anchor,
                    span_start,
                    span_end,
                    is_embed,
                    is_external: false,
                });
            }
            i += 1;
        }
        None
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::forward_scan::{assert_linear, assert_steady};
    use proptest::prelude::*;

    fn scan_wikilinks(source: &str, code: &[(usize, usize)]) -> Vec<ParsedLink> {
        scan_wikilinks_and_formulas(source, code, &[], &[]).links
    }

    #[derive(Default)]
    struct RecordingEventSink {
        events: Vec<String>,
        wikilinks: Vec<ParsedLink>,
    }

    impl MarkdownEventSink for RecordingEventSink {
        fn observe_event(&mut self, event: &Event<'_>) {
            self.events.push(format!("{event:?}"));
        }

        fn observe_links(&mut self, links: &[ParsedLink]) {
            let wikilinks = links.iter().filter(|link| link.kind == LinkKind::Wikilink);
            self.wikilinks.extend(wikilinks.cloned());
        }

        fn is_satisfied(&self) -> bool {
            false
        }
    }

    #[derive(Default)]
    struct InitiallySatisfiedSink {
        observed_events: usize,
    }

    impl MarkdownEventSink for InitiallySatisfiedSink {
        fn observe_event(&mut self, _event: &Event<'_>) {
            self.observed_events += 1;
        }

        fn is_satisfied(&self) -> bool {
            true
        }
    }

    fn target(link: &ParsedLink) -> &str {
        &link.target_raw
    }

    #[test]
    fn shared_event_extraction_is_output_compatible_and_forwards_drained_inline_events_once() {
        let source = "[**bold\nsoft** `code`](target.md) and ![*alt*](img.png) [[Wiki|Alias]]";
        let expected_links = extract_links(source);
        let expected_events: Vec<String> = Parser::new_ext(source, Options::ENABLE_STRIKETHROUGH)
            .map(|event| format!("{event:?}"))
            .collect();

        let mut sink = RecordingEventSink::default();
        let actual_links = extract_links_with_event_sink(source, &mut sink);

        assert_eq!(actual_links, expected_links);
        assert_eq!(sink.events, expected_events);
        assert!(sink.events.iter().any(|event| event.contains("SoftBreak")));
        assert!(sink.events.iter().any(|event| event.contains("Code")));
        assert!(sink.events.iter().any(|event| event.contains("alt")));
        assert_eq!(sink.wikilinks.len(), 1);
        assert_eq!(sink.wikilinks[0].target_raw, "Wiki");
        assert_eq!(sink.wikilinks[0].display_text.as_deref(), Some("Alias"));
    }

    #[test]
    fn proven_linkless_satisfied_sink_observes_nothing_but_angle_autolinks_force_a_full_walk() {
        let mut linkless_sink = InitiallySatisfiedSink::default();
        assert!(extract_links_with_event_sink("plain body", &mut linkless_sink).is_empty());
        assert_eq!(linkless_sink.observed_events, 0);

        let mut autolink_sink = InitiallySatisfiedSink::default();
        let links = extract_links_with_event_sink(
            "<https://example.com> and <person@example.com>",
            &mut autolink_sink,
        );
        assert_eq!(links.len(), 2);
        assert!(links.iter().all(|link| link.kind == LinkKind::Markdown));
        assert!(autolink_sink.observed_events > 0);
    }

    #[test]
    fn every_bracket_led_link_family_bypasses_the_linkless_shortcut() {
        let fixtures = [
            ("[inline](inline.md)", "inline.md"),
            ("[full][ref]\n\n[ref]: full.md", "full.md"),
            ("[collapsed][]\n\n[collapsed]: collapsed.md", "collapsed.md"),
            ("[shortcut]\n\n[shortcut]: shortcut.md", "shortcut.md"),
            ("![image](image.png)", "image.png"),
            ("[[Wiki|label]]", "Wiki"),
        ];

        for (source, target) in fixtures {
            let mut sink = InitiallySatisfiedSink::default();
            let links = extract_links_with_event_sink(source, &mut sink);
            assert_eq!(links.len(), 1, "source={source:?}");
            assert_eq!(links[0].target_raw, target, "source={source:?}");
            assert!(sink.observed_events > 0, "source={source:?}");
        }
    }

    proptest! {
        #[test]
        fn proven_linkless_fast_path_matches_forced_full_extraction(
            source in "[^\\[<]{0,2000}"
        ) {
            prop_assert_eq!(extract_links(&source), extract_links_forced_full(&source));
        }
    }

    // --- Wikilink shapes ---

    #[test]
    fn plain_wikilink() {
        let links = extract_links("see [[Alpha]] for context");
        assert_eq!(links.len(), 1);
        let link = &links[0];
        assert_eq!(link.kind, LinkKind::Wikilink);
        assert_eq!(target(link), "Alpha");
        assert!(link.display_text.is_none());
        assert!(link.anchor.is_none());
        assert!(!link.is_embed);
        assert!(!link.is_external);
        assert_eq!(
            &"see [[Alpha]] for context"[link.span_start..link.span_end],
            "[[Alpha]]"
        );
    }

    #[test]
    fn wikilink_with_display_text() {
        let links = extract_links("[[Alpha|the first one]] arrives");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "Alpha");
        assert_eq!(links[0].display_text.as_deref(), Some("the first one"));
    }

    #[test]
    fn wikilink_with_heading_anchor() {
        let links = extract_links("[[Alpha#Introduction]]");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "Alpha");
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Heading("Introduction".to_string()))
        );
    }

    #[test]
    fn wikilink_with_block_anchor() {
        let links = extract_links("[[Alpha^abc123]]");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "Alpha");
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Block("abc123".to_string()))
        );
    }

    #[test]
    fn wikilink_with_obsidian_block_anchor() {
        // `[[note#^block]]` is Obsidian's canonical block-ref syntax
        // (#413) — must parse as a Block anchor, never
        // Heading("^block").
        let links = extract_links("[[Whipped cream#^method-step-2]]");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "Whipped cream");
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Block("method-step-2".to_string()))
        );
    }

    #[test]
    fn embed_with_obsidian_block_anchor() {
        let links = extract_links("![[Whipped cream#^method-step-2]]");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_embed);
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Block("method-step-2".to_string()))
        );
    }

    #[test]
    fn wikilink_heading_with_caret_suffix_stays_heading() {
        // Obsidian: `#heading^x` is a heading anchor with a literal
        // `^x` suffix. Only an immediate `#^` is a block ref.
        let links = extract_links("[[Alpha#Intro^tail]]");
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Heading("Intro^tail".to_string()))
        );
    }

    #[test]
    fn wikilink_bare_hash_caret_parses_as_no_anchor() {
        // Degenerate `[[Alpha#^]]` — empty block id collapses to no
        // anchor, mirroring the existing empty-heading behavior.
        let links = extract_links("[[Alpha#^]]");
        assert_eq!(target(&links[0]), "Alpha");
        assert_eq!(links[0].anchor, None);
    }

    #[test]
    fn wikilink_with_anchor_and_display() {
        let links = extract_links("[[Alpha#Intro|the intro]]");
        assert_eq!(target(&links[0]), "Alpha");
        assert_eq!(links[0].display_text.as_deref(), Some("the intro"));
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Heading("Intro".to_string()))
        );
    }

    #[test]
    fn wikilink_embed_prefix_sets_flag() {
        let links = extract_links("![[Diagram]]");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_embed);
        assert_eq!(target(&links[0]), "Diagram");
        assert_eq!(
            &"![[Diagram]]"[links[0].span_start..links[0].span_end],
            "![[Diagram]]"
        );
    }

    #[test]
    fn escaped_brackets_do_not_produce_a_link() {
        let links = extract_links(r"this is \[\[not-a-link\]\] really");
        assert!(links.is_empty(), "expected no links, got {:?}", links);
    }

    #[test]
    fn unbalanced_brackets_at_line_break_are_skipped() {
        // The scanner gives up at a newline so an unclosed `[[` doesn't
        // swallow the rest of the file.
        let links = extract_links("[[unclosed\nnext paragraph [[Alpha]]");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "Alpha");
    }

    #[test]
    fn empty_target_is_not_a_link() {
        let links = extract_links("here [[]] and [[ ]] should both vanish");
        assert!(links.is_empty(), "expected no links, got {:?}", links);
    }

    /// #2359: in a table cell the bar has to be typed as `\|`. As in Obsidian
    /// 1.16.2, the backslash is no part of the target, in a table or not.
    #[test]
    fn a_backslash_before_the_bar_is_no_part_of_the_target() {
        let heading = |text: &str| Some(LinkAnchor::Heading(text.to_string()));
        let block = |text: &str| Some(LinkAnchor::Block(text.to_string()));
        for (link, target, anchor, display) in [
            (r"[[Other\|words]]", "Other", None, Some("words")),
            (r"![[pic.png\|200]]", "pic.png", None, Some("200")),
            (r"[[Other \| words ]]", "Other", None, Some("words")),
            (
                r"[[Other#Part\|words]]",
                "Other",
                heading("Part"),
                Some("words"),
            ),
            (r"[[Other#^id\|words]]", "Other", block("id"), Some("words")),
            (r"[[Other^id\|words]]", "Other", block("id"), Some("words")),
            (r"[[Other\|]]", "Other", None, None),
            // Only the first bar is a mark, and only one backslash is its own.
            (r"[[Other\|a\|b]]", "Other", None, Some(r"a\|b")),
            (r"[[Other|a\|b]]", "Other", None, Some(r"a\|b")),
            (r"[[Other\\|words]]", r"Other\", None, Some("words")),
        ] {
            for source in [
                format!("Para {link} here."),
                format!("| a | b |\n| - | - |\n| {link} | x |\n"),
            ] {
                let links = extract_links(&source);
                assert_eq!(links.len(), 1, "{source:?}");
                let found = &links[0];
                assert_eq!(found.target_raw, target, "{source:?}");
                assert_eq!(found.anchor, anchor, "{source:?}");
                assert_eq!(found.display_text.as_deref(), display, "{source:?}");
                assert_eq!(&source[found.span_start..found.span_end], link);
            }
        }
        // Nothing but the backslash is no target.
        for source in [r"[[\|words]]", r"[[ \|words]]"] {
            assert!(extract_links(source).is_empty(), "{source:?}");
        }
        assert_eq!(wikilink_target_segment(r"Other#Part\|words"), "Other#Part");
    }

    /// #2361: as in Obsidian 1.16.2, a `[[` that is left open takes nothing
    /// from the link after it.
    #[test]
    fn a_second_opener_ends_the_first_link() {
        for (source, expected) in [
            ("See [[a [[b]] and [[c]].", vec!["[[b]]", "[[c]]"]),
            ("See [[a\n[[b]] x", vec!["[[b]]"]),
            ("See [[a#h [[b]] y.", vec!["[[b]]"]),
            ("See [[a|x [[b]] y.", vec!["[[b]]"]),
            ("See ![[a ![[b]] y.", vec!["![[b]]"]),
            ("See [[a [[b [[c|d]] y.", vec!["[[c|d]]"]),
            // Three brackets are one opener and a bracket.
            ("See [[[b]] y.", vec!["[[[b]]"]),
            ("See [[[[b]] y.", vec!["[[[b]]"]),
            ("See [[a [b]] y.", vec!["[[a [b]]"]),
            // One that opens nothing still ends the first.
            (r"See [[a \[[b]] y.", vec![]),
            ("See [[a `[[` b]] y.", vec![]),
            ("See [[a [[]] y.", vec![]),
        ] {
            let links = extract_links(source);
            let texts: Vec<_> = links
                .iter()
                .map(|link| &source[link.span_start..link.span_end])
                .collect();
            assert_eq!(texts, expected, "{source:?}");
        }
    }

    // --- Markdown shapes ---

    #[test]
    fn markdown_relative_path_link() {
        let links = extract_links("see [intro](notes/intro.md)");
        assert_eq!(links.len(), 1);
        let link = &links[0];
        assert_eq!(link.kind, LinkKind::Markdown);
        assert_eq!(target(link), "notes/intro.md");
        assert_eq!(link.display_text.as_deref(), Some("intro"));
        assert!(!link.is_external);
    }

    #[test]
    fn markdown_url_is_flagged_external() {
        let links = extract_links("[example](https://example.com)");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_external);
        assert_eq!(target(&links[0]), "https://example.com");
    }

    #[test]
    fn markdown_mailto_is_external() {
        let links = extract_links("ping me: [you](mailto:me@example.com)");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_external);
    }

    #[test]
    fn markdown_fragment_only_is_external() {
        // `#intro` is an in-document anchor, not a vault file. The
        // backlinks table doesn't want a phantom edge from a note to
        // itself.
        let links = extract_links("jump to [intro](#intro)");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_external);
        assert_eq!(target(&links[0]), "#intro");
    }

    #[test]
    fn markdown_windows_drive_letter_is_internal() {
        // `C:\foo\bar.md` is a filesystem path, not a URL scheme.
        // looks_external requires scheme length >= 2 so single-letter
        // drive references stay internal for #49's resolver.
        let links = extract_links("[file](C:\\notes\\intro.md)");
        assert_eq!(links.len(), 1);
        assert!(!links[0].is_external, "got {:?}", links[0]);
    }

    #[test]
    fn markdown_numeric_leading_filename_with_colon_is_internal() {
        // `2024:report.md` is a valid POSIX filename. RFC 3986 says
        // scheme must start with ALPHA, so the digit-leading segment
        // before the colon doesn't count as a scheme and the link
        // stays internal for #49's resolver.
        let links = extract_links("[file](2024:report.md)");
        assert_eq!(links.len(), 1);
        assert!(!links[0].is_external, "got {:?}", links[0]);
    }

    #[test]
    fn markdown_alpha_leading_scheme_filename_is_external() {
        // Locks in the deliberate trade-off: `notes:2024.md` looks
        // syntactically like a URL with scheme `notes`, so we treat
        // it as external. POSIX allows this as a filename but it's
        // ambiguous; users who want a vault-relative link should
        // write `notes/2024.md` or `./notes:2024.md`. Documenting
        // the behavior here so future refactors don't silently flip
        // the classification.
        let links = extract_links("[file](notes:2024.md)");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_external);
    }

    #[test]
    fn escaped_embed_prefix_does_not_set_embed_flag() {
        // `\!` escapes the bang, so what follows is a plain wikilink,
        // not an embed — and the span shouldn't include the escaped
        // bang either.
        let source = r"\![[Alpha]]";
        let links = extract_links(source);
        assert_eq!(links.len(), 1);
        assert!(!links[0].is_embed);
        // span starts at the `[` after the escaped `\!`, not at the
        // `\` or `!`.
        assert_eq!(&source[links[0].span_start..links[0].span_end], "[[Alpha]]");
    }

    #[test]
    fn markdown_heading_fragment_splits_into_anchor() {
        let links = extract_links("see [t](note.md#sec)");
        assert_eq!(links.len(), 1);
        assert_eq!(links[0].kind, LinkKind::Markdown);
        assert_eq!(target(&links[0]), "note.md");
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Heading("sec".to_string()))
        );
        assert!(!links[0].is_external);
    }

    #[test]
    fn markdown_block_fragment_splits_into_anchor() {
        let links = extract_links("see [t](note.md#^blk)");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "note.md");
        assert_eq!(links[0].anchor, Some(LinkAnchor::Block("blk".to_string())));
    }

    #[test]
    fn markdown_image_fragment_splits_into_anchor() {
        let links = extract_links("![a](note.md#sec)");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_embed);
        assert_eq!(target(&links[0]), "note.md");
        assert_eq!(
            links[0].anchor,
            Some(LinkAnchor::Heading("sec".to_string()))
        );
    }

    #[test]
    fn markdown_empty_fragment_yields_no_anchor() {
        let links = extract_links("see [t](note.md#)");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "note.md");
        assert_eq!(links[0].anchor, None);
    }

    #[test]
    fn markdown_external_url_with_fragment_stays_verbatim() {
        // The fragment splitter only runs on internal destinations, so a
        // URL keeps its `#y` in target_raw and gets no anchor.
        let links = extract_links("[t](https://x.com#y)");
        assert_eq!(links.len(), 1);
        assert!(links[0].is_external);
        assert_eq!(target(&links[0]), "https://x.com#y");
        assert_eq!(links[0].anchor, None);
    }

    #[test]
    fn markdown_caret_in_path_is_not_split() {
        // `^` is a legal path character in a Markdown destination — only
        // `#` opens an anchor.
        let links = extract_links("[t](notes/a^b.md)");
        assert_eq!(links.len(), 1);
        assert_eq!(target(&links[0]), "notes/a^b.md");
        assert_eq!(links[0].anchor, None);
    }

    #[test]
    fn markdown_image_is_embed() {
        let links = extract_links("![alt](images/cover.png)");
        assert_eq!(links.len(), 1);
        let link = &links[0];
        assert_eq!(link.kind, LinkKind::Markdown);
        assert!(link.is_embed);
        assert_eq!(target(link), "images/cover.png");
        assert_eq!(link.display_text.as_deref(), Some("alt"));
    }

    // --- Mixed + code-block exclusion ---

    #[test]
    fn mixed_wikilink_and_markdown_in_same_file() {
        let source = "intro [[Alpha]] and a [link](Beta.md) here.";
        let links = extract_links(source);
        assert_eq!(links.len(), 2);
        // Document order: Alpha's [[ comes before Beta's [.
        assert_eq!(links[0].kind, LinkKind::Wikilink);
        assert_eq!(target(&links[0]), "Alpha");
        assert_eq!(links[1].kind, LinkKind::Markdown);
        assert_eq!(target(&links[1]), "Beta.md");
    }

    #[test]
    fn mixed_returned_in_document_order_by_span_start() {
        let source = "[[Alpha]] then [link](Beta.md)";
        let links = extract_links(source);
        assert_eq!(links.len(), 2);
        assert!(links[0].span_start < links[1].span_start);
        assert_eq!(target(&links[0]), "Alpha");
        assert_eq!(target(&links[1]), "Beta.md");
    }

    #[test]
    fn fenced_code_block_suppresses_wikilink_scan() {
        let source = "before\n\n```\n[[NotALink]]\n```\n\nafter [[Real]]";
        let links = extract_links(source);
        assert_eq!(links.len(), 1, "got {:?}", links);
        assert_eq!(target(&links[0]), "Real");
    }

    #[test]
    fn inline_code_suppresses_wikilink_scan() {
        let source = "use `[[NotALink]]` syntax — see [[Real]]";
        let links = extract_links(source);
        assert_eq!(links.len(), 1, "got {:?}", links);
        assert_eq!(target(&links[0]), "Real");
    }

    #[test]
    fn indented_code_block_suppresses_wikilink_scan() {
        let source = "intro\n\n    [[NotALink]]\n\nafter [[Real]]";
        let links = extract_links(source);
        assert_eq!(links.len(), 1, "got {:?}", links);
        assert_eq!(target(&links[0]), "Real");
    }

    #[test]
    fn span_offsets_round_trip_to_source() {
        let source = "alpha [[Beta]] and ![[Embed]] and [md](Gamma.md)";
        let links = extract_links(source);
        assert_eq!(links.len(), 3);
        for link in &links {
            let slice = &source[link.span_start..link.span_end];
            match link.kind {
                LinkKind::Wikilink if link.is_embed => assert!(slice.starts_with("![[")),
                LinkKind::Wikilink => assert!(slice.starts_with("[[")),
                LinkKind::Markdown => assert!(slice.starts_with("[") || slice.starts_with("!")),
            }
        }
    }

    // --- Frontmatter handling (#235) -------------------------------

    #[test]
    fn extract_links_skips_yaml_frontmatter() {
        // A wikilink value inside a YAML scalar would have been
        // emitted as a ParsedLink pre-fix, feeding the backlinks
        // graph from the property block. With the skip, only the
        // body's link counts.
        let source = "---\n\
            related: \"[[Other Note]]\"\n\
            url: \"[md-in-yaml](https://example.com)\"\n\
            ---\n\n\
            body [[Real]] paragraph\n";
        let links = extract_links(source);
        assert_eq!(links.iter().map(target).collect::<Vec<_>>(), vec!["Real"]);
    }

    #[test]
    fn extract_links_span_offsets_remain_in_source_coordinates_after_skip() {
        // Critical: callers (links_db's `snippet_around`) index into
        // the original source using the emitted offsets. The
        // frontmatter-skip rewrite must shift offsets back into the
        // full source's coordinate space, not the body slice's.
        let source = "---\nkey: value\n---\n\nbody [[Alpha]] suffix\n";
        let links = extract_links(source);
        assert_eq!(links.len(), 1);
        let link = &links[0];
        assert_eq!(
            &source[link.span_start..link.span_end],
            "[[Alpha]]",
            "span_start/span_end must point into the full source after frontmatter skip"
        );
    }

    #[test]
    fn extract_links_passthrough_with_no_frontmatter() {
        // Fast-path regression: a plain body should produce the
        // same links as before with no offset shift.
        let source = "alpha [[Beta]] gamma";
        let links = extract_links(source);
        assert_eq!(links.len(), 1);
        assert_eq!(links[0].span_start, 6);
        assert_eq!(&source[links[0].span_start..links[0].span_end], "[[Beta]]");
    }

    #[test]
    fn extract_links_passthrough_with_open_frontmatter_without_close() {
        // Mid-edit shape: leading `---` but no closing `---`.
        // body_after_frontmatter is a no-op, so the link inside
        // the unterminated YAML still gets emitted. Today's
        // pulldown-cmark behaviour stands.
        let source = "---\nrelated: \"[[Other Note]]\"\n\n[[Real]]\n";
        let links = extract_links(source);
        // Both links present because no frontmatter was detected.
        let targets: Vec<&str> = links.iter().map(target).collect();
        assert!(targets.contains(&"Other Note"));
        assert!(targets.contains(&"Real"));
    }

    /// #2310: an opener that comes to nothing must not read the rest of the
    /// line again.
    #[test]
    fn wikilink_scan_reads_each_byte_a_fixed_number_of_times() {
        const N: usize = 4_000;
        let inputs = [
            ("unclosed", "[".repeat(N)),
            ("unclosed, with text", "[[a ".repeat(N)),
            ("no target, alias", format!("{}]]", "[[|".repeat(N))),
            ("no target, heading", format!("{}]]", "[[#".repeat(N))),
            ("no target, block", format!("{}]]", "[[^".repeat(N))),
            ("a `#` after the end", format!("{}]] #|", "[[^".repeat(N))),
            ("one link around all", format!("{}]]", "[[a".repeat(N))),
            ("lines", "[[a\n".repeat(N)),
        ];
        for (name, source) in &inputs {
            assert_linear(name, source, |s| scan_wikilinks(s, &[]));
        }
    }

    /// The code ranges are passed once, not searched for every `[[`.
    #[test]
    fn wikilink_scan_takes_the_same_steps_for_each_byte_between_code() {
        assert_steady(
            "code and links",
            1_000,
            |n| "`x` [[a]]\n".repeat(n),
            |s| {
                let code: Vec<_> = s
                    .match_indices("`x`")
                    .map(|(at, m)| (at, at + m.len()))
                    .collect();
                scan_wikilinks(s, &code)
            },
        );
    }

    /// Every short text after a `[[`, over the characters the scan looks at.
    #[test]
    fn wikilink_scan_matches_the_old_one_on_every_short_text() {
        crate::forward_scan::for_each_text("[]|#^\\a \n", 6, |text| {
            let text = format!("[[{text}");
            assert_eq!(
                scan_wikilinks(&text, &[]),
                oracle::scan_wikilinks(&text, &[]),
                "{text:?}"
            );
        });
    }

    #[test]
    fn wikilink_scan_matches_the_old_one_on_random_notes() {
        let part = prop::sample::select(vec![
            "[", "[[", "[[", "]]", "]]", "]", "|", "\\|", "#", "^", "#^", "!", "\\", "`", "```\n",
            "\n", "\r\n", " ", "\u{a0}", "\u{3000}", "é", "Note",
        ]);
        proptest!(|(parts in prop::collection::vec(part, 0..60))| {
            let text = parts.concat();
            let code = crate::citations::collect_code_ranges(&text);
            prop_assert_eq!(scan_wikilinks(&text, &code), oracle::scan_wikilinks(&text, &code));
        });
    }

    // --- Formulas (#2308) ---

    /// Each formula is followed by a real link, which has to stay.
    #[test]
    fn nothing_in_a_formula_is_a_link() {
        for formula in [
            "$[f](x)$",
            "$$[f](x)$$",
            "text $[f](x)$, and more",
            "$![f](x.png)$",
            "$[[x]]$",
            "$![[x]]$",
            "$<https://e.org/x>$",
            "$$\n[f](x) + [[x]]\n$$",
            "$$\n[f](x)\n\n[[x]]\n$$",
            "> $$\n> [f](x) + [[x]]\n> $$",
            "- $$\n  [f](x) + [[x]]\n  $$",
            "$$\r\n[f](x)\r\n\r\n[[x]]\r\n$$",
            "$a `b` [f](x)$",
        ] {
            for real in ["\n\n[[Real]]", "\n\n[r](Real)", "\n\n$y$ [[Real]] $z$"] {
                let source = format!("{formula}{real}\n");
                let links = extract_links(&source);
                let targets: Vec<_> = links.iter().map(target).collect();
                assert_eq!(targets, ["Real"], "{source:?}");
            }
        }
    }

    /// The text of a link is drained by itself, so its code is easy to miss.
    #[test]
    fn code_in_the_text_of_a_link_holds_no_link() {
        for source in [
            "[`[[no]]` x](Real)",
            "![`[[no]]`](Real)",
            "[**`[[no]]`**](Real)",
            "[![`[[no]]`](no)](Real)",
        ] {
            let links = extract_links(source);
            let targets: Vec<_> = links.iter().map(target).collect();
            assert_eq!(targets, ["Real"], "{source:?}");
        }
    }

    /// A formula and a link are each passed once, whichever begins first.
    #[test]
    fn links_among_formulas_take_the_same_steps_for_each_byte() {
        for unit in [
            "$x$ [[a]]\n",
            "$[[a]]$ [[b]] [c](d)\n",
            "[[a$b]] [[c$d]]\n",
            "[x](a$b) [y](c$d)\n",
            "$$\n[[a]]\n\n$$\n\n",
        ] {
            assert_steady(unit, 1_000, |n| unit.repeat(n), extract_links);
        }
    }

    /// The plainest form of the sweep: go through the text once for every
    /// candidate and every link, in order, and let whichever begins first win.
    fn naive_links_and_formulas(
        source: &str,
        code: &[(usize, usize)],
        candidates: &[(usize, usize)],
        markdown: &[(usize, usize)],
    ) -> (Vec<ParsedLink>, Vec<(usize, usize)>) {
        let holds = |ranges: &[(usize, usize)], at: usize| {
            ranges.iter().any(|&(start, end)| start <= at && at < end)
        };
        let bytes = source.as_bytes();
        let (mut links, mut formulas) = (Vec::new(), Vec::new());
        // Every link so far, of both kinds.
        let mut accepted: Vec<(usize, usize)> = Vec::new();
        let mut wikilink_end = 0;
        for at in 0..source.len() {
            for &(start, end) in candidates.iter().filter(|c| c.0 == at) {
                if !accepted
                    .iter()
                    .any(|l| l.0 < start && start < l.1 && l.1 < end)
                {
                    formulas.push((start, end));
                }
            }
            if holds(&formulas, at) {
                continue;
            }
            accepted.extend(markdown.iter().filter(|link| link.0 == at));
            if at >= wikilink_end
                && bytes[at..].starts_with(b"[[")
                && !is_escaped_at(bytes, at)
                && !holds(code, at)
                && let Some((end, true)) = WikilinkLookahead::default().body_end(source, at + 2)
                && let Some(link) = try_parse_wikilink(source, bytes, at, end)
            {
                wikilink_end = link.span_end;
                accepted.push((at, wikilink_end));
                links.push(link);
            }
        }
        (links, formulas)
    }

    #[test]
    fn links_and_formulas_match_the_plainest_form_on_random_notes() {
        let part = prop::sample::select(vec![
            "$",
            "$",
            "$",
            "$$",
            "$$\n",
            "$x$",
            "\\",
            "[[",
            "[[a$b]]",
            "[[a]]",
            "]]",
            "[x](a$b)",
            "[x](y)",
            "![$i$](j)",
            "<https://e.org/$a>",
            "[",
            "](u)",
            "`",
            "`$`",
            "\n",
            "\n\n",
            " ",
            "a",
            "5",
            "> ",
            "- ",
            "| $a | b$ |\n| - | - |\n",
        ]);
        proptest!(|(parts in prop::collection::vec(part, 0..60))| {
            let body = parts.concat();
            let walk = walk_markdown(&body, PARSE_OPTIONS, &mut NoopMarkdownEventSink, false);
            let code = walk.code;
            let spans = spans_of(&walk.links);
            let candidates = crate::math::formula_ranges(&body, Options::empty());
            let scan = scan_wikilinks_and_formulas(&body, &code, &candidates, &spans);
            prop_assert_eq!(
                (scan.links, scan.formulas),
                naive_links_and_formulas(&body, &code, &candidates, &spans)
            );
        });
    }

    /// Text that only looks like a formula hides no link: the backlinks and a
    /// rename need it. Obsidian lists these links too.
    #[test]
    fn a_dollar_that_makes_no_formula_hides_no_link() {
        for (source, expected) in [
            (
                "Cost is $$ here.\n\n[[Kept]]\n\nAnd $$ there.",
                vec!["Kept"],
            ),
            ("$HOME to [[Kept]] and $", vec!["Kept"]),
            ("Set $HOME to [[Kept]] and $PATH too.", vec!["Kept"]),
            ("$a [[Kept]] b$5", vec!["Kept"]),
            ("$5 for [[Kept]] or 6$", vec!["Kept"]),
            ("`$`[[Kept]]`$`", vec!["Kept"]),
            ("\\$a [[Kept]] b\\$", vec!["Kept"]),
            // A `$` in a link belongs to the link.
            ("[[a$b]] and [[c$d]]", vec!["a$b", "c$d"]),
            ("[x](a$b.md) and [y](c$d.md)", vec!["a$b.md", "c$d.md"]),
            ("[[a$b]] and [y](c$d.md)", vec!["a$b", "c$d.md"]),
            ("[x](a$b.md) and [[c$d]]", vec!["a$b.md", "c$d"]),
            ("[[a$b]] [k](Kept) [[c$d]]", vec!["a$b", "Kept", "c$d"]),
            ("[[$x$]] [[Kept]]", vec!["$x$", "Kept"]),
            // A formula can't leave its table cell.
            (
                "| $a | [[B]] | c$ |\n| --- | --- | --- |\n| $a | [[C]] | c$ |",
                vec!["B", "C"],
            ),
        ] {
            let links = extract_links(source);
            let targets: Vec<_> = links.iter().map(target).collect();
            assert_eq!(targets, expected, "{source:?}");
        }
    }

    #[test]
    fn a_formula_after_properties_hides_only_its_own_links() {
        let source = "---\ntitle: $a\n---\n$[f](x)$ [[Real]]\n";
        let links = extract_links(source);
        assert_eq!(links.len(), 1);
        assert_eq!(&source[links[0].span_start..links[0].span_end], "[[Real]]");
    }
}
