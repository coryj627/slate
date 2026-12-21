// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! SQLite storage + query surface for note-to-note links.
//!
//! Schema lives in `migrations/004_links.sql`. Bulk rows are written
//! by [`replace_links_for_file`] (save path, scan slow path, purge),
//! which draws each target's candidate paths from a [`LinkCandidates`]:
//! the scan's and rename's snapshot, or a save's [`FoldedNameLookup`]
//! (#1295); two narrower mutations exist beside it:
//! [`re_resolve_unresolved_links`] flips NULL `target_path`s to resolved,
//! and the move flow's bulk inbound repoint (`finish_structural_move`)
//! rewrites `target_path` old → new. FK CASCADE additionally erases a
//! deleted file's rows. The query side serves the backlinks panel,
//! outgoing-links panel, unresolved-links audit (issues #51, #52), and the
//! graph mirror's replay hooks (Milestone P #550).

use std::collections::HashMap;

use rusqlite::{Connection, Transaction, params};
use unicode_segmentation::{GraphemeCursor, UnicodeSegmentation};

use crate::VaultError;
use crate::file_meta_db::{FileMetaParseArtifact, FileMetaPreviewObserver};
use crate::graph::{GraphLinkRow, GraphOp, GraphOpSink, InboundRow};
use crate::link_resolver::{
    CandidateProbe, InMemoryVaultIndex, LinkCandidateSelector, ResolvedLink, VaultIndex,
    resolve_link, resolve_link_through,
};
use crate::links::{LinkAnchor, LinkKind, extract_links_with_event_sink};
use crate::session::{Page, Paging};

/// One outgoing link from a source file (the file being queried) —
/// includes resolved, unresolved, and external links so the UI can
/// render them all in one list with kind flags.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct OutgoingLink {
    /// Resolved vault-relative path, or `None` for unresolved internal
    /// links and external links.
    pub target_path: Option<String>,
    /// Authored target string (what the user typed). Always populated.
    pub target_raw: String,
    /// Wikilink-style anchor (`#heading` / `^block`), serialized as
    /// `Some(("heading", text))` or `Some(("block", text))`.
    pub target_anchor: Option<(String, String)>,
    pub kind: String,
    pub is_embed: bool,
    pub is_external: bool,
    pub is_unresolved: bool,
    pub snippet: String,
    pub ordinal: u32,
    /// Exact authored source range in whole-file UTF-8 bytes.
    pub span_start: u32,
    pub span_end: u32,
    /// The link's display text — for `![alt](src)` image embeds this
    /// is the author's alt text (#433). `None` when not authored.
    pub display_text: Option<String>,
}

/// One backlink — a file that links TO the path we queried.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Backlink {
    /// Vault-relative path of the source file containing the link.
    pub source_path: String,
    /// Context around the link site, from cached content, on whole words
    /// with "…" where it was cut (`present_snippet`).
    pub snippet: String,
    /// Source-file ordinal (0-based) of the link within its file.
    pub ordinal: u32,
    pub kind: String,
    pub is_embed: bool,
}

/// One unresolved internal link — a `[[target]]` or `[link](rel)` that
/// doesn't point to any indexed file.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct UnresolvedLink {
    pub source_path: String,
    pub target_raw: String,
    pub ordinal: u32,
    pub snippet: String,
}

pub(crate) struct LinkReplaceResult {
    pub(crate) rows: Vec<GraphLinkRow>,
    pub(crate) file_meta_artifact: FileMetaParseArtifact,
}

#[cfg(test)]
thread_local! {
    /// #1295 test seam: the paths [`replace_links_for_file`]'s own link
    /// resolution offered to its selectors on this thread — the rows a
    /// save's resolution visits, apart from any other resolution the same
    /// operation runs (the heal a path's first index runs,
    /// [`heal_rows_naming_first_indexed`]).
    pub(crate) static RESOLUTION_ROWS_VISITED: std::cell::Cell<usize> =
        const { std::cell::Cell::new(0) };
    /// #1295 test seam: while set, the save lookup's statement fails to
    /// prepare on this thread — a genuine SQLite error on the lookup's own
    /// path, so a fact can show it surfaces instead of dropping a link.
    pub(crate) static LOOKUP_FAULT: std::cell::Cell<bool> =
        const { std::cell::Cell::new(false) };
    /// #1429 test seam: while set, the whole-index snapshot's statement
    /// ([`indexed_paths_in_path_order`]) fails to prepare on this thread —
    /// a genuine SQLite error on the read a snapshot lookup is built from.
    pub(crate) static SNAPSHOT_FAULT: std::cell::Cell<bool> =
        const { std::cell::Cell::new(false) };
    /// #1429 test seam: paths [`indexed_paths_in_path_order`] returned on
    /// this thread, beside `link_resolver::SNAPSHOT_PATHS` (every path a
    /// snapshot materialized), so a fact can show a snapshot was read
    /// through the path-order helper and through nothing else.
    pub(crate) static PATH_ORDER_SNAPSHOT_PATHS: std::cell::Cell<usize> =
        const { std::cell::Cell::new(0) };
    /// #1486 test seam: candidate reads [`for_each_folded_candidate`] ran
    /// on this thread — one statement each.
    pub(crate) static FOLDED_CANDIDATE_READS: std::cell::Cell<usize> =
        const { std::cell::Cell::new(0) };
    /// #1426 test seam: dangling rows [`re_resolve_unresolved_links_naming`]
    /// read on this thread — the rows the heal of a path's first index
    /// visits (#1704).
    pub(crate) static HEAL_ROWS_VISITED: std::cell::Cell<usize> =
        const { std::cell::Cell::new(0) };
    /// #1704 test seam: the heals of a first-indexed path run on this
    /// thread, counted on entry, so a fact can tell "no heal ran" from "a
    /// heal ran and read nothing" (a heal reads only rows still dangling).
    pub(crate) static FIRST_INDEX_HEALS: std::cell::Cell<usize> =
        const { std::cell::Cell::new(0) };
    /// #1426 test seam: while set, a first index on this thread heals
    /// through the vault-wide [`re_resolve_unresolved_links`], so a fact
    /// can compare the two heals on twin vaults.
    pub(crate) static FIRST_INDEX_HEAL_VAULT_WIDE: std::cell::Cell<bool> =
        const { std::cell::Cell::new(false) };
}

/// Where [`replace_links_for_file`] draws a target's candidate paths from
/// (#1295): the one thing its callers differ by. The rule is
/// [`resolve_link`]'s for all of them — the same normalization, the same
/// [`LinkCandidateSelector`] and its tiebreaks, each distinct target of a
/// note resolved once ([`resolve_remembered`]). Scan and rename draw on the
/// snapshot of `files` they captured ([`InMemoryVaultIndex`]); a save, a
/// create, a repair and the `open_base` repair draw on
/// [`FoldedNameLookup`], which reads only the rows a target's probe names,
/// as the heal of a path's first index does (#1704). Both offer only those
/// rows (#1429), so a link costs its own candidates, not the vault.
pub(crate) trait LinkCandidates {
    /// Offer `selector` the indexed paths its target could match: at least
    /// every path its probe ([`LinkCandidateSelector::probe`]) names — an
    /// extra path never changes the winner — and, among paths equal under
    /// lowercase, in a whole-table snapshot's order (path order), which
    /// decides a tie between them. An error is the caller's to propagate:
    /// a link whose candidates could not be read is never dropped, and
    /// never written unresolved.
    fn offer_to(
        &self,
        conn: &Connection,
        selector: &mut LinkCandidateSelector,
    ) -> Result<(), VaultError>;
}

/// Scan and rename keep their snapshot (the scan's at its start, healed
/// after the walk): of the paths it captured, the ones a target's probe
/// names, looked up in the snapshot's own table and offered in its order
/// (#1429; [`VaultIndex::offer_candidates`]). The lookup is in memory and
/// cannot fail.
impl LinkCandidates for InMemoryVaultIndex {
    fn offer_to(
        &self,
        _conn: &Connection,
        selector: &mut LinkCandidateSelector,
    ) -> Result<(), VaultError> {
        self.offer_candidates(selector);
        Ok(())
    }
}

/// Every indexed path, in path order: the snapshot scan, rename and the
/// dangling-link pass resolve over (#1429). Path order is byte order — the
/// `path` column's default `BINARY` collation, so `Twin/Case.md` sorts
/// before `twin/case.md` — and it is the order the save lookup gives a path
/// target's rows ([`candidate_rows_sql`]), so between two paths equal under
/// lowercase — case twins a case-sensitive volume can hold — a snapshot and
/// a save pick the same one. The `ORDER BY` makes that the query's promise
/// rather than the planner's; the covering index on `path` (its `UNIQUE`
/// constraint) serves it without a sort, which
/// `the_whole_table_snapshot_reads_in_path_order` pins.
pub(crate) fn indexed_paths_in_path_order(conn: &Connection) -> Result<Vec<String>, VaultError> {
    #[cfg(test)]
    if SNAPSHOT_FAULT.with(std::cell::Cell::get) {
        conn.prepare("SELECT path FROM slate_test_snapshot_fault")?;
    }
    let mut statement = conn.prepare_cached(INDEXED_PATHS_SQL)?;
    let paths = statement
        .query_map([], |row| row.get::<_, String>(0))?
        .collect::<Result<Vec<_>, _>>()?;
    #[cfg(test)]
    PATH_ORDER_SNAPSHOT_PATHS.with(|count| count.set(count.get() + paths.len()));
    Ok(paths)
}

/// [`indexed_paths_in_path_order`]'s statement.
const INDEXED_PATHS_SQL: &str = "SELECT path FROM files ORDER BY path";

/// The folded-name lookup a save, a create, a repair, the `open_base`
/// repair and the heal of a path's first index (#1704) draw candidates
/// from (#1295; locked decision 05 §4 and §9.3.1): the rows a
/// target's probe names, looked up by the registered Unicode fold through
/// `idx_files_path_fold` or `idx_files_name_fold` — the lookup #1279 gave
/// the embed resolver — so a save reads its own targets' candidate rows,
/// never the whole `files` table. The rows are read on the caller's
/// connection: the save's own transaction, which already holds the saved
/// file's row.
///
/// The answer is the whole-index answer. The fold (NFC + full-Unicode
/// lowercase, the final sigma folded to sigma, #1705) is a superset of the
/// selector's comparison, so no
/// row the selector would take is left out, and the selector still decides.
/// A path target's rows arrive in path order, the order a whole-table
/// snapshot offers them in ([`indexed_paths_in_path_order`]), because
/// between two paths equal under lowercase — case twins a case-sensitive
/// volume can hold — the first offered wins; a basename's rank is total
/// (distance, then path), so its rows need no order.
#[derive(Debug, Clone, Copy, Default)]
pub(crate) struct FoldedNameLookup;

impl LinkCandidates for FoldedNameLookup {
    fn offer_to(
        &self,
        conn: &Connection,
        selector: &mut LinkCandidateSelector,
    ) -> Result<(), VaultError> {
        for_each_folded_candidate(conn, &selector.probe(), |path| selector.offer(path))
    }
}

/// Every row `probe` names, read through the fold indexes in the order
/// [`FoldedNameLookup`] offers them, handed to `each` — for a caller that
/// resolves one target from many sources and keeps the rows (#1486). Each
/// call runs one (cached) SQL statement, so a caller resolving one target
/// many times should keep the rows rather than call again.
pub(crate) fn for_each_folded_candidate(
    conn: &Connection,
    probe: &CandidateProbe,
    mut each: impl FnMut(&str),
) -> Result<(), VaultError> {
    let (column, keys) = match probe {
        CandidateProbe::None => return Ok(()),
        CandidateProbe::Paths(keys) => (CandidateColumn::Path, keys),
        CandidateProbe::Names(keys) => (CandidateColumn::Name, keys),
    };
    #[cfg(test)]
    FOLDED_CANDIDATE_READS.with(|reads| reads.set(reads.get() + 1));
    #[cfg(test)]
    if LOOKUP_FAULT.with(std::cell::Cell::get) {
        conn.prepare("SELECT path FROM slate_test_lookup_fault")?;
    }
    let folded: Vec<String> = keys
        .iter()
        .map(|key| crate::db::tree_sort_key(key))
        .collect();
    let mut statement = conn.prepare_cached(&candidate_rows_sql(column, folded.len()))?;
    let mut rows = statement.query(rusqlite::params_from_iter(folded.iter()))?;
    while let Some(row) = rows.next()? {
        let path: String = row.get(0)?;
        each(&path);
    }
    Ok(())
}

/// `target_raw`, authored in `source_path`, resolved under [`resolve_link`]'s
/// rule from the paths `candidates` offers — and a target already in
/// `winners` answered from it, so each distinct target resolves once.
/// `winners` holds what one source's targets resolved to against one state
/// of the index (a basename's winner depends on the source's directory): a
/// caller keeps one per note, as [`replace_links_for_file`] does.
pub(crate) fn resolve_remembered(
    candidates: &dyn LinkCandidates,
    winners: &mut HashMap<String, Option<String>>,
    conn: &Connection,
    target_raw: &str,
    anchor: Option<LinkAnchor>,
    source_path: &str,
) -> Result<ResolvedLink, VaultError> {
    resolve_link_through(target_raw, anchor, source_path, |mut selector| {
        if let Some(winner) = winners.get(target_raw) {
            return Ok(winner.clone());
        }
        candidates.offer_to(conn, &mut selector)?;
        let winner = selector.into_winner();
        winners.insert(target_raw.to_string(), winner.clone());
        Ok(winner)
    })
}

/// The fold index a [`CandidateProbe`] reads.
#[derive(Debug, Clone, Copy)]
pub(crate) enum CandidateColumn {
    /// `idx_files_path_fold`: a qualified or rooted target's exact paths.
    Path,
    /// `idx_files_name_fold`: a basename target's file names.
    Name,
}

/// The candidate-row statement for `keys` folded keys: one IN lookup on the
/// fold of the probe's column, the keys bound, never interpolated; a path
/// lookup in path order ([`FoldedNameLookup`] says why).
pub(crate) fn candidate_rows_sql(column: CandidateColumn, keys: usize) -> String {
    let placeholders = (1..=keys)
        .map(|index| format!("?{index}"))
        .collect::<Vec<_>>()
        .join(", ");
    match column {
        CandidateColumn::Path => format!(
            "SELECT path FROM files WHERE slate_tree_sort_key(path) IN ({placeholders}) \
             ORDER BY path"
        ),
        CandidateColumn::Name => {
            format!("SELECT path FROM files WHERE slate_tree_sort_key(name) IN ({placeholders})")
        }
    }
}

/// Atomically replace every row for `source_file_id` with links
/// extracted from `markdown_source`, each distinct target resolved once
/// from the paths `candidates` offers: the scan's snapshot (captured at
/// scan start) or a save's lookup ([`LinkCandidates`]). A candidate read
/// that fails fails the replacement, and with it the caller's transaction.
///
/// Called by the scanner's slow path and the save/purge paths; the
/// scan fast path never touches this table so unchanged files don't
/// churn link rows.
///
/// Returns both the graph-relevant projection of exactly the rows it wrote and
/// the owned metadata artifact observed during that same authoritative parse.
/// The graph hook can replay without a read (Milestone P #550), and file-meta
/// finalization avoids a second Markdown parse when no valid wikilink rewrite
/// is required.
//
// 5 params is one over clippy's default ceiling but the bundling
// options (a borrow-laden struct, or splitting tx out) hurt
// readability more than they help: each param carries a distinct
// piece of shared scanner state that the caller already has on the
// stack.
#[allow(clippy::too_many_arguments)]
pub(crate) fn replace_links_for_file(
    tx: &Transaction,
    source_file_id: i64,
    source_path: &str,
    markdown_source: &str,
    candidates: &dyn LinkCandidates,
) -> Result<LinkReplaceResult, VaultError> {
    tx.execute(
        "DELETE FROM links WHERE source_file_id = ?1",
        params![source_file_id],
    )?;
    let mut preview_observer = FileMetaPreviewObserver::new();
    let parsed = extract_links_with_event_sink(markdown_source, &mut preview_observer);
    let file_meta_artifact = preview_observer.into_artifact();
    if parsed.is_empty() {
        return Ok(LinkReplaceResult {
            rows: Vec::new(),
            file_meta_artifact,
        });
    }
    let mut stmt = tx.prepare_cached(
        "INSERT INTO links (
            source_file_id, ordinal, target_path, target_raw, target_anchor,
            kind, is_embed, is_external, snippet, span_start, span_end,
            display_text
        ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12)",
    )?;
    let mut written = Vec::with_capacity(parsed.len());
    // One note, one source, one state of the index: a target's winner holds
    // for every link that repeats it (#1295, memoized per save).
    let mut winners = HashMap::new();
    for (ordinal, link) in parsed.into_iter().enumerate() {
        #[cfg(test)]
        let offered_before = crate::link_resolver::PATHS_OFFERED.with(std::cell::Cell::get);
        let resolved = resolve_remembered(
            candidates,
            &mut winners,
            tx,
            &link.target_raw,
            link.anchor.clone(),
            source_path,
        )?;
        #[cfg(test)]
        record_resolution_rows(offered_before);
        let (target_path, is_external) = match &resolved {
            ResolvedLink::Resolved { target_path, .. } => (Some(target_path.clone()), false),
            ResolvedLink::Unresolved { .. } => (None, false),
            ResolvedLink::External => (None, true),
        };
        let anchor_str = serialize_anchor(link.anchor.as_ref());
        let kind = link_kind_to_str(link.kind);
        let snippet = snippet_around(markdown_source, link.span_start, link.span_end);
        stmt.execute(params![
            source_file_id,
            ordinal as i64,
            target_path,
            link.target_raw,
            anchor_str,
            kind,
            link.is_embed as i64,
            is_external as i64,
            snippet,
            link.span_start as i64,
            link.span_end as i64,
            link.display_text,
        ])?;
        written.push(GraphLinkRow {
            target_path,
            target_raw: link.target_raw,
            is_embed: link.is_embed,
            is_external,
        });
    }
    Ok(LinkReplaceResult {
        rows: written,
        file_meta_artifact,
    })
}

/// #1295 test seam: add the paths offered since `offered_before` to
/// [`RESOLUTION_ROWS_VISITED`].
#[cfg(test)]
fn record_resolution_rows(offered_before: usize) {
    let offered = crate::link_resolver::PATHS_OFFERED.with(std::cell::Cell::get) - offered_before;
    RESOLUTION_ROWS_VISITED.with(|rows| rows.set(rows.get() + offered));
}

/// The graph-relevant projection of one source's current rows, in
/// ordinal order — the replay payload after `re_resolve_unresolved_links`
/// touches a source the graph hook didn't just rewrite itself.
pub(crate) fn graph_linkset_for(
    tx: &Transaction,
    source_path: &str,
) -> Result<Vec<GraphLinkRow>, VaultError> {
    let mut stmt = tx.prepare_cached(
        "SELECT links.target_path, links.target_raw, links.is_embed, links.is_external
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE files.path = ?1
         ORDER BY links.ordinal ASC",
    )?;
    let rows = stmt.query_map(params![source_path], |row| {
        Ok(GraphLinkRow {
            target_path: row.get::<_, Option<String>>(0)?,
            target_raw: row.get::<_, String>(1)?,
            is_embed: row.get::<_, i64>(2)? != 0,
            is_external: row.get::<_, i64>(3)? != 0,
        })
    })?;
    rows.collect::<Result<Vec<_>, _>>()
        .map_err(VaultError::from)
}

/// Every internal row pointing AT `target_path`, in deterministic
/// `(source path, ordinal)` order. Captured by the graph hooks
/// in-transaction — before a CASCADE delete erases the target's
/// `files` row, or right after a file (re)appears at a path that
/// dangling rows still name (p0_spec P0-1 rule 1a).
pub(crate) fn graph_inbound_rows(
    conn: &Connection,
    target_path: &str,
) -> Result<Vec<InboundRow>, VaultError> {
    let mut stmt = conn.prepare_cached(
        "SELECT files.path, links.target_raw, links.is_embed
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE links.target_path = ?1 AND links.is_external = 0
         ORDER BY files.path ASC, links.ordinal ASC",
    )?;
    let rows = stmt.query_map(params![target_path], |row| {
        Ok(InboundRow {
            source_path: row.get::<_, String>(0)?,
            target_raw: row.get::<_, String>(1)?,
            is_embed: row.get::<_, i64>(2)? != 0,
        })
    })?;
    rows.collect::<Result<Vec<_>, _>>()
        .map_err(VaultError::from)
}

/// After the initial scan completes, re-resolve any link whose
/// `target_path` was NULL because the target file hadn't been
/// inserted yet at the time the source file was scanned.
///
/// Pure SQL pass — reads every unresolved internal link, runs the
/// resolver against the now-complete vault index, and updates rows
/// that newly resolve. Each link is offered only the paths its target
/// could name, looked up in a snapshot of `files` taken once, when some
/// link dangles (#1429): the pass costs per unresolved link, not
/// unresolved links × files.
///
/// Returns the sorted, distinct source paths whose rows actually
/// changed, so the graph hook can replay each affected linkset
/// (Milestone P #550). Empty when nothing resolved.
pub(crate) fn re_resolve_unresolved_links(tx: &Transaction) -> Result<Vec<String>, VaultError> {
    re_resolve_unresolved_links_under(tx, &crate::CancelToken::new())
}

/// [`re_resolve_unresolved_links`] under a scan's token (W7-7 PR 7, codex
/// PR 7 round 3 finding 2): polled before each row, so a cancelled scan's
/// tail stops here with `Cancelled`.
pub(crate) fn re_resolve_unresolved_links_under(
    tx: &Transaction,
    cancel: &crate::CancelToken,
) -> Result<Vec<String>, VaultError> {
    let mut select = tx.prepare(
        "SELECT links.rowid, files.path, links.target_raw, links.target_anchor
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE links.target_path IS NULL AND links.is_external = 0",
    )?;
    let rows: Vec<(i64, String, String, Option<String>)> = select
        .query_map([], |row| {
            Ok((
                row.get::<_, i64>(0)?,
                row.get::<_, String>(1)?,
                row.get::<_, String>(2)?,
                row.get::<_, Option<String>>(3)?,
            ))
        })?
        .collect::<Result<Vec<_>, _>>()?;

    if rows.is_empty() {
        return Ok(Vec::new());
    }
    // The index as this transaction holds it now (after a scan's walk and
    // prunes), in path order.
    let index = InMemoryVaultIndex::new(indexed_paths_in_path_order(tx)?);

    let mut affected: Vec<String> = Vec::new();
    let mut update = tx.prepare("UPDATE links SET target_path = ?1 WHERE rowid = ?2")?;
    for (rowid, source_path, target_raw, anchor_str) in rows {
        crate::session::scan_point("re-resolve row");
        cancel.check()?;
        let anchor = deserialize_anchor(anchor_str.as_deref());
        let resolved = resolve_link(&target_raw, anchor, &source_path, &index);
        if let ResolvedLink::Resolved { target_path, .. } = resolved {
            update.execute(params![target_path, rowid])?;
            affected.push(source_path);
        }
    }
    affected.sort();
    affected.dedup();
    Ok(affected)
}

/// The heal a path's first index runs inside its own transaction (#1704):
/// the dangling rows whose authored target could name `path` re-resolve
/// ([`re_resolve_unresolved_links_naming`], WB-19's targeted heal, #1426),
/// and each source a row healed in has its linkset staged for the graph,
/// so the graph replays SQLite as it does after a rename or a move.
///
/// Every route that writes a path's first `files` row outside a scan calls
/// it, after the row exists: a save or a create (`index_saved_file`), a
/// repair (`reindex_path_locked`, which the host repairs and the
/// abandoned-intent sweep reach), `open_base`'s repair and `open_canvas`.
/// A path that already had a row is not healed here. A scan never calls
/// it: the scan heals once, at its tail, over the whole index, because a
/// heal per file during the walk would resolve against only the files
/// walked so far, and the tail re-resolves only rows still dangling.
///
/// Until #1704 only a create healed (W6-2 PR B, #746: a note created from
/// a graph row's ghost stayed unresolved until the next full scan, which
/// the mac runs after every structural mutation and the Windows shell does
/// not). A failed read or lookup is the caller's error, so the first index
/// fails with its whole transaction: never skipped, never written
/// unresolved.
pub(crate) fn heal_rows_naming_first_indexed(
    tx: &Transaction,
    path: &str,
    graph_sink: &mut GraphOpSink,
) -> Result<(), VaultError> {
    #[cfg(test)]
    FIRST_INDEX_HEALS.with(|heals| heals.set(heals.get() + 1));
    let healed_sources = rows_naming_first_indexed(tx, path)?;
    if graph_sink.live() {
        for source in &healed_sources {
            graph_sink.stage_with(|| {
                Ok(GraphOp::LinksetChanged {
                    source_path: source.clone(),
                    rows: graph_linkset_for(tx, source)?,
                })
            })?;
        }
    }
    Ok(())
}

/// [`heal_rows_naming_first_indexed`]'s rows: the targeted heal, or the
/// vault-wide one under the test seam that compares the two.
fn rows_naming_first_indexed(tx: &Transaction, path: &str) -> Result<Vec<String>, VaultError> {
    #[cfg(test)]
    if FIRST_INDEX_HEAL_VAULT_WIDE.with(std::cell::Cell::get) {
        return re_resolve_unresolved_links(tx);
    }
    re_resolve_unresolved_links_naming(tx, path)
}

/// Which of migration 041's partial indexes a heal statement reads (#1426).
#[derive(Debug, Clone, Copy)]
pub(crate) enum HealKey {
    /// `idx_links_target_path_fold`: an exact target, by its path.
    Path,
    /// `idx_links_target_name_fold`: a bare name, by its name.
    Name,
}

/// The dangling rows whose folded target key, in `key`'s mode, is one of
/// `keys` placeholders — through that mode's partial index, whose predicate
/// the statement repeats. `INDEXED BY` names it: `target_path IS NULL` also
/// reads as an equality on `idx_links_target`, which the planner otherwise
/// prefers, and that walks every dangling row.
pub(crate) fn heal_rows_sql(key: HealKey, keys: usize) -> String {
    let (function, index) = match key {
        HealKey::Path => ("slate_link_target_path", "idx_links_target_path_fold"),
        HealKey::Name => ("slate_link_target_name", "idx_links_target_name_fold"),
    };
    let placeholders = (1..=keys)
        .map(|index| format!("?{index}"))
        .collect::<Vec<_>>()
        .join(", ");
    format!(
        "SELECT links.rowid, files.path, links.target_raw, links.target_anchor
         FROM links INDEXED BY {index}
         JOIN files ON files.id = links.source_file_id
         WHERE links.target_path IS NULL AND links.is_external = 0
           AND slate_tree_sort_key({function}(links.target_raw)) IN ({placeholders})"
    )
}

/// `form` without a trailing Markdown extension (any case) in its final
/// component — the inverse of the selector's implied extension.
fn without_implied_extension(form: &str) -> Option<&str> {
    let (stem, extension) = form.rsplit_once('.')?;
    (!extension.contains('/')
        && crate::link_resolver::MD_EXTENSIONS
            .iter()
            .any(|md| md.eq_ignore_ascii_case(extension)))
    .then_some(stem)
}

/// The targeted heal of a path's first index (#1426; every first index
/// since #1704, [`heal_rows_naming_first_indexed`]): only the dangling rows
/// whose authored target could name `path`, each resolved through the
/// folded-name lookup in `tx`. The keys invert the selector's two modes. An
/// exact target is found by the path, and a bare name by its final
/// component. Each
/// form is also tried without a trailing Markdown extension, because the
/// selector implies one. The fold (NFC, then lowercase with the final sigma
/// folded, #1705) is a superset of the selector's comparison, and the selector still decides, so
/// this heals exactly what [`re_resolve_unresolved_links`] heals. A failed
/// read, or a row whose lookup fails, is the caller's error: never skipped,
/// never written unresolved.
pub(crate) fn re_resolve_unresolved_links_naming(
    tx: &Transaction,
    path: &str,
) -> Result<Vec<String>, VaultError> {
    // The stem without its extension both before and after folding:
    // lowercasing reads context (a sigma before `.md` folds medial, alone
    // final), and an extension can fold to a Markdown one (a Kelvin sign).
    // An extra key reads only rows the selector then rejects.
    let keys_of = |form: &str| {
        let folded = crate::db::tree_sort_key(form);
        let mut keys = vec![folded.clone()];
        if let Some(stem) = without_implied_extension(form) {
            keys.push(crate::db::tree_sort_key(stem));
        }
        if let Some(stem) = without_implied_extension(&folded) {
            keys.push(stem.to_string());
        }
        keys.sort();
        keys.dedup();
        keys
    };
    let name = crate::link_resolver::final_component(path);
    let mut rows: Vec<(i64, String, String, Option<String>)> = Vec::new();
    for (key, form) in [(HealKey::Path, path), (HealKey::Name, name)] {
        let keys = keys_of(form);
        let mut select = tx.prepare_cached(&heal_rows_sql(key, keys.len()))?;
        let found = select
            .query_map(rusqlite::params_from_iter(keys.iter()), |row| {
                Ok((row.get(0)?, row.get(1)?, row.get(2)?, row.get(3)?))
            })?
            .collect::<Result<Vec<_>, _>>()?;
        rows.extend(found);
    }
    #[cfg(test)]
    HEAL_ROWS_VISITED.with(|visited| visited.set(visited.get() + rows.len()));

    let mut affected: Vec<String> = Vec::new();
    // One memo per source: a basename's winner depends on its source.
    let mut winners: HashMap<String, HashMap<String, Option<String>>> = HashMap::new();
    let mut update = tx.prepare("UPDATE links SET target_path = ?1 WHERE rowid = ?2")?;
    for (rowid, source_path, target_raw, anchor_str) in rows {
        let resolved = resolve_remembered(
            &FoldedNameLookup,
            winners.entry(source_path.clone()).or_default(),
            tx,
            &target_raw,
            deserialize_anchor(anchor_str.as_deref()),
            &source_path,
        )?;
        if let ResolvedLink::Resolved { target_path, .. } = resolved {
            update.execute(params![target_path, rowid])?;
            affected.push(source_path);
        }
    }
    affected.sort();
    affected.dedup();
    Ok(affected)
}

/// All outgoing links from `source_path`, in document order.
pub(crate) fn outgoing_links_for(
    conn: &Connection,
    source_path: &str,
) -> Result<Vec<OutgoingLink>, VaultError> {
    let mut stmt = conn.prepare_cached(
        "SELECT links.target_path, links.target_raw, links.target_anchor,
                links.kind, links.is_embed, links.is_external, links.snippet,
                links.ordinal, links.span_start, links.span_end, links.display_text
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE files.path = ?1
         ORDER BY links.ordinal ASC",
    )?;
    let rows = stmt.query_map(params![source_path], outgoing_link_from_row)?;
    let mut out = Vec::new();
    for r in rows {
        out.push(r?);
    }
    Ok(out)
}

/// Snippet byte ceiling at the READ boundary (W4-2 round 12): the
/// cached `links.snippet` stores the complete authored span, so a
/// `[[hub|<megabytes of alias>]]` source made every row that carries
/// it megabytes big — 200 backlink rows of that crossing FFI is a
/// multi-GB allocation. Capping on read covers already-cached rows
/// without a migration; the ceiling is far above any legitimate
/// one-line context.
pub(crate) const MAX_LINK_SNIPPET_BYTES: usize = 4096;

pub(crate) fn bound_snippet(mut snippet: String) -> String {
    if snippet.len() <= MAX_LINK_SNIPPET_BYTES {
        return snippet;
    }
    let mut end = MAX_LINK_SNIPPET_BYTES;
    while end > 0 && !snippet.is_char_boundary(end) {
        end -= 1;
    }
    snippet.truncate(end);
    snippet.push('…');
    snippet
}

fn outgoing_link_from_row(row: &rusqlite::Row<'_>) -> rusqlite::Result<OutgoingLink> {
    // PRESENTATION strings are bounded; ACTIVATION strings stay
    // exact (W4-2 rounds 12-14). snippet and display_text are pure
    // display — bounding them is safe. target_raw and anchor text
    // are behaviorally significant: a truncated URL could open a
    // DIFFERENT address, and a truncated heading anchor stops a
    // legitimately long heading from resolving — so they cross
    // verbatim. That stays bounded in aggregate: every span is a
    // distinct substring of ONE note (≤ the indexed-file ceiling),
    // so the row-capped panel arrays can never exceed one note's
    // size in exact-field bytes; hosts bound their DISPLAY of these
    // fields instead.
    let span_start = row.get::<_, i64>(8)? as u32;
    let span_end = row.get::<_, i64>(9)? as u32;
    Ok(OutgoingLink {
        target_path: row.get::<_, Option<String>>(0)?,
        target_raw: row.get::<_, String>(1)?,
        target_anchor: deserialize_anchor_pair(row.get::<_, Option<String>>(2)?.as_deref()),
        kind: row.get::<_, String>(3)?,
        is_embed: row.get::<_, i64>(4)? != 0,
        is_external: row.get::<_, i64>(5)? != 0,
        // Unresolved when the link is internal (not external) AND the
        // resolver couldn't pick a target. The fast-to-derive flag
        // keeps consumers from re-implementing the "internal +
        // null target" check at every call site.
        is_unresolved: row.get::<_, Option<String>>(0)?.is_none() && row.get::<_, i64>(5)? == 0,
        snippet: present_snippet(row.get::<_, String>(6)?, span_start, span_end),
        ordinal: row.get::<_, i64>(7)? as u32,
        span_start,
        span_end,
        display_text: row.get::<_, Option<String>>(10)?.map(bound_snippet),
    })
}

/// Bounded outgoing links (W4-2 round 10): the LIMIT lives in SQL so
/// a link-dense note never materializes an unbounded `Vec` before a
/// UI-side cap can apply. `embeds_only` restricts to embed links —
/// the panel's embed candidates are bounded separately from the
/// display rows.
pub(crate) fn outgoing_links_bounded(
    conn: &Connection,
    source_path: &str,
    limit: u32,
    embeds_only: bool,
) -> Result<Vec<OutgoingLink>, VaultError> {
    let sql = if embeds_only {
        "SELECT links.target_path, links.target_raw, links.target_anchor,
                links.kind, links.is_embed, links.is_external, links.snippet,
                links.ordinal, links.span_start, links.span_end, links.display_text
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE files.path = ?1 AND links.is_embed != 0
         ORDER BY links.ordinal ASC
         LIMIT ?2"
    } else {
        "SELECT links.target_path, links.target_raw, links.target_anchor,
                links.kind, links.is_embed, links.is_external, links.snippet,
                links.ordinal, links.span_start, links.span_end, links.display_text
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE files.path = ?1
         ORDER BY links.ordinal ASC
         LIMIT ?2"
    };
    let mut stmt = conn.prepare_cached(sql)?;
    let rows = stmt.query_map(params![source_path, limit], outgoing_link_from_row)?;
    let mut out = Vec::new();
    for r in rows {
        out.push(r?);
    }
    Ok(out)
}

/// True totals for the bounded reads above.
pub(crate) fn outgoing_links_count(
    conn: &Connection,
    source_path: &str,
    embeds_only: bool,
) -> Result<u32, VaultError> {
    let sql = if embeds_only {
        "SELECT COUNT(*)
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE files.path = ?1 AND links.is_embed != 0"
    } else {
        "SELECT COUNT(*)
         FROM links
         JOIN files ON files.id = links.source_file_id
         WHERE files.path = ?1"
    };
    let mut stmt = conn.prepare_cached(sql)?;
    let count: i64 = stmt.query_row(params![source_path], |row| row.get(0))?;
    Ok(count.max(0) as u32)
}

/// Paged backlinks for a target path — every file with a resolved
/// link pointing at it. External links are excluded by construction
/// (their target_path is NULL). Cursor is the encoded
/// `(source_path, ordinal)` pair so identical-source files with
/// multiple inbound links page deterministically.
pub(crate) fn backlinks_for(
    conn: &Connection,
    target_path: &str,
    paging: Paging,
) -> Result<Page<Backlink>, VaultError> {
    let limit = paging.limit.clamp(1, 1000);
    let (after_path, after_ordinal): (Option<String>, Option<i64>) =
        if let Some(cursor) = paging.cursor.as_deref() {
            decode_backlink_cursor(cursor)
        } else {
            (None, None)
        };

    let sql = "SELECT files.path, links.snippet, links.ordinal, links.kind, links.is_embed,
                      links.span_start, links.span_end
               FROM links
               JOIN files ON files.id = links.source_file_id
               WHERE links.target_path = ?1
                 AND (
                     ?2 IS NULL
                     OR files.path > ?2
                     OR (files.path = ?2 AND links.ordinal > ?3)
                 )
               ORDER BY files.path ASC, links.ordinal ASC
               LIMIT ?4";
    // SQLite needs a real integer parameter for the ordinal even when
    // path is NULL; use -1 as a sentinel that the path-comparison
    // branch makes unreachable.
    let ordinal_param = after_ordinal.unwrap_or(-1);
    let mut stmt = conn.prepare_cached(sql)?;
    let rows: Vec<Backlink> = stmt
        .query_map(
            params![target_path, after_path, ordinal_param, limit as i64 + 1],
            |row| {
                Ok(Backlink {
                    source_path: row.get::<_, String>(0)?,
                    snippet: present_snippet(
                        row.get::<_, String>(1)?,
                        row.get::<_, i64>(5)? as u32,
                        row.get::<_, i64>(6)? as u32,
                    ),
                    ordinal: row.get::<_, i64>(2)? as u32,
                    kind: row.get::<_, String>(3)?,
                    is_embed: row.get::<_, i64>(4)? != 0,
                })
            },
        )?
        .collect::<Result<Vec<_>, _>>()?;

    let total_filtered: u64 = conn.query_row(
        "SELECT COUNT(*) FROM links WHERE target_path = ?1",
        params![target_path],
        |row| row.get::<_, i64>(0),
    )? as u64;

    // Cursor derives from the LAST returned item (not the lookahead
    // row at index `limit`). The next page's WHERE clause is
    // `path > ? OR (path = ? AND ordinal > ?)` — exclusive of the
    // cursor's row — so encoding the lookahead row would skip it.
    let has_more = rows.len() > limit as usize;
    let items: Vec<Backlink> = rows.into_iter().take(limit as usize).collect();
    let next_cursor = if has_more {
        items
            .last()
            .map(|row| encode_backlink_cursor(&row.source_path, row.ordinal))
    } else {
        None
    };
    Ok(Page {
        items,
        next_cursor,
        total_filtered,
    })
}

/// Paged audit of every unresolved internal link in the vault. The
/// UI surfaces this in #52's unresolved-links panel.
pub(crate) fn unresolved_links(
    conn: &Connection,
    paging: Paging,
) -> Result<Page<UnresolvedLink>, VaultError> {
    let limit = paging.limit.clamp(1, 1000);
    let (after_path, after_ordinal): (Option<String>, Option<i64>) =
        if let Some(cursor) = paging.cursor.as_deref() {
            decode_backlink_cursor(cursor)
        } else {
            (None, None)
        };
    let sql = "SELECT files.path, links.target_raw, links.ordinal, links.snippet,
                      links.span_start, links.span_end
               FROM links
               JOIN files ON files.id = links.source_file_id
               WHERE links.target_path IS NULL AND links.is_external = 0
                 AND (
                     ?1 IS NULL
                     OR files.path > ?1
                     OR (files.path = ?1 AND links.ordinal > ?2)
                 )
               ORDER BY files.path ASC, links.ordinal ASC
               LIMIT ?3";
    let ordinal_param = after_ordinal.unwrap_or(-1);
    let mut stmt = conn.prepare_cached(sql)?;
    let rows: Vec<UnresolvedLink> = stmt
        .query_map(
            params![after_path, ordinal_param, limit as i64 + 1],
            |row| {
                Ok(UnresolvedLink {
                    source_path: row.get::<_, String>(0)?,
                    target_raw: row.get::<_, String>(1)?,
                    ordinal: row.get::<_, i64>(2)? as u32,
                    snippet: present_snippet(
                        row.get::<_, String>(3)?,
                        row.get::<_, i64>(4)? as u32,
                        row.get::<_, i64>(5)? as u32,
                    ),
                })
            },
        )?
        .collect::<Result<Vec<_>, _>>()?;
    let total_filtered: u64 = conn.query_row(
        "SELECT COUNT(*) FROM links WHERE target_path IS NULL AND is_external = 0",
        [],
        |row| row.get::<_, i64>(0),
    )? as u64;

    // Cursor derives from the LAST returned item, not the lookahead
    // row — see backlinks_for for the off-by-one rationale.
    let has_more = rows.len() > limit as usize;
    let items: Vec<UnresolvedLink> = rows.into_iter().take(limit as usize).collect();
    let next_cursor = if has_more {
        items
            .last()
            .map(|row| encode_backlink_cursor(&row.source_path, row.ordinal))
    } else {
        None
    };
    Ok(Page {
        items,
        next_cursor,
        total_filtered,
    })
}

/// Bytes of context [`snippet_around`] keeps on each side of a link,
/// before it rounds out to char boundaries.
const SNIPPET_RADIUS: usize = 60;

/// The most bytes that rounding out to a char boundary adds to a side.
const CHAR_ROUNDING: usize = 3;

/// Build a ±60-byte snippet centered on the link site. Falls back to
/// less than 60 bytes if the source isn't that long on one side; we
/// trim to char boundaries so the snippet stays valid UTF-8 even on
/// multibyte input. What a reader is shown of it is
/// [`present_snippet`]'s.
fn snippet_around(source: &str, span_start: usize, span_end: usize) -> String {
    let start = span_start.saturating_sub(SNIPPET_RADIUS);
    let end = span_end.saturating_add(SNIPPET_RADIUS).min(source.len());
    let safe_start = round_down_to_char_boundary(source, start);
    let safe_end = round_up_to_char_boundary(source, end);
    let raw = &source[safe_start..safe_end];
    // Collapse interior line breaks to spaces — the snippet renders
    // inline in the backlinks panel, so a literal `\n` would push
    // the cursor's spoken position off the line VoiceOver expected.
    raw.replace(['\n', '\r'], " ")
}

/// A link row's context as a reader is shown it (CB-32, #1782; CD22).
/// `snippet` is what [`snippet_around`] stored for the link at
/// `span_start..span_end` of its note: sixty bytes on each side, usually
/// cut inside a word. Each side it cut now starts or ends on a whole word
/// (a UAX #29 word segment holding an alphanumeric character) and carries
/// "…" joined to that word, the shape [`bound_snippet`] writes; a side the
/// note itself ended on is whole and unmarked. The trim happens when a row
/// is read, so nothing is re-indexed and the stored text stays
/// [`snippet_around`]'s.
///
/// What the stored text cannot tell costs a reader a little, accepted in
/// CD22: when a cut fell exactly on a word boundary, one whole word is
/// dropped; a note that ends 60 to 63 bytes after a link reads as cut, so
/// its last word goes under a "…".
///
/// The result is never longer than [`bound_snippet`]'s ceiling plus one
/// "…", and never carries two marks on one side. A row this rule did not
/// write (no link of the span's length where [`snippet_around`] put it) is
/// only bounded.
fn present_snippet(snippet: String, span_start: u32, span_end: u32) -> String {
    const MARK: char = '…';
    let (span_start, span_end) = (span_start as usize, span_end as usize);
    let Some(span_len) = span_end.checked_sub(span_start).filter(|len| *len > 0) else {
        return bound_snippet(snippet);
    };
    // Where the link sits in the stored text: `snippet_around` started at
    // `span_start - 60` rounded down to a char boundary, or at 0, so the link
    // starts somewhere in `min(60, span_start)..=min(63, span_start)`, and
    // the stored text cannot say where. A link of the span's length starts
    // with `[`, `!` or `<` and ends with `]`, `)` or `>`: `[[…]]`, `![[…]]`,
    // `[…](…)`, `![…](…)`, and the autolinks `<https://…>` and `<a@b.co>`.
    // When brackets beside the link qualify too (a wikilink's second `[`
    // starts a false place one byte in, when a `)`, `]` or `>` follows it),
    // each cut test takes the place that reads a cut, and each guard the
    // place that keeps the most text: the left guard the smallest, the
    // right guard the largest, so neither trims into the link.
    let first = span_start.min(SNIPPET_RADIUS);
    let last = span_start.min(SNIPPET_RADIUS + CHAR_ROUNDING);
    let mut places = (first..=last).filter(|&at| holds_link_at(&snippet, at, span_len));
    let Some(smallest) = places.next() else {
        return bound_snippet(snippet);
    };
    let largest = places.next_back().unwrap_or(smallest);

    // A cut is read as a cut whenever any place says so: a false place one
    // byte in must not hide a partial first word (Codex round 1). Marking a
    // cut that did not happen costs one whole word under a "…", the loss
    // CD22 accepted; hiding one leaves the broken word this trim removes.
    let left_cut = smallest < span_start;
    let right_cut = snippet.len() - (smallest + span_len) >= SNIPPET_RADIUS;
    // A cluster that joins the link (a combining mark after its last `]`,
    // a prepended mark before its first `[`) is kept whole: the edges
    // never fall inside the cluster at either end of the link (Codex
    // round 2).
    let start = if left_cut {
        out_of_markup_left(&snippet, left_edge(&snippet, smallest), smallest)
            .min(grapheme_floor(&snippet, smallest))
    } else {
        0
    };
    let end = if right_cut {
        let link_end = (largest + span_len).min(snippet.len());
        out_of_markup_right(&snippet, right_edge(&snippet, link_end), link_end)
            .max(grapheme_ceil(&snippet, link_end))
    } else {
        snippet.len()
    };
    // Only a row this rule did not write, with a span of two or three
    // bytes, could put its two places further apart than the span is long.
    let end = end.max(start);

    // The ceiling bounds the text between the marks, so a long link keeps
    // today's ceiling plus one "…"; its truncation takes the right mark,
    // once, whether or not the right side was cut too.
    let mut body = &snippet[start..end];
    let mut right_mark = right_cut;
    let limit = MAX_LINK_SNIPPET_BYTES - if left_cut { MARK.len_utf8() } else { 0 };
    if body.len() > limit {
        // One cluster longer than the ceiling at the start of the body has
        // no grapheme boundary under it: break it at a char boundary rather
        // than show an empty row (#1955 comment 7065704776).
        let floor = match grapheme_floor(body, limit) {
            0 => round_down_to_char_boundary(body, limit),
            floor => floor,
        };
        body = &body[..floor];
        right_mark = true;
    }
    if !left_cut && !right_mark {
        return snippet;
    }
    let mut shown = String::with_capacity(body.len() + 2 * MARK.len_utf8());
    if left_cut {
        shown.push(MARK);
    }
    shown.push_str(body);
    if right_mark {
        shown.push(MARK);
    }
    shown
}

/// Whether `snippet_around`'s text holds a link of `span_len` bytes at
/// `at`, with no more right context than it keeps.
fn holds_link_at(text: &str, at: usize, span_len: usize) -> bool {
    let end = at + span_len;
    end <= text.len()
        && text.len() - end <= SNIPPET_RADIUS + CHAR_ROUNDING
        && text.is_char_boundary(at)
        && text.is_char_boundary(end)
        && matches!(text.as_bytes()[at], b'[' | b'!' | b'<')
        && matches!(text.as_bytes()[end - 1], b']' | b')' | b'>')
}

/// A UAX #29 word segment that holds a word, not space or punctuation.
fn is_word_like(segment: &str) -> bool {
    segment.chars().any(char::is_alphanumeric)
}

/// Where a cut left side starts: at the first whole word before the link
/// at `link_start`, a word-like segment that follows space or punctuation
/// or follows another word-like segment (UAX #29 breaks between two Han
/// ideographs, or two kana, with nothing between them); else at the link
/// itself, when space or punctuation comes before it; else (one unbroken
/// word of sixty bytes or more) at the first grapheme boundary that stands
/// whatever the cut dropped. Only the left context, at most 63 bytes, is
/// segmented.
fn left_edge(text: &str, link_start: usize) -> usize {
    let context = &text[..link_start];
    let segments: Vec<(usize, &str)> = context.split_word_bound_indices().collect();
    // A first segment of space or punctuation can be the tail of what the
    // cut went through, and the boundary after it then is not the note's
    // own: "can't" cut after "can" stores "'" then "t", and "étoile"
    // written as `e` + U+0301 cut after the `e` stores a lone accent then
    // "toile". Only white space there is a boundary whatever came before.
    let boundary_after =
        |segment: usize| segment > 0 || segments[0].1.chars().any(char::is_whitespace);
    // A first segment that starts on a combining mark is what the cut left
    // of a cluster, never a whole word, even when Unicode counts the mark
    // as alphabetic (an Indic vowel sign, an Arabic haraka, a Hebrew
    // point): "किताब" cut on its vowel sign stores "ि" then "ताब", and
    // neither starts the row (the CB-32 merge judge's minor 1).
    let whole_word_before = |segment: usize, text: &str| {
        is_word_like(text)
            && !(segment == 0
                && text
                    .chars()
                    .next()
                    .is_some_and(unicode_normalization::char::is_combining_mark))
    };
    for (i, pair) in segments.windows(2).enumerate() {
        let (before, word) = (pair[0].1, pair[1]);
        if is_word_like(word.1) && (whole_word_before(i, before) || boundary_after(i)) {
            return word.0;
        }
    }
    if segments
        .last()
        .is_some_and(|(_, segment)| !is_word_like(segment))
    {
        return link_start;
    }
    context
        .char_indices()
        .skip(1)
        .map(|(at, _)| at)
        .find(|&at| is_known_grapheme_boundary(text, at))
        .unwrap_or(link_start)
}

/// Where a cut right side ends, mirroring [`left_edge`]: at the end of the
/// last whole word after the link ending at `link_end`, a word-like
/// segment that space, punctuation or another word-like segment follows;
/// else at the link's end, when space or punctuation follows it; else at
/// the last grapheme boundary that stands whatever the cut dropped. Only
/// the right context, at most 63 bytes, is segmented.
fn right_edge(text: &str, link_end: usize) -> usize {
    let context = &text[link_end..];
    let segments: Vec<(usize, &str)> = context.split_word_bound_indices().collect();
    // A last segment of space or punctuation can be the head of what the
    // cut went through ("foo:bar" cut after the colon stores "foo" then
    // ":").
    let last = segments.len().saturating_sub(1);
    let boundary_before =
        |segment: usize| segment < last || segments[last].1.chars().any(char::is_whitespace);
    for (i, pair) in segments.windows(2).enumerate().rev() {
        let (word, after) = (pair[0], pair[1].1);
        if is_word_like(word.1) && (is_word_like(after) || boundary_before(i + 1)) {
            return link_end + word.0 + word.1.len();
        }
    }
    if segments
        .first()
        .is_some_and(|(_, segment)| !is_word_like(segment))
    {
        return link_end;
    }
    context
        .char_indices()
        .rev()
        .map(|(at, _)| at)
        .take_while(|&at| at > 0)
        .map(|at| link_end + at)
        .find(|&at| is_known_grapheme_boundary(text, at))
        .unwrap_or(link_end)
}

/// Where a link's markup sits in a stretch of a stored snippet, as byte
/// ranges with whether the stretch ends inside them. Whole links are the
/// ones the index's own parser finds in the stretch ([`extract_links`]:
/// wikilinks and embeds, Markdown links and images, autolinks), so a
/// bracket in prose that is not a link (`[sic]`, `a[0]`, `[^1]`, `- [ ]`)
/// is not one, and labels, destinations and titles end where the parser
/// says. `open_head` also takes the tail of a link the cut went through at
/// the stretch's start: text up to a `]]`, or a `](…)`, whose bracket no
/// `[` before it closes (`sic]]`, `a [b] cee]]`, `page](https://…)`, but not
/// `arr[idx[0]]`). `open_tail` takes the head of one at the stretch's end:
/// from a `[` nothing after it closes (`[[note-na`, `[the pa`), or from a
/// label whose destination does not close (`[the page](https://ex`). A
/// bracket in a code span, or escaped, is text in both scans.
fn link_ranges(text: &str, open_head: bool, open_tail: bool) -> Vec<(usize, usize, bool)> {
    let bytes = text.as_bytes();
    let with_bang = |at: usize| {
        if at > 0 && bytes[at - 1] == b'!' {
            at - 1
        } else {
            at
        }
    };
    // The end of a destination that opens at `open` (a `(`): after its
    // balancing `)`, skipping escaped ones and those inside a quoted title.
    let destination_end = |open: usize| {
        let mut depth = 0usize;
        let mut escaped = false;
        let mut quote = None;
        for (at, &byte) in bytes.iter().enumerate().skip(open) {
            match (byte, quote) {
                _ if escaped => escaped = false,
                (b'\\', _) => escaped = true,
                (b'"' | b'\'', None) if depth == 1 && at > open + 1 => quote = Some(byte),
                (_, Some(q)) if byte == q => quote = None,
                (_, Some(_)) => {}
                (b'(', None) => depth += 1,
                (b')', None) => {
                    depth -= 1;
                    if depth == 0 {
                        return Some(at + 1);
                    }
                }
                _ => {}
            }
        }
        None
    };
    // A bracket in a code span or escaped (`\\[`) is no link's.
    let code = crate::citations::collect_code_ranges(text);
    let literal = |at: usize| {
        (at > 0 && bytes[at - 1] == b'\\') || code.iter().any(|&(from, to)| from <= at && at < to)
    };
    let mut ranges: Vec<(usize, usize, bool)> = Vec::new();
    if text.contains(['[', '<']) {
        ranges.extend(
            crate::links::extract_links(text)
                .into_iter()
                .filter(|link| link.span_start < link.span_end && link.span_end <= text.len())
                .map(|link| (link.span_start, link.span_end, false)),
        );
    }
    if open_head {
        let first_whole = ranges.first().map_or(text.len(), |range| range.0);
        let mut depth = 0usize;
        for at in 0..first_whole {
            if literal(at) {
                continue;
            }
            match bytes[at] {
                b'[' => depth += 1,
                b']' if depth > 0 => depth -= 1,
                b']' => {
                    let end = if bytes.get(at + 1) == Some(&b']') {
                        Some(at + 2)
                    } else if at > 0 && bytes[at - 1] == b']' {
                        Some(at + 1)
                    } else if bytes.get(at + 1) == Some(&b'(') {
                        destination_end(at + 1)
                    } else {
                        None
                    };
                    if let Some(end) = end.filter(|&end| end <= first_whole) {
                        ranges.insert(0, (0, end, false));
                        break;
                    }
                }
                _ => {}
            }
        }
    }
    if open_tail {
        let from = ranges.last().map_or(0, |range| range.1);
        let mut unclosed: Vec<usize> = Vec::new();
        let mut open_label = None;
        for at in from..bytes.len() {
            if literal(at) {
                continue;
            }
            match bytes[at] {
                b'[' => unclosed.push(at),
                b']' => {
                    if let Some(label) = unclosed.pop()
                        && unclosed.is_empty()
                        && bytes.get(at + 1) == Some(&b'(')
                        && destination_end(at + 1).is_none()
                    {
                        open_label = Some(label);
                        break;
                    }
                }
                _ => {}
            }
        }
        if let Some(start) = unclosed.first().copied().or(open_label) {
            ranges.push((with_bang(start), text.len(), true));
        }
    }
    ranges
}

/// [`left_edge`]'s start, moved out of a neighbouring link: when it falls
/// inside one ("basic" inside `![[basic]]`, "Notes" inside a cut
/// `[[Meeting Notes 2024]]`), the side starts on that link when it is
/// whole, or on the first word after it when the cut went through it. A
/// bracket that is not a link keeps the word rule, so prose and scripts
/// without spaces read as CD22 has them. Never past the link at
/// `link_start`, and never off a grapheme boundary that stands whatever
/// the cut dropped (#1955 comment 7065704776).
fn out_of_markup_left(text: &str, edge: usize, link_start: usize) -> usize {
    if edge >= link_start {
        return edge;
    }
    let context = &text[..link_start];
    let Some(&(from, to, _)) = link_ranges(context, true, false)
        .iter()
        .find(|&&(from, to, _)| from < edge && edge < to)
    else {
        return edge;
    };
    let start = if from > 0 {
        from
    } else {
        context[to..]
            .find(|c: char| !c.is_whitespace())
            .map_or(link_start, |at| to + at)
    };
    if start == link_start || is_known_grapheme_boundary(text, start) {
        start
    } else {
        edge
    }
}

/// [`right_edge`]'s end, moved out of a neighbouring link as
/// [`out_of_markup_left`] does on the left: to the end of a whole link
/// (`[[other]]`), or back before one the cut went through (`[[note-na`,
/// `[[Other|the alias t`). Never before the link's end at `link_end`.
fn out_of_markup_right(text: &str, edge: usize, link_end: usize) -> usize {
    if edge <= link_end {
        return edge;
    }
    let context = &text[link_end..];
    let edge_in = edge - link_end;
    let Some(&(from, to, open)) = link_ranges(context, false, true)
        .iter()
        .find(|&&(from, to, _)| from < edge_in && edge_in < to)
    else {
        return edge;
    };
    let stands = |end: usize| end == link_end || is_known_grapheme_boundary(text, end);
    // A whole link that ends where the stored text ends may have lost a
    // combining mark to the cut, so its end is not known to stand: the side
    // ends before it, as before a link the cut went through.
    let after = link_end + to;
    let before = link_end + context[..from].trim_end().len();
    if !open && stands(after) {
        after
    } else if stands(before) {
        before
    } else {
        edge
    }
}

/// Whether `text` has a grapheme cluster boundary at `at` that holds
/// whatever the note had before and after `text`: a rule that needs to
/// see past either end (a combining mark at the start, a regional
/// indicator's pairing, a ZWJ emoji sequence) answers "not known".
fn is_known_grapheme_boundary(text: &str, at: usize) -> bool {
    let mut cursor = GraphemeCursor::new(at + 1, text.len() + 2, true);
    cursor.is_boundary(text, 1) == Ok(true)
}

/// The smallest grapheme cluster boundary of `text` at or after `at`.
fn grapheme_ceil(text: &str, at: usize) -> usize {
    let at = round_down_to_char_boundary(text, at);
    let mut cursor = GraphemeCursor::new(at, text.len(), true);
    match cursor.is_boundary(text, 0) {
        Ok(true) => at,
        _ => cursor
            .next_boundary(text, 0)
            .ok()
            .flatten()
            .unwrap_or(text.len()),
    }
}

/// The largest grapheme cluster boundary of `text` at or before `at`.
fn grapheme_floor(text: &str, at: usize) -> usize {
    let at = round_down_to_char_boundary(text, at);
    let mut cursor = GraphemeCursor::new(at, text.len(), true);
    match cursor.is_boundary(text, 0) {
        Ok(true) => at,
        _ => cursor.prev_boundary(text, 0).ok().flatten().unwrap_or(0),
    }
}

fn round_down_to_char_boundary(s: &str, mut idx: usize) -> usize {
    while idx > 0 && !s.is_char_boundary(idx) {
        idx -= 1;
    }
    idx
}

fn round_up_to_char_boundary(s: &str, mut idx: usize) -> usize {
    while idx < s.len() && !s.is_char_boundary(idx) {
        idx += 1;
    }
    idx
}

fn link_kind_to_str(kind: LinkKind) -> &'static str {
    match kind {
        LinkKind::Wikilink => "wikilink",
        LinkKind::Markdown => "markdown",
    }
}

fn serialize_anchor(anchor: Option<&LinkAnchor>) -> Option<String> {
    anchor.map(|a| match a {
        LinkAnchor::Heading(t) => format!("h:{}", t),
        LinkAnchor::Block(t) => format!("b:{}", t),
    })
}

fn deserialize_anchor(stored: Option<&str>) -> Option<LinkAnchor> {
    let s = stored?;
    if let Some(rest) = s.strip_prefix("h:") {
        Some(LinkAnchor::Heading(rest.to_string()))
    } else {
        s.strip_prefix("b:")
            .map(|rest| LinkAnchor::Block(rest.to_string()))
    }
}

/// Same as `deserialize_anchor` but returns the `("heading"|"block",
/// text)` shape that the FFI expects.
fn deserialize_anchor_pair(stored: Option<&str>) -> Option<(String, String)> {
    let s = stored?;
    if let Some(rest) = s.strip_prefix("h:") {
        Some(("heading".to_string(), rest.to_string()))
    } else {
        s.strip_prefix("b:")
            .map(|rest| ("block".to_string(), rest.to_string()))
    }
}

fn encode_backlink_cursor(path: &str, ordinal: u32) -> String {
    // Path can't contain ASCII unit-separator (0x1F) per our path
    // policy elsewhere, so use it as a delimiter that stays
    // base64-safe-looking without bringing in a crate. Fits in
    // SQLite TEXT.
    format!("{}\x1f{}", path, ordinal)
}

fn decode_backlink_cursor(cursor: &str) -> (Option<String>, Option<i64>) {
    match cursor.split_once('\x1f') {
        Some((p, ord)) => (Some(p.to_string()), ord.parse::<i64>().ok()),
        // Malformed cursor — fall through as if there were no cursor.
        // Better degraded paging than 500ing the caller.
        None => (None, None),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn snippet_around_centers_on_span_with_radius() {
        let text = "before before before before before [[Target]] after after after after after";
        let span_start = text.find("[[").unwrap();
        let span_end = text.find("]]").unwrap() + 2;
        let s = snippet_around(text, span_start, span_end);
        assert!(s.contains("[[Target]]"));
        // Snippet is no longer than 2 * RADIUS + (span_end - span_start).
        assert!(s.len() <= 60 + 60 + (span_end - span_start), "got {:?}", s);
    }

    #[test]
    fn snippet_collapses_newlines_to_spaces() {
        let text = "intro line\n[[Target]]\ntrailing line";
        let span_start = text.find("[[").unwrap();
        let span_end = text.find("]]").unwrap() + 2;
        let s = snippet_around(text, span_start, span_end);
        assert!(!s.contains('\n'), "newlines should collapse, got {:?}", s);
        assert!(s.contains("[[Target]]"));
    }

    #[test]
    fn snippet_respects_utf8_boundaries() {
        // Multibyte char before/after the span — naive byte slicing
        // would split it and produce invalid UTF-8. The boundary
        // rounding prevents that.
        let text = "プレフィックス [[Target]] サフィックス";
        let span_start = text.find("[[").unwrap();
        let span_end = text.find("]]").unwrap() + 2;
        let s = snippet_around(text, span_start, span_end);
        assert!(s.contains("[[Target]]"));
        // The fact that snippet_around returned a String at all means
        // we didn't panic on a non-boundary cut; assert the surrounding
        // chars survived intact.
        assert!(s.contains('プ') || s.contains('サ'));
    }

    #[test]
    fn anchor_round_trip_through_storage_form() {
        let h = Some(LinkAnchor::Heading("Intro".to_string()));
        let serialized = serialize_anchor(h.as_ref());
        assert_eq!(serialized.as_deref(), Some("h:Intro"));
        assert_eq!(deserialize_anchor(serialized.as_deref()), h);

        let b = Some(LinkAnchor::Block("abc".to_string()));
        let serialized = serialize_anchor(b.as_ref());
        assert_eq!(serialized.as_deref(), Some("b:abc"));
        assert_eq!(deserialize_anchor(serialized.as_deref()), b);

        assert!(deserialize_anchor(None).is_none());
        assert!(deserialize_anchor(Some("garbage")).is_none());
    }

    #[test]
    fn cursor_round_trip_handles_subpaths_with_dashes() {
        let encoded = encode_backlink_cursor("notes/sub-folder/file.md", 7);
        let (path, ord) = decode_backlink_cursor(&encoded);
        assert_eq!(path.as_deref(), Some("notes/sub-folder/file.md"));
        assert_eq!(ord, Some(7));
    }

    #[test]
    fn cursor_decode_tolerates_malformed_input() {
        let (path, ord) = decode_backlink_cursor("no-separator-here");
        assert!(path.is_none());
        assert!(ord.is_none());
    }

    fn migrated_db() -> Connection {
        let mut conn = crate::db::open_in_memory(512).expect("open in-memory db");
        crate::db::migrate(&mut conn).expect("migrate");
        conn
    }

    /// #1295: the save lookup's statements read through the fold indexes —
    /// an index search, never a scan of `files` — for both probe columns
    /// and both key counts a probe binds (a target with an extension, one
    /// without).
    #[test]
    fn the_save_lookup_searches_the_fold_indexes() {
        let conn = migrated_db();
        for (column, index) in [
            (CandidateColumn::Path, "idx_files_path_fold"),
            (CandidateColumn::Name, "idx_files_name_fold"),
        ] {
            for keys in [1, 5] {
                let plan: Vec<String> = conn
                    .prepare(&format!(
                        "EXPLAIN QUERY PLAN {}",
                        candidate_rows_sql(column, keys)
                    ))
                    .unwrap()
                    .query_map(
                        rusqlite::params_from_iter((0..keys).map(|n| format!("key{n}"))),
                        |row| row.get::<_, String>(3),
                    )
                    .unwrap()
                    .map(|step| step.unwrap())
                    .collect();
                assert!(
                    plan.iter().any(|step| step.contains(index)),
                    "{column:?} with {keys} keys must use {index}: {plan:?}"
                );
                assert!(
                    !plan.iter().any(|step| step.starts_with("SCAN files")),
                    "{column:?} with {keys} keys must not scan files: {plan:?}"
                );
            }
        }
    }

    /// #1295, #1429: the whole-table snapshot that scan, rename and the
    /// dangling-link pass resolve over reads `files` in path order,
    /// whatever order the rows were written in — the order the save lookup
    /// gives a path target's rows, so the two break a tie between case twins
    /// alike — by its own `ORDER BY`, served by the covering index on
    /// `path` without a sort.
    #[test]
    fn the_whole_table_snapshot_reads_in_path_order() {
        let conn = migrated_db();
        for path in ["b.md", "a.md", "B.md", "notes/a.md", "A.md"] {
            conn.execute(
                "INSERT INTO files
                    (path, name, extension, size_bytes, mtime_ms, ctime_ms, birthtime_ms,
                     content_hash, parser_version, indexed_at_ms, is_markdown, body_text)
                 VALUES (?1, ?1, 'md', 0, 0, 0, 0, '', 1, 1, 1, '')",
                [path],
            )
            .unwrap();
        }
        assert_eq!(
            indexed_paths_in_path_order(&conn).unwrap(),
            ["A.md", "B.md", "a.md", "b.md", "notes/a.md"]
        );
        let plan: Vec<String> = conn
            .prepare(&format!("EXPLAIN QUERY PLAN {INDEXED_PATHS_SQL}"))
            .unwrap()
            .query_map([], |row| row.get::<_, String>(3))
            .unwrap()
            .map(|step| step.unwrap())
            .collect();
        assert!(
            plan.iter().any(|step| step.contains("COVERING INDEX")),
            "the snapshot must read the covering index on path: {plan:?}"
        );
        assert!(
            !plan.iter().any(|step| step.contains("TEMP B-TREE")),
            "the snapshot must not sort: {plan:?}"
        );
    }

    /// CB-32 (#1782): one note's link rows as an index writes them, and
    /// as the panels read them back.
    struct ReadBack {
        /// `links.snippet` as stored: `snippet_around`'s cut, untouched.
        stored: Vec<String>,
        /// The backlink rows of `Target.md` and `Λογος.md`.
        backlinks: Vec<String>,
        /// The note's outgoing rows, in document order.
        outgoing: Vec<String>,
    }

    fn snippets_read_back(source: &str) -> ReadBack {
        let mut conn = migrated_db();
        let paths = ["Source.md", "Target.md", "Λογος.md"];
        for path in paths {
            conn.execute(
                "INSERT INTO files
                    (path, name, extension, size_bytes, mtime_ms, ctime_ms, birthtime_ms,
                     content_hash, parser_version, indexed_at_ms, is_markdown, body_text)
                 VALUES (?1, ?1, 'md', 0, 0, 0, 0, '', 1, 1, 1, '')",
                [path],
            )
            .unwrap();
        }
        let tx = conn.transaction().unwrap();
        let source_id: i64 = tx
            .query_row("SELECT id FROM files WHERE path = 'Source.md'", [], |row| {
                row.get(0)
            })
            .unwrap();
        let snapshot = InMemoryVaultIndex::new(paths.iter().map(|path| path.to_string()).collect());
        replace_links_for_file(&tx, source_id, "Source.md", source, &snapshot).unwrap();
        tx.commit().unwrap();
        let stored = conn
            .prepare("SELECT snippet FROM links ORDER BY ordinal")
            .unwrap()
            .query_map([], |row| row.get::<_, String>(0))
            .unwrap()
            .map(|row| row.unwrap())
            .collect();
        let mut backlinks = Vec::new();
        for target in ["Target.md", "Λογος.md"] {
            let page = backlinks_for(&conn, target, Paging::first(100)).unwrap();
            backlinks.extend(page.items.into_iter().map(|row| row.snippet));
        }
        let outgoing = outgoing_links_for(&conn, "Source.md")
            .unwrap()
            .into_iter()
            .map(|row| row.snippet)
            .collect();
        ReadBack {
            stored,
            backlinks,
            outgoing,
        }
    }

    /// Step 0's paragraph (#1782): more than sixty bytes of words on each
    /// side of the link, so `snippet_around` cuts inside "epsilon" on the
    /// left and inside "lambda" on the right.
    const WORD_RUN: &str =
        "alpha beta gamma delta epsilon zeta eta theta iota kappa lambda mu nu xi omicron pi rho";

    fn cut_paragraph(link: &str) -> String {
        format!("{WORD_RUN} {link} {WORD_RUN}")
    }

    /// What a reader is shown for [`cut_paragraph`]: whole words on each
    /// side, and "…" joined to the word on each side that was cut.
    fn cut_paragraph_shown(link: &str) -> String {
        format!(
            "…zeta eta theta iota kappa lambda mu nu xi omicron pi rho {link} \
             alpha beta gamma delta epsilon zeta eta theta iota kappa…"
        )
    }

    /// Words of filler `len` bytes long, starting and ending on a space.
    fn filler(len: usize) -> String {
        let mut text = String::from(" ");
        while text.len() + "word ".len() <= len {
            text.push_str("word ");
        }
        while text.len() < len {
            text.push(' ');
        }
        text
    }

    /// `shown` is "…" where cut, then a run of `source` that starts and
    /// ends on a whole word (UAX #29) and on a grapheme boundary, with no
    /// half of a flag in it; it holds the link whole.
    fn assert_whole_words(source: &str, shown: &str, link: &str) {
        use unicode_segmentation::UnicodeSegmentation;
        let body = shown
            .strip_prefix('…')
            .and_then(|rest| rest.strip_suffix('…'))
            .unwrap_or_else(|| panic!("both cut sides carry a mark: {shown:?}"));
        assert!(
            !body.starts_with('…') && !body.ends_with('…'),
            "one mark a side: {shown:?}"
        );
        assert!(body.contains(link), "the link stays whole: {shown:?}");
        assert_eq!(
            source.matches(body).count(),
            1,
            "the text between the marks is the note's own: {shown:?}"
        );
        let start = source.find(body).unwrap();
        let end = start + body.len();
        let graphemes: Vec<usize> = source
            .grapheme_indices(true)
            .map(|(at, _)| at)
            .chain([source.len()])
            .collect();
        let words: Vec<usize> = source
            .split_word_bound_indices()
            .map(|(at, _)| at)
            .chain([source.len()])
            .collect();
        for (side, at) in [("start", start), ("end", end)] {
            assert!(
                graphemes.contains(&at),
                "the {side} is a grapheme boundary of the note: {shown:?}"
            );
            assert!(
                words.contains(&at),
                "the {side} is a word boundary of the note: {shown:?}"
            );
        }
        let regional = body
            .chars()
            .filter(|c| ('\u{1F1E6}'..='\u{1F1FF}').contains(c))
            .count();
        assert_eq!(regional % 2, 0, "no half of a flag remains: {shown:?}");
    }

    #[test]
    fn a_snippet_starts_and_ends_on_a_word_with_a_mark_where_cut() {
        let source = cut_paragraph("[[Λογος]]");
        let read = snippets_read_back(&source);
        let shown = cut_paragraph_shown("[[Λογος]]");
        assert_eq!(read.backlinks, [shown.as_str()], "the backlink row");
        assert_eq!(read.outgoing, [shown.as_str()], "the outgoing row");
        assert_whole_words(&source, &shown, "[[Λογος]]");
    }

    /// Han ideographs are each a word to UAX #29, with no space or
    /// punctuation between them, so a cut side starts and ends between two
    /// of them: the context is kept, not dropped down to the link.
    #[test]
    fn a_snippet_in_a_script_without_spaces_keeps_its_context() {
        let source = "我们今天在图书馆里读了很多关于历史和文化的书籍然后回家 [[Λογος]] \
                      之后我们一起吃晚饭并且讨论了明天的计划和安排还有很多事情";
        let read = snippets_read_back(source);
        let shown = "…里读了很多关于历史和文化的书籍然后回家 [[Λογος]] \
                     之后我们一起吃晚饭并且讨论了明天的计划…";
        assert_eq!(read.backlinks, [shown], "the backlink row in Chinese");
        assert_eq!(read.outgoing, [shown], "the outgoing row in Chinese");
        assert_whole_words(source, shown, "[[Λογος]]");
    }

    #[test]
    fn an_autolink_snippet_is_trimmed_too() {
        for link in ["<https://example.com/a>", "<a@b.co>"] {
            let read = snippets_read_back(&cut_paragraph(link));
            assert_eq!(
                read.outgoing,
                [cut_paragraph_shown(link)],
                "the outgoing row of {link}"
            );
        }
    }

    /// A guard: a side the note itself ends on was never cut, so it takes
    /// no mark, and a whole short note comes back whole.
    #[test]
    fn a_snippet_at_the_start_or_end_of_a_note_has_no_mark_on_that_side() {
        let source = format!("[[Target]] opens it, {WORD_RUN}, and it closes on [[Target]]");
        let read = snippets_read_back(&source);
        let [first, last] = read.outgoing.as_slice() else {
            panic!("two outgoing rows: {:?}", read.outgoing);
        };
        assert!(first.starts_with("[[Target]] opens it,"), "{first:?}");
        assert!(last.ends_with("it closes on [[Target]]"), "{last:?}");
        // The notes the two mutation goldens hold, and step 0's `C.md`
        // shape: whole, so unchanged.
        for note in [
            "See [[a]]. ",
            "Link: [[renamed2]]. ",
            "Lead. [[Target]] tail.",
        ] {
            assert_eq!(snippets_read_back(note).outgoing, [note], "{note:?}");
        }
    }

    #[test]
    fn a_snippet_never_splits_a_grapheme() {
        let link = "[[Target]]";
        let family = "\u{1F468}\u{200D}\u{1F469}\u{200D}\u{1F467}";
        let flags = "\u{1F1EC}\u{1F1F7}\u{1F1EB}\u{1F1F7}";
        // Each note puts `snippet_around`'s left cut, sixty bytes before the
        // link, and its right cut, sixty bytes after it, inside a sequence.
        let cases = [
            (
                "inside e + U+0301, in a word on each side",
                format!(
                    "Zut. e\u{301}toile{}{link}{}cafe\u{301} au lait.",
                    filler(60 + 1 - "e\u{301}toile".len()),
                    filler(60 - "cafe".len()),
                ),
                "\u{301}toile",
                "cafe",
            ),
            (
                "inside a ZWJ family",
                format!(
                    "Zut {family}{}{link}{}{family} fin.",
                    filler(60 + 4 - family.len()),
                    filler(60 - "\u{1F468}\u{200D}".len()),
                ),
                "\u{200D}\u{1F469}",
                "\u{1F468}\u{200D}",
            ),
            (
                "inside a flag pair",
                format!(
                    "Zut {flags}{}{link}{}{flags} fin.",
                    filler(60 + 4 - flags.len()),
                    filler(60 - "\u{1F1EC}\u{1F1F7}\u{1F1EB}".len()),
                ),
                "\u{1F1F7}\u{1F1EB}\u{1F1F7}",
                "\u{1F1EC}\u{1F1F7}\u{1F1EB}",
            ),
        ];
        for (case, source, stored_starts, stored_ends) in cases {
            let read = snippets_read_back(&source);
            let [stored] = read.stored.as_slice() else {
                panic!("{case}: one row: {:?}", read.stored);
            };
            assert!(
                stored.starts_with(stored_starts) && stored.ends_with(stored_ends),
                "{case}: the stored cut falls inside the sequence: {stored:?}"
            );
            for shown in read.backlinks.iter().chain(&read.outgoing) {
                assert_whole_words(&source, shown, link);
            }
        }
    }

    #[test]
    fn a_bracket_beside_a_link_never_lets_the_trim_into_it() {
        // A wikilink's second `[` is a false place one byte in whenever a
        // `)`, `]` or `>` follows the link; with no word to start on in the
        // left context, the edge falls back to the guard, which must be the
        // link's first byte, not the false place (CB-32's red team).
        let cases = [
            (
                format!(
                    "Checksum sha256:{} ([[Checksums]]) and the rest of it.",
                    "ab12".repeat(16)
                ),
                "[[Checksums]]",
            ),
            (
                format!("{} ([[Target]]) tail.", "a1".repeat(60)),
                "[[Target]]",
            ),
            (
                format!("{} ![[diagram.png]]) end", "=".repeat(59)),
                "![[diagram.png]]",
            ),
            (
                format!("{} <[[ab]]> {}", "-".repeat(58), "-".repeat(58)),
                "[[ab]]",
            ),
        ];
        for (source, link) in cases {
            let read = snippets_read_back(&source);
            for shown in read.backlinks.iter().chain(&read.outgoing) {
                assert!(shown.contains(link), "{link} stays whole: {shown:?}");
            }
        }
    }

    #[test]
    fn a_cut_on_a_combining_mark_never_starts_on_the_rest_of_its_word() {
        // A cut that lands on an alphabetic combining mark (an Indic vowel
        // sign, an Arabic haraka, a Hebrew point) stores the mark, then the
        // rest of the broken word; neither is a whole word, so the row
        // starts on the next one (the CB-32 merge judge's minor 1).
        for (word, mark) in [("किताब", "\u{93F}"), ("كَتَبَ", "\u{64E}"), ("סֵפֶר", "\u{5B5}")]
        {
            let mark_at = 2 + word.find(mark).unwrap();
            let run = mark_at + 56 - word.len();
            let source = format!("x {word} {} [[Target]] tail.", "y".repeat(run));
            assert_eq!(
                source.find("[[Target]]").unwrap() - 60,
                mark_at,
                "the fixture puts the cut on the mark of {word}"
            );
            let read = snippets_read_back(&source);
            for shown in read.backlinks.iter().chain(&read.outgoing) {
                assert!(
                    shown.starts_with("…yyy") && shown.ends_with("[[Target]] tail."),
                    "{word}: the row starts on a whole word: {shown:?}"
                );
            }
        }
    }

    #[test]
    fn a_cluster_that_joins_the_link_is_kept_whole() {
        use unicode_segmentation::UnicodeSegmentation;
        // A combining mark right after the link joins its last `]`, and a
        // prepended mark right before it joins its first `[`: the trim
        // keeps the whole cluster, never half of it (Codex round 2).
        let cases = [
            format!("[[Target]]\u{301}{}", "a".repeat(100)),
            format!("{} \u{600}[[Target]] tail.", "a".repeat(100)),
        ];
        for source in cases {
            let read = snippets_read_back(&source);
            for shown in read.backlinks.iter().chain(&read.outgoing) {
                let body = shown.trim_start_matches('…').trim_end_matches('…');
                let at = source.find(body).unwrap_or_else(|| panic!("{shown:?}"));
                for edge in [at, at + body.len()] {
                    assert!(
                        edge == source.len()
                            || source.grapheme_indices(true).any(|(i, _)| i == edge),
                        "the edge at {edge} splits a cluster: {shown:?}"
                    );
                }
            }
        }
    }

    #[test]
    fn a_bracket_beside_a_link_never_hides_a_cut() {
        // The same false place, one byte past the link's start, must not
        // read as "nothing was cut": with the link at bytes 61 to 63 the
        // stored text starts inside "Reading", and the shown text starts
        // on a whole word after a mark (Codex round 1).
        for pad in 0..3 {
            let source = format!(
                "Reading {}{}see ([[Target]]) tail.",
                " ".repeat(pad),
                "words ".repeat(8)
            );
            let link_at = source.find("[[Target]]").unwrap();
            assert_eq!(link_at, 61 + pad, "the fixture puts the link at {link_at}");
            let read = snippets_read_back(&source);
            for shown in read.backlinks.iter().chain(&read.outgoing) {
                assert!(
                    shown.starts_with("…words "),
                    "the cut is marked and starts on a word: {shown:?}"
                );
                assert!(shown.contains("([[Target]]) tail."), "{shown:?}");
            }
        }
    }

    #[test]
    fn a_trimmed_side_never_starts_or_ends_inside_a_neighbouring_links_markup() {
        // The word rule alone put the left edge on "basic" inside
        // "![[basic]]", so a reader heard "basic right bracket right
        // bracket", and the right edge after "note" inside a cut
        // "[[note-na", or after "other" inside a whole "[[other]]". A side
        // whose edge falls inside a neighbouring link moves to that link's
        // edge when the link is whole, and past it when the cut went
        // through it; link names and aliases may hold spaces (#1955
        // comment 7065704776, and 46-06's red team and Codex round 1).
        let left = "My [[basic]] ![[basic]] word word word word word word word word an \
                    [[Target]] tail.";
        let left_spaced = "Go [[Meeting Notes 2024]] word word word word word word word word a \
                           [[Target]] tail.";
        let left_markdown = "Go [the page](https://ex.com/a) word word word word word word and \
                             [[Target]] tail.";
        for (source, cut_at) in [
            (left, "My [[ba"),
            (left_spaced, "Go [[Mee"),
            (left_markdown, "Go [th"),
        ] {
            assert_eq!(
                source.find("[[Target]]").unwrap() - 60,
                cut_at.len(),
                "{source:?}"
            );
        }
        let words = |n: usize| vec!["word"; n].join(" ");
        let cases = [
            (
                left.to_string(),
                "…![[basic]] word word word word word word word word an [[Target]] tail."
                    .to_string(),
            ),
            (
                left_spaced.to_string(),
                format!("…{} a [[Target]] tail.", words(8)),
            ),
            (
                left_markdown.to_string(),
                format!("…{} and [[Target]] tail.", words(6)),
            ),
            (
                format!("Lead. [[Target]] {} [[note-name]] end.", words(10)),
                format!("Lead. [[Target]] {}…", words(10)),
            ),
            (
                format!("Lead. [[Target]] word [[other]] {}", "-".repeat(60)),
                "Lead. [[Target]] word [[other]]…".to_string(),
            ),
            (
                format!("Lead. [[Target]] {} [[Meeting Notes 2024]] end.", words(9)),
                format!("Lead. [[Target]] {}…", words(9)),
            ),
            (
                format!(
                    "Lead. [[Target]] {} [[Other|the alias text]] end.",
                    words(8)
                ),
                format!("Lead. [[Target]] {}…", words(8)),
            ),
        ];
        for (source, shown) in cases {
            let read = snippets_read_back(&source);
            assert_eq!(
                read.backlinks,
                [shown.as_str()],
                "the backlink row of {source:?}"
            );
        }
    }

    /// The edges of 46-06's red team and Codex round 2: a Markdown label
    /// or image cut before its `](`, a destination with parentheses in
    /// it, brackets inside a wikilink, a whole link that ends where the
    /// stored text ends (a mark after it may have been cut, so the side
    /// ends before it rather than inside it), and an index expression that
    /// is not a link tail.
    #[test]
    fn a_trimmed_side_knows_where_each_kind_of_link_ends() {
        let words = |n: usize| vec!["word"; n].join(" ");
        let dashes = "-".repeat(60);
        let index_prose = "The value of arr[idx[0]] is word word word word word word word an \
                           [[Target]] tail.";
        assert_eq!(index_prose.find("[[Target]]").unwrap() - 60, "The va".len());
        let cases = [
            (
                format!(
                    "Lead. [[Target]] {} [the page](https://ex.com/a) end.",
                    words(10)
                ),
                format!("Lead. [[Target]] {}…", words(10)),
            ),
            (
                format!("Lead. [[Target]] {} ![the page](img.png) end.", words(9)),
                format!("Lead. [[Target]] {}…", words(9)),
            ),
            (
                format!("Lead. [[Target]] word [Foo](https://en.wiki/Foo_(bar)) {dashes}"),
                "Lead. [[Target]] word [Foo](https://en.wiki/Foo_(bar))…".to_string(),
            ),
            (
                format!("Lead. [[Target]] word [[a [b] cee]] {dashes}"),
                "Lead. [[Target]] word [[a [b] cee]]…".to_string(),
            ),
            (
                format!("Lead. [[Target]] {} [[other]] tail", words(10)),
                format!("Lead. [[Target]] {}…", words(10)),
            ),
            (
                format!("Go [[a [b] cee]] {}a [[Target]] tail.", "word ".repeat(9)),
                format!("…{}a [[Target]] tail.", "word ".repeat(9)),
            ),
            (
                format!("Lead. [[Target]] word [an [inner] label](https://example.com) {dashes}"),
                "Lead. [[Target]] word [an [inner] label](https://example.com)…".to_string(),
            ),
            (
                format!("Lead. [[Target]] word [Foo](Other \"a ) title\") {dashes}"),
                "Lead. [[Target]] word [Foo](Other \"a ) title\")…".to_string(),
            ),
            (
                "Lead. [[Target]] Type `[` to open an optional argument and then continue typing text."
                    .to_string(),
                "Lead. [[Target]] Type `[` to open an optional argument and then continue…"
                    .to_string(),
            ),
            (
                "Write `]]` to close a link, then word word word word word word [[Target]] tail."
                    .to_string(),
                "…to close a link, then word word word word word word [[Target]] tail.".to_string(),
            ),
            (
                index_prose.to_string(),
                "…of arr[idx[0]] is word word word word word word word an [[Target]] tail."
                    .to_string(),
            ),
        ];
        for (source, shown) in cases {
            let read = snippets_read_back(&source);
            assert_eq!(
                read.backlinks,
                [shown.as_str()],
                "the backlink row of {source:?}"
            );
        }
    }

    /// A bracket that is not a link (an annotation, an index, a footnote)
    /// keeps the word rule: scripts without spaces keep their context.
    #[test]
    fn a_bracket_that_is_not_a_link_keeps_the_word_rule() {
        let cases = [
            (
                "我们今天在图书馆里读了很多关于[历史]和文化的书籍然后回家 [[Target]] tail.",
                "…读了很多关于[历史]和文化的书籍然后回家 [[Target]] tail.",
            ),
            (
                "Lead [[Target]] 之后我们一起吃晚饭并且[讨论]了明天的计划和安排还有很多事情",
                "Lead [[Target]] 之后我们一起吃晚饭并且[讨论]了明天的计…",
            ),
        ];
        for (source, shown) in cases {
            let read = snippets_read_back(source);
            assert_eq!(read.backlinks, [shown], "the backlink row of {source:?}");
        }
    }

    #[test]
    fn a_cluster_longer_than_the_ceiling_still_shows_some_of_the_row() {
        // One grapheme cluster longer than the 4 KB ceiling, at the start
        // of what is shown: the floor to a grapheme boundary was 0, and the
        // row read as an empty "…" (#1955 comment 7065704776). It now
        // breaks the cluster at a char boundary under the ceiling.
        let link = format!("[{}](Target)", "\u{301}".repeat(3000));
        let snippet = format!("{link} tail.");
        let shown = present_snippet(snippet, 0, link.len() as u32);
        let body = shown
            .strip_suffix('…')
            .expect("the ceiling marks the right side");
        assert!(
            body.starts_with("[\u{301}"),
            "the row keeps its start: {shown:?}"
        );
        assert!(body.len() <= MAX_LINK_SNIPPET_BYTES, "{}", body.len());
        assert!(body.len() > MAX_LINK_SNIPPET_BYTES - 8, "{}", body.len());
    }

    #[test]
    fn an_unbroken_word_beside_a_link_keeps_the_link_whole() {
        use unicode_segmentation::UnicodeSegmentation;
        // No UAX #29 word break in either run (a URL would not do: it
        // breaks at `:`, `/`, `?` and `=`); the second puts the cut between
        // an `e` and its combining accent.
        let runs = [
            "a1".repeat(60),
            format!("{}e\u{301}{}", "a1".repeat(30), "b2".repeat(29)),
        ];
        for run in runs {
            let source = format!("{run}[[Target]] tail.");
            let read = snippets_read_back(&source);
            for shown in read.backlinks.iter().chain(&read.outgoing) {
                let body = shown
                    .strip_prefix('…')
                    .unwrap_or_else(|| panic!("the cut side carries a mark: {shown:?}"));
                assert!(
                    body.ends_with("[[Target]] tail.") && source.ends_with(body),
                    "the link stays whole: {shown:?}"
                );
                let start = source.len() - body.len();
                assert!(
                    source.grapheme_indices(true).any(|(at, _)| at == start),
                    "the edge is a grapheme boundary of the note: {shown:?}"
                );
            }
        }
    }
}
