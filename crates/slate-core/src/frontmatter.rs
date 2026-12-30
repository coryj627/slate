// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! YAML frontmatter parser with type inference.
//!
//! A note's frontmatter is the YAML block bracketed by `---` lines at
//! the start of the file. We pull every leaf value out as a typed
//! `Property` so downstream storage (#54) and UI (#55) can render it
//! as a structured Properties Panel without re-doing the YAML walk.
//!
//! ## Detection
//!
//! Per the spec: a `---` line at byte 0, content until the next `---`
//! line at column 0. No leading whitespace allowed on either delimiter.
//! The next line can be that line: the block is empty then, and all below
//! it is the note's text, as in Obsidian (#2299).
//! Files that don't start with `---` get an empty result without any
//! YAML parsing — fast path for the (very common) plain-Markdown case.
//!
//! ## YAML crate choice
//!
//! `yaml-rust2` over `serde_yaml`:
//!   - serde_yaml is officially deprecated as of 0.9.34.
//!   - yaml-rust2 is the maintained YAML 1.2 fork and surfaces the
//!     raw `Yaml` enum, which is what we want — we're not
//!     deserializing into known shapes; we're walking the parsed tree
//!     to classify leaves and flatten nested objects.
//!
//! ## Type inference
//!
//! Each leaf maps to one of `text` / `number` / `boolean` / `date` /
//! `datetime` / `wikilink`, or a `list` of those, or a `tag_list`
//! (Obsidian-flavored hashtag convention). Heuristics are bounded:
//! we don't second-guess yaml-rust2's existing scalar typing for
//! numbers / booleans / null — we only layer date / datetime /
//! wikilink / tag-list on top of strings it already classified as
//! text.
//!
//! ## Nested objects
//!
//! Flattened via dotted keys: `person.name`, `person.role.title`,
//! etc. Documented as a deliberate choice in the issue; revisit if
//! testers find it surprising.
//!
//! ## Malformed YAML
//!
//! The parser never returns an error to the caller. yaml-rust2's
//! `YamlLoader::load_from_str` is whole-document — any syntax
//! error in the frontmatter aborts the parse and we return an
//! empty `Vec<Property>` plus a single `PropertyParseWarning`
//! describing the failure. We do NOT do per-line shrink + retry;
//! a malformed line wipes the row's properties. Future-issue:
//! implement a real partial parser if testers report frequent
//! "lost everything on one typo" friction.
//!
//! ## Deep nesting
//!
//! `walk_value` is recursion-bounded by `MAX_WALK_DEPTH` so a
//! synced vault containing a pathological note (mappings nested
//! beyond reasonable structure) doesn't stack-overflow the
//! scanner. Past the depth we record a warning and stop
//! descending — the prefix that fit under the budget still
//! lands.

use std::ops::Range;

use yaml_rust2::yaml::Hash as YamlHash;
use yaml_rust2::{Yaml, YamlEmitter, YamlLoader};

/// Maximum nesting depth for `walk_value`. yaml-rust2 has a
/// parser-side guard but no runtime cap on the resulting tree, so a
/// pathologically deep mapping in a synced vault note could blow
/// the indexer's stack. 32 levels covers any realistic frontmatter
/// shape (Obsidian / Logseq / Bear style); past it we emit a
/// `PropertyParseWarning` and stop descending. The prefix that fit
/// under the budget still lands.
const MAX_WALK_DEPTH: usize = 32;

/// One parsed frontmatter key-value pair with its inferred type.
#[derive(Debug, Clone, PartialEq)]
pub struct Property {
    /// Dot-joined key path: `tags`, `person.name`, etc. Unicode keys
    /// pass through verbatim.
    pub key: String,
    /// Stable source-key identity. Pass this to identity-based writes;
    /// `key` alone cannot distinguish typed keys from quoted string keys.
    pub key_identity: String,
    pub value: PropertyValue,
}

/// Inferred type + value for a single property.
///
/// Variants are deliberately flat — no metadata (provenance, parse
/// site, etc.) — so the storage layer (#54) can persist them with a
/// single discriminator column.
#[derive(Debug, Clone, PartialEq)]
pub enum PropertyValue {
    Text(String),
    Integer(i64),
    Float(f64),
    Boolean(bool),
    /// `YYYY-MM-DD` strings get classified as dates rather than
    /// generic text. The original string is preserved verbatim so
    /// downstream formatters can re-emit it without timezone games.
    Date(String),
    /// ISO-8601 datetime strings (`YYYY-MM-DDTHH:MM:SS` + optional
    /// `Z` or `±HH:MM`). Preserved as text.
    Datetime(String),
    /// A YAML string of the form `[[target]]` (Obsidian convention
    /// for wikilinks inside frontmatter values). The inner target is
    /// stored; the brackets are stripped.
    Wikilink(String),
    /// Homogeneous list of leaf values. Mixed-type input collapses
    /// to a `List` of `Text` per the spec.
    List(Vec<PropertyValue>),
    /// List of bare tag strings. Produced when either:
    ///   - the key is exactly `tags` (Obsidian convention), or
    ///   - the value is a list whose entries are all `#`-prefixed
    ///     strings (we strip the `#` when storing each tag).
    TagList(Vec<String>),
}

/// A non-fatal warning produced while parsing frontmatter. Returned
/// alongside any properties that did parse so the caller can show the
/// user "we read this much of your frontmatter, here's what went
/// wrong with the rest."
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PropertyParseWarning {
    /// Best-effort key path the warning belongs to. `None` when the
    /// failure happened before any keys could be associated (e.g. the
    /// YAML lexer aborted at line 1).
    pub key_path: Option<String>,
    pub message: String,
}

/// Find the frontmatter block bounds in `source`, returning the
/// byte range of the YAML body (between the two `---` lines).
///
/// `None` when the file doesn't start with a delimiter line; this is
/// the fast path for plain-Markdown notes and gets taken on the vast
/// majority of files in a typical vault.
pub fn frontmatter_range(source: &str) -> Option<Range<usize>> {
    // Strict: the leading delimiter must be at byte 0.
    let after_first = strip_opening_delimiter(source)?;
    let body_start = source.len() - after_first.len();
    // Look for the closing `---` at the start of a line, the first included.
    let mut line_start = 0usize;
    loop {
        if let Some(after_delim) = after_first[line_start..].strip_prefix("---") {
            // The closing delimiter line must be exactly `---` followed
            // by EOL (with optional trailing whitespace).
            let line_end = after_delim.find('\n').unwrap_or(after_delim.len());
            if after_delim[..line_end].trim().is_empty() {
                return Some(body_start..body_start + line_start);
            }
        }
        line_start += after_first[line_start..].find("\n---")? + 1; // past the `\n`
    }
}

/// Return the source slice past a YAML frontmatter block, if any —
/// i.e. the Markdown body the reader actually sees. When there's no
/// detectable frontmatter (no leading `---` line, or no matching
/// closing `---`), returns `source` unchanged.
///
/// Wrap-around helper for parsers that operate on the body and would
/// be confused by YAML's `---` delimiters (which pulldown-cmark
/// reads as Setext H2 underlines when they follow non-blank text —
/// issue #227). Uses `frontmatter_range` for detection so the
/// definition of "is this a frontmatter block" stays in one place.
///
/// Line-ending support after the closing `---`: LF and CRLF are
/// consumed. Bare CR (classic-Mac line terminators) is not — those
/// files would pass the leading CR through to the parser, but
/// classic-Mac line endings have been out of practical use for two
/// decades and pulldown-cmark itself doesn't treat bare CR as a
/// line boundary either, so the asymmetry doesn't matter in
/// practice.
pub fn body_after_frontmatter(source: &str) -> &str {
    let Some(range) = frontmatter_range(source) else {
        return source;
    };
    // `range.end` is the start of the closing `---` line. Skip the
    // `---` plus its line ending (CRLF or LF). If the file ended at
    // the closing delimiter with no trailing newline, return the
    // empty slice past it.
    let after_body = &source[range.end..];
    let Some(rest) = after_body.strip_prefix("---") else {
        return source;
    };
    rest.strip_prefix("\r\n")
        .or_else(|| rest.strip_prefix('\n'))
        .unwrap_or(rest)
}

/// A note split into its frontmatter source and its Markdown body — the
/// data model the U3 editor stands on (the editor buffer holds
/// `body` only; the properties widget owns `fm_source`), landed by #469.
///
/// `fm_source` is the **exact bytes between the delimiters** (no `---`),
/// and `""` when the note has no well-formed frontmatter — the public
/// contract [`split_note`]/[`compose_note`] round-trip against. An empty
/// block (`---` on the first two lines) has [`EMPTY_BLOCK_SOURCE`] instead of
/// no bytes, or a host that saves the body would drop it.
///
/// The two private `open`/`close` fields capture the exact delimiter
/// bytes [`split_note`] consumed (the opening line incl. any BOM and
/// trailing whitespace; the closing `---` line incl. its line ending or
/// its absence at EOF). They exist solely so [`NoteParts::compose`] can
/// reconstruct the original file **byte-for-byte** for a pass-through
/// save — `body_after_frontmatter`'s boundary tolerates `--- \n`
/// openers, CRLF closers, a leading BOM, and a missing final newline,
/// and none of those survive a fixed `---\n…---\n` template. Keeping
/// them private preserves the public two-field shape the Swift side
/// (`NoteDocument.fmSource`/`bodyText`) mirrors while making the
/// round-trip law exact regardless of authored delimiter shape.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct NoteParts {
    /// Exact bytes between the `---` delimiters (trailing newline of the
    /// last YAML line included), or `""` when there is no frontmatter, or
    /// [`EMPTY_BLOCK_SOURCE`] when there is nothing between them.
    pub fm_source: String,
    /// The Markdown body — everything after the closing delimiter line,
    /// or the whole file when there is no frontmatter.
    pub body: String,
    /// Opening-delimiter bytes consumed from byte 0 (`\u{FEFF}?---<ws>*\n`),
    /// or `""` when there is no frontmatter. Private: reconstruction only.
    open: String,
    /// Closing-delimiter bytes (`---` + `\r\n`/`\n`/nothing-at-EOF), or
    /// `""` when there is no frontmatter. Private: reconstruction only.
    close: String,
    /// Nothing stands between the delimiters. Private: reconstruction only.
    is_empty_block: bool,
}

/// The `fm_source` of a note whose frontmatter block is empty: a blank line.
const EMPTY_BLOCK_SOURCE: &str = "\n";

impl NoteParts {
    /// Reconstruct the source this `NoteParts` was split from, byte for
    /// byte. This is the pass-through save path: `split_note(s).compose()
    /// == s` for every `s` (the round-trip law), because `open`/`close`
    /// carry the exact delimiter bytes the split consumed.
    #[must_use]
    pub fn compose(&self) -> String {
        let mut out = String::with_capacity(
            self.open.len() + self.fm_source.len() + self.close.len() + self.body.len(),
        );
        out.push_str(&self.open);
        if !self.is_empty_block {
            out.push_str(&self.fm_source);
        }
        out.push_str(&self.close);
        out.push_str(&self.body);
        out
    }
}

/// Split a note into `{ fm_source, body }` at the frontmatter boundary.
///
/// Total: **any** input splits. When `source` has well-formed
/// frontmatter (per [`frontmatter_range`] — the single source of truth
/// for the boundary, reused here so there is never a second delimiter
/// parser), `fm_source` is the exact bytes between the delimiters and
/// `body` is everything after the closing delimiter line. Otherwise
/// `fm_source == ""` and `body == source` (the plain-Markdown fast
/// path, and the mid-edit "opener but no close" shape both land here —
/// `frontmatter_range` returns `None` for both).
///
/// The returned [`NoteParts`] round-trips byte-exact via
/// [`NoteParts::compose`]; see that method and the type docs for why the
/// delimiter bytes are captured privately.
#[must_use]
pub fn split_note(source: &str) -> NoteParts {
    let Some(range) = frontmatter_range(source) else {
        // No frontmatter: everything is body; nothing to reconstruct
        // around. `compose()` then returns `body` unchanged.
        return NoteParts {
            fm_source: String::new(),
            body: source.to_string(),
            open: String::new(),
            close: String::new(),
            is_empty_block: false,
        };
    };
    // `range` is `body_start..closing_line_start`. Byte 0..body_start is
    // the opening delimiter (BOM + `---` + trailing ws + `\n`); the slice
    // `range` is `fm_source`. The closing delimiter is `---` plus its
    // line ending, computed exactly as `body_after_frontmatter` strips
    // it, so `open ⊕ fm_source ⊕ close ⊕ body == source`.
    let open = source[..range.start].to_string();
    let is_empty_block = range.is_empty();
    let fm_source = if is_empty_block {
        EMPTY_BLOCK_SOURCE.to_string()
    } else {
        source[range.clone()].to_string()
    };
    let after_body = &source[range.end..];
    // `after_body` starts with `---` by construction (that's what
    // `frontmatter_range` located). Consume it plus one CRLF or LF, or
    // nothing if the file ended at the delimiter — mirroring
    // `body_after_frontmatter` precisely.
    let rest = after_body
        .strip_prefix("---")
        .expect("frontmatter_range guarantees a closing `---` at range.end");
    let body = rest
        .strip_prefix("\r\n")
        .or_else(|| rest.strip_prefix('\n'))
        .unwrap_or(rest);
    let close_len = after_body.len() - body.len();
    NoteParts {
        fm_source,
        body: body.to_string(),
        open,
        close: source[range.end..range.end + close_len].to_string(),
        is_empty_block,
    }
}

/// A note split at its frontmatter boundary, with the body's place in the
/// whole text: what a host's body-only buffer is built from.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct NoteSplit {
    pub fm_source: String,
    pub body: String,
    /// Body start in the whole text, UTF-8 bytes.
    pub body_byte_offset: u64,
    /// Newlines before the body start (whole-text line → body line).
    pub body_line_offset: u32,
}

/// [`split_note`] with the body's offsets, computed exactly as
/// `VaultSession::read_note_parts` computes them for a file's bytes (it
/// calls this), so a buffer built from kept text (plan 43 PR 29 §5) and
/// one loaded from disk agree. The body is a suffix of `source`
/// (`split_note` never rewrites bytes), so the prefix length is the
/// difference.
#[must_use]
pub fn split_note_with_offsets(source: &str) -> NoteSplit {
    let parts = split_note(source);
    let body_byte_offset = source.len() - parts.body.len();
    let body_line_offset = source[..body_byte_offset]
        .bytes()
        .filter(|b| *b == b'\n')
        .count() as u32;
    NoteSplit {
        fm_source: parts.fm_source,
        body: parts.body,
        body_byte_offset: body_byte_offset as u64,
        body_line_offset,
    }
}

/// Compose a frontmatter source and a body back into a note, applying
/// the **canonical** delimiter shape.
///
/// - `fm_source == ""` → the note has no frontmatter; returns `body`
///   unchanged (no delimiters synthesized).
/// - `fm_source != ""` → emits `---\n{fm}\n---\n{body}`, where `{fm}` is
///   `fm_source` with any trailing newlines collapsed (the closing
///   delimiter owns the newline that ends the block). CRLF authored
///   *inside* the frontmatter is preserved per-line — only the trailing
///   run at the very end is trimmed. If nothing else is in it, the block
///   is empty: `---\n---\n{body}`.
///
/// This is the path a caller takes when the frontmatter text **changed**
/// relative to the loaded [`NoteParts`] (e.g. the properties widget wrote
/// new YAML): it normalizes the delimiter/newline shape rather than
/// trying to preserve a shape that no longer corresponds to authored
/// bytes. A pure pass-through save — body edited, frontmatter untouched
/// — should go through [`NoteParts::compose`] instead, which is
/// byte-exact. When `fm_source` is already in canonical shape (a single
/// trailing `\n`, LF delimiters, no BOM — the form
/// [`set_property_in_source`]/`emit_hash_body` produce), the two agree.
#[must_use]
pub fn compose_note(fm_source: &str, body: &str) -> String {
    if fm_source.is_empty() {
        return body.to_string();
    }
    // Collapse the trailing newline run so the emitted `---` closing line
    // sits flush — the delimiter owns that separator. `trim_end_matches`
    // over both `\n` and `\r` handles an authored `…\r\n` or `…\n` tail
    // without disturbing interior CRLF line breaks.
    let fm_trimmed = fm_source.trim_end_matches(['\n', '\r']);
    let mut out = String::with_capacity(fm_trimmed.len() + body.len() + 9);
    out.push_str("---\n");
    if !fm_trimmed.is_empty() {
        out.push_str(fm_trimmed);
        out.push('\n');
    }
    out.push_str("---\n");
    out.push_str(body);
    out
}

/// The `fm_source` that leaves `body` without a property: none, or an empty
/// block if `body` starts like a block itself. It would be read as one.
pub(crate) fn source_of_no_properties(body: &str) -> &'static str {
    if frontmatter_range(body).is_some() {
        EMPTY_BLOCK_SOURCE
    } else {
        ""
    }
}

/// Validate that `fm_source` is acceptable frontmatter to store: either
/// empty (the note will carry no frontmatter) or a single YAML document
/// that parses as a **mapping** (Obsidian's frontmatter contract). On
/// failure returns [`FrontmatterEditError::MalformedFrontmatter`] with a
/// line/column-bearing message and — critically — the caller writes
/// nothing (the show-source YAML toggle keeps the user's draft on a
/// parse error, DoD §F).
///
/// Unlike [`set_property_in_source`], this does **not** round-trip the
/// text through yaml-rust2's emitter: `set_frontmatter_source` stores the
/// user's authored YAML verbatim, so comments, anchors, and formatting
/// are preserved (they're the source of truth, not a re-emitted view).
/// Validation is therefore parse-only — we confirm the shape, we don't
/// rewrite it.
///
/// An empty-but-present block (whitespace/comments only, parsing to
/// `Null`/`BadValue`) is accepted: it's a valid empty mapping the user
/// may be mid-authoring, and storing it verbatim loses nothing.
pub fn validate_frontmatter_source(fm_source: &str) -> Result<(), FrontmatterEditError> {
    if fm_source.is_empty() {
        return Ok(());
    }
    let docs = YamlLoader::load_from_str(fm_source).map_err(|e| {
        // `ScanError`'s Display already reads
        // "<info> at byte N line L column C" — surface it verbatim so the
        // UI can show the user exactly where their YAML broke.
        FrontmatterEditError::MalformedFrontmatter(format!("YAML parse error: {e}"))
    })?;
    // Corruption guards (Codoki #500 + principal review). The written block
    // must READ BACK as itself: `split_note(compose_note(fm, body))` must
    // return exactly `fm`. Two ways an accepted-by-YAML block can violate
    // that and silently truncate on the NEXT load:
    //   1. Multi-document YAML — the interior `---` separator line is a
    //      closing delimiter to the note scanner.
    //   2. A line the scanner reads as a closing delimiter inside a SINGLE
    //      document (e.g. a `---` line as block-scalar content) — legal
    //      YAML, still corrupts the note. The re-split identity check below
    //      is the total guard; the multi-doc check first gives the clearer
    //      message for the common case.
    if docs.len() > 1 {
        return Err(FrontmatterEditError::MalformedFrontmatter(
            "frontmatter must be a single YAML document (an interior '---' \
             line would be read as the closing delimiter)"
                .to_string(),
        ));
    }
    // Re-split identity: the block must read back as itself. `fm_source`
    // includes the final line's `\n` (bytes between delimiters) and
    // `compose_note` re-normalizes the tail, so compare both sides with
    // trailing newlines trimmed — a delimiter-look-alike line truncates the
    // reread block, which this catches regardless of tail shape.
    let reread = split_note(&compose_note(fm_source, ""));
    if reread.fm_source.trim_end_matches(['\n', '\r']) != fm_source.trim_end_matches(['\n', '\r']) {
        return Err(FrontmatterEditError::MalformedFrontmatter(
            "frontmatter contains a line that would be read as the closing \
             '---' delimiter; quote or indent it"
                .to_string(),
        ));
    }
    match docs.into_iter().next() {
        Some(Yaml::Hash(_)) => Ok(()),
        // A block that parses to nothing / null / a bad scalar is an
        // acceptable empty mapping — same tolerance as `parse_hash`'s
        // empty-frontmatter starting point, minus the comments-only guard
        // (verbatim storage preserves comments here, so there's nothing to
        // silently drop).
        None | Some(Yaml::Null) | Some(Yaml::BadValue) => Ok(()),
        Some(other) => Err(FrontmatterEditError::MalformedFrontmatter(format!(
            "frontmatter must be a YAML mapping; got {}",
            yaml_type_name(&other)
        ))),
    }
}

/// True when `source` begins with a frontmatter **opening** delimiter line
/// (`---` + optional trailing whitespace + `\n`, after an optional UTF-8 BOM)
/// — the necessary precondition for any frontmatter block, independent of
/// whether a closing delimiter exists. Reads only the first line.
///
/// The #407 rope-native `apply_edit` uses this to decide, after materialising
/// only a bounded head, whether a `fm_end == 0` result is final (no opener ⇒
/// no frontmatter, stable under any edit below) or whether it must keep
/// scanning further for a closing delimiter (opener present, close not yet
/// seen in the materialised head).
pub fn starts_with_opening_delimiter(source: &str) -> bool {
    strip_opening_delimiter(source).is_some()
}

/// Returns the source slice past the opening `---` line if and only
/// if the file starts with one (byte 0 must be `-`, or a UTF-8 BOM
/// followed by `-`).
///
/// The dashes must be followed by EOL, with optional trailing
/// whitespace tolerated on the line. The closing delimiter already
/// accepts the same shape via `trailing.trim().is_empty()`; symmetry
/// matters because files authored with `--- \n` at byte 0 previously
/// looked like "no frontmatter at all" while the same trailing-space
/// pattern on the closing delimiter was accepted (#93 item 4).
///
/// A leading UTF-8 BOM (`\u{FEFF}`) is tolerated and consumed before
/// the dash check — many editors default-save UTF-8-with-BOM, and
/// without this the writer would synthesize a duplicate frontmatter
/// block ahead of the BOM and silently shadow the user's original
/// (audit #173).
///
/// A bare `---` at EOF still isn't a valid opening (no body can
/// follow), so a missing newline returns `None`.
fn strip_opening_delimiter(source: &str) -> Option<&str> {
    let body_source = source.strip_prefix('\u{FEFF}').unwrap_or(source);
    let after_dashes = body_source.strip_prefix("---")?;
    let line_end = after_dashes.find('\n')?;
    let trailing = &after_dashes[..line_end];
    if !trailing.chars().all(char::is_whitespace) {
        return None;
    }
    Some(&after_dashes[line_end + 1..])
}

/// Parse the frontmatter block out of `source` and return typed
/// properties plus any non-fatal warnings.
///
/// Always returns: never panics, never errors. Bad YAML produces an
/// empty (or partial) properties vec + a warning entry.
pub fn extract_frontmatter(source: &str) -> (Vec<Property>, Vec<PropertyParseWarning>) {
    let (properties, warnings, _) = extract_frontmatter_with_root(source, |_| ());
    (properties, warnings)
}

/// The TOP-LEVEL YAML keys of a frontmatter block, in document order.
///
/// This is deliberately *not* derivable from [`extract_frontmatter`]: that
/// flattens nested mappings (`person: {name: …}` becomes `person.name`) and
/// drops shapes it can't type, so a caller checking "does this key already
/// exist?" against properties would miss the container key and silently
/// replace it on write (W4-4 adversarial round 6). Add-property surfaces must
/// collision-check against this instead.
pub fn frontmatter_top_level_keys(source: &str) -> Vec<String> {
    let Some(range) = frontmatter_range(source) else {
        return Vec::new();
    };
    let Ok(docs) = YamlLoader::load_from_str(&source[range]) else {
        return Vec::new();
    };
    match docs.into_iter().next() {
        Some(Yaml::Hash(map)) => map.iter().map(|(k, _)| yaml_key_to_string(k)).collect(),
        _ => Vec::new(),
    }
}

/// Parse frontmatter once while allowing another crate-internal projection to
/// inspect the same raw YAML root before it is converted to Slate's typed,
/// flattened [`Property`] model.
///
/// This is intentionally crate-visible rather than public API. Most callers
/// should use [`extract_frontmatter`]; scanner projections whose source
/// contract cannot be recovered from `PropertyValue` (for example, recursively
/// nested Dataview tag arrays) can supply a bounded `project` closure and avoid
/// reparsing the document. `None` means there was no parseable YAML document.
pub(crate) fn extract_frontmatter_with_root<T>(
    source: &str,
    project: impl FnOnce(&Yaml) -> T,
) -> (Vec<Property>, Vec<PropertyParseWarning>, Option<T>) {
    let range = match frontmatter_range(source) {
        Some(r) => r,
        None => return (Vec::new(), Vec::new(), None),
    };
    let yaml_src = &source[range];

    let docs = match YamlLoader::load_from_str(yaml_src) {
        Ok(d) => d,
        Err(e) => {
            return (
                Vec::new(),
                vec![PropertyParseWarning {
                    key_path: None,
                    message: format!("YAML parse error: {e}"),
                }],
                None,
            );
        }
    };

    let Some(root) = docs.into_iter().next() else {
        return (Vec::new(), Vec::new(), None);
    };
    let projected = Some(project(&root));

    let mut props = Vec::new();
    let mut warnings = Vec::new();

    match root {
        Yaml::Hash(map) => {
            for (k, v) in map {
                let key = yaml_key_to_string(&k);
                let identity = crate::property_key::yaml_key_identity(&k);
                walk_value(&key, &identity, &v, 0, &mut props, &mut warnings);
            }
        }
        Yaml::Null | Yaml::BadValue => {
            // Empty `---\n---` block is fine — no properties, no warning.
        }
        other => {
            warnings.push(PropertyParseWarning {
                key_path: None,
                message: format!(
                    "frontmatter root must be a YAML mapping; got {}",
                    yaml_type_name(&other)
                ),
            });
        }
    }

    (props, warnings, projected)
}

/// Recursively walk one YAML value, emitting flat `Property` rows for
/// every leaf. Nested mappings get dotted-key flattening; lists get
/// classified as `List` or `TagList`.
///
/// `depth` is the current nesting level; root callers pass 0. Past
/// `MAX_WALK_DEPTH` we emit a warning and stop descending so a
/// pathologically nested note can't stack-overflow the scanner.
fn walk_value(
    key: &str,
    identity: &str,
    value: &Yaml,
    depth: usize,
    props: &mut Vec<Property>,
    warnings: &mut Vec<PropertyParseWarning>,
) {
    match value {
        Yaml::Hash(map) => {
            // Boundary guard sits on the parent (this Hash), not on
            // each child. Recursing into N children at depth+1 and
            // letting each one trip its own guard would emit N
            // warnings for a wide map at the cap — Codoki PR 95
            // callout. Emit one warning for the boundary key and
            // don't iterate.
            if depth >= MAX_WALK_DEPTH {
                warnings.push(PropertyParseWarning {
                    key_path: Some(key.to_string()),
                    message: format!(
                        "nesting exceeds the maximum depth of {MAX_WALK_DEPTH}; deeper keys are skipped"
                    ),
                });
                return;
            }
            for (k, v) in map {
                let sub_key = yaml_key_to_string(k);
                let full_key = format!("{key}.{sub_key}");
                let child_identity = crate::property_key::nested_key_identity(identity, k);
                walk_value(&full_key, &child_identity, v, depth + 1, props, warnings);
            }
        }
        Yaml::Array(items) => match classify_list(key, items) {
            Some(value) => props.push(Property {
                key: key.to_string(),
                key_identity: identity.to_string(),
                value,
            }),
            None => warnings.push(PropertyParseWarning {
                key_path: Some(key.to_string()),
                message:
                    "list contains a nested mapping; flattening lists of objects is not supported"
                        .to_string(),
            }),
        },
        Yaml::Null => {
            // Explicit null in YAML — represent as empty text for
            // now. The properties panel can render this as "(empty)".
            props.push(Property {
                key: key.to_string(),
                key_identity: identity.to_string(),
                value: PropertyValue::Text(String::new()),
            });
        }
        leaf => {
            if let Some(value) = classify_leaf(key, leaf) {
                props.push(Property {
                    key: key.to_string(),
                    key_identity: identity.to_string(),
                    value,
                });
            } else {
                warnings.push(PropertyParseWarning {
                    key_path: Some(key.to_string()),
                    message: format!("unsupported YAML value type {}", yaml_type_name(leaf)),
                });
            }
        }
    }
}

/// Classify a single YAML leaf — non-string scalars go through
/// yaml-rust2's existing typing; strings get layered date / datetime /
/// wikilink detection on top.
fn classify_leaf(key: &str, value: &Yaml) -> Option<PropertyValue> {
    match value {
        Yaml::Integer(i) => Some(PropertyValue::Integer(*i)),
        // yaml-rust2 marks scalars as Real when they look numeric but
        // aren't integers. Most of those parse cleanly as f64
        // (`3.14`, `1e-3`, etc.), but `.nan` / `.inf` / `-.inf` and
        // numerically-suspect forms can fail. Falling back to Text
        // keeps the property visible to the user instead of
        // surfacing an unsupported-type warning — Codoki's PR 81
        // callout.
        Yaml::Real(s) => Some(
            s.parse::<f64>()
                .map(PropertyValue::Float)
                .unwrap_or_else(|_| PropertyValue::Text(s.clone())),
        ),
        Yaml::Boolean(b) => Some(PropertyValue::Boolean(*b)),
        Yaml::String(s) => Some(classify_string(key, s)),
        // BadValue is yaml-rust2's "couldn't parse this scalar"
        // signal; treat as text so the user sees what was authored.
        Yaml::BadValue => Some(PropertyValue::Text(value_to_string(value))),
        // yaml-rust2 leaves YAML aliases (`*ref`) unresolved — it
        // hands us a `Yaml::Alias(anchor_id)` without expanding to
        // the anchor target. We don't keep the anchor table around
        // long enough to resolve it ourselves, so emit a visible
        // placeholder. Without this branch the key would route
        // through the walk_value default arm and get dropped behind
        // an "unsupported YAML value type alias" warning — meaning
        // a YAML feature the user explicitly wrote vanishes from
        // the properties panel.
        Yaml::Alias(_) => Some(PropertyValue::Text(
            "<YAML alias — not resolved>".to_string(),
        )),
        _ => None,
    }
}

/// Layered inference on top of a YAML string. Order matters:
/// wikilink → datetime → date → text fallback. (Datetime checked
/// before date because `2024-01-02T03:04:05` matches the date prefix
/// too.)
fn classify_string(key: &str, s: &str) -> PropertyValue {
    if let Some(target) = wikilink_target(s) {
        return PropertyValue::Wikilink(target);
    }
    if is_datetime(s) {
        return PropertyValue::Datetime(s.to_string());
    }
    if is_date(s) {
        return PropertyValue::Date(s.to_string());
    }
    let _ = key; // reserved for future per-key inference (e.g. URL on a `url:` key)
    PropertyValue::Text(s.to_string())
}

/// Returns the bracketed inner target if `s` matches `[[target]]`
/// exactly (no surrounding whitespace, no display text). YAML
/// strings holding wikilinks are an Obsidian convention; this
/// gives the storage layer a typed bridge into #50's links table
/// without re-parsing on the read path.
fn wikilink_target(s: &str) -> Option<String> {
    let inner = s.strip_prefix("[[")?.strip_suffix("]]")?;
    if inner.is_empty() || inner.contains("\n") {
        return None;
    }
    Some(inner.to_string())
}

/// Strict `YYYY-MM-DD` check: 4 digits + `-` + 2 digits + `-` + 2
/// digits, exactly 10 characters total. Doesn't validate that the
/// date is real (Feb 31 etc.) — that's calendar arithmetic that
/// neither the YAML spec nor V1's Properties Panel needs.
fn is_date(s: &str) -> bool {
    let bytes = s.as_bytes();
    bytes.len() == 10
        && bytes[..4].iter().all(|b| b.is_ascii_digit())
        && bytes[4] == b'-'
        && bytes[5..7].iter().all(|b| b.is_ascii_digit())
        && bytes[7] == b'-'
        && bytes[8..10].iter().all(|b| b.is_ascii_digit())
}

/// ISO 8601-ish datetime: a date prefix + `T` + `HH:MM:SS`, plus an
/// optional zone suffix (`Z` or `±HH:MM`).
fn is_datetime(s: &str) -> bool {
    let bytes = s.as_bytes();
    if bytes.len() < 19 {
        return false;
    }
    if !is_date(&s[..10]) {
        return false;
    }
    if bytes[10] != b'T' {
        return false;
    }
    if !(bytes[11..13].iter().all(|b| b.is_ascii_digit())
        && bytes[13] == b':'
        && bytes[14..16].iter().all(|b| b.is_ascii_digit())
        && bytes[16] == b':'
        && bytes[17..19].iter().all(|b| b.is_ascii_digit()))
    {
        return false;
    }
    let suffix = &s[19..];
    if suffix.is_empty() || suffix == "Z" {
        return true;
    }
    // ±HH:MM
    let bytes = suffix.as_bytes();
    bytes.len() == 6
        && (bytes[0] == b'+' || bytes[0] == b'-')
        && bytes[1..3].iter().all(|b| b.is_ascii_digit())
        && bytes[3] == b':'
        && bytes[4..6].iter().all(|b| b.is_ascii_digit())
}

/// Classify a YAML list. Returns `None` if it contains a nested
/// mapping (which we don't flatten — that would lose ordering).
fn classify_list(key: &str, items: &[Yaml]) -> Option<PropertyValue> {
    // `tags:` key with a list of bare strings → TagList regardless
    // of `#` prefix. The list values may include `#`-prefixed forms;
    // strip the prefix for storage so consumers don't have to.
    let key_is_tags = key.eq_ignore_ascii_case("tags");

    let mut child_values: Vec<PropertyValue> = Vec::with_capacity(items.len());
    let mut all_strings_hash_prefixed = true;
    let mut any_string = false;

    for item in items {
        if matches!(item, Yaml::Hash(_)) {
            return None;
        }
        let classified = match item {
            Yaml::Array(_) => {
                // Lists-of-lists: collapse the inner list to text to
                // keep the outer list homogeneous-classified-as-Text.
                PropertyValue::Text(value_to_string(item))
            }
            _ => match classify_leaf(key, item) {
                Some(v) => v,
                None => PropertyValue::Text(value_to_string(item)),
            },
        };
        if let PropertyValue::Text(s) = &classified {
            any_string = true;
            if !s.starts_with('#') {
                all_strings_hash_prefixed = false;
            }
        } else {
            all_strings_hash_prefixed = false;
        }
        child_values.push(classified);
    }

    if key_is_tags {
        let tags: Vec<String> = child_values
            .iter()
            .map(|v| match v {
                PropertyValue::Text(s) => s.strip_prefix('#').unwrap_or(s).to_string(),
                other => value_to_string_value(other),
            })
            .collect();
        return Some(PropertyValue::TagList(tags));
    }

    if any_string && all_strings_hash_prefixed {
        let tags: Vec<String> = child_values
            .iter()
            .map(|v| match v {
                PropertyValue::Text(s) => s.strip_prefix('#').unwrap_or(s).to_string(),
                _ => unreachable!("guarded by all_strings_hash_prefixed"),
            })
            .collect();
        return Some(PropertyValue::TagList(tags));
    }

    // Homogeneous? If yes, return the list as-is. If mixed types,
    // collapse to a list of Text per the spec.
    let homogeneous = is_homogeneous(&child_values);
    if homogeneous {
        Some(PropertyValue::List(child_values))
    } else {
        let texts: Vec<PropertyValue> = child_values
            .into_iter()
            .map(|v| PropertyValue::Text(value_to_string_value(&v)))
            .collect();
        Some(PropertyValue::List(texts))
    }
}

fn is_homogeneous(values: &[PropertyValue]) -> bool {
    let first = match values.first() {
        Some(v) => v,
        None => return true,
    };
    values
        .iter()
        .all(|v| std::mem::discriminant(v) == std::mem::discriminant(first))
}

fn yaml_key_to_string(k: &Yaml) -> String {
    match k {
        Yaml::String(s) => s.clone(),
        Yaml::Null => "null".to_string(),
        other => value_to_string(other),
    }
}

fn value_to_string(value: &Yaml) -> String {
    match value {
        Yaml::String(s) => s.clone(),
        Yaml::Integer(i) => i.to_string(),
        Yaml::Real(s) => s.clone(),
        Yaml::Boolean(b) => b.to_string(),
        Yaml::Null => String::new(),
        Yaml::BadValue => "<bad>".to_string(),
        Yaml::Array(_) | Yaml::Hash(_) | Yaml::Alias(_) => format!("{value:?}"),
    }
}

fn value_to_string_value(v: &PropertyValue) -> String {
    match v {
        PropertyValue::Text(s) => s.clone(),
        PropertyValue::Integer(i) => i.to_string(),
        PropertyValue::Float(f) => f.to_string(),
        PropertyValue::Boolean(b) => b.to_string(),
        PropertyValue::Date(s) => s.clone(),
        PropertyValue::Datetime(s) => s.clone(),
        PropertyValue::Wikilink(t) => format!("[[{t}]]"),
        PropertyValue::List(items) => {
            let parts: Vec<String> = items.iter().map(value_to_string_value).collect();
            parts.join(", ")
        }
        PropertyValue::TagList(tags) => tags
            .iter()
            .map(|t| format!("#{t}"))
            .collect::<Vec<_>>()
            .join(", "),
    }
}

fn yaml_type_name(value: &Yaml) -> &'static str {
    match value {
        Yaml::Real(_) => "real",
        Yaml::Integer(_) => "integer",
        Yaml::String(_) => "string",
        Yaml::Boolean(_) => "boolean",
        Yaml::Array(_) => "array",
        Yaml::Hash(_) => "hash",
        Yaml::Alias(_) => "alias",
        Yaml::Null => "null",
        Yaml::BadValue => "bad-value",
    }
}

// --- Edit primitives for set_property / delete_property ---------------

/// Outcome of a delete-property edit on a source string.
///
/// `Unchanged` covers the cases where the requested key isn't in the
/// frontmatter (or there's no frontmatter at all) — callers short-
/// circuit on this without writing to disk.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum FrontmatterEdit {
    Unchanged,
    Changed(String),
}

/// Errors that prevent us from editing the frontmatter cleanly.
///
/// `MalformedFrontmatter` covers source-side problems (broken YAML,
/// stacked delimiters, anchors we can't preserve). `InvalidPropertyValue`
/// covers caller-side problems (a `PropertyValue` whose shape can't be
/// emitted such that the read path will round-trip it back to the
/// same variant — non-finite floats, wikilinks containing `]]`, etc.).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum FrontmatterEditError {
    MalformedFrontmatter(String),
    InvalidPropertyValue { reason: String },
}

impl std::fmt::Display for FrontmatterEditError {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            FrontmatterEditError::MalformedFrontmatter(reason) => {
                write!(f, "frontmatter is malformed: {reason}")
            }
            FrontmatterEditError::InvalidPropertyValue { reason } => {
                write!(f, "invalid property value: {reason}")
            }
        }
    }
}

impl std::error::Error for FrontmatterEditError {}

/// Insert or replace `key` → `value` in the frontmatter block, returning
/// the rewritten source.
///
/// Behavior:
///   - If `source` has no frontmatter block, prepend one carrying just
///     this key. The body byte range is left untouched.
///   - If the block exists, the YAML hash is mutated via the
///     `LinkedHashMap::replace` semantics: existing keys keep their
///     position; brand-new keys append at the end.
///   - YAML comments inside the block are stripped by the emitter —
///     `yaml-rust2`'s emitter doesn't round-trip them. The body
///     (everything after the closing `---`) is byte-identical to the
///     input.
///   - A malformed YAML block returns `MalformedFrontmatter`; we don't
///     try to merge into broken YAML.
pub fn set_property_in_source(
    source: &str,
    key: &str,
    value: &PropertyValue,
) -> Result<String, FrontmatterEditError> {
    reject_dotted_key(key)?;
    set_property_with_key(source, Yaml::String(key.to_string()), value, Some(key))
}

/// Set the exact top-level source key published in `Property.key_identity`.
pub fn set_property_by_identity_in_source(
    source: &str,
    identity: &str,
    value: &PropertyValue,
) -> Result<String, FrontmatterEditError> {
    let key = crate::property_key::property_key_yaml(identity)?;
    set_property_with_key(source, key, value, None)
}

fn set_property_with_key(
    source: &str,
    yaml_key: Yaml,
    value: &PropertyValue,
    legacy_key: Option<&str>,
) -> Result<String, FrontmatterEditError> {
    let yaml_value = property_value_to_yaml(value)?;

    match frontmatter_range(source) {
        None => synthesize_block(source, yaml_key, yaml_value),
        Some(range) => {
            let yaml_src = &source[range.clone()];
            let mut hash = parse_hash(yaml_src)?;
            if let Some(key) = legacy_key {
                reject_projected_non_string_key(&hash, key)?;
            }
            hash.replace(yaml_key, yaml_value);
            let new_yaml = emit_hash_body(&hash);
            Ok(replace_range(source, range, &new_yaml))
        }
    }
}

/// Remove `key` from the frontmatter block. Returns `Unchanged` if the
/// key (or the whole block) isn't present.
///
/// If removing `key` empties the frontmatter, the entire `---`-bracketed
/// block is removed too — no empty frontmatter shell left behind, unless the
/// text below it would become the frontmatter then.
///
/// As with `set_property_in_source`, a malformed YAML block returns
/// `MalformedFrontmatter`. Comments inside the block are not preserved
/// when the rest of the YAML round-trips through the emitter.
pub fn delete_property_in_source(
    source: &str,
    key: &str,
) -> Result<FrontmatterEdit, FrontmatterEditError> {
    reject_dotted_key(key)?;
    delete_property_with_key(source, Yaml::String(key.to_string()), Some(key))
}

/// Delete the exact top-level source key published in `Property.key_identity`.
pub fn delete_property_by_identity_in_source(
    source: &str,
    identity: &str,
) -> Result<FrontmatterEdit, FrontmatterEditError> {
    let key = crate::property_key::property_key_yaml(identity)?;
    delete_property_with_key(source, key, None)
}

fn delete_property_with_key(
    source: &str,
    yaml_key: Yaml,
    legacy_key: Option<&str>,
) -> Result<FrontmatterEdit, FrontmatterEditError> {
    let Some(range) = frontmatter_range(source) else {
        return Ok(FrontmatterEdit::Unchanged);
    };
    let yaml_src = &source[range.clone()];
    let mut hash = parse_hash(yaml_src)?;
    if let Some(key) = legacy_key {
        reject_projected_non_string_key(&hash, key)?;
    }
    if hash.remove(&yaml_key).is_none() {
        return Ok(FrontmatterEdit::Unchanged);
    }
    if hash.is_empty() {
        // The block is now empty — strip the whole `---<eol>…---<eol>`
        // shell. `frontmatter_range` guarantees the opening delimiter
        // starts at byte 0, so the block runs `0..closing----<eol>`.
        // The closing `---` sits at `range.end..range.end + 3`; its
        // trailing newline (LF or CRLF) follows immediately, but is
        // not always present (a file ending mid-frontmatter has no
        // trailing newline at all).
        let mut block_end = range.end + 3;
        if source.as_bytes().get(block_end) == Some(&b'\r') {
            block_end += 1;
        }
        if source.as_bytes().get(block_end) == Some(&b'\n') {
            block_end += 1;
        }
        let body = &source[block_end..];
        let without_block = compose_note(source_of_no_properties(body), body);
        return Ok(FrontmatterEdit::Changed(without_block));
    }
    let new_yaml = emit_hash_body(&hash);
    Ok(FrontmatterEdit::Changed(replace_range(
        source, range, &new_yaml,
    )))
}

/// Find a top-level scalar key's one-based source line by YAML identity.
/// Parser events preserve quoting, tags, and markers; feeding each scalar
/// through YamlLoader shares the reader's typing rules instead of mirroring them.
pub(crate) fn scalar_key_line(source: &str, identity: &str) -> Option<u32> {
    use yaml_rust2::parser::{Event, MarkedEventReceiver, Parser};
    let wanted = crate::property_key::property_key_yaml(identity).ok()?;
    let range = frontmatter_range(source)?;
    let offset = source[..range.start]
        .bytes()
        .filter(|b| *b == b'\n')
        .count();
    let mut parser = Parser::new_from_str(&source[range]);
    let mut depth = 0usize;
    let mut expecting_key = true;
    loop {
        let (event, marker) = parser.next_token().ok()?;
        match event {
            Event::MappingStart(_, _) | Event::SequenceStart(_, _) => {
                if depth == 0 && !matches!(event, Event::MappingStart(..)) {
                    return None;
                }
                depth += 1;
            }
            Event::MappingEnd | Event::SequenceEnd => {
                depth = depth.checked_sub(1)?;
                if depth == 0 {
                    return None;
                }
                if depth == 1 {
                    expecting_key = !expecting_key;
                }
            }
            Event::Scalar(..) | Event::Alias(_) if depth == 1 => {
                if expecting_key && matches!(event, Event::Scalar(..)) {
                    let mut loader = YamlLoader::default();
                    loader.on_event(event, marker);
                    loader.on_event(Event::DocumentEnd, marker);
                    if loader.documents().first() == Some(&wanted) {
                        return u32::try_from(offset + marker.line()).ok();
                    }
                }
                expecting_key = !expecting_key;
            }
            Event::StreamEnd | Event::DocumentEnd => return None,
            _ => {}
        }
    }
}

/// Outcome of renaming an exact top-level source key.
pub(crate) enum FrontmatterRename {
    Changed(String),
    Unchanged,
    KeyCollision,
}

/// Rename an exact source key to a string name while retaining the original
/// YAML value, including nulls and nested values that the flat read model
/// cannot losslessly reconstruct. Reports collisions against the original mapping, including mapping-valued destinations.
pub(crate) fn rename_property_by_identity_in_source(
    source: &str,
    identity: &str,
    new_key: &str,
) -> Result<FrontmatterRename, FrontmatterEditError> {
    reject_dotted_key(new_key)?;
    let old_key = crate::property_key::property_key_yaml(identity)?;
    let Some(range) = frontmatter_range(source) else {
        return Ok(FrontmatterRename::Unchanged);
    };
    let mut hash = parse_hash(&source[range.clone()])?;
    let new_key = Yaml::String(new_key.to_string());
    if hash.contains_key(&new_key) {
        return Ok(FrontmatterRename::KeyCollision);
    }
    let Some(value) = hash.remove(&old_key) else {
        return Ok(FrontmatterRename::Unchanged);
    };
    hash.insert(new_key, value);
    Ok(FrontmatterRename::Changed(replace_range(
        source,
        range,
        &emit_hash_body(&hash),
    )))
}

/// Reject dotted keys at the API boundary.
///
/// The read path flattens nested mappings (`person:\n  name: X` →
/// `person.name`), so a UI that surfaces dotted keys to the user
/// would otherwise naturally pass them back to `set_property` /
/// `delete_property` / `rename_property_across_vault`. The write
/// path can't drill into nested mappings — it would create a
/// duplicate top-level key alongside the original (audit #179) —
/// so we refuse at the boundary and route the caller to a different
/// flow. (Today: no flow; users hand-edit the file. Future: a
/// dedicated "edit nested property" surface.)
fn reject_dotted_key(key: &str) -> Result<(), FrontmatterEditError> {
    if key.contains('.') {
        return Err(FrontmatterEditError::InvalidPropertyValue {
            reason: format!(
                "dotted keys (e.g. {key:?}) aren't supported by the write API; \
                 the read path's dotted-key flattening isn't symmetric with the \
                 writer, and editing a nested property requires a different surface"
            ),
        });
    }
    Ok(())
}

/// Convert a `PropertyValue` to the `Yaml` representation we want the
/// emitter to write. Choices here are what controls how a property
/// round-trips through `extract_frontmatter`:
///   - `Date` / `Datetime` / `Text` → quoted/plain string, classified
///     back to the same variant by `classify_string`.
///   - `Wikilink(t)` → emitted as `"[[t]]"` so the read path
///     recognises it as a wikilink again. Targets that would be
///     ambiguous on round-trip (containing `]]`, newline, or empty)
///     are rejected with `InvalidPropertyValue` (audit #176).
///   - `Float(f)` → emitted as a decimal-form `Real`. Non-finite
///     values (NaN, ±inf) are rejected because neither
///     `yaml-rust2`'s emitter nor Rust's `f64::parse` round-trip
///     them as floats; the value would silently demote to `Text` on
///     the next read (audit #175).
///   - `List` and `TagList` always emit block style. `TagList`
///     strips a leading `#` from each tag before re-prepending one,
///     so `TagList(["#foo"])` round-trips as `TagList(["foo"])`
///     instead of growing a `##` prefix on disk (audit #180).
fn property_value_to_yaml(value: &PropertyValue) -> Result<Yaml, FrontmatterEditError> {
    Ok(match value {
        PropertyValue::Text(s) => Yaml::String(s.clone()),
        PropertyValue::Integer(i) => Yaml::Integer(*i),
        PropertyValue::Float(f) => {
            if !f.is_finite() {
                return Err(FrontmatterEditError::InvalidPropertyValue {
                    reason: format!(
                        "non-finite float ({f}) can't be safely round-tripped through YAML"
                    ),
                });
            }
            // yaml-rust2's `Real` is the string form a YAML float
            // would be written as. `f64::to_string` matches Rust's
            // canonical decimal form — EXCEPT for integral values,
            // where it drops the decimal point ("1.0" → "1") and the
            // re-read would classify Integer, silently flipping the
            // number kind (W4-4 adversarial round 4). Append ".0" so
            // an integral float survives the round trip as a float.
            {
                let mut s = f.to_string();
                if !s.contains('.') && !s.contains('e') && !s.contains('E') {
                    s.push_str(".0");
                }
                Yaml::Real(s)
            }
        }
        PropertyValue::Boolean(b) => Yaml::Boolean(*b),
        PropertyValue::Date(s) | PropertyValue::Datetime(s) => Yaml::String(s.clone()),
        PropertyValue::Wikilink(target) => {
            if target.is_empty() {
                return Err(FrontmatterEditError::InvalidPropertyValue {
                    reason: "wikilink target is empty".to_string(),
                });
            }
            if target.contains('\n') || target.contains('\r') {
                return Err(FrontmatterEditError::InvalidPropertyValue {
                    reason: "wikilink target contains a newline".to_string(),
                });
            }
            if target.contains("]]") {
                return Err(FrontmatterEditError::InvalidPropertyValue {
                    reason: "wikilink target contains `]]` which would produce ambiguous output"
                        .to_string(),
                });
            }
            Yaml::String(format!("[[{target}]]"))
        }
        PropertyValue::List(items) => Yaml::Array(
            items
                .iter()
                .map(property_value_to_yaml)
                .collect::<Result<Vec<_>, _>>()?,
        ),
        PropertyValue::TagList(tags) => Yaml::Array(
            tags.iter()
                .map(|t| {
                    let bare = t.strip_prefix('#').unwrap_or(t);
                    Yaml::String(format!("#{bare}"))
                })
                .collect(),
        ),
    })
}

fn parse_hash(yaml_src: &str) -> Result<YamlHash, FrontmatterEditError> {
    // Audit #181: anchors and aliases get expanded inline by
    // `YamlLoader` so we can't preserve them through the round-trip.
    // Refuse rather than silently rewriting `&b shared` / `*b` into
    // two literal copies. Detection walks the Parser event stream
    // (the AST drops the anchor info, but the parser exposes it).
    detect_anchors_or_aliases(yaml_src)?;

    let docs = YamlLoader::load_from_str(yaml_src).map_err(|e| {
        FrontmatterEditError::MalformedFrontmatter(rewrite_duplicate_key_message(e.to_string()))
    })?;
    // Audit W4-4 round 7: a block can hold MORE than one YAML document
    // when it contains an interior separator our delimiter scan doesn't
    // treat as the closing fence (`--- # note`). Every edit path
    // replaces the whole frontmatter range from this single parsed
    // mapping, so keeping only the first document would silently delete
    // the rest. Refuse, exactly like anchors/aliases above.
    if docs.len() > 1 {
        return Err(FrontmatterEditError::MalformedFrontmatter(
            "frontmatter block contains more than one YAML document; editing would \
             silently drop all but the first. Remove the interior `---` separator \
             before editing properties"
                .to_string(),
        ));
    }
    match docs.into_iter().next() {
        Some(Yaml::Hash(h)) => Ok(h),
        // Empty `---\n---` is a valid starting point for edits — treat
        // it as an empty mapping so `set_property` can populate it.
        // But "empty" YAML that the source authored as comments-only
        // (`---\n# do not edit\n---`) would silently lose those
        // comments on round-trip; refuse if any non-whitespace text
        // remains in the source slice (audit #181).
        None | Some(Yaml::Null) | Some(Yaml::BadValue) => {
            if yaml_src.chars().all(char::is_whitespace) {
                Ok(YamlHash::new())
            } else {
                Err(FrontmatterEditError::MalformedFrontmatter(
                    "frontmatter block contains only comments; editing would silently \
                     drop them. Add a real key (or delete the block) before editing properties"
                        .to_string(),
                ))
            }
        }
        Some(other) => Err(FrontmatterEditError::MalformedFrontmatter(format!(
            "frontmatter root must be a YAML mapping; got {}",
            yaml_type_name(&other)
        ))),
    }
}

/// Refuse to edit a key whose live YAML form is NOT a string.
///
/// The read path stringifies keys for the flat `Property` model
/// (`1: x` publishes as key `"1"`), but every write path constructs
/// `Yaml::String`. Editing such a row would therefore INSERT a second,
/// quoted key rather than replace the original, and deleting it would
/// miss entirely and report success — a host that announces "Property
/// 1 deleted." while the key is still on disk (W4-4 adversarial round
/// 8). Fail closed until typed key identity exists end to end.
fn reject_projected_non_string_key(hash: &YamlHash, key: &str) -> Result<(), FrontmatterEditError> {
    for (existing, _) in hash.iter() {
        if !matches!(existing, Yaml::String(_)) && yaml_key_to_string(existing) == key {
            return Err(FrontmatterEditError::MalformedFrontmatter(format!(
                "frontmatter key `{key}` is a non-string YAML key; editing it would \
                 duplicate rather than replace it. Quote the key in the note before \
                 editing this property"
            )));
        }
    }
    Ok(())
}

/// Walk the parser event stream looking for anchor IDs or aliases.
/// Returns `Err(MalformedFrontmatter)` on the first hit. yaml-rust2's
/// AST hides anchor info (aliases are expanded inline to their target
/// value), so a successful parse alone can't tell us whether the
/// source used them.
fn detect_anchors_or_aliases(yaml_src: &str) -> Result<(), FrontmatterEditError> {
    use yaml_rust2::parser::{Event, Parser};
    let mut parser = Parser::new(yaml_src.chars());
    loop {
        let (ev, _marker) = match parser.next_token() {
            Ok(pair) => pair,
            // A scan error here resurfaces as a more user-friendly
            // MalformedFrontmatter when `YamlLoader` runs over the
            // same input below; treat anchor detection as best-
            // effort and let the loader produce the message.
            Err(_) => return Ok(()),
        };
        match ev {
            Event::Alias(_) => {
                return Err(FrontmatterEditError::MalformedFrontmatter(
                    "frontmatter uses YAML aliases (`*ref`) which the editor can't \
                     preserve through the round-trip. Inline the alias values \
                     before editing properties"
                        .to_string(),
                ));
            }
            Event::Scalar(_, _, anchor, _)
            | Event::SequenceStart(anchor, _)
            | Event::MappingStart(anchor, _)
                if anchor != 0 =>
            {
                return Err(FrontmatterEditError::MalformedFrontmatter(
                    "frontmatter uses YAML anchors (`&name`) which the editor can't \
                     preserve through the round-trip. Inline the anchor values \
                     before editing properties"
                        .to_string(),
                ));
            }
            Event::StreamEnd => return Ok(()),
            _ => {}
        }
    }
}

/// Audit #182: yaml-rust2's duplicate-key parse error renders as
/// `String("title"): duplicated key in mapping at byte N line L col C`.
/// Rewrite it to surface the offending key in a form the UI can show
/// without re-parsing. Falls through with the raw text if the message
/// shape changes in a future yaml-rust2 release.
fn rewrite_duplicate_key_message(raw: String) -> String {
    let dup_marker = "duplicated key in mapping";
    if !raw.contains(dup_marker) {
        return format!("YAML parse error: {raw}");
    }
    let prefix = "String(\"";
    if let Some(key_start) = raw.find(prefix) {
        let after_quote = &raw[key_start + prefix.len()..];
        if let Some(end_quote) = after_quote.find("\")") {
            let key = &after_quote[..end_quote];
            return format!(
                "duplicate frontmatter key `{key}`. Remove the duplicate before \
                 editing properties through this API"
            );
        }
    }
    format!("YAML parse error: {raw}")
}

/// Emit a YAML hash as a frontmatter body — i.e. without the leading
/// `---\n` that `YamlEmitter::dump` always prepends, and with a single
/// trailing newline so the closing `---` line sits flush.
fn emit_hash_body(hash: &YamlHash) -> String {
    let mut raw = String::new();
    {
        let mut emitter = YamlEmitter::new(&mut raw);
        // `dump` is infallible for our inputs (no recursion, no IO);
        // the emitter only errors on `BadValue`, which we never
        // construct.
        let _ = emitter.dump(&Yaml::Hash(hash.clone()));
    }
    // Strip the leading `---\n` document marker.
    let stripped = raw.strip_prefix("---\n").unwrap_or(&raw);
    // Ensure a trailing newline so the next line (the closing `---`)
    // sits at column 0.
    if stripped.ends_with('\n') {
        stripped.to_string()
    } else {
        format!("{stripped}\n")
    }
}

fn synthesize_block(source: &str, key: Yaml, value: Yaml) -> Result<String, FrontmatterEditError> {
    // Walk past a UTF-8 BOM if present so the synthesized block lands
    // *after* the BOM, not before it — otherwise the next reader's
    // BOM-tolerant `strip_opening_delimiter` would still find the
    // synthesized block, but external tools that don't tolerate BOM
    // would see a stray BOM in what they call the body (#173).
    let (prefix, after_bom) = match source.strip_prefix('\u{FEFF}') {
        Some(rest) => ("\u{FEFF}", rest),
        None => ("", source),
    };

    // Guard against inputs that look like a half-formed frontmatter
    // block: a leading `---\n` (or `--- \n` etc.) followed by content
    // that `frontmatter_range` couldn't pair with a closing delimiter.
    // Synthesizing a fresh block ahead of those would stack `---`
    // lines and produce visibly broken Markdown (#177).
    if looks_like_unfinished_opening_delimiter(after_bom) {
        return Err(FrontmatterEditError::MalformedFrontmatter(
            "file appears to start with a frontmatter delimiter but no closing \
             `---` line was found; fix the YAML in this note before editing properties"
                .to_string(),
        ));
    }

    let mut hash = YamlHash::new();
    hash.insert(key, value);
    let body = emit_hash_body(&hash);
    // Prepend `---\n<body>---\n` to the source. Body already ends with
    // `\n`, so the closing `---\n` lines up cleanly.
    let mut out = String::with_capacity(source.len() + body.len() + 8);
    out.push_str(prefix);
    out.push_str("---\n");
    out.push_str(&body);
    out.push_str("---\n");
    out.push_str(after_bom);
    Ok(out)
}

/// `true` when `s` opens with a frontmatter-style `---<whitespace>*\n`
/// line. Mirrors the shape `strip_opening_delimiter` accepts so the
/// synthesize-block guard rejects exactly the inputs the
/// `frontmatter_range`-returning-None path would otherwise stack a
/// duplicate `---` ahead of.
fn looks_like_unfinished_opening_delimiter(s: &str) -> bool {
    let Some(after_dashes) = s.strip_prefix("---") else {
        return false;
    };
    let Some(line_end) = after_dashes.find('\n') else {
        return false;
    };
    after_dashes[..line_end].chars().all(char::is_whitespace)
}

fn replace_range(source: &str, range: Range<usize>, replacement: &str) -> String {
    let mut out = String::with_capacity(source.len() - range.len() + replacement.len());
    out.push_str(&source[..range.start]);
    out.push_str(replacement);
    out.push_str(&source[range.end..]);
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    fn props(source: &str) -> Vec<Property> {
        extract_frontmatter(source).0
    }

    fn find(props: &[Property], key: &str) -> Option<PropertyValue> {
        props.iter().find(|p| p.key == key).map(|p| p.value.clone())
    }

    // --- Detection ---

    #[test]
    fn no_frontmatter_returns_empty() {
        let (p, w) = extract_frontmatter("# Heading\n\nbody only");
        assert!(p.is_empty());
        assert!(w.is_empty());
    }

    #[test]
    fn leading_whitespace_before_delim_disqualifies() {
        // The delimiter must be at byte 0. A blank line before `---`
        // means the file's actually plain Markdown that happens to
        // start with an `<hr>`.
        let (p, w) = extract_frontmatter(" ---\nkey: value\n---\n");
        assert!(p.is_empty());
        assert!(w.is_empty());
    }

    #[test]
    fn detects_empty_frontmatter_block() {
        let (p, w) = extract_frontmatter("---\n---\nbody\n");
        assert!(p.is_empty());
        assert!(w.is_empty());
    }

    #[test]
    fn detects_crlf_opening_delim() {
        let (p, _) = extract_frontmatter("---\r\nkey: value\r\n---\r\nbody");
        assert_eq!(
            find(&p, "key"),
            Some(PropertyValue::Text("value".to_string()))
        );
    }

    // --- Scalars ---

    #[test]
    fn parses_text_scalar() {
        let p = props("---\ntitle: My Note\n---\n");
        assert_eq!(
            find(&p, "title"),
            Some(PropertyValue::Text("My Note".to_string()))
        );
    }

    #[test]
    fn parses_integer_vs_float() {
        // Using 3.5 (not 3.14) to dodge clippy's approx_constant check
        // for pi — same coverage of float parsing without the lint
        // collision.
        let p = props("---\nint_val: 42\nfloat_val: 3.5\n---\n");
        assert_eq!(find(&p, "int_val"), Some(PropertyValue::Integer(42)));
        match find(&p, "float_val") {
            Some(PropertyValue::Float(f)) => assert!((f - 3.5).abs() < 1e-9),
            other => panic!("expected Float, got {other:?}"),
        }
    }

    #[test]
    fn parses_boolean() {
        let p = props("---\npublished: true\ndraft: false\n---\n");
        assert_eq!(find(&p, "published"), Some(PropertyValue::Boolean(true)));
        assert_eq!(find(&p, "draft"), Some(PropertyValue::Boolean(false)));
    }

    #[test]
    fn parses_date_and_datetime_distinctly() {
        let p = props(
            "---\ncreated: 2024-01-02\nupdated: 2024-01-02T03:04:05\nfixed: 2024-01-02T03:04:05Z\n---\n",
        );
        assert_eq!(
            find(&p, "created"),
            Some(PropertyValue::Date("2024-01-02".to_string()))
        );
        assert_eq!(
            find(&p, "updated"),
            Some(PropertyValue::Datetime("2024-01-02T03:04:05".to_string()))
        );
        assert_eq!(
            find(&p, "fixed"),
            Some(PropertyValue::Datetime("2024-01-02T03:04:05Z".to_string()))
        );
    }

    #[test]
    fn parses_datetime_with_offset() {
        let p = props("---\nat: \"2024-01-02T03:04:05+02:00\"\n---\n");
        assert_eq!(
            find(&p, "at"),
            Some(PropertyValue::Datetime(
                "2024-01-02T03:04:05+02:00".to_string()
            ))
        );
    }

    #[test]
    fn parses_embedded_wikilink() {
        let p = props("---\nrelated: \"[[Alpha]]\"\n---\n");
        assert_eq!(
            find(&p, "related"),
            Some(PropertyValue::Wikilink("Alpha".to_string()))
        );
    }

    // --- Lists ---

    #[test]
    fn parses_homogeneous_list_of_text() {
        let p = props("---\nauthors:\n  - alice\n  - bob\n---\n");
        match find(&p, "authors") {
            Some(PropertyValue::List(items)) => {
                assert_eq!(items.len(), 2);
                assert_eq!(items[0], PropertyValue::Text("alice".to_string()));
                assert_eq!(items[1], PropertyValue::Text("bob".to_string()));
            }
            other => panic!("expected List, got {other:?}"),
        }
    }

    #[test]
    fn mixed_type_list_collapses_to_list_of_text() {
        let p = props("---\nstuff:\n  - 1\n  - hello\n  - true\n---\n");
        match find(&p, "stuff") {
            Some(PropertyValue::List(items)) => {
                assert_eq!(items.len(), 3);
                assert!(matches!(items[0], PropertyValue::Text(_)));
                assert!(matches!(items[1], PropertyValue::Text(_)));
                assert!(matches!(items[2], PropertyValue::Text(_)));
            }
            other => panic!("expected List, got {other:?}"),
        }
    }

    #[test]
    fn tags_key_produces_tag_list_even_without_hash_prefix() {
        let p = props("---\ntags:\n  - alpha\n  - beta\n---\n");
        assert_eq!(
            find(&p, "tags"),
            Some(PropertyValue::TagList(vec![
                "alpha".to_string(),
                "beta".to_string()
            ]))
        );
    }

    #[test]
    fn tag_list_strips_hash_prefix() {
        let p = props("---\ntags:\n  - \"#alpha\"\n  - \"#beta\"\n---\n");
        assert_eq!(
            find(&p, "tags"),
            Some(PropertyValue::TagList(vec![
                "alpha".to_string(),
                "beta".to_string()
            ]))
        );
    }

    #[test]
    fn list_of_hash_prefixed_strings_under_other_key_becomes_tag_list() {
        let p = props("---\ntopics:\n  - \"#science\"\n  - \"#math\"\n---\n");
        assert_eq!(
            find(&p, "topics"),
            Some(PropertyValue::TagList(vec![
                "science".to_string(),
                "math".to_string()
            ]))
        );
    }

    // --- Nested + Unicode keys ---

    #[test]
    fn nested_object_flattens_to_dotted_keys() {
        let p = props("---\nperson:\n  name: Alice\n  role: author\n---\n");
        assert_eq!(
            find(&p, "person.name"),
            Some(PropertyValue::Text("Alice".to_string()))
        );
        assert_eq!(
            find(&p, "person.role"),
            Some(PropertyValue::Text("author".to_string()))
        );
        // No bare `person` key in the output — only the flattened leaves.
        assert!(find(&p, "person").is_none());
    }

    #[test]
    fn deeply_nested_object_flattens_recursively() {
        let p = props("---\na:\n  b:\n    c: deep\n---\n");
        assert_eq!(
            find(&p, "a.b.c"),
            Some(PropertyValue::Text("deep".to_string()))
        );
    }

    #[test]
    fn unicode_keys_preserved_verbatim() {
        let p = props("---\nプロジェクト: 値\n作者: 山田\n---\n");
        assert_eq!(
            find(&p, "プロジェクト"),
            Some(PropertyValue::Text("値".to_string()))
        );
        assert_eq!(
            find(&p, "作者"),
            Some(PropertyValue::Text("山田".to_string()))
        );
    }

    // --- Malformed YAML ---

    #[test]
    fn malformed_yaml_produces_warning_without_crashing() {
        // Tab indentation is invalid YAML and yaml-rust2 rejects it.
        // The contract documented at the top of this module is
        // whole-document parse: a syntax error anywhere aborts the
        // parse and yields empty props + a single warning. (We do
        // NOT do a per-line shrink + retry — that was the previous
        // doc comment's claim and it was wrong.)
        let (props, warnings) = extract_frontmatter("---\nkey:\n\t- value\n---\n");
        assert!(
            props.is_empty(),
            "malformed YAML must not yield partial props"
        );
        assert_eq!(warnings.len(), 1);
        assert!(
            warnings[0].message.contains("YAML parse error"),
            "expected a YAML parse error warning, got {:?}",
            warnings[0].message
        );
    }

    #[test]
    fn unbalanced_quote_yields_empty_props_with_warning() {
        // Second malformed-YAML shape: an unterminated string. Same
        // contract as the tab-indent case — empty props + warning,
        // no panic, no partial result.
        let (props, warnings) = extract_frontmatter("---\nkey: \"unterminated\n---\n");
        assert!(props.is_empty());
        assert!(!warnings.is_empty());
    }

    // --- Depth limit ---

    #[test]
    fn nesting_past_depth_limit_records_warning_and_stops_descending() {
        // Build a YAML mapping nested past MAX_WALK_DEPTH. The walk
        // must record a warning at the boundary and return rather
        // than recurse the rest of the way — synced vaults can
        // contain hostile or generated files with pathological
        // shapes, and a stack overflow during indexing would take
        // down the whole scanner.
        let depth = MAX_WALK_DEPTH + 3;
        let mut source = String::from("---\n");
        for i in 0..depth {
            source.push_str(&"  ".repeat(i));
            source.push_str(&format!("k{i}:\n"));
        }
        source.push_str(&"  ".repeat(depth));
        source.push_str("leaf: deep\n");
        source.push_str("---\n");
        let (_props, warnings) = extract_frontmatter(&source);
        let nesting: Vec<_> = warnings
            .iter()
            .filter(|w| w.message.contains("nesting exceeds"))
            .collect();
        assert_eq!(
            nesting.len(),
            1,
            "expected exactly one nesting-depth warning, got {nesting:?}"
        );
    }

    #[test]
    fn wide_map_at_depth_boundary_emits_one_warning_not_per_child() {
        // Regression for Codoki PR 95 medium: with the old guard
        // (top-level `depth > MAX_WALK_DEPTH` after the recursive
        // call), a wide map sitting AT the boundary would recurse
        // into each child at depth+1 and emit one warning per
        // child — flooding the warnings list for a fan-out shape.
        // The boundary guard now lives on the parent Hash and
        // emits exactly one warning regardless of fan-out.
        //
        // Build a chain of MAX_WALK_DEPTH+1 nested maps so the
        // deepest Hash lands at depth=MAX_WALK_DEPTH (=32), where
        // the new guard fires.
        let chain = MAX_WALK_DEPTH + 1;
        let mut source = String::from("---\n");
        for i in 0..chain {
            source.push_str(&"  ".repeat(i));
            source.push_str(&format!("k{i}:\n"));
        }
        // 10 wide children under the deepest Hash. Each would
        // have tripped its own warning under the old guard.
        for j in 0..10 {
            source.push_str(&"  ".repeat(chain));
            source.push_str(&format!("w{j}: x\n"));
        }
        source.push_str("---\n");
        let (_props, warnings) = extract_frontmatter(&source);
        let nesting: Vec<_> = warnings
            .iter()
            .filter(|w| w.message.contains("nesting exceeds"))
            .collect();
        assert_eq!(
            nesting.len(),
            1,
            "wide map at the boundary must emit one warning, not one per child; got {nesting:?}"
        );
    }

    // --- YAML aliases ---

    #[test]
    fn yaml_alias_key_survives_with_placeholder() {
        // yaml-rust2 hands us `Yaml::Alias(id)` for `*ref` rather
        // than expanding the anchor. Before this branch the key
        // dropped silently behind an "unsupported value type alias"
        // warning — a YAML feature the author wrote intentionally
        // shouldn't vanish from the properties panel. We emit a
        // visible placeholder instead.
        let (p, _) = extract_frontmatter("---\nbase: &b anchor-value\nref: *b\n---\n");
        // The anchored value parses normally.
        assert!(find(&p, "base").is_some());
        // The alias-bearing key survives. yaml-rust2 may or may not
        // resolve the alias internally — both outcomes are fine, the
        // invariant is "the key isn't dropped."
        assert!(
            find(&p, "ref").is_some(),
            "alias-bearing key was dropped from properties"
        );
    }

    #[test]
    fn root_array_produces_warning() {
        let (p, w) = extract_frontmatter("---\n- not a mapping\n- still not\n---\n");
        assert!(p.is_empty());
        assert_eq!(w.len(), 1);
        assert!(w[0].message.contains("mapping"));
    }

    // --- Range detection ---

    #[test]
    fn yaml_real_edge_values_fall_back_to_text() {
        // Codoki callout on PR 81: yaml-rust2 marks `.nan` / `.inf` /
        // `-.inf` as `Real` scalars that may not round-trip through
        // f64.parse cleanly. We treat them as Text so the property
        // stays visible rather than getting silently dropped behind
        // a warning.
        let p = props("---\nnan_val: .nan\ninf_val: .inf\nneg_inf: -.inf\n---\n");
        // We don't care whether yaml-rust2 routes these through
        // Real or Text — only that they end up in the props vec
        // with a known value, not as a warning.
        for key in ["nan_val", "inf_val", "neg_inf"] {
            assert!(
                find(&p, key).is_some(),
                "expected {key} to be classified, got nothing"
            );
        }
    }

    #[test]
    fn yaml_real_with_exponent_parses_as_float() {
        let p = props("---\nscientific: 1e-3\n---\n");
        match find(&p, "scientific") {
            Some(PropertyValue::Float(f)) => assert!((f - 0.001).abs() < 1e-12),
            other => panic!("expected Float, got {other:?}"),
        }
    }

    #[test]
    fn opening_delimiter_tolerates_trailing_whitespace() {
        // #93 item 4: the opening delimiter parse was strict
        // (`---\n` / `---\r\n` only) while the closing parse
        // accepted any-whitespace-then-newline via
        // `trailing.trim().is_empty()`. A file with `--- \n` at
        // byte 0 looked like "no frontmatter" while the same
        // trailing-space pattern on the close was accepted.
        // Both sides now share the same tolerance.
        let (p, _) = extract_frontmatter("--- \nkey: value\n---\n");
        assert_eq!(
            find(&p, "key"),
            Some(PropertyValue::Text("value".to_string()))
        );
        let (p, _) = extract_frontmatter("---\t\nkey: value\n---\n");
        assert_eq!(
            find(&p, "key"),
            Some(PropertyValue::Text("value".to_string()))
        );
        let (p, _) = extract_frontmatter("--- \r\nkey: value\r\n---\r\n");
        assert_eq!(
            find(&p, "key"),
            Some(PropertyValue::Text("value".to_string()))
        );
    }

    #[test]
    fn opening_delimiter_rejects_non_whitespace_trailing_chars() {
        // The tolerance is for whitespace only — `---xyz\n` is still
        // a regular markdown line, not a frontmatter opening.
        let (p, w) = extract_frontmatter("---xyz\nkey: value\n---\n");
        assert!(p.is_empty());
        assert!(w.is_empty());
    }

    #[test]
    fn bare_triple_dash_at_eof_is_not_a_frontmatter_opening() {
        // Documents the explicit rejection: `---` without a trailing
        // newline isn't a usable opening (no body can follow it).
        assert!(frontmatter_range("---").is_none());
        assert!(frontmatter_range("---abc").is_none());
    }

    #[test]
    fn frontmatter_range_returns_yaml_byte_range() {
        let src = "---\nkey: value\n---\nbody starts here";
        let range = frontmatter_range(src).unwrap();
        assert_eq!(&src[range], "key: value\n");
    }

    #[test]
    fn body_after_frontmatter_returns_post_block_slice() {
        let src = "---\nkey: value\n---\nbody text\n";
        assert_eq!(body_after_frontmatter(src), "body text\n");
    }

    #[test]
    fn body_after_frontmatter_handles_crlf_after_closing_delim() {
        let src = "---\r\nkey: value\r\n---\r\nbody text\r\n";
        // `frontmatter_range` is line-ending-tolerant only on the
        // closing-delimiter trim, so the CRLF after the closing
        // `---` is consumed by the trailing newline strip.
        assert_eq!(body_after_frontmatter(src), "body text\r\n");
    }

    #[test]
    fn body_after_frontmatter_passes_through_when_no_frontmatter() {
        let src = "# just a body\nno frontmatter here\n";
        assert_eq!(body_after_frontmatter(src), src);
    }

    #[test]
    fn body_after_frontmatter_passes_through_when_open_without_close() {
        // Mid-edit shape: opening `---` but no closing delimiter
        // anywhere — frontmatter_range returns None, so the body
        // helper is a no-op and we keep all the user's text visible.
        let src = "---\nstill writing\nno close yet\n";
        assert_eq!(body_after_frontmatter(src), src);
    }

    #[test]
    fn frontmatter_range_handles_missing_close() {
        // Opening delimiter but no close → treated as no frontmatter.
        // The whole file is body.
        let src = "---\nkey: value\nno close here";
        assert!(frontmatter_range(src).is_none());
    }

    // --- set_property_in_source / delete_property_in_source ---

    #[test]
    fn set_property_inserts_new_key_into_existing_frontmatter() {
        let src = "---\ntitle: Hello\n---\nbody\n";
        let out = set_property_in_source(src, "author", &PropertyValue::Text("Cory".to_string()))
            .unwrap();
        let p = props(&out);
        assert_eq!(
            find(&p, "title"),
            Some(PropertyValue::Text("Hello".to_string()))
        );
        assert_eq!(
            find(&p, "author"),
            Some(PropertyValue::Text("Cory".to_string()))
        );
    }

    #[test]
    fn set_property_appends_new_key_at_end_not_alphabetical() {
        let src = "---\nzebra: 1\nalpha: 2\n---\nbody\n";
        let out = set_property_in_source(src, "middle", &PropertyValue::Integer(99)).unwrap();
        // Read keys back in document order.
        let p = props(&out);
        let order: Vec<&str> = p.iter().map(|p| p.key.as_str()).collect();
        assert_eq!(order, vec!["zebra", "alpha", "middle"]);
    }

    #[test]
    fn set_property_updates_existing_key_in_place() {
        let src = "---\nzebra: 1\nalpha: 2\nomega: 3\n---\nbody\n";
        let out = set_property_in_source(src, "alpha", &PropertyValue::Integer(42)).unwrap();
        let p = props(&out);
        let order: Vec<&str> = p.iter().map(|p| p.key.as_str()).collect();
        // Order preserved — `alpha` didn't migrate to the end.
        assert_eq!(order, vec!["zebra", "alpha", "omega"]);
        assert_eq!(find(&p, "alpha"), Some(PropertyValue::Integer(42)));
    }

    #[test]
    fn set_property_synthesizes_block_when_no_frontmatter() {
        let src = "# Note\n\nBody text.\n";
        let out =
            set_property_in_source(src, "title", &PropertyValue::Text("Hi".to_string())).unwrap();
        assert!(out.starts_with("---\n"));
        assert!(out.ends_with("# Note\n\nBody text.\n"));
        let p = props(&out);
        assert_eq!(
            find(&p, "title"),
            Some(PropertyValue::Text("Hi".to_string()))
        );
    }

    #[test]
    fn set_property_keeps_body_byte_identical() {
        // The byte range after the closing `---\n` must round-trip
        // through `set_property_in_source` untouched. This is the
        // load-bearing guarantee: editing frontmatter never disturbs
        // note content.
        let src = "---\ntitle: Old\n---\n# Heading\n\nParagraph with **bold** and `code`.\n\n- list item\n";
        let body = &src["---\ntitle: Old\n---\n".len()..];
        let out =
            set_property_in_source(src, "title", &PropertyValue::Text("New".to_string())).unwrap();
        assert!(out.ends_with(body));
    }

    #[test]
    fn set_property_round_trips_each_value_variant() {
        let src = "---\nplaceholder: x\n---\nbody\n";
        let cases: Vec<(&str, PropertyValue)> = vec![
            ("text_k", PropertyValue::Text("hello world".to_string())),
            ("int_k", PropertyValue::Integer(-7)),
            ("float_k", PropertyValue::Float(3.5)),
            // Integral floats must NOT flip to Integer on re-read
            // (W4-4 adversarial round 4): the emitter keeps a real
            // decimal marker.
            ("float_int_k", PropertyValue::Float(1.0)),
            ("float_exp_k", PropertyValue::Float(1e3)),
            ("bool_k", PropertyValue::Boolean(true)),
            ("date_k", PropertyValue::Date("2026-05-24".to_string())),
            (
                "dt_k",
                PropertyValue::Datetime("2026-05-24T10:00:00Z".to_string()),
            ),
            ("wiki_k", PropertyValue::Wikilink("Note Title".to_string())),
            (
                "list_k",
                PropertyValue::List(vec![
                    PropertyValue::Text("a".to_string()),
                    PropertyValue::Text("b".to_string()),
                ]),
            ),
            (
                "tags",
                PropertyValue::TagList(vec!["foo".to_string(), "bar".to_string()]),
            ),
        ];
        let mut current = src.to_string();
        for (k, v) in &cases {
            current = set_property_in_source(&current, k, v).unwrap();
        }
        let p = props(&current);
        for (k, v) in &cases {
            assert_eq!(
                find(&p, k).as_ref(),
                Some(v),
                "round-trip failed for key {k}"
            );
        }
    }

    #[test]
    fn editing_a_non_string_key_refuses_instead_of_duplicating_or_false_deleting() {
        // The read path publishes `1: old` as key "1"; the write path
        // builds Yaml::String("1"). Without the guard, set INSERTS a
        // second quoted key and delete reports success while the
        // numeric key survives (W4-4 adversarial round 8).
        let src = "---\n1: old\ntitle: Hi\n---\nbody\n";
        let props = props(src);
        assert_eq!(
            find(&props, "1"),
            Some(PropertyValue::Text("old".to_string()))
        );

        let set_err =
            set_property_in_source(src, "1", &PropertyValue::Text("new".to_string())).unwrap_err();
        assert!(
            matches!(set_err, FrontmatterEditError::MalformedFrontmatter(ref m)
                if m.contains("non-string YAML key")),
            "unexpected set error: {set_err:?}"
        );

        let delete_err = delete_property_in_source(src, "1").unwrap_err();
        assert!(
            matches!(delete_err, FrontmatterEditError::MalformedFrontmatter(ref m)
                if m.contains("non-string YAML key")),
            "unexpected delete error: {delete_err:?}"
        );

        // Ordinary string keys in the same block still edit fine.
        let out =
            set_property_in_source(src, "title", &PropertyValue::Text("Bye".to_string())).unwrap();
        assert!(out.contains("title: Bye"));
    }

    #[test]
    fn non_string_key_guard_covers_every_key_shape_without_false_positives() {
        // The guard compares with the SAME `yaml_key_to_string` the
        // read path uses, so its verdict cannot drift from what the
        // row actually published. These pin each shape.
        // (A float key like `1.5` stringifies to "1.5" and is already
        // refused one guard earlier by `reject_dotted_key`, so it is
        // covered without reaching this one.)
        for (src, key) in [
            ("---\ntrue: x\n---\nbody\n", "true"),
            ("---\n~: x\n---\nbody\n", "null"),
        ] {
            // The row really does publish under this stringified key…
            assert!(
                props(src).iter().any(|p| p.key == key),
                "expected published key {key:?} for {src:?}"
            );
            // …and both write paths refuse it.
            let set_err = set_property_in_source(src, key, &PropertyValue::Text("new".to_string()))
                .unwrap_err();
            assert!(
                matches!(set_err, FrontmatterEditError::MalformedFrontmatter(ref m)
                    if m.contains("non-string YAML key")),
                "set should refuse {key:?}: {set_err:?}"
            );
            let delete_err = delete_property_in_source(src, key).unwrap_err();
            assert!(
                matches!(delete_err, FrontmatterEditError::MalformedFrontmatter(ref m)
                    if m.contains("non-string YAML key")),
                "delete should refuse {key:?}: {delete_err:?}"
            );
        }

        // NO FALSE POSITIVES: an explicitly QUOTED numeric key is a
        // real string key and must stay editable, even though it
        // stringifies identically to the numeric form.
        let quoted = "---\n\"1\": old\n---\nbody\n";
        let out =
            set_property_in_source(quoted, "1", &PropertyValue::Text("new".to_string())).unwrap();
        assert_eq!(
            find(&props(&out), "1"),
            Some(PropertyValue::Text("new".to_string()))
        );
        assert!(
            matches!(
                delete_property_in_source(quoted, "1").unwrap(),
                FrontmatterEdit::Changed(_)
            ),
            "a quoted string key must delete normally"
        );

        // Keys differing only by CASE are distinct string keys; the
        // guard must not couple them.
        let cased = "---\ntitle: lower\nTitle: upper\n---\nbody\n";
        let out =
            set_property_in_source(cased, "Title", &PropertyValue::Text("edited".to_string()))
                .unwrap();
        let after = props(&out);
        assert_eq!(
            find(&after, "Title"),
            Some(PropertyValue::Text("edited".to_string()))
        );
        assert_eq!(
            find(&after, "title"),
            Some(PropertyValue::Text("lower".to_string()))
        );
    }

    #[test]
    fn set_property_refuses_multi_document_frontmatter_instead_of_truncating() {
        // `--- # second` is a YAML document separator but not a Slate
        // closing fence, so the block parses as TWO documents. Editing
        // rewrites the whole range, which would drop everything after
        // the separator (W4-4 adversarial round 7).
        let src = "---\ntitle: A\n--- # second\nperson: Alice\n---\nbody\n";
        let err = set_property_in_source(src, "added", &PropertyValue::Text("x".to_string()))
            .unwrap_err();
        assert!(
            matches!(err, FrontmatterEditError::MalformedFrontmatter(ref m)
                if m.contains("more than one YAML document")),
            "unexpected error: {err:?}"
        );
    }

    #[test]
    fn set_property_on_malformed_yaml_returns_error() {
        // Unterminated string — yaml-rust2 rejects the parse.
        let src = "---\ntitle: \"unterminated\n---\nbody\n";
        let err = set_property_in_source(src, "author", &PropertyValue::Text("x".to_string()))
            .unwrap_err();
        assert!(matches!(err, FrontmatterEditError::MalformedFrontmatter(_)));
    }

    #[test]
    fn delete_property_missing_key_returns_unchanged() {
        let src = "---\ntitle: Hi\n---\nbody\n";
        assert_eq!(
            delete_property_in_source(src, "author").unwrap(),
            FrontmatterEdit::Unchanged
        );
    }

    #[test]
    fn delete_property_no_frontmatter_returns_unchanged() {
        let src = "# Note\n\nBody.\n";
        assert_eq!(
            delete_property_in_source(src, "anything").unwrap(),
            FrontmatterEdit::Unchanged
        );
    }

    #[test]
    fn delete_property_removes_one_of_many_keys_in_place() {
        let src = "---\ntitle: Hi\nauthor: Cory\nyear: 2026\n---\nbody\n";
        let out = match delete_property_in_source(src, "author").unwrap() {
            FrontmatterEdit::Changed(s) => s,
            other => panic!("expected Changed, got {other:?}"),
        };
        let p = props(&out);
        let order: Vec<&str> = p.iter().map(|p| p.key.as_str()).collect();
        assert_eq!(order, vec!["title", "year"]);
        assert!(out.ends_with("body\n"));
    }

    #[test]
    fn delete_property_on_last_key_strips_whole_block() {
        let src = "---\ntitle: Hi\n---\nbody\n";
        let out = match delete_property_in_source(src, "title").unwrap() {
            FrontmatterEdit::Changed(s) => s,
            other => panic!("expected Changed, got {other:?}"),
        };
        // No `---` block left at all.
        assert_eq!(out, "body\n");
    }

    #[test]
    fn delete_property_on_empty_frontmatter_returns_unchanged() {
        // `---\n---\n` is technically a frontmatter block with zero
        // keys. Deleting any key from it is unchanged.
        let src = "---\n---\nbody\n";
        assert_eq!(
            delete_property_in_source(src, "anything").unwrap(),
            FrontmatterEdit::Unchanged
        );
    }

    #[test]
    fn delete_property_strips_block_with_crlf_line_endings() {
        // Same shape as the LF case but with Windows line endings on
        // the frontmatter delimiters. The `\r\n` after the closing
        // `---` must also be consumed.
        let src = "---\r\ntitle: Hi\r\n---\r\nbody\n";
        let out = match delete_property_in_source(src, "title").unwrap() {
            FrontmatterEdit::Changed(s) => s,
            other => panic!("expected Changed, got {other:?}"),
        };
        assert_eq!(out, "body\n");
    }

    #[test]
    fn delete_property_keeps_body_byte_identical() {
        let src = "---\ntitle: Hi\nauthor: Cory\n---\n# Heading\n\nParagraph.\n";
        let body = &src["---\ntitle: Hi\nauthor: Cory\n---\n".len()..];
        let out = match delete_property_in_source(src, "author").unwrap() {
            FrontmatterEdit::Changed(s) => s,
            other => panic!("expected Changed, got {other:?}"),
        };
        assert!(out.ends_with(body));
    }

    // --- Audit fixes -------------------------------------------------

    #[test]
    fn set_property_tolerates_leading_bom_and_edits_existing_block() {
        // Audit #173: a UTF-8 BOM ahead of `---` was making
        // frontmatter_range return None, so set_property synthesized
        // a duplicate block ahead of the BOM and silently shadowed
        // the original frontmatter. With BOM tolerance, the existing
        // block is detected and edited in place.
        let src = "\u{FEFF}---\ntitle: Original\n---\nbody\n";
        let out = set_property_in_source(src, "year", &PropertyValue::Integer(2026)).unwrap();
        let (props, _) = extract_frontmatter(&out);
        let keys: Vec<&str> = props.iter().map(|p| p.key.as_str()).collect();
        assert_eq!(keys, vec!["title", "year"]);
        // BOM is preserved at byte 0.
        assert!(out.starts_with('\u{FEFF}'));
        // Body bytes after the closing `---\n` are byte-identical.
        assert!(out.ends_with("body\n"));
    }

    #[test]
    fn set_property_synthesizes_after_bom_for_plain_markdown() {
        // BOM-prefixed file with no frontmatter still gets a
        // synthesized block — but the BOM stays at byte 0 so external
        // tools and BOM-tolerant readers agree on where the
        // frontmatter starts.
        let src = "\u{FEFF}# Note\n\nbody\n";
        let out = set_property_in_source(src, "title", &PropertyValue::Text("Hi".into())).unwrap();
        assert!(out.starts_with("\u{FEFF}---\n"));
        let (props, _) = extract_frontmatter(&out);
        let keys: Vec<&str> = props.iter().map(|p| p.key.as_str()).collect();
        assert_eq!(keys, vec!["title"]);
    }

    #[test]
    fn set_property_refuses_to_stack_delimiters_on_half_formed_frontmatter() {
        // Audit #177: source already starts with `---\n` but the
        // closing delimiter isn't where frontmatter_range expects it.
        // Synthesizing a fresh block would produce stacked `---`
        // lines and visibly broken Markdown — refuse instead.
        for src in [
            "---\nfoo bar\n",         // missing close
            "\u{FEFF}---\nfoo bar\n", // same with BOM
        ] {
            let err =
                set_property_in_source(src, "title", &PropertyValue::Text("X".into())).unwrap_err();
            assert!(
                matches!(err, FrontmatterEditError::MalformedFrontmatter(_)),
                "expected MalformedFrontmatter for {src:?}, got {err:?}"
            );
        }
    }

    #[test]
    fn delete_property_tolerates_leading_bom() {
        let src = "\u{FEFF}---\ntitle: Hi\nauthor: Cory\n---\nbody\n";
        let out = match delete_property_in_source(src, "author").unwrap() {
            FrontmatterEdit::Changed(s) => s,
            other => panic!("expected Changed, got {other:?}"),
        };
        assert!(out.starts_with('\u{FEFF}'));
        let (props, _) = extract_frontmatter(&out);
        let keys: Vec<&str> = props.iter().map(|p| p.key.as_str()).collect();
        assert_eq!(keys, vec!["title"]);
    }

    #[test]
    fn set_property_refuses_non_finite_floats() {
        // Audit #175: NaN/inf/-inf would round-trip from Float to
        // Text (yaml-rust2 produces Real(".nan") which Rust's
        // f64::parse rejects, falling back to PropertyValue::Text).
        // Refuse at emit time instead.
        let src = "---\np: x\n---\nbody\n";
        for f in [f64::NAN, f64::INFINITY, f64::NEG_INFINITY] {
            let err = set_property_in_source(src, "nv", &PropertyValue::Float(f)).unwrap_err();
            assert!(
                matches!(err, FrontmatterEditError::InvalidPropertyValue { .. }),
                "expected InvalidPropertyValue for {f}, got {err:?}"
            );
        }
        // A list containing one bad float is rejected as a whole —
        // the previous behavior demoted every element of the list to
        // Text on round-trip (audit #175 cascade).
        let bad_list = PropertyValue::List(vec![
            PropertyValue::Float(f64::NAN),
            PropertyValue::Float(1.25),
        ]);
        assert!(matches!(
            set_property_in_source(src, "vals", &bad_list).unwrap_err(),
            FrontmatterEditError::InvalidPropertyValue { .. }
        ));
    }

    #[test]
    fn set_property_refuses_invalid_wikilink_targets() {
        // Audit #176: empty / newline / `]]` targets either silently
        // demote on round-trip (empty, newline) or produce ambiguous
        // output (`]]`). All three rejected at emit time.
        let src = "---\np: x\n---\nbody\n";
        for target in ["", "a\nb", "evil]]injected", "trail\r"] {
            let err =
                set_property_in_source(src, "link", &PropertyValue::Wikilink(target.to_string()))
                    .unwrap_err();
            assert!(
                matches!(err, FrontmatterEditError::InvalidPropertyValue { .. }),
                "expected InvalidPropertyValue for target {target:?}, got {err:?}"
            );
        }
        // Valid target still round-trips.
        let out = set_property_in_source(
            src,
            "link",
            &PropertyValue::Wikilink("Plain Note".to_string()),
        )
        .unwrap();
        let (props, _) = extract_frontmatter(&out);
        let link = props.iter().find(|p| p.key == "link").unwrap();
        assert_eq!(
            link.value,
            PropertyValue::Wikilink("Plain Note".to_string())
        );
    }

    #[test]
    fn set_property_refuses_to_overwrite_anchors_and_aliases() {
        // Audit #181: yaml-rust2's loader expands anchors and
        // aliases inline. Round-tripping a frontmatter that uses
        // them would silently turn `&b shared` + `*b` into two
        // literal `shared` copies. Refuse instead.
        let src = "---\nbase: &b shared\nref: *b\nplain: keep\n---\nbody\n";
        let err = set_property_in_source(src, "year", &PropertyValue::Integer(2026)).unwrap_err();
        assert!(matches!(err, FrontmatterEditError::MalformedFrontmatter(_)));

        // Just an anchor, no alias use, still refused — round-trip
        // would still drop the anchor token from disk.
        let src = "---\nbase: &b shared\nplain: keep\n---\nbody\n";
        let err = set_property_in_source(src, "year", &PropertyValue::Integer(2026)).unwrap_err();
        assert!(matches!(err, FrontmatterEditError::MalformedFrontmatter(_)));
    }

    #[test]
    fn set_property_refuses_to_clobber_comments_only_block() {
        // Audit #181: a frontmatter consisting entirely of comments
        // parses to an empty hash. Without a guard, set_property
        // would synthesize a fresh block carrying just the new key
        // and silently lose every comment line.
        let src = "---\n# IMPORTANT: machine-managed\n# generated 2026-05-24\n---\nbody\n";
        let err =
            set_property_in_source(src, "title", &PropertyValue::Text("New".into())).unwrap_err();
        assert!(matches!(err, FrontmatterEditError::MalformedFrontmatter(_)));
    }

    #[test]
    fn set_property_duplicate_key_error_names_the_key() {
        // Audit #182: yaml-rust2's raw duplicate-key error is hard
        // to act on. Rewrite it to call out the offending key by
        // name so the UI can present it without re-parsing.
        let src = "---\ntitle: First\ntitle: Second\n---\nbody\n";
        let err = set_property_in_source(src, "year", &PropertyValue::Integer(2026)).unwrap_err();
        match err {
            FrontmatterEditError::MalformedFrontmatter(msg) => {
                assert!(
                    msg.contains("duplicate frontmatter key `title`"),
                    "expected duplicate-key message naming `title`, got {msg:?}"
                );
            }
            other => panic!("expected MalformedFrontmatter, got {other:?}"),
        }
    }

    #[test]
    fn set_property_rejects_dotted_keys() {
        // Audit #179: the reader flattens nested mappings to dotted
        // keys (`person:\n  name: X` → `person.name`). The writer
        // can't drill into the mapping, so a dotted key would create
        // a duplicate top-level entry. Refuse at the boundary.
        let src = "---\nperson:\n  name: Original\n---\nbody\n";
        let err = set_property_in_source(src, "person.name", &PropertyValue::Text("Y".into()))
            .unwrap_err();
        assert!(matches!(
            err,
            FrontmatterEditError::InvalidPropertyValue { .. }
        ));

        // Same rejection on a plain-flat file — the rule is at the
        // API boundary, not contingent on the source shape.
        let src = "---\ntitle: Hi\n---\nbody\n";
        let err = set_property_in_source(src, "a.b", &PropertyValue::Text("X".into())).unwrap_err();
        assert!(matches!(
            err,
            FrontmatterEditError::InvalidPropertyValue { .. }
        ));

        // delete_property symmetric.
        let err = delete_property_in_source(src, "a.b").unwrap_err();
        assert!(matches!(
            err,
            FrontmatterEditError::InvalidPropertyValue { .. }
        ));
    }

    #[test]
    fn set_property_taglist_strips_existing_hash_before_re_prefixing() {
        // Audit #180A: TagList(["#foo"]) was emitting as `- "##foo"`
        // on disk. Round-trip preserved the type but disk content
        // grew an extra `#` the user didn't author.
        let src = "---\np: x\n---\nbody\n";
        let out = set_property_in_source(
            src,
            "tags",
            &PropertyValue::TagList(vec!["#leading".to_string()]),
        )
        .unwrap();
        // The on-disk form has a single `#` prefix.
        assert!(
            out.contains("- \"#leading\"") || out.contains("- '#leading'"),
            "expected single-# emit, got {out:?}"
        );
        assert!(!out.contains("##"), "got double-# in {out:?}");
        // Round-trips as the same tag value.
        let (props, _) = extract_frontmatter(&out);
        let tags = props.iter().find(|p| p.key == "tags").unwrap();
        assert_eq!(
            tags.value,
            PropertyValue::TagList(vec!["leading".to_string()])
        );
    }

    // --- an empty block (#2299) ---------------------------------------

    /// `---` on the first two lines, and what stands below them.
    const EMPTY_BLOCKS: [(&str, &str); 6] = [
        ("---\n---\n", "# Intro\nNote: keep\n\n---\n# Next\n"),
        (
            "---\r\n---\r\n",
            "# Intro\r\nNote: keep\r\n\r\n---\r\n# Next\r\n",
        ),
        ("\u{FEFF}---\n---\n", "# Intro\nNote: keep\n\n---\n# Next\n"),
        ("---\n---\n", "a: b\n---\n# Next\n"),
        ("---\n---\n", "# Intro\n"),
        ("---\n---\n", ""),
    ];

    #[test]
    fn two_delimiter_lines_are_an_empty_block() {
        for (block, body) in EMPTY_BLOCKS {
            let note = format!("{block}{body}");
            assert_eq!(body_after_frontmatter(&note), body, "{note:?}");
            assert_eq!(extract_frontmatter(&note), (vec![], vec![]), "{note:?}");
            assert!(frontmatter_top_level_keys(&note).is_empty(), "{note:?}");
        }
        assert_eq!(body_after_frontmatter("---\n---"), "");
        for space in [" ", "\t"] {
            let note = format!("---\n---{space}\n# Intro\nNote: keep\n\n---\n# Next\n");
            let body = body_after_frontmatter(&note);
            assert!(body.contains("# Intro\nNote: keep"), "{note:?} {body:?}");
        }
        // These are no `---` line.
        for note in ["---\n----\na: b\n---\nt\n", "---\n---a: b\n---\nt\n"] {
            assert_eq!(body_after_frontmatter(note), "t\n", "{note:?}");
        }
    }

    #[test]
    fn a_property_goes_into_an_empty_block_and_the_text_stays() {
        let title = PropertyValue::Text("X".into());
        for (block, body) in EMPTY_BLOCKS {
            let note = format!("{block}{body}");
            let with_title = set_property_in_source(&note, "title", &title).unwrap();
            assert_eq!(body_after_frontmatter(&with_title), body, "{note:?}");
            assert_eq!(frontmatter_top_level_keys(&with_title), ["title"]);
            assert_eq!(
                delete_property_in_source(&note, "Note").unwrap(),
                FrontmatterEdit::Unchanged,
                "{note:?}"
            );
        }
        assert_eq!(
            set_property_in_source("---\n--- \ntext\n\n---\n", "title", &title).unwrap(),
            "---\ntitle: X\n--- \ntext\n\n---\n"
        );
    }

    /// A host keeps the text of the block and the body, and joins them again.
    #[test]
    fn an_empty_block_survives_a_save_of_the_body() {
        for (block, body) in EMPTY_BLOCKS {
            let parts = split_note(&format!("{block}{body}"));
            assert_eq!(parts.body, body);
            let saved = compose_note(&parts.fm_source, &parts.body);
            assert_eq!(saved, format!("---\n---\n{body}"));
            assert_eq!(split_note(&saved).body, body);
            validate_frontmatter_source(&parts.fm_source).unwrap();
        }
    }

    #[test]
    fn deleting_the_last_property_makes_no_property_of_the_text() {
        let body = "---\na: b\n---\n# Next\n";
        let note = format!("---\ntitle: X\n---\n{body}");
        let FrontmatterEdit::Changed(left) = delete_property_in_source(&note, "title").unwrap()
        else {
            panic!("the note has the property");
        };
        assert_eq!(body_after_frontmatter(&left), body, "{left:?}");
        // Nothing is left behind where the text needs no block above it.
        assert_eq!(
            delete_property_in_source("---\ntitle: X\n---\n---\ntext\n", "title").unwrap(),
            FrontmatterEdit::Changed("---\ntext\n".into())
        );
    }

    // --- split_note / compose_note (#469, U3-5) ----------------------

    /// The load-bearing invariant: `split_note(s).compose() == s` for
    /// every input, and `fm_source ⊕ …` matches what the reader path
    /// (`body_after_frontmatter`) sees for the body. This is the
    /// pass-through-save byte-exactness the editor relies on.
    fn assert_round_trip(s: &str) {
        let parts = split_note(s);
        assert_eq!(
            parts.compose(),
            s,
            "round-trip law violated for {s:?}: parts = {parts:?}"
        );
        // The split's body must equal the reader's body — the two
        // definitions of "the Markdown body" cannot diverge.
        assert_eq!(
            parts.body,
            body_after_frontmatter(s),
            "split body disagrees with body_after_frontmatter for {s:?}"
        );
    }

    #[test]
    fn split_note_exhaustive_delimiter_fixtures_round_trip() {
        // The spec's exhaustive delimiter edge-case set. Each must
        // round-trip byte-exact through split → compose.
        let fixtures = [
            // Plain body, no frontmatter.
            "",
            "# just a body\n",
            "# body\nno trailing newline",
            // Normal frontmatter.
            "---\nkey: value\n---\nbody\n",
            "---\ntitle: Hi\nauthor: Cory\n---\n# Heading\n\nText.\n",
            // Empty frontmatter block (`---\n---`).
            "---\n---\nbody\n",
            "---\n---\n",
            // Frontmatter-only file (no body at all).
            "---\nkey: value\n---\n",
            "---\nkey: value\n---",
            // No trailing newline anywhere.
            "---\nkey: value\n---\nbody",
            // `---` at EOF: closing delimiter with no newline after it.
            "---\na: 1\n---",
            // CRLF throughout.
            "---\r\nkey: value\r\n---\r\nbody\r\n",
            "---\r\nkey: value\r\n---\r\n",
            // Mixed: CRLF frontmatter, LF body.
            "---\r\nkey: value\r\n---\nbody\n",
            // Trailing whitespace on the opening / closing delimiter
            // lines (both tolerated by the boundary scanner).
            "--- \nkey: value\n--- \nbody\n",
            "---\t\nkey: value\n---\t\nbody\n",
            // Leading UTF-8 BOM, with and without frontmatter.
            "\u{FEFF}---\nkey: value\n---\nbody\n",
            "\u{FEFF}# body only\n",
            // `---` INSIDE the body (thematic break) — must NOT be
            // mistaken for a second delimiter; the first close wins.
            "---\na: 1\n---\nbefore\n\n---\n\nafter\n",
            // Frontmatter-like block MID-file (not at byte 0) → no
            // frontmatter at all; the whole thing is body.
            "intro\n---\nkey: value\n---\nrest\n",
            // Opener but no close (mid-edit): no frontmatter, all body.
            "---\nstill writing\nno close yet\n",
            // Blank frontmatter body line.
            "---\n\n---\nbody\n",
            // An empty block, with a third `---` further down (#2299).
            "---\n---\n# Intro\ntext\n\n---\n# Next\n",
            "---\r\n---\r\ntext\r\n\r\n---\r\n",
            "\u{FEFF}---\n--- \ntext\n\n---\n",
            "---\n---",
            // Unicode inside frontmatter and body.
            "---\nプロジェクト: 値\n---\n本文テキスト\n",
        ];
        for s in fixtures {
            assert_round_trip(s);
        }
    }

    #[test]
    fn split_note_fm_source_is_bytes_between_delimiters() {
        let parts = split_note("---\nkey: value\n---\nbody\n");
        assert_eq!(parts.fm_source, "key: value\n");
        assert_eq!(parts.body, "body\n");
        // No frontmatter → empty fm_source, body is the whole file.
        let parts = split_note("# no fm\n");
        assert_eq!(parts.fm_source, "");
        assert_eq!(parts.body, "# no fm\n");
    }

    #[test]
    fn compose_note_empty_fm_returns_body_unchanged() {
        assert_eq!(compose_note("", "body\n"), "body\n");
        assert_eq!(compose_note("", ""), "");
        assert_eq!(compose_note("", "# H\n\ntext"), "# H\n\ntext");
    }

    #[test]
    fn compose_note_canonical_shape_for_changed_fm() {
        // The "fm changed" path emits the normalized `---\n{fm}\n---\n`.
        assert_eq!(
            compose_note("key: value", "body\n"),
            "---\nkey: value\n---\nbody\n"
        );
        // A trailing newline in the fm text is collapsed (delimiter owns
        // it) — no blank line before the closing `---`.
        assert_eq!(
            compose_note("key: value\n", "body\n"),
            "---\nkey: value\n---\nbody\n"
        );
        // Multiple trailing newlines all collapse.
        assert_eq!(
            compose_note("key: value\n\n\n", "body\n"),
            "---\nkey: value\n---\nbody\n"
        );
    }

    #[test]
    fn compose_note_agrees_with_canonical_split_parts() {
        // When fm_source is ALREADY in canonical shape (single trailing
        // \n, LF delimiters, no BOM — the emit_hash_body form), the free
        // composer and the byte-exact reconstruction agree.
        let canonical = "---\nkey: value\n---\nbody\n";
        let parts = split_note(canonical);
        assert_eq!(compose_note(&parts.fm_source, &parts.body), canonical);
        assert_eq!(parts.compose(), canonical);
    }

    #[test]
    fn compose_note_preserves_interior_crlf_trims_only_trailing() {
        // CRLF authored on an interior fm line survives; only the
        // trailing newline run is trimmed before the closing delimiter.
        assert_eq!(
            compose_note("a: 1\r\nb: 2\r\n", "body"),
            "---\na: 1\r\nb: 2\n---\nbody"
        );
    }

    #[test]
    fn validate_frontmatter_source_accepts_mapping_and_empty() {
        assert!(validate_frontmatter_source("").is_ok());
        assert!(validate_frontmatter_source("key: value").is_ok());
        assert!(validate_frontmatter_source("a: 1\nb: 2\n").is_ok());
        // Comments-only / whitespace-only parse to null → accepted here
        // (verbatim storage preserves the comments).
        assert!(validate_frontmatter_source("# just a comment\n").is_ok());
        assert!(validate_frontmatter_source("   \n").is_ok());
    }

    #[test]
    fn validate_frontmatter_source_rejects_non_mapping() {
        // A bare sequence is not a mapping.
        let err = validate_frontmatter_source("- a\n- b\n").unwrap_err();
        match err {
            FrontmatterEditError::MalformedFrontmatter(msg) => {
                assert!(msg.contains("mapping"), "got {msg:?}");
            }
            other => panic!("expected MalformedFrontmatter, got {other:?}"),
        }
        // A bare scalar is not a mapping.
        assert!(matches!(
            validate_frontmatter_source("just a string").unwrap_err(),
            FrontmatterEditError::MalformedFrontmatter(_)
        ));
    }

    #[test]
    fn validate_frontmatter_source_rejects_multi_document_yaml() {
        // Codoki #500: an interior `---` document separator would be read
        // as the CLOSING delimiter on the next load, truncating the block.
        let err = validate_frontmatter_source("title: a\n---\ntitle: b\n").unwrap_err();
        match err {
            FrontmatterEditError::MalformedFrontmatter(msg) => {
                assert!(msg.contains("single YAML document"), "got {msg:?}");
            }
            other => panic!("expected MalformedFrontmatter, got {other:?}"),
        }
    }

    #[test]
    fn validate_frontmatter_source_rejects_delimiter_lookalike_in_scalar() {
        // Principal review on #500: a `---` line as BLOCK-SCALAR CONTENT is
        // a single, legal YAML document — multi-doc rejection alone misses
        // it — but the scanner would still read that line as the closing
        // delimiter. The re-split identity guard catches it.
        let fm = "note: |\n  first\n---\n  second\n";
        let err = validate_frontmatter_source(fm).unwrap_err();
        match err {
            FrontmatterEditError::MalformedFrontmatter(msg) => {
                assert!(msg.contains("closing"), "got {msg:?}");
            }
            other => panic!("expected MalformedFrontmatter, got {other:?}"),
        }
        // Indented `---` inside the scalar is fine — the scanner only
        // recognizes a column-0 delimiter line.
        validate_frontmatter_source("note: |\n  first\n  ---\n  second\n")
            .expect("indented --- is content, not a delimiter");
    }

    #[test]
    fn validate_frontmatter_source_reports_line_column_on_bad_yaml() {
        // Unbalanced quote — the message must carry the location so the
        // show-source UI can point the user at the break.
        let err = validate_frontmatter_source("key: \"unterminated\nother: 1\n").unwrap_err();
        match err {
            FrontmatterEditError::MalformedFrontmatter(msg) => {
                assert!(
                    msg.contains("line") && msg.contains("column"),
                    "expected a line/column-bearing message, got {msg:?}"
                );
            }
            other => panic!("expected MalformedFrontmatter, got {other:?}"),
        }
    }
}
