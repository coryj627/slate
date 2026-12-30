// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Slate's own syntax in a note, with the overlaps settled (#2323).
//!
//! [`note_syntax`] lists the comments, wikilinks, embeds, Markdown links,
//! citations, tags and block ids of a note. It is for programs that show or
//! edit notes without a vault, such as Stylus. The editor's colors follow the
//! same rules, because `editor_spans` takes these items from here.
//!
//! It links no tree-sitter grammar, so a small program stays small.
//! `scripts/check-note-syntax-links.sh` checks that.
//!
//! ## Which one counts
//!
//! - A **comment** counts before everything else. It is one item from `%%` to
//!   `%%`, also over a code block, and nothing in it is an item. An item that
//!   would run into a comment is none.
//! - Nothing begins in code, a formula, HTML, or the address or title of a
//!   link.
//! - A **wikilink**, an embed or a **citation** owns all of its text, also
//!   the code in it, so `[[#Part]]` holds no tag.
//! - A **citation** in brackets is in one block, and runs into no wikilink,
//!   Markdown link or comment. If it would, only its `@key` is a citation.
//! - Only a **Markdown link** can hold other items. It is none if it lies in
//!   a wikilink: in `[[Note]]` with `[Note]: https://e.org`, the wikilink
//!   counts.
//!
//! What follows a comment is read as if the comment were a plain word: a
//! backtick, a `$` or a bracket in it pairs with nothing outside.
//!
//! ## Where the index differs
//!
//! `extract_links` and `extract_blocks` also give what is in a comment,
//! because a rename must reach the links there. And they still take a wikilink
//! or an id in HTML or in a link's address or title for one, let a backtick in
//! a comment pair with one after it, and let a citation run into a link.

use std::borrow::Cow;
use std::ops::Range;

use pulldown_cmark::Options;

use crate::citations::{CitationReference, scan_citations_between};
use crate::comments::Comments;
use crate::forward_scan::RangeCursor;
use crate::links::{BodyLinks, ParsedBody, ParsedLink, WikilinkScan, join_ranges, spans_of};

/// How the reader's Markdown parser differs from Slate's.
///
/// What is code depends on the parser. After `[^a]: text`, an empty line and
/// `%%` indented by four spaces, the `%%` is code for Slate, and text for a
/// parser that knows footnotes. A program that must hide whatever *either*
/// takes for a comment can ask once for each.
///
/// The default is Slate's own reading.
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct NoteDialect {
    /// `[^a]` and `[^a]: text`.
    pub footnotes: bool,
    /// `| a | b |`.
    pub tables: bool,
    /// `- [x] done`, so that `[x]` is no link.
    pub task_lists: bool,
}

/// What [`note_syntax`] finds.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct NoteSyntax {
    /// In the order of the note. A Markdown link comes before the items in it.
    pub items: Vec<SyntaxItem>,
    /// From here on, it is not clear where a comment ends, so whatever leaves
    /// comments out must hide everything from here to the last `%%`. Either a
    /// `%%` in a code block closed a comment, and may belong to the code; or a
    /// comment that began after text on its line closed on a later line.
    pub unclear_from: Option<usize>,
}

/// One item, with its place in the note in bytes, marks included.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SyntaxItem {
    pub range: Range<usize>,
    pub kind: SyntaxKind,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SyntaxKind {
    /// `%%text%%`.
    Comment,
    /// `[[Note]]`. For a place in the same note (`[[#Part]]`, `[[^id]]`), the
    /// target is empty.
    Wikilink(ParsedLink),
    /// `![[Note]]`, also without a target.
    Embed(ParsedLink),
    /// `[text](address)`, `[text][label]`, `<address>`, and images
    /// (`is_embed`). Only the outermost: an image in the text of a link is not
    /// listed. Its strings leave out the comments in it.
    MarkdownLink(ParsedLink),
    Citation(CitationReference),
    /// `#tag`. The name has no `#`.
    Tag(String),
    /// `^id`, if a link to it leads somewhere: the id has a block, and no
    /// better one with the same name counts instead.
    BlockId {
        id: String,
        /// The outermost paragraph, list item, quote or heading that it names.
        block: Range<usize>,
    },
}

/// List Slate's syntax in `source`.
///
/// The properties end at `body_start`. That is taken as given: nothing before
/// it is read, and nothing after it is taken for properties. Slate's own
/// answer is `source.len() - body_after_frontmatter(source).len()`.
///
/// # Panics
///
/// If `body_start` is not on a character boundary of `source`.
///
/// # Examples
///
/// ```
/// use slate_core::{NoteDialect, SyntaxKind, note_syntax};
///
/// let note = "See [[Plan#Costs]] %%not [[Draft]]%% #todo";
/// let found = note_syntax(note, 0, NoteDialect::default());
/// let texts: Vec<_> = found.items.iter().map(|item| &note[item.range.clone()]).collect();
/// assert_eq!(texts, ["[[Plan#Costs]]", "%%not [[Draft]]%%", "#todo"]);
/// assert!(matches!(&found.items[0].kind, SyntaxKind::Wikilink(link) if link.target_raw == "Plan"));
/// ```
pub fn note_syntax(source: &str, body_start: usize, dialect: NoteDialect) -> NoteSyntax {
    let body = &source[body_start..];
    let more = dialect.options();
    let found = BodySyntax::of(body, more);
    let ids = crate::blocks::anchors(body, &found.where_no_id_is(), more);

    let place = |start: usize, end: usize| body_start + start..body_start + end;
    let link = |mut link: ParsedLink, kind: fn(ParsedLink) -> SyntaxKind| {
        let range = place(link.span_start, link.span_end);
        (link.span_start, link.span_end) = (range.start, range.end);
        SyntaxItem {
            range,
            kind: kind(link),
        }
    };
    let wikilink = |parsed: ParsedLink| match parsed.is_embed {
        true => link(parsed, SyntaxKind::Embed),
        false => link(parsed, SyntaxKind::Wikilink),
    };
    let line_starts = match found.citations.is_empty() {
        true => Vec::new(),
        false => crate::citations::line_starts(source),
    };

    let mut items: Vec<SyntaxItem> = Vec::new();
    items.extend(
        found
            .comments
            .ranges
            .iter()
            .map(|&(start, end)| SyntaxItem {
                range: place(start, end),
                kind: SyntaxKind::Comment,
            }),
    );
    items.extend(found.links_to_a_part.iter().filter_map(|&(start, end)| {
        crate::links::parse_link_to_a_part(body, start, end).map(wikilink)
    }));
    items.extend(found.wikilinks.into_iter().map(wikilink));
    let markdown = found.markdown.into_iter();
    items.extend(markdown.map(|parsed| link(parsed, SyntaxKind::MarkdownLink)));
    items.extend(found.citations.into_iter().map(|mut citation| {
        let (start, end) = citation_range(&citation);
        let range = place(start, end);
        citation.byte_offset = range.start as u32;
        citation.line = crate::citations::line_for(&line_starts, range.start);
        SyntaxItem {
            range,
            kind: SyntaxKind::Citation(citation),
        }
    }));
    items.extend(found.tags.iter().map(|&(start, end)| SyntaxItem {
        range: place(start, end),
        kind: SyntaxKind::Tag(body[start + 1..end].to_string()),
    }));
    items.extend(ids.into_iter().map(|anchor| SyntaxItem {
        range: place(anchor.at, anchor.at + 1 + anchor.id.len()),
        kind: SyntaxKind::BlockId {
            id: anchor.id.to_string(),
            block: place(anchor.block.byte_start, anchor.byte_end),
        },
    }));
    items.sort_by_key(|item| item.range.start);
    NoteSyntax {
        items,
        unclear_from: found.comments.unclear_from.map(|at| body_start + at),
    }
}

impl NoteDialect {
    /// The parser options that this adds to Slate's.
    fn options(self) -> Options {
        let mut options = Options::empty();
        options.set(Options::ENABLE_FOOTNOTES, self.footnotes);
        options.set(Options::ENABLE_TABLES, self.tables);
        options.set(Options::ENABLE_TASKLISTS, self.task_lists);
        options
    }
}

/// What stands in for the text of a comment. The Markdown parser takes it for
/// a letter without a meaning, in an address too.
pub(crate) const FILLER: char = '\u{7f}';

/// The backtick that [`plain_comments`] leaves in a comment.
const KEPT_BACKTICK: &str = "\u{7f}\\`";

/// Takes what stands in for the comments out of the strings of a link. `source`
/// is the whole link in the filled note.
pub(crate) fn without_filler(source: &str) -> impl Fn(&str) -> String {
    let has_kept_one = source.contains(KEPT_BACKTICK);
    move |text| {
        if has_kept_one {
            // The parser has taken the backslash off.
            text.replace("\u{7f}`", "").replace(FILLER, "")
        } else {
            text.replace(FILLER, "")
        }
    }
}

/// What a comment can hold that pairs with something outside it.
const PAIRS: [char; 10] = ['`', '$', '[', ']', '(', ')', '<', '\\', '"', '\''];

/// The items of a body, settled, except for the block ids. Every place is one
/// in the body. Each list is in order.
pub(crate) struct BodySyntax {
    pub(crate) comments: Comments,
    /// Those that name a note.
    pub(crate) wikilinks: Vec<ParsedLink>,
    /// `[[#Part]]`, and `[[#]]` too.
    links_to_a_part: Vec<(usize, usize)>,
    markdown: Vec<ParsedLink>,
    pub(crate) citations: Vec<CitationReference>,
    pub(crate) tags: Vec<(usize, usize)>,
    /// The inline code that begins in no comment, wikilink or citation. The
    /// editor colors it. It colors no link to a part, so code in one stays.
    pub(crate) inline_code: Vec<(usize, usize)>,
    pub(crate) formulas: Vec<(usize, usize)>,
    /// Code, formulas, HTML, and the addresses and titles of links.
    not_text: Vec<(usize, usize)>,
}

impl BodySyntax {
    /// `more` are parser options beside Slate's own.
    pub(crate) fn of(body: &str, more: Options) -> Self {
        let (mut parsed, mut scan, comments) = parse_with_comments(body, more);

        // Tags and citations are looked for in `text`, where a comment is one
        // plain word.
        let mut text = Cow::Borrowed(body);
        // The blocks stay those of the note, whatever a comment holds.
        let code_blocks = parsed.code_blocks().to_vec();
        if !comments.ranges.is_empty() {
            text = Cow::Owned(fill(body, &comments.ranges, FILLER));
            let pairs = |&(start, end): &(usize, usize)| body[start..end].contains(PAIRS);
            if comments.ranges.iter().any(pairs) || parsed.has_link_over(&comments.ranges) {
                let plain = plain_comments(body, &comments.ranges, &code_blocks);
                parsed = ParsedBody::of_filled(&plain, more);
            }
            // A wikilink ends with its line, so none reaches into a comment.
            let lines = fill(body, &comments.ranges, '\n');
            scan = parsed.scan(&lines, &parsed.not_text(&code_blocks));
        }

        let mut inline_code = parsed.inline_code();
        let mut links = BodyLinks::new(parsed, scan);
        let not_text = join_ranges([&links.not_text(), &code_blocks]);
        settle_links(&mut links, &comments.ranges);
        let wikilinks = spans_of(&links.wikilinks);
        let owned = join_ranges([&comments.ranges, &wikilinks, &links.links_to_a_part]);

        let markdown = spans_of(&links.markdown);
        let mut walls = join_ranges([&owned, &markdown, &code_blocks]);
        let no_citation = join_ranges([&not_text, &owned, &markdown]);
        let mut citations = scan_citations_between(&text, &no_citation, &walls);
        // A citation is in one block. Few have a line end, so ask only then.
        let has_line_end = |c: &CitationReference| c.raw.contains(['\n', '\r']);
        if citations.iter().any(has_line_end) {
            let edges = crate::comments::block_starts(body, more);
            walls.extend(edges.into_iter().map(|edge| (edge, edge)));
            walls.sort_unstable();
            citations = scan_citations_between(&text, &no_citation, &walls);
        }

        let cited: Vec<_> = citations.iter().map(citation_range).collect();
        let no_tag = join_ranges([&not_text, &owned, &cited]);
        let colored = join_ranges([&comments.ranges, &wikilinks, &cited, &code_blocks]);
        let mut taken = RangeCursor::new(&colored);
        inline_code.retain(|code| !taken.contains(code.0));
        let mut taken = RangeCursor::new(&no_tag);
        let mut tags = scan_tags(&text, &links.ranges_without_tags());
        tags.retain(|tag| !taken.contains(tag.0));

        Self {
            comments,
            wikilinks: links.wikilinks,
            links_to_a_part: links.links_to_a_part,
            markdown: links.markdown,
            citations,
            tags,
            inline_code,
            formulas: links.formulas,
            not_text,
        }
    }

    fn where_no_id_is(&self) -> Vec<(usize, usize)> {
        let cited: Vec<_> = self.citations.iter().map(citation_range).collect();
        join_ranges([
            &self.not_text,
            &self.comments.ranges,
            &spans_of(&self.wikilinks),
            &self.links_to_a_part,
            &cited,
        ])
    }
}

fn parse_with_comments(body: &str, more: Options) -> (ParsedBody, WikilinkScan, Comments) {
    let parsed = ParsedBody::of(body, more);
    let scan = parsed.scan(body, &parsed.not_text(&[]));
    let literal = parsed.literal_ranges(&scan.formulas);
    let comments = Comments::of(body, parsed.code_blocks(), &literal, more);
    (parsed, scan, comments)
}

/// The comments of `body`, for a reader that hides them, and the body as that
/// reader is to parse it: as long as `body`, with [`FILLER`] for what the
/// comments say. `None` if it has none.
pub(crate) fn body_without_comments(body: &str) -> Option<(Vec<(usize, usize)>, String)> {
    if !body.contains("%%") {
        return None;
    }
    let (parsed, _, Comments { ranges, .. }) = parse_with_comments(body, Options::empty());
    if ranges.is_empty() {
        return None;
    }
    let plain = plain_comments(body, &ranges, parsed.code_blocks());
    Some((ranges, plain))
}

/// Of two links that overlap, the one that begins first counts. It may hold the
/// other only if it is a Markdown link and the other ends in it. None runs into
/// a comment.
fn settle_links(links: &mut BodyLinks, comments: &[(usize, usize)]) {
    let of_slate = join_sorted(&spans_of(&links.wikilinks), &links.links_to_a_part);
    let mut of_slate = of_slate.into_iter().peekable();
    let mut in_comment = RangeCursor::new(comments);
    let mut ends_in = RangeCursor::new(comments);
    let mut dropped: Vec<usize> = Vec::new();
    let mut last_kept = (0, 0);
    links.markdown.retain(|link| {
        let (start, end) = (link.span_start, link.span_end);
        while let Some(next) = of_slate.next_if(|next| next.0 < start) {
            last_kept = next;
        }
        let is_link = last_kept.1 <= start
            && !in_comment.contains(start)
            && ends_in
                .holding(end - 1)
                .is_none_or(|comment| comment.1 <= end);
        if is_link {
            while let Some(next) = of_slate.next_if(|next| next.0 < end) {
                if next.1 > end {
                    dropped.push(next.0);
                }
            }
        }
        is_link
    });
    if !dropped.is_empty() {
        let is_kept = |start: usize| dropped.binary_search(&start).is_err();
        links.wikilinks.retain(|link| is_kept(link.span_start));
        links.links_to_a_part.retain(|part| is_kept(part.0));
    }
}

fn join_sorted(a: &[(usize, usize)], b: &[(usize, usize)]) -> Vec<(usize, usize)> {
    let mut all = [a, b].concat();
    all.sort_unstable();
    all
}

pub(crate) fn citation_range(citation: &CitationReference) -> (usize, usize) {
    let start = citation.byte_offset as usize;
    (start, start + citation.raw.len())
}

/// `body` with `filler`, one byte long, for each byte of the `ranges`. Line
/// ends stay.
fn fill(body: &str, ranges: &[(usize, usize)], filler: char) -> String {
    let mut filled = String::with_capacity(body.len());
    let mut at = 0;
    for &(start, end) in ranges {
        filled.push_str(&body[at..start]);
        filled.extend(body[start..end].bytes().map(|b| match b {
            b'\n' | b'\r' => char::from(b),
            _ => filler,
        }));
        at = end;
    }
    filled.push_str(&body[at..]);
    filled
}

/// `body` for the Markdown parser, with [`FILLER`] for what the comments say.
///
/// Only what is said within a paragraph goes. The parser must find the same
/// blocks, so code blocks stay, and what a line of a comment begins with, such
/// as the mark of a quote or a list.
fn plain_comments(
    body: &str,
    comments: &[(usize, usize)],
    code_blocks: &[(usize, usize)],
) -> String {
    let mut code = RangeCursor::new(code_blocks);
    let mut words: Vec<(usize, usize)> = Vec::new();
    for &(start, end) in comments {
        let mut begins_line = false;
        for (at, c) in body[start..end].char_indices() {
            let at = start + at;
            begins_line = match c {
                '\n' | '\r' => true,
                ' '
                | '\t'
                | '>'
                | '#'
                | '='
                | '-'
                | '+'
                | '*'
                | '_'
                | '~'
                | '|'
                | ':'
                | '.'
                | ')'
                | '0'..='9' => begins_line,
                _ => false,
            };
            if begins_line || code.contains(at) {
                continue;
            }
            match words.last_mut() {
                Some(word) if word.1 == at => word.1 += c.len_utf8(),
                _ => words.push((at, at + c.len_utf8())),
            }
        }
    }
    let mut plain = fill(body, &words, FILLER);
    // A backtick in a comment can be all that keeps the ```` ``` ```` before it
    // from opening a code block. An escaped one does too, and pairs with none.
    let mut can_open_block = false;
    let mut at = 0;
    for &(start, end) in comments {
        let before = &body[at..start];
        let line = before
            .rfind(['\n', '\r'])
            .map(|line_end| &before[line_end..]);
        can_open_block = line.is_none() && can_open_block || line.unwrap_or(before).contains("```");
        let comment = &body[start..end];
        let first_line = comment.split(['\n', '\r']).next().unwrap_or(comment);
        if can_open_block && first_line.contains('`') {
            plain.replace_range(start..start + KEPT_BACKTICK.len(), KEPT_BACKTICK);
        }
        can_open_block &= first_line.len() == comment.len();
        at = end;
    }
    plain
}

/// Scan inline `#tag`s: `#` + ASCII letter + Unicode word chars / `-` /
/// `/`, not preceded by a word char or another `#` (so `# heading`,
/// `##`, `word#x`, and `café#x` don't match), and not escaped (`\#x`).
/// Mirrors the Swift `(?<![\w#])#[A-Za-z][\w/-]*` with Unicode-aware `\w`
/// (#385), so it goes by chars, not bytes.
///
/// No tag begins in `excluded` (links' addresses, HTML and formulas: sorted
/// and disjoint) or in a bare address (`https://e.org/#part`). The caller
/// leaves out those in code and in other items.
pub(crate) fn scan_tags(body: &str, excluded: &[(usize, usize)]) -> Vec<(usize, usize)> {
    let mut excluded = crate::forward_scan::RangeCursor::new(excluded);
    let mut out = Vec::new();
    let mut previous = ' ';
    let mut in_address = false;
    let mut tag_end = 0;
    for (at, c) in body.char_indices() {
        let before = std::mem::replace(&mut previous, c);
        if at < tag_end {
            continue;
        }
        if excluded.contains(at) || c.is_whitespace() || c == '<' {
            in_address = false;
            continue;
        }
        let rest = &body[at..];
        in_address |= c == ':' && before.is_ascii_alphanumeric() && rest.starts_with("://")
            || c == 'w' && !is_word_char(before) && rest.starts_with("www.");
        if c != '#'
            || in_address
            || is_word_char(before)
            || before == '#'
            || !rest[1..].starts_with(|first: char| first.is_ascii_alphabetic())
            || crate::links::is_escaped_at(body.as_bytes(), at)
        {
            continue;
        }
        let length = rest[1..]
            .find(|c| !is_tag_char(c))
            .map_or(rest.len(), |end| end + 1);
        tag_end = at + length;
        out.push((at, tag_end));
    }
    out
}

fn is_word_char(c: char) -> bool {
    c.is_alphanumeric() || c == '_'
}

fn is_tag_char(c: char) -> bool {
    c.is_alphanumeric() || matches!(c, '_' | '-' | '/')
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::forward_scan::{assert_steady, for_each_text};
    use crate::links::LinkAnchor;
    use proptest::prelude::*;

    fn read(note: &str) -> NoteSyntax {
        note_syntax(note, 0, NoteDialect::default())
    }

    fn name(kind: &SyntaxKind) -> &'static str {
        match kind {
            SyntaxKind::Comment => "comment",
            SyntaxKind::Wikilink(_) => "wikilink",
            SyntaxKind::Embed(_) => "embed",
            SyntaxKind::MarkdownLink(_) => "link",
            SyntaxKind::Citation(_) => "citation",
            SyntaxKind::Tag(_) => "tag",
            SyntaxKind::BlockId { .. } => "id",
        }
    }

    /// Each item as its kind and text.
    fn listed<'a>(note: &'a str, found: &NoteSyntax) -> Vec<(&'static str, &'a str)> {
        let of = |item: &SyntaxItem| (name(&item.kind), &note[item.range.clone()]);
        found.items.iter().map(of).collect()
    }

    #[track_caller]
    fn check(note: &str, expected: &[(&str, &str)]) {
        assert_eq!(listed(note, &read(note)), expected, "{note:?}");
    }

    const KINDS: [(&str, &str); 7] = [
        ("comment", "%%c%%"),
        ("wikilink", "[[Note]]"),
        ("embed", "![[Note]]"),
        ("link", "[text](u.md)"),
        ("citation", "[@key]"),
        ("tag", "#tag"),
        ("id", "^id"),
    ];

    #[test]
    fn each_kind_next_to_each_other() {
        for first in KINDS {
            for second in KINDS {
                if first.0 == "id" && second.0 == "id" {
                    continue;
                }
                check(&format!("{} {}", first.1, second.1), &[first, second]);
            }
        }
    }

    /// Each kind in each other kind, then a real one. A Markdown link keeps
    /// what is in its text. Every other kind owns all of its text.
    #[test]
    fn each_kind_inside_each_other() {
        for (inner, text) in KINDS {
            let real = match inner {
                "id" => "^real",
                _ => text,
            };
            for (outer, before, after) in [
                ("comment", "%%a ", " b%%"),
                ("wikilink", "[[N|a ", " b]]"),
                ("embed", "![[N|a ", " b]]"),
                ("citation", "[@k, a ", " b]"),
            ] {
                let note = format!("{before}{text}{after} {real}");
                let whole = format!("{before}{text}{after}");
                let found = listed(&note, &read(&note));
                assert_eq!(found.last(), Some(&(inner, real)), "{note:?}");
                let first = match (outer, inner) {
                    // A comment ends at the next `%%`.
                    ("comment", "comment") => ("comment", "%%a %%"),
                    // Of a citation that would run into an item, the key stays.
                    ("citation", "comment" | "wikilink" | "embed" | "link") => ("citation", "@k"),
                    (_, "comment") => ("comment", "%%c%%"),
                    // A wikilink ends at the next `]]`.
                    ("wikilink", "wikilink" | "embed") => {
                        ("wikilink", &note[..note.find("]]").unwrap() + 2])
                    }
                    ("embed", "wikilink" | "embed") => {
                        ("embed", &note[..note.find("]]").unwrap() + 2])
                    }
                    // A citation ends at the next `]`.
                    ("citation", "citation") => ("citation", "[@k, a [@key]"),
                    _ => (outer, whole.as_str()),
                };
                assert_eq!(found.first(), Some(&first), "{note:?}");
            }
            let note = format!("[a {text} b](u.md) {real}");
            let link = format!("[a {text} b](u.md)");
            let expected = match inner {
                // The inner of two links counts.
                "link" => vec![(inner, text), (inner, real)],
                "citation" => vec![("link", link.as_str()), (inner, real)],
                _ => vec![("link", link.as_str()), (inner, text), (inner, real)],
            };
            check(&note, &expected);
        }
    }

    #[test]
    fn nothing_begins_in_what_is_no_text() {
        for (inner, text) in KINDS {
            let real = if inner == "id" { "^real" } else { text };
            for (before, after) in [
                ("`a ", " b`"),
                ("$a ", " b$"),
                ("$$\na ", " b\n$$"),
                ("```\na ", " b\n```"),
                ("    a ", " b"),
                ("<b title=\"a ", " b\">x</b>"),
                ("<div>\na ", " b\n</div>"),
            ] {
                // A comment closes on any `%%`, so it can stand in HTML.
                if inner == "comment" && before.starts_with('<') {
                    continue;
                }
                check(
                    &format!("{before}{text}{after}\n\nz {real}"),
                    &[(inner, real)],
                );
            }
            if inner == "comment" {
                continue;
            }
            for link in [
                format!("[x](<{text}>)"),
                format!("[x](u.md \"a {text} b\")"),
                format!("![x](u.md 'a {text} b')"),
            ] {
                check(
                    &format!("{link} z {real}"),
                    &[("link", &link), (inner, real)],
                );
            }
            check(&format!("[r]: <{text}>\n\nz {real}"), &[(inner, real)]);
        }
    }

    #[test]
    fn a_wikilink_wins_over_what_begins_in_it() {
        check(
            "[[N `x]]` y]] [[Real]]",
            &[("wikilink", "[[N `x]]"), ("wikilink", "[[Real]]")],
        );
        check(
            "[[N|the `b` #t]] #real",
            &[("wikilink", "[[N|the `b` #t]]"), ("tag", "#real")],
        );
        check(
            "[[N]] x [N]\n\n[N]: https://e.org",
            &[("wikilink", "[[N]]"), ("link", "[N]")],
        );
        check(
            "[[a](b)]] [c](d)",
            &[("wikilink", "[[a](b)]]"), ("link", "[c](d)")],
        );
        // Unless a link begins before it and ends in it.
        let link = "[>)![[][@k]>)](<](u)";
        check(
            &format!("{link}]] [[Real]]"),
            &[("link", link), ("wikilink", "[[Real]]")],
        );
        check(
            "[[@smith]] [@smith]",
            &[("wikilink", "[[@smith]]"), ("citation", "[@smith]")],
        );
    }

    #[test]
    fn a_citation_stays_in_its_block() {
        check("[a\n# b\n@k #t]", &[("citation", "@k"), ("tag", "#t")]);
        check("[a\n# b [@k]", &[("citation", "[@k]")]);
        check(
            "- [a\n- @k #t] [@k]",
            &[("citation", "@k"), ("tag", "#t"), ("citation", "[@k]")],
        );
        check("> [a\n> @k #t]", &[("citation", "[a\n> @k #t]")]);
        check(
            "[@k\n```\n]\n```\n\n#real",
            &[("citation", "@k"), ("tag", "#real")],
        );
        check(
            "[see `x` #t @k] #real",
            &[("citation", "[see `x` #t @k]"), ("tag", "#real")],
        );
    }

    #[test]
    fn a_link_to_a_part_of_the_note_is_listed() {
        let note = "[[#Part|the #part]] ![[#^id]] [[^old]] [[#]] [[]] [[|x]] #real";
        check(
            note,
            &[
                ("wikilink", "[[#Part|the #part]]"),
                ("embed", "![[#^id]]"),
                ("wikilink", "[[^old]]"),
                ("tag", "#real"),
            ],
        );
        let links: Vec<_> = read(note)
            .items
            .into_iter()
            .filter_map(|item| match item.kind {
                SyntaxKind::Wikilink(link) | SyntaxKind::Embed(link) => Some(link),
                _ => None,
            })
            .collect();
        assert!(links.iter().all(|link| link.target_raw.is_empty()));
        assert_eq!(links[0].anchor, Some(LinkAnchor::Heading("Part".into())));
        assert_eq!(links[0].display_text.as_deref(), Some("the #part"));
        assert_eq!(links[1].anchor, Some(LinkAnchor::Block("id".into())));
        assert_eq!(links[2].anchor, Some(LinkAnchor::Block("old".into())));
    }

    #[test]
    fn a_comment_is_one_item_over_a_code_block() {
        let comment = "%% a\n\n```\ncode\n```\n\nb %%";
        check(
            &format!("{comment} #real"),
            &[("comment", comment), ("tag", "#real")],
        );
    }

    /// What stands in a comment pairs with nothing outside it.
    #[test]
    fn what_follows_a_comment_is_read_afresh() {
        for (note, expected) in [
            (
                "%% ` %% [[N]] ` #real",
                vec![("wikilink", "[[N]]"), ("tag", "#real")],
            ),
            (
                "%% ` %% [k](u.md) ` #real",
                vec![("link", "[k](u.md)"), ("tag", "#real")],
            ),
            (
                "%% ` %% [@a] ` #real",
                vec![("citation", "[@a]"), ("tag", "#real")],
            ),
            (
                "%% $x %% [[N]] $ #real",
                vec![("wikilink", "[[N]]"), ("tag", "#real")],
            ),
            ("%%[[a%% b]] [[Real]]", vec![("wikilink", "[[Real]]")]),
            ("%%[[a%% [[Real]]", vec![("wikilink", "[[Real]]")]),
            ("%%[%% a](u.md) [b](u.md)", vec![("link", "[b](u.md)")]),
            (
                "%%[see %% @a] [@b]",
                vec![("citation", "@a"), ("citation", "[@b]")],
            ),
            (
                "%%<b %% [[N]]> #real",
                vec![("wikilink", "[[N]]"), ("tag", "#real")],
            ),
            (
                "%%\n<div>\n%%\n[[N]]\n\n#real",
                vec![("wikilink", "[[N]]"), ("tag", "#real")],
            ),
            ("%%https://x%%#real", vec![("tag", "#real")]),
            ("%% \n\n%% a] [@k]", vec![("citation", "[@k]")]),
        ] {
            let found = read(note);
            assert!(
                matches!(found.items[0].kind, SyntaxKind::Comment),
                "{note:?}"
            );
            assert_eq!(listed(note, &found)[1..], expected, "{note:?}");
        }
    }

    #[test]
    fn an_item_that_runs_into_a_comment_is_none() {
        check(
            "[[a%%b%%c]] [[Real]]",
            &[("comment", "%%b%%"), ("wikilink", "[[Real]]")],
        );
        check(
            "[[a%%b]] c%% [[Real]]",
            &[("comment", "%%b]] c%%"), ("wikilink", "[[Real]]")],
        );
        check(
            "[a %%b](u) c%% [d](u)",
            &[("comment", "%%b](u) c%%"), ("link", "[d](u)")],
        );
        check(
            "[see %%x%% @a] [@b]",
            &[
                ("comment", "%%x%%"),
                ("citation", "@a"),
                ("citation", "[@b]"),
            ],
        );
        check(
            "[a %%\n \n%% [@b]",
            &[("comment", "%%\n \n%%"), ("citation", "[@b]")],
        );
        check(
            "[a [[N]] [@b]",
            &[("wikilink", "[[N]]"), ("citation", "[@b]")],
        );
        check(
            "https://e.org/%% %%#part #real",
            &[("comment", "%% %%"), ("tag", "#real")],
        );
    }

    #[test]
    fn a_link_in_a_comment_defines_nothing_outside() {
        let hidden = "%%\n\n[r]: https://e.org/private \"Private note\"\n\n%%";
        check(
            &format!("See [public][r] #real\n\n{hidden}\n"),
            &[("tag", "#real"), ("comment", hidden)],
        );
    }

    #[test]
    fn a_link_says_nothing_of_the_comments_in_it() {
        let link = |note: &str| match read(note).items.swap_remove(0).kind {
            SyntaxKind::MarkdownLink(link) => link,
            other => panic!("{note:?}: {other:?}"),
        };
        for note in ["[a %%hid`den%%b](u%%hidden%%.md)", "[a %%hidden%%b](u.md)"] {
            let found = link(note);
            assert_eq!(found.display_text.as_deref(), Some("a b"), "{note:?}");
            assert_eq!(found.target_raw, "u.md", "{note:?}");
        }
        let found = link("[a](%%hidden%%https://e.org/#x)");
        assert_eq!(
            (found.target_raw.as_str(), found.is_external),
            ("https://e.org/#x", true)
        );
        let found = link("[a](u.md#%%hid%%part)");
        assert_eq!(found.anchor, Some(LinkAnchor::Heading("part".into())));
        // The backtick in the comment keeps the line from being a code block.
        let found = read("``` [a%%`x%% b](u%%`%%.md)").items.swap_remove(0);
        let SyntaxKind::MarkdownLink(found) = found.kind else {
            panic!("{found:?}");
        };
        assert_eq!(found.display_text.as_deref(), Some("a b"));
        assert_eq!(found.target_raw, "u.md");
        // Without a comment, the byte that stands in for one stays.
        assert_eq!(
            link("[a\u{7f}b](u.md)").display_text.as_deref(),
            Some("a\u{7f}b")
        );
    }

    #[test]
    fn of_equal_ids_the_last_that_shows_counts() {
        let note = "one ^same\n\ntwo %% ^same %%\n\n`^same`\n\n[x](u \"a ^same\")\n\nlast ^other\n";
        let found = read(note);
        let ids = found.items.iter().filter_map(|item| match &item.kind {
            SyntaxKind::BlockId { id, block } => {
                Some((item.range.start, id.as_str(), &note[block.clone()]))
            }
            _ => None,
        });
        let last = note.find("^other").unwrap();
        assert_eq!(
            ids.collect::<Vec<_>>(),
            [(4, "same", "one ^same"), (last, "other", "last ^other")]
        );
        check("a ^x\n\nb ^x", &[("id", "^x")]);
        assert_eq!(read("a ^x\n\nb ^x").items[0].range, 8..10);
    }

    #[test]
    fn a_heading_shows_its_tags_and_citations() {
        check(
            "# A #tag [@k] [[N]] ^id",
            &[
                ("tag", "#tag"),
                ("citation", "[@k]"),
                ("wikilink", "[[N]]"),
                ("id", "^id"),
            ],
        );
    }

    /// Issue #2299: with two `---` lines, Slate takes text for properties.
    #[test]
    fn the_caller_says_where_the_body_begins() {
        let note = "---\n---\n#a [[N]]\n\n---\n\n#b é [@k] ^id";
        let all = note_syntax(note, 0, NoteDialect::default());
        let body = note_syntax(note, 8, NoteDialect::default());
        let expected = [
            ("tag", "#a"),
            ("wikilink", "[[N]]"),
            ("tag", "#b"),
            ("citation", "[@k]"),
            ("id", "^id"),
        ];
        assert_eq!(listed(note, &body), expected);
        assert_eq!(listed(note, &all), expected);
        for item in &body.items {
            match &item.kind {
                SyntaxKind::Wikilink(link) => {
                    assert_eq!(item.range, link.span_start..link.span_end);
                }
                SyntaxKind::Citation(citation) => {
                    assert_eq!(item.range.start, citation.byte_offset as usize);
                    assert_eq!(citation.line, 7);
                }
                SyntaxKind::BlockId { block, .. } => {
                    assert_eq!(&note[block.clone()], "#b é [@k] ^id")
                }
                _ => {}
            }
        }
        // The other way round: what is before the body is not read.
        let note = "---\nk: \"%% `\"\n---\n#a %%b%%";
        assert_eq!(
            listed(note, &note_syntax(note, 18, NoteDialect::default())),
            [("tag", "#a"), ("comment", "%%b%%")]
        );
        assert_eq!(
            note_syntax(note, note.len(), NoteDialect::default()),
            NoteSyntax::default()
        );
    }

    #[test]
    fn the_unclear_place_is_a_place_in_the_note() {
        assert_eq!(read("a %%b%% c").unclear_from, None);
        let note = "é: x\na %% b\nc %% d";
        assert_eq!(
            note_syntax(note, 6, NoteDialect::default()).unclear_from,
            note.find("%%")
        );
        let note = "%%\n\n```\n%% a\n```\n\n%%b%%";
        assert_eq!(read(note).unclear_from, note.find(" a\n"));
    }

    #[test]
    fn the_caller_says_what_its_parser_knows() {
        let with = |note: &'static str, dialect| listed(note, &note_syntax(note, 0, dialect));
        let slate = NoteDialect::default();

        let footnotes = NoteDialect {
            footnotes: true,
            ..slate
        };
        let note = "[^a]: text\n\n    %%b%% `#x` #y ^id\n";
        assert_eq!(with(note, slate), []);
        assert_eq!(
            with(note, footnotes),
            [("comment", "%%b%%"), ("tag", "#y"), ("id", "^id")]
        );
        let note = "[^1] a\n\n[^1]: https://e.org";
        assert_eq!(with(note, slate), [("link", "[^1]")]);
        assert_eq!(with(note, footnotes), []);
        let note = "[^a]: text\n\n    $$\n    #x\n    $$ #y\n";
        assert_eq!(with(note, footnotes), [("tag", "#y")]);

        let task_lists = NoteDialect {
            task_lists: true,
            ..slate
        };
        let note = "- [x] a\n\n[x]: https://e.org";
        assert_eq!(with(note, slate), [("link", "[x]")]);
        assert_eq!(with(note, task_lists), []);

        let tables = NoteDialect {
            tables: true,
            ..slate
        };
        let note = "| a | b |\n| - | - |\n| ` #x | ` #y |\n";
        assert_eq!(with(note, slate), [("tag", "#y")]);
        assert_eq!(with(note, tables), [("tag", "#x"), ("tag", "#y")]);
    }

    /// The parts of notes that bring the kinds together.
    const PARTS: [&str; 34] = [
        "%%", "%%", "%%", "`", "``", "$", "$$", "[", "]", "[[", "]]", "![[", "](u)", "](<", ">)",
        "<b ", "<div>\n", "|", "#t", "#", "@k", "[@k", ";", "^i", " ", " ", "\n", "\n\n",
        "\n```\n", "\n    ", "> ", "- ", "\\", "é",
    ];

    /// Taking out what the comments say must not make a block or end one. HTML
    /// is the exception: in a comment, `<div>` opens nothing, as in Obsidian.
    #[test]
    fn the_blocks_stay_those_of_the_note() {
        use pulldown_cmark::{Event, Parser, Tag};
        let blocks = |note: &str| -> Vec<_> {
            Parser::new(note)
                .into_offset_iter()
                .filter_map(|(event, range)| match event {
                    Event::Start(
                        tag @ (Tag::Paragraph
                        | Tag::Heading { .. }
                        | Tag::BlockQuote(_)
                        | Tag::List(_)
                        | Tag::Item),
                    ) => Some((tag.to_end(), range)),
                    Event::Start(tag @ Tag::CodeBlock(_)) => Some((tag.to_end(), range)),
                    _ => None,
                })
                .collect()
        };
        let parts = [
            "%%", "`", "```", "~~~", "$", "[", "-", "=", "a", " ", "    ", "> ", "\n",
        ];
        for_each_text("0123456789abc", 5, |text| {
            let digit = |b: u8| char::from(b).to_digit(16).unwrap() as usize;
            let note: String = text.bytes().map(|b| parts[digit(b)]).collect();
            let comments = BodySyntax::of(&note, Options::empty()).comments.ranges;
            if !comments.is_empty() {
                let code_blocks = ParsedBody::of(&note, Options::empty())
                    .code_blocks()
                    .to_vec();
                let plain = plain_comments(&note, &comments, &code_blocks);
                assert_eq!(blocks(&plain), blocks(&note), "{note:?} {plain:?}");
            }
        });
        check(
            "```%%`%% #real [[N]]",
            &[
                ("comment", "%%`%%"),
                ("tag", "#real"),
                ("wikilink", "[[N]]"),
            ],
        );
    }

    fn check_rules(note: &str, dialect: NoteDialect) -> Result<(), TestCaseError> {
        let found = note_syntax(note, 0, dialect);
        let items = &found.items;
        let mut owned_to = 0;
        let mut link_to = 0;
        for (n, item) in items.iter().enumerate() {
            let Range { start, end } = item.range.clone();
            prop_assert!(
                start < end && note.get(start..end).is_some(),
                "{note:?} {item:?}"
            );
            prop_assert!(
                n == 0 || items[n - 1].range.start <= start,
                "{note:?} {items:?}"
            );
            prop_assert!(start >= owned_to, "{note:?} {items:?}");
            if let SyntaxKind::MarkdownLink(_) = item.kind {
                prop_assert!(start >= link_to, "{note:?} {items:?}");
                link_to = end;
            } else {
                prop_assert!(start >= link_to || end <= link_to, "{note:?} {items:?}");
                owned_to = end;
            }
        }
        Ok(())
    }

    /// The items of `note` outside its comments are those of the same note
    /// with a plain word in the place of each comment.
    fn check_against_plain_words(note: &str) -> Result<(), TestCaseError> {
        let found = read(note);
        let mut plain = note.to_string();
        for item in &found.items {
            if item.kind == SyntaxKind::Comment {
                let comment = &note[item.range.clone()];
                // It can hold a block, which the plain word would not.
                let begins_block = |line: &str| line.starts_with(|c: char| !c.is_alphanumeric());
                if comment.split('\n').skip(1).any(begins_block) {
                    return Ok(());
                }
                let word: String = comment
                    .bytes()
                    .map(|b| if b == b'\n' { '\n' } else { FILLER })
                    .collect();
                plain.replace_range(item.range.clone(), &word);
            }
        }
        let blocks = |note: &str| crate::links::BodyLinks::of(note).code_blocks;
        let holds_a_word = |item: &SyntaxItem| plain[item.range.clone()].contains('\u{7f}');
        let expected = read(&plain);
        // A wikilink ends where a comment begins, and not at a plain word.
        let differs = blocks(note) != blocks(&plain)
            || expected.items.iter().any(|item| {
                holds_a_word(item) && !matches!(item.kind, SyntaxKind::MarkdownLink(_))
            });
        if differs || plain.contains("%%") {
            return Ok(());
        }
        let shown = |found: &NoteSyntax| -> Vec<_> {
            let items = found
                .items
                .iter()
                .filter(|item| item.kind != SyntaxKind::Comment);
            items
                .map(|item| (item.range.clone(), name(&item.kind)))
                .collect()
        };
        prop_assert_eq!(shown(&found), shown(&expected), "{:?}", note);
        Ok(())
    }

    #[test]
    fn the_rules_hold_on_every_short_note() {
        let parts = ["%%", "`", "$", "[[", "]]", "[", "](u)", "@k", "#t ", "\n"];
        for_each_text("0123456789", 5, |text| {
            let note: String = text.bytes().map(|b| parts[usize::from(b - b'0')]).collect();
            check_rules(&note, NoteDialect::default()).unwrap();
            check_against_plain_words(&note).unwrap();
        });
    }

    #[test]
    fn the_rules_hold_on_random_notes() {
        let part = prop::sample::select(PARTS.to_vec());
        let dialect = (any::<bool>(), any::<bool>(), any::<bool>());
        proptest!(|(parts in prop::collection::vec(part, 0..40), dialect in dialect)| {
            let (footnotes, tables, task_lists) = dialect;
            let note = parts.concat();
            check_rules(&note, NoteDialect { footnotes, tables, task_lists })?;
            check_against_plain_words(&note)?;
        });
    }

    #[test]
    fn time_grows_with_the_length_of_the_note() {
        for unit in [
            "[",
            "[[",
            "[a ",
            "[[|",
            "[[#",
            "[@a ",
            "%%[[a%% ",
            "%% ` %% `",
            "[a %%b%%](u) ",
            "a `b` $c$ [[d]] #e ^f\n\n",
            "<b> %%<%% ",
            "%%",
            "a %% $ %% `\n",
            "```%%`%% ",
        ] {
            assert_steady(unit, 400, |units| unit.repeat(units), read);
        }
        assert_steady(
            "ids",
            400,
            |units| (0..units).map(|n| format!("text ^id-{n:06}\n\n")).collect(),
            read,
        );
    }
}
