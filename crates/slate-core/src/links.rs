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

use pulldown_cmark::{Event, Options, Parser, Tag};

use crate::forward_scan::{NextMatch, RangeCursor, add_steps};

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

/// Internal observer for callers that can reuse the authoritative Markdown
/// event walk. The public extraction surface remains allocation-compatible by
/// installing a no-op observer.
pub(crate) trait MarkdownEventSink {
    fn observe_event(&mut self, event: &Event<'_>);

    fn observe_wikilinks(&mut self, _links: &[ParsedLink]) {}

    fn is_satisfied(&self) -> bool {
        false
    }
}

struct NoopMarkdownEventSink;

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
        let _ = walk_markdown(body, sink, true);
        return Vec::new();
    }

    // Any possible link opener requires a complete walk even when a secondary
    // observer has already collected everything it needs.
    let (md_links, code_ranges) = walk_markdown(body, sink, false);
    let wiki_links = scan_wikilinks(body, &code_ranges);
    // Report validated wikilinks before their spans shift into full-source
    // coordinates. Metadata preview rewriting operates on this same body.
    sink.observe_wikilinks(&wiki_links);

    let mut out: Vec<ParsedLink> = md_links.into_iter().chain(wiki_links).collect();
    if body_offset > 0 {
        // Shift offsets back into the original-source coordinate
        // space. No-op for the common no-frontmatter path because
        // `body_offset == 0`.
        for link in &mut out {
            link.span_start += body_offset;
            link.span_end += body_offset;
        }
    }
    // Document order so callers (and tests) can rely on positional
    // semantics without sorting at the call site.
    out.sort_by_key(|link| link.span_start);
    out
}

/// Walks the pulldown-cmark event stream once to:
/// - Emit `ParsedLink`s for Markdown link / image events.
/// - Collect byte ranges of code blocks + inline code so the wikilink
///   scanner can skip them.
fn walk_markdown<S: MarkdownEventSink>(
    source: &str,
    sink: &mut S,
    stop_when_sink_satisfied: bool,
) -> (Vec<ParsedLink>, Vec<(usize, usize)>) {
    let mut links = Vec::new();
    let mut code_ranges = Vec::new();

    let mut parser = Parser::new_ext(source, Options::ENABLE_STRIKETHROUGH).into_offset_iter();
    while let Some((event, range)) = parser.next() {
        sink.observe_event(&event);
        if stop_when_sink_satisfied && sink.is_satisfied() {
            break;
        }
        match event {
            Event::Start(Tag::Link { dest_url, .. }) => {
                let display = collect_inline_text(&mut parser, sink);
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
                links.push(ParsedLink {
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
                let display = collect_inline_text(&mut parser, sink);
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
                links.push(ParsedLink {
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
                code_ranges.push((range.start, range.end));
            }
            Event::Start(Tag::CodeBlock(_)) => {
                // CodeBlock event covers the fenced or indented block.
                // pulldown-cmark emits Text events for the body
                // separately, but the outer range covers everything;
                // collect that single range.
                code_ranges.push((range.start, range.end));
            }
            _ => {}
        }
    }
    (links, code_ranges)
}

/// Drain inline events up to the matching closing `End`, joining the
/// textual content into a single string. Used to recover the bracketed
/// display text of `[display](url)` or `![alt](src)`.
///
/// Tracks nesting depth because inline emphasis / code / nested links
/// can also emit their own End events; we stop at the End that
/// matches the outer Start the caller already consumed.
fn collect_inline_text<'a, I, S>(parser: &mut I, sink: &mut S) -> String
where
    I: Iterator<Item = (Event<'a>, std::ops::Range<usize>)>,
    S: MarkdownEventSink,
{
    let mut out = String::new();
    let mut depth = 1usize;
    for (event, _) in parser.by_ref() {
        sink.observe_event(&event);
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
/// opening `[[` falls inside a code range.
pub(crate) fn scan_wikilinks(source: &str, code_ranges: &[(usize, usize)]) -> Vec<ParsedLink> {
    let bytes = source.as_bytes();
    let mut links = Vec::new();
    let mut code = RangeCursor::new(code_ranges);
    let mut ahead = WikilinkLookahead::default();
    let mut i = 0;
    while i + 1 < bytes.len() {
        if bytes[i] == b'['
            && bytes[i + 1] == b'['
            && !is_escaped_at(bytes, i)
            && !code.contains(i)
            && let Some(body_end) = ahead.body_end(source, i + 2)
            && let Some(parsed) = try_parse_wikilink(source, bytes, i, body_end)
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

/// `true` when offset `pos` is preceded by an odd number of `\`
/// backslashes (so the bracket is CommonMark-escaped).
fn is_escaped_at(bytes: &[u8], pos: usize) -> bool {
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
    line_end: NextMatch,
    pipe: NextMatch,
    hash: NextMatch,
}

impl WikilinkLookahead {
    /// The `]]` that ends the wikilink whose body begins at `body_start`.
    ///
    /// `None` when there's no `]]` before the next hard line break or
    /// end-of-source: unbalanced brackets are deliberately left as plain text
    /// rather than swallowing the rest of the file, which matches the way
    /// Obsidian's renderer + index treat them. Also `None` when the target is
    /// empty: `[[]]` shouldn't show up in the link graph. `body_start` must go
    /// up from call to call.
    fn body_end(&mut self, source: &str, body_start: usize) -> Option<usize> {
        let bytes = source.as_bytes();
        let len = bytes.len();
        let close = self
            .close
            .at_or_after(body_start, len, |&p| bytes[p..].starts_with(b"]]"))?;
        let line_end = self
            .line_end
            .at_or_after(body_start, len, |&p| bytes[p] == b'\n');
        if line_end.is_some_and(|at| at < close) {
            return None;
        }

        // An empty target, by the rules of `split_wikilink_body`: nothing but
        // space before the `|`, or before the anchor. `^` starts an anchor
        // only when the segment has no `#`.
        let segment_end = self
            .pipe
            .at_or_after(body_start, len, |&p| bytes[p] == b'|')
            .map_or(close, |pipe| pipe.min(close));
        let first = source[body_start..segment_end]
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
        has_target.then_some(close)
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

/// The wikilink body's TARGET SEGMENT with its anchor still attached —
/// everything before the first `|`, trimmed.
///
/// [`split_wikilink_body`] returns the anchor-CUT target (what the
/// resolver matches on); the reading pipeline additionally needs the
/// authored anchor-attached form (`Note#Sec`) because that is what the
/// activation router carries. Both come from one `|` split here so the
/// two forms can never disagree about where the alias starts (#967).
pub(crate) fn wikilink_target_segment(body: &str) -> String {
    match body.find('|') {
        Some(idx) => body[..idx].trim().to_string(),
        None => body.trim().to_string(),
    }
}

/// Split a wikilink body (text between `[[` and `]]`) into
/// `(target, display, anchor)`.
///
/// Order of split: first `|` separates display from target; then `#`
/// or `^` on the target side separates the anchor. Anchor `#`/`^` on
/// the display side stays as literal display text.
pub(crate) fn split_wikilink_body(body: &str) -> (String, Option<String>, Option<LinkAnchor>) {
    let (target_segment, display) = match body.find('|') {
        Some(idx) => (
            body[..idx].trim().to_string(),
            Some(body[idx + 1..].trim().to_string()),
        ),
        None => (body.trim().to_string(), None),
    };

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

    #[derive(Default)]
    struct RecordingEventSink {
        events: Vec<String>,
        wikilinks: Vec<ParsedLink>,
    }

    impl MarkdownEventSink for RecordingEventSink {
        fn observe_event(&mut self, event: &Event<'_>) {
            self.events.push(format!("{event:?}"));
        }

        fn observe_wikilinks(&mut self, links: &[ParsedLink]) {
            self.wikilinks.extend_from_slice(links);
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
        crate::forward_scan::for_each_text("[]|#^a \n", 6, |text| {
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
            "[", "[[", "[[", "]]", "]]", "]", "|", "#", "^", "#^", "!", "\\", "`", "```\n", "\n",
            "\r\n", " ", "\u{a0}", "\u{3000}", "é", "Note",
        ]);
        proptest!(|(parts in prop::collection::vec(part, 0..60))| {
            let text = parts.concat();
            let code = crate::citations::collect_code_ranges(&text);
            prop_assert_eq!(scan_wikilinks(&text, &code), oracle::scan_wikilinks(&text, &code));
        });
    }
}
