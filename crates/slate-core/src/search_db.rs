// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Full-text search over the `files_fts` virtual table.
//!
//! Exposes a single entry point — `full_text_search` — that runs an
//! FTS5 MATCH query, snippets each hit, and returns a result-set
//! shape that matches `docs/plans/05` §8.4 so #58's UI and the
//! future Bases / query-engine layer can both consume it without
//! adapter shims.
//!
//! ## Tag scope and the empty query
//!
//! [`SearchScope::Tag`] intersects the FTS MATCH with the `file_tags`
//! predicate (exact tag OR nested child). It also carries a special
//! EMPTY-query behavior found nowhere else: an empty query lists every
//! file with the tag (no FTS, snippet `""`, score `0.0`, path order).
//! `Vault` / `Folder` keep their empty-query contract (empty result
//! set) unchanged — the tag-scope divergence is deliberate: reading-
//! view tag activation opens the overlay with an empty query and
//! expects the tag's files listed, not nothing.
//!
//! ## Plain text and tags (#2026)
//!
//! A query FTS5 reads runs as FTS5 reads it. A query it refuses is read
//! once more as plain text, as the owner put it (2026-12-24 and
//! 2026-12-28): each word goes to FTS5 in double quotes, so `don't`
//! searches the words FTS5 makes of it, and a word with no letter or digit
//! drops out. `AND`, `OR`, `NOT`, a quoted phrase and a trailing `*` keep
//! their meaning. A `#tag` outside quotes, a trailing `,.;:!?` left off, is
//! the Tag scope's predicate (the tag or a tag under it), joined with AND.
//! A tag alone lists its notes as the Tag scope's empty search does: path
//! order, no snippet, score `0.0`.
//!
//! The search is refused with core's sentence, never read as something
//! else, where the second reading would have to know FTS5's own groups: a
//! `NEAR` group, brackets beside an operator, an operator right before a
//! `^` or a `{`, and a tag where taking it out would change what an operator
//! joins. So is a query with more than 32
//! tags, and one FTS5 refuses twice. See `read_as_plain_text`.
//!
//! ## Line numbers — deferred to the UI
//!
//! `QueryHit` deliberately does NOT carry a `line_number`. The
//! previous shape selected `files.body_text` for every hit just so
//! the Rust side could scan it for a query-token offset and emit a
//! 1-based line — for a 10MB note matching a broad term, that was
//! ~10MB pulled through SQLite plus a `to_lowercase()` allocation
//! per row (#92 item 1). The body never needed to make the trip:
//! the line is only consumed by the UI at result-activation time
//! (scroll target + post-activation announcement), and the UI
//! loads the note body anyway when the user opens the hit. The
//! Swift side now derives the line from its loaded note text at
//! click time, using the same first-token-occurrence heuristic.

use rusqlite::Connection;

use crate::VaultError;
use crate::session::CancelToken;

/// What corner of the vault to search.
///
/// `Vault`, `Folder`, and `Tag` are live. `File` (single-file
/// find-in-page) is still reserved and returns
/// `VaultError::Unsupported`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SearchScope {
    /// All files in the index.
    Vault,
    /// Files whose `path` starts with the given vault-relative
    /// directory prefix (`notes` matches `notes/foo.md` and
    /// `notes/sub/bar.md` but not `archive/foo.md`).
    Folder(String),
    /// Reserved: single-file find-in-page.
    File(String),
    /// Tag-scoped search over the honest tag dimension (`file_tags`:
    /// inline `#tag`s AND frontmatter `tags:` values — see `tags_db`).
    ///
    /// The tag matches a file when the file carries the tag exactly OR
    /// carries a nested child of it: scope `Tag("a")` matches a file
    /// tagged `a` or `a/b`, but NOT one tagged only `b` (Obsidian
    /// parity — `#a` matches `#a/b`).
    ///
    /// Unlike `Vault` / `Folder`, an EMPTY query under `Tag` scope
    /// lists every file with the tag (snippet `""`, score `0.0`, path
    /// order) rather than returning nothing — for a scope that *is* a
    /// filter, "no query" means "list the scope", which is what
    /// reading-view tag activation needs.
    Tag(String),
}

/// One result row.
///
/// Manual `PartialEq` (no `Eq`) because `score` is an `f64` and
/// f64 doesn't implement `Eq`. Test paths compare via `assert_eq`
/// on the derived PartialEq.
///
/// No `line_number` field — see the module-level docs for why the
/// line is derived UI-side at activation time instead.
#[derive(Debug, Clone, PartialEq)]
pub struct QueryHit {
    pub path: String,
    /// FTS5 `snippet()` output: ±60 chars around the match with
    /// `\u{0002}` / `\u{0003}` (ASCII STX/ETX) wrapping the
    /// matched tokens. The UI replaces these with attributed-
    /// string emphasis runs. STX/ETX picked because they don't
    /// occur in legitimate Markdown content.
    pub snippet: String,
    /// FTS5 BM25 score (lower = more relevant). Surfaced for
    /// callers that want to re-rank; the API returns rows sorted
    /// by score already.
    pub score: f64,
}

/// Result set returned by `full_text_search`. Shape matches
/// `docs/plans/05` §8.4 so a Bases-style query engine can consume
/// it without translation.
#[derive(Debug, Clone, PartialEq)]
pub struct QueryResultSet {
    pub rows: Vec<QueryHit>,
    /// Pre-rendered audio summary string for VoiceOver
    /// announcements (`"Search returned N results"`).
    pub summary: String,
}

/// Hit-marker delimiters used in `snippet`. Public so the UI can
/// import the same constants when parsing the snippet for
/// attributed-string ranges.
pub const SNIPPET_HIT_START: &str = "\u{0002}";
pub const SNIPPET_HIT_END: &str = "\u{0003}";

/// Run a full-text search over the vault.
///
/// Honors cancellation: each row collected from the FTS cursor
/// checks the cancel token before continuing.
pub fn full_text_search(
    conn: &Connection,
    query: &str,
    scope: &SearchScope,
    cancel: &CancelToken,
) -> Result<QueryResultSet, VaultError> {
    if cancel.is_cancelled() {
        return Err(VaultError::Cancelled);
    }

    // Reserved scope — surface `Unsupported` (not `Cancelled`) so a
    // caller with retry-on-cancel logic doesn't loop forever and so
    // log lines for "feature not landed yet" don't conflate with
    // "user pressed Esc" (#93 item 2). `Tag` is now live (below);
    // only `File` (single-file find-in-page) remains reserved.
    if let SearchScope::File(_) = scope {
        return Err(VaultError::Unsupported {
            feature: "search scope: File".to_string(),
        });
    }

    let trimmed = query.trim();

    // Tag scope owns the empty query: it lists the tag's files rather
    // than returning nothing. Vault / Folder keep the empty → empty
    // contract (handled below). This branch runs before the shared
    // empty-query short-circuit so an empty tag query is NOT swallowed.
    let answer = if let SearchScope::Tag(tag) = scope {
        tag_scoped_search(conn, trimmed, tag, cancel)
    } else if trimmed.is_empty() {
        return Ok(QueryResultSet {
            rows: Vec::new(),
            summary: summary_for(0),
        });
    } else {
        fts_search(conn, trimmed, scope, cancel)
    };

    // A query FTS5 refuses is read again as plain text (#2026, the module
    // docs). A tag whose meaning the reading would change keeps the
    // refusal.
    match answer {
        Err(refusal @ VaultError::InvalidQuery { .. }) => match read_as_plain_text(trimmed) {
            Some(reading) => plain_text_search(conn, &reading, scope, cancel),
            None => Err(refusal),
        },
        answer => answer,
    }
}

/// The Vault or Folder scope's search for a query as FTS5 reads it.
fn fts_search(
    conn: &Connection,
    trimmed: &str,
    scope: &SearchScope,
    cancel: &CancelToken,
) -> Result<QueryResultSet, VaultError> {
    // Two flavours of SQL: with and without a folder filter. We
    // can't use `?N IS NULL OR …` for the path-prefix branch
    // because SQLite's LIKE optimizer drops the index when the
    // pattern is a bound parameter — duplicating the SQL is the
    // tractable way to keep both paths covered by the
    // `idx_files_path` index.
    let (sql, folder_prefix) = match scope {
        SearchScope::Folder(folder) => {
            // Folder pattern: `folder/%` for the path-prefix match.
            // Escape SQLite LIKE metacharacters (`%`, `_`, `\`) in
            // the folder name so a vault with a directory named
            // `sales_q1` doesn't over-match `sales-q1` etc. The `\`
            // ESCAPE clause in the SQL below makes the escape
            // explicit.
            let mut prefix = escape_like(folder.trim_matches('/'));
            prefix.push('/');
            prefix.push('%');
            (
                "SELECT files.path,
                        snippet(files_fts, 0, ?2, ?3, '…', 12) AS sn,
                        bm25(files_fts) AS score
                 FROM files_fts
                 JOIN files ON files.id = files_fts.rowid
                 WHERE files_fts MATCH ?1
                   AND files.path LIKE ?4 ESCAPE '\\'
                 ORDER BY score ASC",
                Some(prefix),
            )
        }
        SearchScope::Vault => (
            "SELECT files.path,
                    snippet(files_fts, 0, ?2, ?3, '…', 12) AS sn,
                    bm25(files_fts) AS score
             FROM files_fts
             JOIN files ON files.id = files_fts.rowid
             WHERE files_fts MATCH ?1
             ORDER BY score ASC",
            None,
        ),
        // File short-circuits to Unsupported above; Tag routes to
        // tag_scoped_search above. Neither reaches this SQL builder.
        SearchScope::File(_) | SearchScope::Tag(_) => unreachable!(),
    };

    let mut stmt = conn.prepare_cached(sql)?;

    let mut rows = Vec::new();
    // A query FTS5 refuses becomes `InvalidQuery` carrying core's plain
    // sentence, kept apart from a corrupt-cache `Db` error; see
    // `map_fts5_error` for how the two are told apart.
    let cursor_result = match folder_prefix.as_ref() {
        Some(prefix) => stmt.query(rusqlite::params![
            trimmed,
            SNIPPET_HIT_START,
            SNIPPET_HIT_END,
            prefix,
        ]),
        None => stmt.query(rusqlite::params![
            trimmed,
            SNIPPET_HIT_START,
            SNIPPET_HIT_END,
        ]),
    };
    let mut cursor = match cursor_result {
        Ok(c) => c,
        Err(err) => return Err(map_fts5_error(err)),
    };
    loop {
        let row = match cursor.next() {
            Ok(Some(r)) => r,
            Ok(None) => break,
            Err(err) => return Err(map_fts5_error(err)),
        };
        // Periodic cancel check — same cooperative pattern as
        // `scan_initial`. Bail before allocating the next row.
        if cancel.is_cancelled() {
            return Err(VaultError::Cancelled);
        }
        let path: String = row.get(0)?;
        let snippet: String = row.get(1)?;
        let score: f64 = row.get(2)?;
        rows.push(QueryHit {
            path,
            snippet,
            score,
        });
    }

    let summary = summary_for(rows.len());
    Ok(QueryResultSet { rows, summary })
}

/// The VoiceOver summary string for a result count. Shared by the FTS
/// and tag-scope paths so the announcement wording never diverges.
fn summary_for(count: usize) -> String {
    // Rendered THROUGH the a11y vocabulary (#969): this string is
    // spoken, so its wording is a §W-D anchor and the Windows twin
    // renders it from the same template. Composing it a second time
    // here is exactly the drift the residue conversion removes.
    crate::a11y::A11yEvent::SearchResultsSummary {
        count: u32::try_from(count).unwrap_or(u32::MAX),
    }
    .render()
}

/// Tag-scoped search over `file_tags`. The tag predicate is `tag_norm
/// = :tag` (exact) OR `tag_norm LIKE :prefix ESCAPE '\'` where
/// `:prefix` is the LIKE-escaped tag plus `/%` — so `Tag("a")` matches
/// a file tagged `a` or `a/b` but not one tagged only `b` (Obsidian
/// parity). The scope tag is normalized identically to the index
/// (`tags_db::normalize_tag`: trim, strip one leading `#`, Unicode
/// lowercase) so `#Project` in a note meets a scope of `project`.
///
/// EMPTY query → list every file with the tag (no FTS, snippet `""`,
/// score `0.0`, path order). NON-EMPTY query → the FTS MATCH result
/// set INTERSECTED with the tag predicate (a file needs both the tag
/// and the term). See the type-level docs on [`SearchScope::Tag`].
fn tag_scoped_search(
    conn: &Connection,
    trimmed_query: &str,
    tag: &str,
    cancel: &CancelToken,
) -> Result<QueryResultSet, VaultError> {
    // Normalize the scope tag the same way the indexer did. An empty
    // normalized tag (caller passed `#` or whitespace) can never match
    // a stored row, so short-circuit to no results.
    let Some(tag_norm) = crate::tags_db::normalize_tag(tag) else {
        return Ok(QueryResultSet {
            rows: Vec::new(),
            summary: summary_for(0),
        });
    };
    // Nested-child prefix. The exact arm uses the raw normalized tag;
    // the prefix arm escapes LIKE metachars so a tag like `a_b`
    // doesn't wildcard-match `aXb`. Paired with `ESCAPE '\'` below.
    let mut tag_prefix = escape_like(&tag_norm);
    tag_prefix.push_str("/%");

    if trimmed_query.is_empty() {
        return tag_scoped_list_all(conn, &tag_norm, &tag_prefix, cancel);
    }

    // Non-empty: FTS MATCH intersected with the tag predicate via an
    // EXISTS subquery against file_tags (index-backed by
    // idx_file_tags_tag on both the equality and the prefix probe).
    let sql = "SELECT files.path,
                      snippet(files_fts, 0, ?2, ?3, '…', 12) AS sn,
                      bm25(files_fts) AS score
               FROM files_fts
               JOIN files ON files.id = files_fts.rowid
               WHERE files_fts MATCH ?1
                 AND EXISTS (
                     SELECT 1 FROM file_tags t
                     WHERE t.file_id = files.id
                       AND (t.tag_norm = ?4 OR t.tag_norm LIKE ?5 ESCAPE '\\')
                 )
               ORDER BY score ASC";
    let mut stmt = conn.prepare_cached(sql)?;
    let cursor_result = stmt.query(rusqlite::params![
        trimmed_query,
        SNIPPET_HIT_START,
        SNIPPET_HIT_END,
        tag_norm,
        tag_prefix,
    ]);
    let mut cursor = match cursor_result {
        Ok(c) => c,
        Err(err) => return Err(map_fts5_error(err)),
    };
    let mut rows = Vec::new();
    loop {
        let row = match cursor.next() {
            Ok(Some(r)) => r,
            Ok(None) => break,
            Err(err) => return Err(map_fts5_error(err)),
        };
        if cancel.is_cancelled() {
            return Err(VaultError::Cancelled);
        }
        rows.push(QueryHit {
            path: row.get(0)?,
            snippet: row.get(1)?,
            score: row.get(2)?,
        });
    }
    let summary = summary_for(rows.len());
    Ok(QueryResultSet { rows, summary })
}

/// Empty-query tag scope: every markdown file carrying the tag (exact
/// or nested child), path-ordered, with an empty snippet and score
/// `0.0`. No FTS is consulted — the tag predicate alone defines the
/// set. `DISTINCT` collapses a file that matches both the exact and a
/// child form into one row.
fn tag_scoped_list_all(
    conn: &Connection,
    tag_norm: &str,
    tag_prefix: &str,
    cancel: &CancelToken,
) -> Result<QueryResultSet, VaultError> {
    let sql = "SELECT DISTINCT files.path
               FROM files
               JOIN file_tags t ON t.file_id = files.id
               WHERE (t.tag_norm = ?1 OR t.tag_norm LIKE ?2 ESCAPE '\\')
                 AND files.is_markdown = 1
               ORDER BY files.path";
    let mut stmt = conn.prepare_cached(sql)?;
    let mut cursor = stmt.query(rusqlite::params![tag_norm, tag_prefix])?;
    let mut rows = Vec::new();
    loop {
        let row = match cursor.next()? {
            Some(r) => r,
            None => break,
        };
        if cancel.is_cancelled() {
            return Err(VaultError::Cancelled);
        }
        rows.push(QueryHit {
            path: row.get(0)?,
            snippet: String::new(),
            score: 0.0,
        });
    }
    let summary = summary_for(rows.len());
    Ok(QueryResultSet { rows, summary })
}

/// A refused query read as the owner put it (#2026): the FTS5 expression
/// for its words and operators, and the tags a note must carry.
#[derive(Debug, Clone, PartialEq, Eq)]
struct PlainReading {
    /// `None` when the query holds no word and no operator.
    expression: Option<String>,
    /// Each `#tag`, normalized as the index stores it.
    tags: Vec<String>,
}

/// A piece of the typed query, as FTS5's parser splits it.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum Piece<'q> {
    /// Text up to whitespace or a quote.
    Word(&'q str),
    /// A quoted phrase, with a `*` right after it; or a quote nothing
    /// closes, with the rest of the query.
    Phrase(&'q str),
}

/// One part of a reading, in the query's order.
#[derive(Debug, Clone, PartialEq, Eq)]
enum Part {
    /// FTS5 text: a word in double quotes, a phrase as typed, or an
    /// unclosed quote and the rest of the query.
    Text(String),
    /// `AND`, `OR` or `NOT`.
    Operator(&'static str),
    /// A tag, normalized.
    Tag(String),
}

/// The most tags one query may hold. Each is a predicate of its own in the
/// search's SQL, so a query with more is refused, as FTS5 refuses a query
/// past its depth.
const MAX_QUERY_TAGS: usize = 32;

/// The whitespace FTS5's query parser skips: space, tab, line feed and
/// carriage return.
fn is_fts5_space(c: char) -> bool {
    matches!(c, ' ' | '\t' | '\n' | '\r')
}

/// The typed query's pieces.
fn pieces(query: &str) -> Vec<Piece<'_>> {
    let mut pieces = Vec::new();
    let mut rest = query.trim_start_matches(is_fts5_space);
    while !rest.is_empty() {
        let len = if rest.starts_with('"') {
            let len = phrase_len(rest).unwrap_or(rest.len());
            pieces.push(Piece::Phrase(&rest[..len]));
            len
        } else {
            let len = rest
                .find(|c: char| is_fts5_space(c) || c == '"')
                .unwrap_or(rest.len());
            pieces.push(Piece::Word(&rest[..len]));
            len
        };
        rest = rest[len..].trim_start_matches(is_fts5_space);
    }
    pieces
}

/// The length of the phrase `text` opens with its quote, to its closing
/// quote and a `*` right after it, or `None` when no quote closes it. Two
/// quotes together are one quote inside the phrase, as FTS5 reads them.
fn phrase_len(text: &str) -> Option<usize> {
    let bytes = text.as_bytes();
    let mut index = 1;
    while index < bytes.len() {
        if bytes[index] == b'"' {
            if bytes.get(index + 1) == Some(&b'"') {
                index += 2;
                continue;
            }
            let end = index + 1;
            return Some(if bytes.get(end) == Some(&b'*') {
                end + 1
            } else {
                end
            });
        }
        index += 1;
    }
    None
}

/// The tag a word names: `#`, a letter, then letters, digits, `_`, `-` and
/// `/`, with brackets on either side and a trailing `,.;:!?` left off, as a
/// note's inline tag ends at the first character a tag cannot hold.
/// Normalized as the index stores it (`tags_db::normalize_tag`).
fn tag_of(word: &str) -> Option<String> {
    let name = word
        .trim_start_matches(['(', ')'])
        .strip_prefix('#')?
        .trim_end_matches(['(', ')', ',', '.', ';', ':', '!', '?']);
    if !name.chars().next().is_some_and(char::is_alphabetic)
        || !name
            .chars()
            .all(|c| c.is_alphanumeric() || matches!(c, '_' | '-' | '/'))
    {
        return None;
    }
    crate::tags_db::normalize_tag(name)
}

/// `AND`, `OR` or `NOT`, when `text` is one.
fn operator_of(text: &str) -> Option<&'static str> {
    ["AND", "OR", "NOT"].into_iter().find(|op| *op == text)
}

/// Whether the query holds what only FTS5 reads: a NEAR group, brackets
/// beside an operator, or an operator right before a `^` or a `{`. An
/// operator is one only where FTS5 could read it as one, as in `OR(` and
/// `OR^`; in `#OR`, `AND/OR` and `ROCK-AND-ROLL` it is part of a word.
fn needs_fts5(pieces: &[Piece<'_>]) -> bool {
    let mut brackets = false;
    let mut operators = false;
    // `NEAR` ends the piece before, so a `(` opens its group.
    let mut near = false;
    for piece in pieces {
        let Piece::Word(word) = piece else {
            near = false;
            continue;
        };
        if near && word.starts_with('(') {
            return true;
        }
        for text in word.split_inclusive(ends_an_operator) {
            if text == "NEAR(" {
                return true;
            }
            brackets |= text.ends_with(['(', ')']);
            if operator_of(text.trim_end_matches(ends_an_operator)).is_some() {
                if text.ends_with(['^', '{']) {
                    return true;
                }
                operators = true;
            }
        }
        near = word.rsplit(ends_an_operator).next() == Some("NEAR");
    }
    brackets && operators
}

/// Whether FTS5 reads an operator or `NEAR` right beside `c`, with no space
/// between.
fn ends_an_operator(c: char) -> bool {
    matches!(c, '(' | ')' | '{' | '}' | '^' | '*' | ':')
}

/// The query's parts. Each word is plain text in double quotes, where FTS5
/// makes its words of what is inside; one with no letter or digit has no
/// word to search. A `*` after a word or a phrase is its prefix star, past
/// closing brackets and a space too, as FTS5 reads one; any other `*` is
/// plain text, as in `**bold**`.
fn parts_of(pieces: &[Piece<'_>]) -> Vec<Part> {
    let mut parts = Vec::new();
    // Only closing brackets stand between the last part and this piece.
    let mut touches = false;
    for piece in pieces {
        let word = match piece {
            Piece::Word(word) => *word,
            Piece::Phrase(phrase) => {
                parts.push(Part::Text((*phrase).to_owned()));
                touches = true;
                continue;
            }
        };
        let end = word
            .char_indices()
            .rfind(|(_, c)| c.is_alphanumeric())
            .map_or(0, |(index, c)| index + c.len_utf8());
        let (body, tail) = word.split_at(end);
        if body.is_empty() {
            if word.trim_matches(')') == "*"
                && touches
                && let Some(Part::Text(text)) = parts.last_mut()
                && text.ends_with('"')
            {
                text.push('*');
            }
            touches &= word.chars().all(|c| c == ')');
            continue;
        }
        touches = true;
        let star = tail
            .trim_end_matches(')')
            .strip_suffix('*')
            .is_some_and(|before| !before.ends_with(['*', '(']));
        parts.push(if let Some(operator) = operator_of(word) {
            Part::Operator(operator)
        } else if star {
            Part::Text(format!("\"{body}\"*"))
        } else if let Some(tag) = tag_of(word) {
            Part::Tag(tag)
        } else {
            Part::Text(format!("\"{word}\""))
        });
    }
    parts
}

/// Whether the nearest part of `parts` that is not a tag is an operator:
/// the last one when `back`, else the first.
fn next_is_operator(parts: &[Part], back: bool) -> bool {
    let mut others = parts.iter().filter(|part| !matches!(part, Part::Tag(_)));
    let next = if back {
        others.next_back()
    } else {
        others.next()
    };
    matches!(next, Some(Part::Operator(_)))
}

/// Read a query FTS5 refused as the owner put it (#2026, the module docs):
/// the FTS5 expression for its words and operators, and its tags. `None`
/// keeps the refusal: what only FTS5 reads, a tag where taking it out
/// would change what an operator joins (beside an operator, in a query with
/// an `OR`, or after a `NOT`: FTS5's implicit AND binds tighter than both),
/// and more than [`MAX_QUERY_TAGS`] tags.
fn read_as_plain_text(query: &str) -> Option<PlainReading> {
    let pieces = pieces(query);
    if needs_fts5(&pieces) {
        return None;
    }
    let parts = parts_of(&pieces);
    let is_tag = |part: &Part| matches!(part, Part::Tag(_));
    if parts.iter().filter(|part| is_tag(part)).count() > MAX_QUERY_TAGS {
        return None;
    }
    let or = parts.contains(&Part::Operator("OR"));
    let not = parts.iter().position(|part| *part == Part::Operator("NOT"));
    for (index, _) in parts.iter().enumerate().filter(|(_, part)| is_tag(part)) {
        if or
            || not.is_some_and(|not| not < index)
            || next_is_operator(&parts[..index], true)
            || next_is_operator(&parts[index + 1..], false)
        {
            return None;
        }
    }
    let mut expression = Vec::new();
    let mut tags: Vec<String> = Vec::new();
    for part in parts {
        match part {
            Part::Tag(tag) => {
                if !tags.contains(&tag) {
                    tags.push(tag);
                }
            }
            Part::Text(text) => expression.push(text),
            Part::Operator(operator) => expression.push(operator.to_owned()),
        }
    }
    Some(PlainReading {
        expression: (!expression.is_empty()).then(|| expression.join(" ")),
        tags,
    })
}

/// The search for a refused query's plain reading: its expression, if
/// any, through FTS5, and each tag, the Folder scope's prefix and the Tag
/// scope's tag as predicates beside it. Rows come by BM25 score with
/// snippets; with no expression, by path with no snippet and score `0.0`,
/// as the Tag scope's empty search gives them. A reading with no word and
/// no tag finds nothing.
fn plain_text_search(
    conn: &Connection,
    reading: &PlainReading,
    scope: &SearchScope,
    cancel: &CancelToken,
) -> Result<QueryResultSet, VaultError> {
    if cancel.is_cancelled() {
        return Err(VaultError::Cancelled);
    }
    let nothing = || QueryResultSet {
        rows: Vec::new(),
        summary: summary_for(0),
    };
    if reading.expression.is_none() && reading.tags.is_empty() {
        return Ok(nothing());
    }
    let mut tags = reading.tags.clone();
    let mut folder_prefix = None;
    match scope {
        SearchScope::Vault => {}
        SearchScope::Folder(folder) => {
            let mut prefix = escape_like(folder.trim_matches('/'));
            prefix.push_str("/%");
            folder_prefix = Some(prefix);
        }
        SearchScope::Tag(tag) => match crate::tags_db::normalize_tag(tag) {
            Some(tag_norm) => {
                if !tags.contains(&tag_norm) {
                    tags.push(tag_norm);
                }
            }
            None => return Ok(nothing()),
        },
        // `full_text_search` answers the File scope before any search.
        SearchScope::File(_) => unreachable!(),
    }

    let mut params: Vec<String> = Vec::new();
    let mut sql = if let Some(expression) = &reading.expression {
        params.extend([
            expression.clone(),
            SNIPPET_HIT_START.to_owned(),
            SNIPPET_HIT_END.to_owned(),
        ]);
        String::from(
            "SELECT files.path,
                    snippet(files_fts, 0, ?2, ?3, '…', 12) AS sn,
                    bm25(files_fts) AS score
             FROM files_fts
             JOIN files ON files.id = files_fts.rowid
             WHERE files_fts MATCH ?1",
        )
    } else {
        String::from(
            "SELECT files.path, '' AS sn, 0.0 AS score
             FROM files
             WHERE files.is_markdown = 1",
        )
    };
    if let Some(prefix) = folder_prefix {
        params.push(prefix);
        sql.push_str(&format!(
            "\n               AND files.path LIKE ?{} ESCAPE '\\'",
            params.len()
        ));
    }
    for tag in tags {
        let mut child = escape_like(&tag);
        child.push_str("/%");
        params.push(tag);
        params.push(child);
        let exact = params.len() - 1;
        sql.push_str(&format!(
            "\n               AND EXISTS (
                   SELECT 1 FROM file_tags t
                   WHERE t.file_id = files.id
                     AND (t.tag_norm = ?{exact} OR t.tag_norm LIKE ?{} ESCAPE '\\')
               )",
            exact + 1
        ));
    }
    sql.push_str(if reading.expression.is_some() {
        "\n             ORDER BY score ASC"
    } else {
        "\n             ORDER BY files.path"
    });

    let mut stmt = conn.prepare_cached(&sql)?;
    let mut cursor = stmt
        .query(rusqlite::params_from_iter(params.iter()))
        .map_err(map_fts5_error)?;
    let mut rows = Vec::new();
    loop {
        let row = match cursor.next() {
            Ok(Some(r)) => r,
            Ok(None) => break,
            Err(err) => return Err(map_fts5_error(err)),
        };
        if cancel.is_cancelled() {
            return Err(VaultError::Cancelled);
        }
        rows.push(QueryHit {
            path: row.get(0)?,
            snippet: row.get(1)?,
            score: row.get(2)?,
        });
    }
    let summary = summary_for(rows.len());
    Ok(QueryResultSet { rows, summary })
}

/// SQLite's own texts for a query FTS5 refuses: the ones its query
/// parser raises (`sqlite3Fts5ParseError` in the bundled `sqlite3.c`) and
/// its cursor's special-query check. FTS5's corruption texts also begin
/// "fts5:" ("fts5: corruption found reading blob …", "fts5: missing row
/// …"), so that bare prefix is not one of them. The parser's two refusals
/// of a column or phrase query under a `detail=` option are left out: the
/// index's default `detail=full` cannot raise them, and a later `detail=`
/// change would show here as a `Db` error.
const FTS5_QUERY_REFUSALS: &[&str] = &[
    // An operator with nothing to join, a symbol FTS5 does not read
    // (`#`, an apostrophe, a period, a comma), a stray parenthesis.
    "syntax error",
    // A quote left open.
    "unterminated string",
    // A query that begins with `*` (`*`, `*foo`, `**bold**`).
    "unknown special query",
    // Groups nested deeper than the parser's stack.
    "parser stack overflow",
    // An expression deeper than 256 (a long chain of NOT).
    "expression tree is too large",
    // A column filter: `foo:bar`, `TODO:`, a link's `https:`, and a
    // hyphen, which FTS5 reads as one (`well-known`, `2024-01-01`).
    "no such column",
    // A NEAR distance that is not a number.
    "expected integer",
];

/// Tell a query FTS5 refuses from a database fault, and give the refusal
/// core's plain sentence.
///
/// SQLite raises FTS5's refusals as `rusqlite::Error::SqliteFailure` with
/// code `Unknown` (SQLITE_ERROR) and no typed variant, so a failure with
/// that code is matched against SQLite's own refusal texts
/// ([`FTS5_QUERY_REFUSALS`]). A refusal is `InvalidQuery` carrying
/// [`crate::a11y::SEARCH_QUERY_UNREADABLE`], the sentence a host speaks
/// (the owner, 2026-11-20: "Plain words."): SQLite's text and the query
/// are not kept, and the reader has the query in the field. Anything else
/// is `Db`, so a reader is never told to check a search that is fine.
///
/// The code check comes first because a damaged database's message can
/// hold a refusal text too: a cached statement is re-prepared inside the
/// step after the schema changes, and a damaged `sqlite_schema` row fails
/// that with SQLITE_CORRUPT and "malformed database schema (…) - near
/// …: syntax error". A damaged full-text index fails with
/// SQLITE_CORRUPT_VTAB and texts that begin "fts5:".
///
/// Only the MATCH cursor's errors arrive here: the outer statement is
/// prepared before the cursor runs, so a schema error in it fails at
/// prepare as `Db`. One SQLITE_ERROR could still read as a refusal: FTS5
/// prepares its own content-table statement during the step and passes
/// that statement's error text out, so a `files` table without
/// `body_text` would read "no such column". The migrations, which run
/// before any search, rule that out.
fn map_fts5_error(err: rusqlite::Error) -> VaultError {
    let refused = match &err {
        rusqlite::Error::SqliteFailure(failure, _)
            if failure.code == rusqlite::ErrorCode::Unknown =>
        {
            let message = err.to_string();
            FTS5_QUERY_REFUSALS
                .iter()
                .any(|refusal| message.contains(refusal))
        }
        _ => false,
    };
    if refused {
        VaultError::InvalidQuery {
            message: crate::a11y::SEARCH_QUERY_UNREADABLE.to_owned(),
        }
    } else {
        VaultError::from(err)
    }
}

/// Escape SQLite LIKE metacharacters (`%`, `_`, `\`) so a literal
/// folder name compares as a path prefix, not a glob. Paired with
/// `LIKE ? ESCAPE '\'` in the SQL above.
fn escape_like(s: &str) -> String {
    let mut out = String::with_capacity(s.len());
    for c in s.chars() {
        match c {
            '\\' | '%' | '_' => {
                out.push('\\');
                out.push(c);
            }
            c => out.push(c),
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn escape_like_handles_percent_underscore_backslash() {
        assert_eq!(escape_like("plain"), "plain");
        assert_eq!(escape_like("sales_q1"), "sales\\_q1");
        assert_eq!(escape_like("100%"), "100\\%");
        assert_eq!(
            escape_like(r"path\with\backslash"),
            r"path\\with\\backslash"
        );
    }

    fn sqlite_failure(code: std::os::raw::c_int, message: &str) -> rusqlite::Error {
        rusqlite::Error::SqliteFailure(rusqlite::ffi::Error::new(code), Some(message.to_owned()))
    }

    /// A refusal is SQLITE_ERROR carrying one of FTS5's refusal texts. A
    /// damaged database whose own message holds such a text stays a
    /// database error: a cached MATCH statement re-prepared against a
    /// damaged `sqlite_schema` fails with SQLITE_CORRUPT and "malformed
    /// database schema (extra) - near ",": syntax error" (the merge judge's
    /// reproduction), and the reader must not hear it as their query.
    #[test]
    fn only_an_sqlite_error_with_a_refusal_text_is_a_refused_query() {
        for refusal in [
            "fts5: syntax error near \"AND\"",
            "unterminated string",
            "no such column: known",
        ] {
            match map_fts5_error(sqlite_failure(rusqlite::ffi::SQLITE_ERROR, refusal)) {
                VaultError::InvalidQuery { message } => {
                    assert_eq!(message, crate::a11y::SEARCH_QUERY_UNREADABLE, "{refusal}");
                }
                other => panic!("{refusal}: expected InvalidQuery, got {other:?}"),
            }
        }
        for (code, damage) in [
            (
                rusqlite::ffi::SQLITE_CORRUPT,
                "malformed database schema (extra) - near \",\": syntax error",
            ),
            (
                rusqlite::ffi::SQLITE_CORRUPT_VTAB,
                "fts5: syntax error in a damaged record",
            ),
            (
                rusqlite::ffi::SQLITE_IOERR,
                "disk I/O error: no such column",
            ),
        ] {
            let error = map_fts5_error(sqlite_failure(code, damage));
            assert!(
                matches!(error, VaultError::Db(_)),
                "{damage} (code {code}): expected Db, got {error:?}"
            );
        }
    }

    fn plain(query: &str) -> Option<(Option<String>, Vec<String>)> {
        read_as_plain_text(query).map(|reading| (reading.expression, reading.tags))
    }

    fn words_only(expression: &str) -> Option<(Option<String>, Vec<String>)> {
        Some((Some(expression.to_owned()), Vec::new()))
    }

    fn tags_only(tags: &[&str]) -> Option<(Option<String>, Vec<String>)> {
        Some((None, tags.iter().map(|tag| (*tag).to_owned()).collect()))
    }

    /// Each word goes to FTS5 in double quotes; an operator, a quoted phrase
    /// and a trailing `*` keep their meaning; a word with no letter or digit
    /// drops out.
    #[test]
    fn a_refused_query_is_read_as_plain_text_with_its_operators() {
        for (query, expression) in [
            ("don't", "\"don't\""),
            ("well-known AND node.js", "\"well-known\" AND \"node.js\""),
            ("a b OR c-d", "\"a\" \"b\" OR \"c-d\""),
            ("\"well known\" node.js", "\"well known\" \"node.js\""),
            ("foo ()", "\"foo\""),
            // Brackets with no operator beside them are plain text.
            ("budget (draft)", "\"budget\" \"(draft)\""),
            ("f(x)", "\"f(x)\""),
            ("(see above", "\"(see\" \"above\""),
            // A prefix star, and stars that are plain text.
            ("well-kno*", "\"well-kno\"*"),
            ("e.g.*", "\"e.g\"*"),
            ("(well-kno)*", "\"(well-kno\"*"),
            ("(\"well-kno\") *", "\"well-kno\"*"),
            ("**bold**", "\"**bold**\""),
            // A star against AND, OR or NOT makes it the start of a word.
            ("a OR* c-d", "\"a\" \"OR\"* \"c-d\""),
            ("well-kno + *", "\"well-kno\""),
            // A quote nothing closes stays as typed, so FTS5 refuses it.
            ("unbalanced\"", "\"unbalanced\" \""),
        ] {
            assert_eq!(plain(query), words_only(expression), "{query}");
        }
        for symbols in ["? + * -", "()", "(?)"] {
            assert_eq!(plain(symbols), Some((None, Vec::new())), "{symbols}");
        }
        for group in [
            "(a OR b) AND c-d",
            "a OR(c-d)",
            "a OR c-d )",
            "f(x) OR b",
            "NEAR(a c-d)",
            "NEAR (a c-d)",
            "((NEAR (a c-d)))",
            "(a OR^c-d)",
            "(a*OR c-d)",
            "body_text:NEAR(a c-d)",
            // An operator with no space before FTS5's `^` or `{`.
            "a NOT^b c-d",
            "a OR{body_text}:b c-d",
        ] {
            assert_eq!(plain(group), None, "{group}");
        }
        // Not a group: no bracket follows the word.
        assert_eq!(plain("NEAR c-d"), words_only("\"NEAR\" \"c-d\""));
    }

    /// A `#tag` outside quotes is a tag the note must carry; in quotes, or
    /// not a tag's shape, it is text. Beside an operator, in a query with an
    /// `OR` or after a `NOT`, it keeps the refusal, and so do more than 32
    /// tags.
    #[test]
    fn a_tag_is_read_apart_from_the_words() {
        assert_eq!(
            plain("#Project budget"),
            Some((Some("\"budget\"".to_owned()), vec!["project".to_owned()]))
        );
        assert_eq!(
            plain("#project/sub #project/sub"),
            tags_only(&["project/sub"])
        );
        assert_eq!(
            plain("\"#project\" well-known"),
            words_only("\"#project\" \"well-known\"")
        );
        assert_eq!(plain("#1"), words_only("\"#1\""));
        // A trailing run of `,.;:!?` is not part of the tag.
        assert_eq!(plain("#project,"), tags_only(&["project"]));
        assert_eq!(plain("#project?!"), tags_only(&["project"]));
        assert_eq!(plain("#project, #area."), tags_only(&["project", "area"]));
        assert_eq!(plain("#,"), Some((None, Vec::new())));
        // Brackets around plain words, or around the tag, are plain text.
        assert_eq!(
            plain("#project notes (draft)"),
            Some((
                Some("\"notes\" \"(draft)\"".to_owned()),
                vec!["project".to_owned()]
            ))
        );
        assert_eq!(plain("(#project)"), tags_only(&["project"]));
        // Left of a `NOT` with no `OR`, the tag joins what FTS5 joins.
        assert_eq!(
            plain("#project alpha NOT beta"),
            Some((
                Some("\"alpha\" NOT \"beta\"".to_owned()),
                vec!["project".to_owned()]
            ))
        );
        for refused in [
            "alpha OR #project",
            "#project AND alpha",
            "NOT #project",
            "(#project OR alpha)",
            "NEAR(#project alpha)",
            "alpha OR beta #project",
            "#project alpha OR beta",
            "alpha NOT beta #project",
        ] {
            assert_eq!(plain(refused), None, "{refused}");
        }
        let many = |count: usize| {
            (1..=count)
                .map(|n| format!("#tag{n}"))
                .collect::<Vec<_>>()
                .join(" ")
        };
        assert_eq!(plain(&many(32)).map(|(_, tags)| tags.len()), Some(32));
        assert_eq!(plain(&many(33)), None);
    }
}
