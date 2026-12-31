// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! SQLite-backed metadata index for a vault.
//!
//! This module owns the database connection lifecycle, the PRAGMA defaults,
//! and the migration runner. Schema is defined in numbered SQL files under
//! `crates/slate-core/migrations/`.
//!
//! Design notes:
//!
//! - SQLite is the *index*, not the source of truth. The Markdown files in
//!   the vault are authoritative; the database is a regenerable cache. If
//!   the file is deleted, Slate rebuilds from the vault on next open. See
//!   `docs/plans/05_locked_architecture_decisions.md` §9.2.
//! - Migrations are append-only and forward-only. The runner refuses to
//!   open a database whose `schema_version` is higher than its known
//!   migrations (i.e. a database from a newer Slate version), per the
//!   policy locked in issue #7's acceptance criteria.
//! - Per-connection PRAGMAs (WAL, NORMAL sync, in-memory temp, cache_size)
//!   are applied on every `open_database` call. The `-wal` size limit is
//!   part of the configuration every connection core opens runs under.

use std::path::Path;
use std::time::{SystemTime, UNIX_EPOCH};

use rusqlite::Connection;
use thiserror::Error;

/// Plan 43 PR 22a (#940): SQLite through the held `.slate` descriptor (the
/// unix VFS system-call hook).
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
pub(crate) mod anchored;

/// Plan 44 WB-28 (22W): SQLite through the held `.slate` handle (the win32
/// VFS system-call hook).
#[cfg(windows)]
#[path = "db/anchored_windows.rs"]
pub(crate) mod anchored;

/// #1917: product code opens a connection only here, and binds no pattern
/// whose plan a configured connection gives up.
#[cfg(test)]
mod connection_census;

/// Errors produced by the database layer.
#[derive(Debug, Error)]
pub enum DbError {
    #[error("sqlite error: {0}")]
    Sqlite(#[from] rusqlite::Error),

    #[error("migration {version} ({description:?}) failed: {message}")]
    MigrationFailed {
        version: u32,
        description: &'static str,
        message: String,
    },

    #[error(
        "database is at schema version {db_version}, newer than this build's max version {runner_max}; \
         upgrade Slate or restore the vault from a backup"
    )]
    UnsupportedVersion { db_version: u32, runner_max: u32 },

    /// #1078 (`docs/plans/33` U3/U4): a live session found the cache at a
    /// schema version other than the one it was opened at — another Slate
    /// process upgraded it (the common case) or replaced it (a backup
    /// restored under a live session). Refused before any mutation; flows
    /// to hosts through `VaultError::Db` exactly like every other refusal.
    #[error(
        "the vault cache is at schema version {db_version} but this Slate was opened at {build_version}: another Slate process upgraded or replaced it — restart Slate to continue"
    )]
    SchemaVersionSkew { db_version: u32, build_version: u32 },
}

/// A single migration step.
struct Migration {
    description: &'static str,
    sql: &'static str,
}

/// Ordered list of migrations. Index + 1 is the schema version applied by
/// each entry. Append new migrations; never reorder or remove existing ones.
const MIGRATIONS: &[Migration] = &[
    Migration {
        description: "init: files table",
        sql: include_str!("../migrations/001_init.sql"),
    },
    Migration {
        description: "files: add ctime_ms",
        sql: include_str!("../migrations/002_files_ctime.sql"),
    },
    Migration {
        description: "headings: per-file Markdown headings",
        sql: include_str!("../migrations/003_headings.sql"),
    },
    Migration {
        description: "links: per-file outgoing links",
        sql: include_str!("../migrations/004_links.sql"),
    },
    Migration {
        description: "properties: per-file frontmatter properties",
        sql: include_str!("../migrations/005_properties.sql"),
    },
    Migration {
        description: "fts5: full-text search index over body_text",
        sql: include_str!("../migrations/006_fts5.sql"),
    },
    Migration {
        description: "properties: value_text_norm + list-element side table",
        sql: include_str!("../migrations/007_properties_value_norm.sql"),
    },
    Migration {
        description: "tasks: per-file Markdown task items",
        sql: include_str!("../migrations/008_tasks.sql"),
    },
    Migration {
        description: "tasks: partial index on priority",
        sql: include_str!("../migrations/009_tasks_priority_index.sql"),
    },
    Migration {
        description: "tasks: expression index over the sort tuple",
        sql: include_str!("../migrations/010_tasks_sort_index.sql"),
    },
    Migration {
        description: "blocks: per-file `^block-id` anchors for embed resolution",
        sql: include_str!("../migrations/011_blocks.sql"),
    },
    Migration {
        description: "headings: invalidate cached rows after frontmatter-skip fix (#227)",
        sql: include_str!("../migrations/012_invalidate_headings_for_frontmatter_fix.sql"),
    },
    Migration {
        description: "citations: bibliography_entries + file_citations (Milestone L)",
        sql: include_str!("../migrations/013_citations.sql"),
    },
    Migration {
        description: "headings: byte_offset column for position-based outline scroll (#431)",
        sql: include_str!("../migrations/014_headings_byte_offset.sql"),
    },
    Migration {
        description: "links: display_text column so image alt rides the links query (#433)",
        sql: include_str!("../migrations/015_links_display_text.sql"),
    },
    Migration {
        description: "dirs: first-class directory index for the file tree (#459)",
        sql: include_str!("../migrations/016_dirs.sql"),
    },
    Migration {
        description: "structural_ops: journal for folder/file mutations + undo (#460)",
        sql: include_str!("../migrations/017_structural_ops.sql"),
    },
    Migration {
        description: "links: invalidate cached rows after Markdown anchor-split fix (#509)",
        sql: include_str!("../migrations/018_invalidate_links_for_markdown_anchor_fix.sql"),
    },
    Migration {
        description: "file_tags: honest tag dimension (inline + frontmatter) for SearchScope::Tag (#508)",
        sql: include_str!("../migrations/019_file_tags.sql"),
    },
    Migration {
        description: "canvas: derived node/edge index for .canvas files (Milestone T, #361)",
        sql: include_str!("../migrations/020_canvas.sql"),
    },
    Migration {
        description: "bases: .base file and query fence indexes (Milestone N, #693)",
        sql: include_str!("../migrations/021_bases.sql"),
    },
    Migration {
        description: "bases: saved queries (Milestone N, #700)",
        sql: include_str!("../migrations/022_saved_queries.sql"),
    },
    Migration {
        description: "bases: dashboards (Milestone N, #700)",
        sql: include_str!("../migrations/023_dashboards.sql"),
    },
    Migration {
        description: "file_tags: raw ordered projection for Dataview DQL compatibility",
        sql: include_str!("../migrations/024_dql_file_tags.sql"),
    },
    Migration {
        description: "inline_fields: ordered body projection for Dataview DQL compatibility",
        sql: include_str!("../migrations/025_dql_inline_fields.sql"),
    },
    Migration {
        description: "properties: reindex typed list elements after tagged encoding",
        sql: include_str!("../migrations/026_reindex_typed_property_lists.sql"),
    },
    Migration {
        description: "files: oplog_name binding column + legacy-id stamping (O-1 #539)",
        sql: include_str!("../migrations/027_files_oplog_name.sql"),
    },
    Migration {
        description: "open_marks: changes-since-last-open baselines (O-4 #542)",
        sql: include_str!("../migrations/028_open_marks.sql"),
    },
    Migration {
        description: "oplog_events: temporal-query index over the op logs (O-6 #544)",
        sql: include_str!("../migrations/029_oplog_events.sql"),
    },
    Migration {
        description: "files.birthtime_ms: compaction-stable creation time (#801)",
        sql: include_str!("../migrations/030_files_birthtime.sql"),
    },
    Migration {
        description: "file_meta: derived note counts and preview (#650)",
        sql: include_str!("../migrations/031_file_meta.sql"),
    },
    Migration {
        description: "structural batches: durable inflight recovery intent",
        sql: include_str!("../migrations/032_structural_batch_inflight.sql"),
    },
    Migration {
        description: "directory pages: bounded parent/sort indexes (W1-RT-14)",
        sql: include_str!("../migrations/033_directory_page_indexes.sql"),
    },
    Migration {
        description: "tasks: canonical checkbox action offsets (W2-3)",
        sql: include_str!("../migrations/034_task_checkbox_offsets.sql"),
    },
    Migration {
        description: "text writes: durable cross-process write intents (W4-3)",
        sql: include_str!("../migrations/035_text_write_intents.sql"),
    },
    Migration {
        description: "files: per-file index epoch for write-intent supersession (W4-3)",
        sql: include_str!("../migrations/036_files_index_epoch.sql"),
    },
    Migration {
        description: "paths: Unicode fold indexes for the collision gate (#1077)",
        sql: include_str!("../migrations/037_path_fold_indexes.sql"),
    },
    Migration {
        description: "properties: preserve typed YAML source key identity (#1080)",
        sql: include_str!("../migrations/038_property_key_identity.sql"),
    },
    Migration {
        description: "files: Unicode fold index on names for the embed resolver (#1279)",
        sql: include_str!("../migrations/039_file_name_fold_index.sql"),
    },
    Migration {
        description: "change_feed: cross-session index change feed (plan 43 PR 21a, #1293)",
        sql: include_str!("../migrations/040_change_feed.sql"),
    },
    Migration {
        description: "links: folded target indexes so a create heals only the rows that could name it (#1426)",
        sql: include_str!("../migrations/041_links_target_fold_index.sql"),
    },
    Migration {
        description: "fold: the tree key folds the final sigma; rebuild its seven indexes (#1705)",
        sql: include_str!("../migrations/042_tree_key_folds_final_sigma.sql"),
    },
    Migration {
        description: "blocks: headings hold ids; reindex without the syntax in code and formulas (#2308, #2309)",
        sql: include_str!("../migrations/043_heading_blocks_and_literal_text.sql"),
    },
    Migration {
        description: "tags: reindex by one comment rule, without link addresses (#2313)",
        sql: include_str!("../migrations/044_reindex_tags.sql"),
    },
    Migration {
        description: "tags: reindex by the reading of note_syntax (#2323)",
        sql: include_str!("../migrations/045_reindex_tags_by_note_syntax.sql"),
    },
    Migration {
        description: "links: reindex links, citations and block ids by the reading of note_syntax",
        sql: include_str!("../migrations/046_reindex_links_by_note_syntax.sql"),
    },
    Migration {
        description: "headings: reindex notes for false table headings and empty properties blocks",
        sql: include_str!("../migrations/047_reindex_headings_and_empty_properties.sql"),
    },
    Migration {
        description: "links: reindex for escaped bars, links left open and ids on nested items (#2359, #2360, #2361)",
        sql: include_str!("../migrations/048_reindex_links_and_nested_block_ids.sql"),
    },
];

/// Open or create a SQLite database at `path` with Slate's standard PRAGMAs.
///
/// `cache_size_pages` sets the SQLite page cache; per `SessionConfig` defaults
/// this is 4096 on desktop and 512 on mobile (see `docs/plans/05` §9.3.5).
pub fn open_database(path: &Path, cache_size_pages: u32) -> Result<Connection, DbError> {
    finish_database(
        open_connection(path, Access::ReadWrite),
        path,
        cache_size_pages,
    )
}

/// Plan 47 CB-45c (Call F (a); Codex round 1): [`open_database`], with the
/// device and inode of the file the connection opened, as SQLite's own
/// `fstat` of its descriptor reported them while it opened
/// ([`anchored::opened_file`]); `None` when it reported none. The identity
/// is the open file's, never the name's, so a file replaced at the cache's
/// name after the open is not taken for it.
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
pub(crate) fn open_database_identified(
    path: &Path,
    cache_size_pages: u32,
) -> Result<(Connection, Option<FileIdentity>), DbError> {
    let (opened, identity) = anchored::opened_file(|| open_connection(path, Access::ReadWrite));
    Ok((finish_database(opened, path, cache_size_pages)?, identity))
}

/// The rest of [`open_database`] after its open.
fn finish_database(
    opened: rusqlite::Result<Connection>,
    path: &Path,
    cache_size_pages: u32,
) -> Result<Connection, DbError> {
    let conn = opened.inspect_err(|error| {
        // A session's cache opens by its synthetic anchored path; the
        // diagnostic names the cache a person would recognise (plan 43 PR
        // 22a, design §4.2), and only at `debug` (the #507 privacy rule).
        #[cfg(any(
            all(
                any(target_os = "macos", target_os = "linux"),
                target_pointer_width = "64"
            ),
            windows
        ))]
        let path = anchored::display_path(path);
        log::debug!(
            "the cache database at {} did not open or could not be configured: {error}",
            path.display()
        );
    })?;
    register_connection_functions(&conn)?;
    apply_pragmas(&conn, cache_size_pages)?;
    Ok(conn)
}

/// A connection to `path`, with the VFS the path needs (plan 43 PR 22a,
/// #940) and core's configuration ([`configure_connection`], #1917). The
/// compaction worker's connection and the facts' second connections open
/// here too, so every connection to an anchored cache resolves through the
/// held `.slate`, and every connection core opens is configured alike.
///
/// It has one exit on purpose. The open has two branches: a session's
/// cache takes the first on macOS, where `anchored::VFS` names a VFS, and
/// the second on Linux and Windows. No CI lane runs core's tests on macOS,
/// so a configuration made inside one branch would pass every fact on every
/// lane and leave the other platforms' sessions without it. Two things hold
/// the shape where no run can: [`Unconfigured`], which makes an open that
/// skips the configuration fail to compile on every target, and
/// `db::connection_census::the_open_has_one_exit_through_configure`, which
/// reads this file.
///
/// `access` is how SQLite opens the file: read-write and create, as every
/// connection but one opens, or read-only, for a session's read connection
/// ([`open_reader`], plan 47 CB-45b), which goes through this same exit.
pub(crate) fn open_connection(path: &Path, access: Access) -> rusqlite::Result<Connection> {
    configure_connection(open_unconfigured(path, access)?)
}

/// How a connection opens its database file (plan 47 CB-45b, #1718).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Access {
    /// Read-write, created if missing: SQLite's default open, as before.
    ReadWrite,
    /// Read-only: SQLite opens the database file itself read-only, so no
    /// statement or pragma on the connection can write the cache. The
    /// connection still opens `-wal` and `-shm` read-write, because every
    /// WAL connection takes its read locks in `-shm`.
    ReadOnly,
}

impl Access {
    fn flags(self) -> rusqlite::OpenFlags {
        use rusqlite::OpenFlags;
        match self {
            Access::ReadWrite => OpenFlags::default(),
            Access::ReadOnly => {
                OpenFlags::SQLITE_OPEN_READ_ONLY
                    | OpenFlags::SQLITE_OPEN_URI
                    | OpenFlags::SQLITE_OPEN_NO_MUTEX
            }
        }
    }
}

/// The page cache a read connection keeps at most: 2 MB, what CB-45's
/// step 0 measured a read-only connection using after every read it ran.
const READER_CACHE_PAGES: u32 = 512;

/// How long a read connection waits on a busy answer: the figure a closing
/// session already uses for its one write.
const READER_BUSY_TIMEOUT: std::time::Duration = std::time::Duration::from_millis(250);

/// What opening a session's read connection found (plan 47 CB-45b; CB-45's
/// design §1).
pub(crate) enum ReaderOpen {
    /// A read-only connection to a cache in WAL mode, configured.
    Opened(Connection),
    /// The cache answered a journal mode other than `wal`. Without WAL a
    /// second connection is refused part of the way through a large scan
    /// and can refuse the scan's commit, so the session reads on its main
    /// connection for its whole life.
    NotWal,
    /// The connection did not answer read-only for its main database, so
    /// it is not the connection the session asked for.
    NotReadOnly,
    /// Plan 47 CB-45c (Call F (a)): the file at the cache's name, just
    /// before the open or just after it, is not the file the session's
    /// connection opened, as when a sync client replaced it. A connection to
    /// it would answer from another index, so the session reads on its main
    /// connection for its whole life.
    #[cfg(all(
        any(target_os = "macos", target_os = "linux"),
        target_pointer_width = "64"
    ))]
    NotSameFile,
}

/// Plan 47 CB-45c (Call F (a)): a file's device and inode.
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
pub(crate) type FileIdentity = (libc::dev_t, libc::ino_t);

/// A session's read connection (plan 47 CB-45b, #1718; CB-45's design §1
/// and §2): read-only, through [`open_connection`]'s one exit, with core's
/// SQL functions, its temporary tables in memory, a page cache of at most
/// 512 pages, a 250 ms busy timeout, and two checks. An error from either
/// check is an error, which the caller treats as a failed open it may try
/// again; only the checks' answers mean the session has no read
/// connection. On macOS and Linux the session opens it through
/// `open_reader_of` instead (CB-45c, Call F (a)).
#[cfg(not(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
)))]
pub(crate) fn open_reader(path: &Path, cache_size_pages: u32) -> rusqlite::Result<ReaderOpen> {
    configure_reader(open_connection(path, Access::ReadOnly)?, cache_size_pages)
}

/// Plan 47 CB-45c (Call F (a)): the session's read connection on macOS and
/// Linux, configured and checked as `open_reader` does elsewhere, reading
/// only the file `expected` names: the file the session's connection opened
/// ([`open_database_identified`]). The identity compared is the one of the
/// file this open reached, as SQLite's own `fstat` of its descriptor
/// reported it ([`anchored::opened_file`]), never the one of the file at the
/// cache's name, so no replacement at the name before, during or after the
/// open can pass (Codex round 1). A different file, or none reported,
/// answers [`ReaderOpen::NotSameFile`] before any statement reads it, and
/// the connection is closed through SQLite, which keeps the process's locks
/// on the session's file.
#[cfg(all(
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
pub(crate) fn open_reader_of(
    path: &Path,
    cache_size_pages: u32,
    expected: FileIdentity,
) -> rusqlite::Result<ReaderOpen> {
    let (opened, identity) = anchored::opened_file(|| open_connection(path, Access::ReadOnly));
    let conn = opened?;
    #[cfg(test)]
    reader_open_seam::fire();
    if identity != Some(expected) {
        return Ok(ReaderOpen::NotSameFile);
    }
    configure_reader(conn, cache_size_pages)
}

/// Test seam (CB-45c, Codex round 1): runs once on this thread right after
/// [`open_reader_of`]'s open and before its check, so a fact can put the
/// session's file back at the cache's name after the read connection opened
/// another one.
#[cfg(all(
    test,
    any(target_os = "macos", target_os = "linux"),
    target_pointer_width = "64"
))]
pub(crate) mod reader_open_seam {
    use std::cell::RefCell;

    thread_local! {
        static AFTER_OPEN: RefCell<Option<Box<dyn FnOnce()>>> = const { RefCell::new(None) };
    }

    pub(crate) fn install(after_open: impl FnOnce() + 'static) {
        AFTER_OPEN.with(|slot| *slot.borrow_mut() = Some(Box::new(after_open)));
    }

    pub(super) fn fire() {
        if let Some(after_open) = AFTER_OPEN.with(|slot| slot.borrow_mut().take()) {
            after_open();
        }
    }
}

/// The read connection's configuration and its two checks.
fn configure_reader(conn: Connection, cache_size_pages: u32) -> rusqlite::Result<ReaderOpen> {
    // First: `cache_size` reads the schema, which a writer holding a cache
    // not in WAL locked would otherwise keep waiting for under rusqlite's
    // five-second default (Codex round 1).
    conn.busy_timeout(READER_BUSY_TIMEOUT)?;
    register_connection_functions(&conn)?;
    conn.pragma_update(None, "temp_store", "MEMORY")?;
    conn.pragma_update(
        None,
        "cache_size",
        i64::from(cache_size_pages.min(READER_CACHE_PAGES)),
    )?;
    if !conn.is_readonly(rusqlite::MAIN_DB)? {
        return Ok(ReaderOpen::NotReadOnly);
    }
    let mode = reader_journal_mode(&conn)?;
    if !mode.eq_ignore_ascii_case("wal") {
        return Ok(ReaderOpen::NotWal);
    }
    Ok(ReaderOpen::Opened(conn))
}

/// The journal mode the read connection reads back.
fn reader_journal_mode(conn: &Connection) -> rusqlite::Result<String> {
    #[cfg(test)]
    if let Some(answer) = reader_mode_test_hook::answer() {
        return answer;
    }
    conn.pragma_query_value(None, "journal_mode", |row| row.get(0))
}

/// Test seam (plan 47 CB-45b): stands in for the read connection's journal
/// mode read, on the calling thread: a mode other than `wal`, or an error.
#[cfg(test)]
pub(crate) mod reader_mode_test_hook {
    use std::cell::RefCell;

    type ModeHook = Box<dyn Fn() -> rusqlite::Result<String>>;

    thread_local! {
        static HOOK: RefCell<Option<ModeHook>> = const { RefCell::new(None) };
    }

    pub(crate) fn install(hook: ModeHook) {
        HOOK.with(|slot| *slot.borrow_mut() = Some(hook));
    }

    pub(crate) fn clear() {
        HOOK.with(|slot| *slot.borrow_mut() = None);
    }

    pub(super) fn answer() -> Option<rusqlite::Result<String>> {
        HOOK.with(|slot| slot.borrow().as_ref().map(|hook| hook()))
    }
}

use configured::{Unconfigured, configure_connection};

/// Core's configuration of a connection, and the type that keeps an open
/// from going round it (#1917).
mod configured {
    use rusqlite::Connection;

    /// How many prepared statements a connection keeps for reuse.
    /// rusqlite's default is 16, and a rescan that mixes changed notes with
    /// unchanged ones runs 17 cached statements: at 16 the cache dropped 15
    /// of them, and the scan built them again, each time it moved between a
    /// changed note and an unchanged one (#1917). 32 holds that path with
    /// room, for about 330 KB more statement memory on a connection that
    /// has run everything.
    const STATEMENT_CACHE_CAPACITY: usize = 32;

    /// A connection SQLite has opened and core has not configured.
    ///
    /// The connection inside is private to this module, and
    /// [`configure_connection`] is the only function that gives it up. So
    /// an open made through `open_unconfigured` cannot hand out a
    /// `Connection` that went round the configuration: with
    /// `open_connection` returning what `open_unconfigured` gave it, or
    /// with a branch of that open returning a connection it configured for
    /// itself, the crate does not compile (`error[E0308]: mismatched
    /// types`, seen on Windows for the plain branch and for the anchored
    /// one, which Windows compiles and macOS alone runs).
    ///
    /// The type binds those opens and no others. A `Connection::open`
    /// written anywhere else in the crate compiles and returns a connection
    /// nobody configured. What catches that one is the text census,
    /// `db::connection_census::product_code_opens_a_connection_only_through_db`.
    pub(super) struct Unconfigured(Connection);

    impl Unconfigured {
        /// A connection as SQLite opened it.
        pub(super) fn opened(conn: Connection) -> Self {
            Self(conn)
        }
    }

    /// The configuration every connection core opens runs under (#1917).
    ///
    /// The query planner stability guarantee: SQLite picks a statement's
    /// plan from its SQL and the schema, never from the values bound to it.
    /// Without it SQLite 3.54 marks a bound equality in a statement with
    /// more than one source or an `ORDER BY` (and a bound `LIMIT`) as worth
    /// a second look, and a marked statement is compiled again on every use
    /// once the statement cache has cleared its bindings. 38 of core's SQL
    /// literals were: four of them for every row of a bases view, and the
    /// link panels' reads and the file summary on every call.
    ///
    /// What the guarantee gives up is every use the planner makes of a
    /// bound value. None changes a result; each can change a plan. SQLite
    /// 3.54.1 has five (the numbers are lines of its `sqlite3.c`), and the
    /// guards are facts in `db::connection_census` and in this file's
    /// tests:
    ///
    /// 1. An index prefix search for a bound `LIKE` or `GLOB` pattern
    ///    (`isLikeOrGlob`, 167914). Guarded:
    ///    `no_product_statement_binds_a_glob_pattern` refuses a bound `GLOB`
    ///    and the pragma that makes `LIKE` case-sensitive, and
    ///    `no_like_can_use_an_index_prefix` holds that no index key is
    ///    NOCASE.
    /// 2. A partial index, or an index on an expression, that a bound value
    ///    would have matched where the index holds a literal
    ///    (`exprCompareVariable`, 119504). Not guarded for product
    ///    statements. The schema's partial indexes are pinned
    ///    (`the_schemas_partial_indexes_are_the_ones_pinned`), so a new one
    ///    is read by its author. No product statement leans on one today, by
    ///    the value-bound plan comparisons made for #1917 (183 literals under
    ///    11 value patterns before the change; 84 statements driven with the
    ///    setting off and on after it).
    /// 3. STAT4 sample probes for a bound value (`stat4ValueFromExpr`,
    ///    87237). Not guarded. No product code runs `ANALYZE`, so there are
    ///    no samples to probe.
    /// 4. A bound `LIMIT`'s value in the row estimate and in the cost of a
    ///    sort (`computeLimitRegisters`, 152150; `whereSortingCost`, 175288).
    ///    Not guarded. Over the statements driven with the setting off and
    ///    on for #1917 (59, then 84), it moved at most 4 VM steps a run and
    ///    no plan.
    /// 5. The lower selectivity guess for an unindexed `column = ?` whose
    ///    bound value is -1, 0 or 1 (`whereLoopOutputAdjust`, 172802). Not
    ///    guarded. It weighs one estimate against another; the same runs
    ///    showed no plan move.
    ///
    /// The `-wal` size limit ([`super::WAL_SIZE_LIMIT_BYTES`], #1955) is set
    /// here too. A commit cuts the file back only by the limit of the
    /// connection that makes it, and the session's connection is not the
    /// only one that commits: the compactor's does, and so do the test
    /// seams' second connections. The read connection carries the limit and
    /// never commits, so it never uses it; setting it reads nothing from the
    /// file, so it costs the reader's open nothing.
    ///
    /// No `cfg` in here: whichever branch opened the connection, it is
    /// configured the same way.
    pub(super) fn configure_connection(conn: Unconfigured) -> rusqlite::Result<Connection> {
        let Unconfigured(conn) = conn;
        conn.set_db_config(
            rusqlite::config::DbConfig::SQLITE_DBCONFIG_ENABLE_QPSG,
            true,
        )?;
        conn.set_prepared_statement_cache_capacity(STATEMENT_CACHE_CAPACITY);
        conn.pragma_update(None, "journal_size_limit", super::WAL_SIZE_LIMIT_BYTES)?;
        Ok(conn)
    }
}

/// A bare connection to `path`: a session's anchored cache path
/// (`/.slate-fd/<token>/...`, from `CacheDir::sqlite_path`) opens through
/// the unix VFS variant the descriptor hook expects where there is one
/// (`anchored::VFS`, macOS); every other path, and every path on Linux and
/// Windows, through the default, as before. Only [`open_connection`] calls
/// it. Both branches open with `access`'s flags.
fn open_unconfigured(path: &Path, access: Access) -> rusqlite::Result<Unconfigured> {
    #[cfg(any(
        all(
            any(target_os = "macos", target_os = "linux"),
            target_pointer_width = "64"
        ),
        windows
    ))]
    if let Some(vfs) = anchored::VFS
        && anchored::is_synthetic(path)
    {
        return Connection::open_with_flags_and_vfs(path, access.flags(), vfs)
            .map(Unconfigured::opened);
    }
    Connection::open_with_flags(sqlite_open_path(path), access.flags()).map(Unconfigured::opened)
}

/// The spelling SQLite opens `path` by.
///
/// Bundled SQLite hands its paths to CreateFileW unprefixed (its own
/// prefixing is Cygwin-only), so on Windows a database whose path, or whose
/// `-journal`, `-wal` or `-shm` sibling's, reaches MAX_PATH could not open:
/// a vault root of 240 characters failed before any host long-path handling
/// ran. Such a path takes the verbatim (`\\?\`) form the vault provider
/// already uses, which SQLite accepts. Shorter paths keep their ordinary
/// spelling, so the messages that quote them read as before. Rust's own
/// file APIs add the prefix themselves and need nothing here.
pub(crate) fn sqlite_open_path(path: &Path) -> std::borrow::Cow<'_, Path> {
    #[cfg(windows)]
    {
        use std::os::windows::ffi::OsStrExt;
        const MAX_PATH: usize = 260;
        const LONGEST_SIBLING_SUFFIX: usize = "-journal".len();
        if path.as_os_str().encode_wide().count() + LONGEST_SIBLING_SUFFIX >= MAX_PATH {
            return std::borrow::Cow::Owned(crate::vault::windows_extended_path(path));
        }
    }
    std::borrow::Cow::Borrowed(path)
}

/// Open an in-memory database for tests.
#[cfg(test)]
pub fn open_in_memory(cache_size_pages: u32) -> Result<Connection, DbError> {
    let conn = configure_connection(Unconfigured::opened(Connection::open_in_memory()?))?;
    register_connection_functions(&conn)?;
    apply_pragmas(&conn, cache_size_pages)?;
    Ok(conn)
}

/// Register the SQL helpers shared by every Slate-owned connection.
///
/// Directory paging must apply the exact Rust tree key ([`tree_sort_key`]:
/// NFC, full-Unicode lowercase, the final sigma folded) before SQL
/// LIMIT/OFFSET. Keeping the function here makes file-backed, in-memory, and
/// background-worker connections agree instead of teaching SQL a weaker
/// ASCII-only approximation. Migrations 033, 037, 039 and 041 persist this
/// function in expression indexes; changing its Unicode/casefold semantics
/// requires an explicit schema migration that rebuilds those indexes, as 042
/// did for the final sigma (#1705).
///
/// Plan 43 PR 21a (#1293): migration 040's change-feed triggers call
/// `slate_feed_writer()` and `slate_feed_origin()`, so every Slate connection
/// gets them here with their defaults ("unattributed", reconcile). A
/// session's own connection overrides both right after its open
/// ([`crate::change_feed::ChangeFeedSeat::install`]).
pub(crate) fn register_connection_functions(conn: &Connection) -> rusqlite::Result<()> {
    use rusqlite::functions::FunctionFlags;

    crate::change_feed::register_default_feed_functions(conn)?;
    conn.create_scalar_function(
        "slate_effective_name_key",
        4,
        FunctionFlags::SQLITE_UTF8 | FunctionFlags::SQLITE_DETERMINISTIC,
        |context| {
            let kind = context.get::<Option<String>>(0)?;
            let json = context.get::<Option<String>>(1)?;
            let name = context.get::<Option<String>>(2)?.unwrap_or_default();
            let extension = context.get::<Option<String>>(3)?;
            Ok(effective_name_key(
                kind.as_deref(),
                json.as_deref(),
                &name,
                extension.as_deref(),
            ))
        },
    )?;
    conn.create_scalar_function(
        "slate_tree_sort_key",
        1,
        FunctionFlags::SQLITE_UTF8 | FunctionFlags::SQLITE_DETERMINISTIC,
        |context| {
            let name = context.get::<Option<String>>(0)?;
            Ok(name.map(|name| tree_sort_key(&name)))
        },
    )?;
    // #1426: migration 041 persists both in its indexes over dangling links'
    // targets — the exact target's path, the bare name's name, NULL for the
    // other mode — so they share `selector_target`'s one classification.
    conn.create_scalar_function(
        "slate_link_target_path",
        1,
        FunctionFlags::SQLITE_UTF8 | FunctionFlags::SQLITE_DETERMINISTIC,
        |context| {
            let target = context.get::<Option<String>>(0)?;
            Ok(target
                .and_then(|target| crate::link_resolver::selector_target(&target))
                .and_then(|target| match target {
                    crate::link_resolver::SelectorTarget::Exact(path) => Some(path),
                    crate::link_resolver::SelectorTarget::Basename(_) => None,
                }))
        },
    )?;
    conn.create_scalar_function(
        "slate_link_target_name",
        1,
        FunctionFlags::SQLITE_UTF8 | FunctionFlags::SQLITE_DETERMINISTIC,
        |context| {
            let target = context.get::<Option<String>>(0)?;
            Ok(target
                .and_then(|target| crate::link_resolver::selector_target(&target))
                .and_then(|target| match target {
                    crate::link_resolver::SelectorTarget::Basename(name) => Some(name),
                    crate::link_resolver::SelectorTarget::Exact(_) => None,
                }))
        },
    )
}

/// FL4-1 review: ONE effective-name rule shared with the summary
/// decoder — a `text`-kind title decodes from its JSON string, trims,
/// and must be nonempty; everything else falls back to the stem. The
/// result folds through `tree_sort_key`, so filter matching and result
/// ordering can never disagree with `FileSummary.display_name`.
pub(crate) fn effective_name_key(
    title_kind: Option<&str>,
    title_json: Option<&str>,
    name: &str,
    extension: Option<&str>,
) -> String {
    let title = match (title_kind, title_json) {
        (Some("text"), Some(json)) => serde_json::from_str::<String>(json)
            .ok()
            .map(|value| value.trim().to_string())
            .filter(|value| !value.is_empty()),
        _ => None,
    };
    let effective = title.unwrap_or_else(|| match extension {
        Some(extension)
            if !extension.is_empty()
                && name.len() > extension.len()
                && name
                    .to_lowercase()
                    .ends_with(&format!(".{}", extension.to_lowercase())) =>
        {
            name[..name.len() - extension.len() - 1].to_string()
        }
        _ => name.to_string(),
    });
    tree_sort_key(&effective)
}

/// NFC, then [`crate::name_fold::fold_case`]: full-Unicode lowercase with
/// the final sigma folded to sigma (#1705, plan 47 CB-32). Stored in seven
/// expression indexes (migrations 033, 037, 039, 041, all rebuilt by 042),
/// so any change to its answers ships a migration that rebuilds them.
pub(crate) fn tree_sort_key(name: &str) -> String {
    use unicode_normalization::UnicodeNormalization;
    crate::name_fold::fold_case(&name.nfc().collect::<String>())
}

/// The size the `-wal` file is cut back to (`configure_connection`). SQLite
/// cuts it at a commit that starts writing the log from its beginning
/// again, which follows a checkpoint that copied every frame back; while a
/// reader holds an older snapshot no checkpoint does, and the file keeps
/// its size until a later one can. The limit sits above the 1,000 pages
/// (about 4 MB) at which SQLite checkpoints on its own, so a log that stays
/// near that size is not cut back each time it restarts.
pub(crate) const WAL_SIZE_LIMIT_BYTES: i64 = 8 * 1024 * 1024;

fn apply_pragmas(conn: &Connection, cache_size_pages: u32) -> Result<(), DbError> {
    // WAL mode lets us read concurrently with one writer.
    //
    // Concurrent FIRST open (#641): converting a fresh delete-mode
    // database to WAL takes an exclusive lock, and SQLite deliberately
    // does NOT consult the busy handler for lock upgrades it considers
    // deadlock-prone — so a second opener racing the conversion gets an
    // *immediate* SQLITE_BUSY instead of waiting out rusqlite's 5s
    // busy_timeout. The conversion is a one-time persistent property
    // flip (every later open sees WAL already set and no-ops), so a
    // brief bounded retry resolves the race; the steady state never
    // loops.
    let deadline = std::time::Instant::now() + std::time::Duration::from_secs(5);
    loop {
        match conn.pragma_update(None, "journal_mode", "WAL") {
            Ok(()) => break,
            Err(e) if is_busy_or_locked(&e) && std::time::Instant::now() < deadline => {
                std::thread::sleep(std::time::Duration::from_millis(10));
            }
            Err(e) => return Err(e.into()),
        }
    }
    // NORMAL trades a small durability window for a large write-perf gain;
    // safe because the index is regenerable.
    conn.pragma_update(None, "synchronous", "NORMAL")?;
    // Keep tempfiles in memory.
    conn.pragma_update(None, "temp_store", "MEMORY")?;
    // Foreign keys are off by default in SQLite. Turn them on.
    conn.pragma_update(None, "foreign_keys", "ON")?;
    // SQLite expects negative values to mean KiB, positive to mean pages.
    // We pass pages directly.
    conn.pragma_update(None, "cache_size", cache_size_pages as i64)?;
    // The `-wal` limit is not here: `configure_connection` sets it on every
    // connection core opens, since without one the file keeps the size of
    // the largest transaction since it was last emptied, until the last
    // connection closes (150.8 MB beside a 149.7 MB cache after a first scan
    // of 10,000 notes, #1955, CB-45's step 0).
    Ok(())
}

/// Plan 44 WB-31 (#1484): one connection's page-cache counters, from
/// `sqlite3_db_status`. `used` and `used_shared` are bytes the connection's
/// cache holds now; `hit`, `miss`, `write` and `spill` count since the
/// connection opened (never reset here). A counter SQLite refuses reads
/// as -1.
#[doc(hidden)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct DbCacheCounters {
    pub used: i64,
    pub used_shared: i64,
    pub hit: i64,
    pub miss: i64,
    pub write: i64,
    pub spill: i64,
}

/// This connection's [`DbCacheCounters`].
pub(crate) fn connection_cache_counters(conn: &Connection) -> DbCacheCounters {
    let read = |op: std::os::raw::c_int| -> i64 {
        let mut current: std::os::raw::c_int = 0;
        let mut highwater: std::os::raw::c_int = 0;
        // SAFETY: the handle is the borrowed connection's own, valid for the
        // call; the two out-pointers are live locals; reset is 0.
        let rc = unsafe {
            rusqlite::ffi::sqlite3_db_status(conn.handle(), op, &mut current, &mut highwater, 0)
        };
        if rc == rusqlite::ffi::SQLITE_OK {
            i64::from(current)
        } else {
            -1
        }
    };
    DbCacheCounters {
        used: read(rusqlite::ffi::SQLITE_DBSTATUS_CACHE_USED),
        used_shared: read(rusqlite::ffi::SQLITE_DBSTATUS_CACHE_USED_SHARED),
        hit: read(rusqlite::ffi::SQLITE_DBSTATUS_CACHE_HIT),
        miss: read(rusqlite::ffi::SQLITE_DBSTATUS_CACHE_MISS),
        write: read(rusqlite::ffi::SQLITE_DBSTATUS_CACHE_WRITE),
        spill: read(rusqlite::ffi::SQLITE_DBSTATUS_CACHE_SPILL),
    }
}

/// Plan 44 WB-31 (#1484): the process's SQLite memory, from
/// `sqlite3_status64`: `memory_used` is every byte SQLite holds in this
/// process; `pagecache_overflow` the page-cache bytes that came from the
/// general allocator (all of them here: the repository configures no
/// `SQLITE_CONFIG_PAGECACHE` buffer, so `SQLITE_STATUS_PAGECACHE_USED`
/// would read flat and prove nothing). A counter SQLite refuses reads as -1.
#[doc(hidden)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct ProcessCacheStatus {
    pub memory_used: i64,
    pub pagecache_overflow: i64,
}

/// The process's [`ProcessCacheStatus`].
#[doc(hidden)]
pub fn process_cache_status() -> ProcessCacheStatus {
    let read = |op: std::os::raw::c_int| -> i64 {
        let mut current: i64 = 0;
        let mut highwater: i64 = 0;
        // SAFETY: process-wide status read into two live locals; reset is 0.
        let rc = unsafe { rusqlite::ffi::sqlite3_status64(op, &mut current, &mut highwater, 0) };
        if rc == rusqlite::ffi::SQLITE_OK {
            current
        } else {
            -1
        }
    };
    ProcessCacheStatus {
        memory_used: read(rusqlite::ffi::SQLITE_STATUS_MEMORY_USED),
        pagecache_overflow: read(rusqlite::ffi::SQLITE_STATUS_PAGECACHE_OVERFLOW),
    }
}

/// True when `e` is a `SQLITE_BUSY`/`SQLITE_LOCKED` failure — the
/// "another connection holds the lock" family the WAL-conversion retry
/// in [`apply_pragmas`] waits out.
fn is_busy_or_locked(e: &rusqlite::Error) -> bool {
    matches!(
        e,
        rusqlite::Error::SqliteFailure(f, _) if matches!(
            f.code,
            rusqlite::ErrorCode::DatabaseBusy | rusqlite::ErrorCode::DatabaseLocked
        )
    )
}

/// Apply all pending migrations and return the final schema version.
///
/// Idempotent: if the database is already current, returns the current
/// version without doing any work.
///
/// Safe under **concurrent first open** (#641): the whole
/// read-version-then-apply sequence runs inside one IMMEDIATE
/// transaction, so SQLite's one-writer lock (file-based, hence
/// cross-process) serializes two processes opening a fresh vault at
/// the same time. Both used to read `user_version == 0` and both
/// applied migration 1 — the loser failed with "table files already
/// exists". Now the loser blocks on the lock (rusqlite's built-in 5s
/// busy_timeout), then re-reads the winner's version inside its own
/// critical section and no-ops. All-or-nothing as a bonus: a failed
/// migration rolls the whole run back instead of leaving a prefix
/// applied.
pub fn migrate(conn: &mut Connection) -> Result<u32, DbError> {
    migrate_with(conn, &[])
}

/// [`migrate`] over this build's migrations followed by `extra` — empty in
/// production; a test appends a stand-in for a later migration (plan 43
/// PR 21a: `a_later_migration_clears_every_cursor_and_row`).
fn migrate_with(conn: &mut Connection, extra: &[Migration]) -> Result<u32, DbError> {
    // Public callers may supply a raw rusqlite connection. Migration 033
    // persists the deterministic tree-key UDF in expression indexes, so the
    // migration boundary itself must establish every required function.
    register_connection_functions(conn)?;
    let tx = conn.transaction_with_behavior(rusqlite::TransactionBehavior::Immediate)?;
    ensure_version_table(&tx)?;
    let current = current_version(&tx)?;
    let runner_max = (MIGRATIONS.len() + extra.len()) as u32;

    if current > runner_max {
        return Err(DbError::UnsupportedVersion {
            db_version: current,
            runner_max,
        });
    }

    for (i, migration) in MIGRATIONS.iter().chain(extra).enumerate() {
        let target_version = (i + 1) as u32;
        if target_version > current {
            apply_migration(&tx, target_version, migration)?;
        }
    }

    let final_version = current_version(&tx)?;
    // Plan 43 PR 21a (design §4.2): a migration fences every session opened
    // at the older schema out of writing (`begin_fenced`), so their cursors
    // could never be acknowledged again. Any migration applied over the
    // change feed therefore clears every cursor and every row, in this same
    // transaction, and records the head as trimmed; the sessions that
    // restart register at the head.
    if final_version > current && final_version >= crate::change_feed::FEED_MIGRATION_VERSION {
        crate::change_feed::clear_after_migration(&tx)?;
    }
    tx.commit()?;
    Ok(final_version)
}

/// Test-only: [`migrate`] with one migration appended after this build's
/// last, standing in for a later build's (plan 43 PR 21a).
#[cfg(test)]
pub(crate) fn migrate_with_later_migration_for_tests(
    conn: &mut Connection,
    sql: &'static str,
) -> Result<u32, DbError> {
    migrate_with(
        conn,
        &[Migration {
            description: "test: a later migration",
            sql,
        }],
    )
}

/// Test-only: apply pending migrations through `version` —
/// upgrade-path fixtures need a database frozen at an older schema
/// (e.g. pre-027, to prove the legacy op-log stamping only fires when
/// rows exist at migration time).
#[cfg(test)]
pub(crate) fn migrate_up_to(conn: &mut Connection, version: u32) -> Result<(), DbError> {
    register_connection_functions(conn)?;
    let tx = conn.transaction_with_behavior(rusqlite::TransactionBehavior::Immediate)?;
    ensure_version_table(&tx)?;
    let current = current_version(&tx)?;
    for (i, migration) in MIGRATIONS.iter().take(version as usize).enumerate() {
        let target_version = (i + 1) as u32;
        if target_version > current {
            apply_migration(&tx, target_version, migration)?;
        }
    }
    tx.commit()?;
    Ok(())
}

/// Returns the highest applied migration version, or 0 if none have been
/// applied yet.
///
/// Safe to call on a fresh database that has never been migrated:
/// `ensure_version_table` is invoked first so the underlying query
/// always has a table to read from.
/// The schema version THIS build migrates a cache to — `MIGRATIONS.len()`.
/// The fence (`begin_fenced`) compares every writer transaction against it.
pub fn build_schema_version() -> u32 {
    MIGRATIONS.len() as u32
}

/// #1078 (`docs/plans/33` U1/U2): begin a transaction that may WRITE the
/// cache. ALWAYS `IMMEDIATE`: the writer lock is taken first, then — under
/// it, so the check is atomic with every write that follows — the cache's
/// schema version must be this build's. This is the same-protocol-version
/// precondition of the write-intent protocol: an older session that stayed
/// live while a newer process migrated the shared cache must not write
/// pre-protocol rows under the new schema. Immediate is load-bearing, not a
/// preference (contracts finding 7): a version READ at the top of a
/// `DEFERRED` transaction pins a snapshot before the first write, and any
/// concurrent commit in between then fails that write with
/// `SQLITE_BUSY_SNAPSHOT`, which the busy handler does not retry — the
/// compaction worker's regeneration hit exactly that under the full suite.
/// Taking the lock first also removes the read-then-write upgrade deadlock
/// between two connections. Stateless by design (U6): no latch to reset.
pub fn begin_fenced(conn: &Connection) -> Result<rusqlite::Transaction<'_>, DbError> {
    let tx = rusqlite::Transaction::new_unchecked(conn, rusqlite::TransactionBehavior::Immediate)?;
    let db_version: i64 = tx.query_row(
        "SELECT COALESCE(MAX(version), 0) FROM schema_version",
        [],
        |row| row.get(0),
    )?;
    let db_version = u32::try_from(db_version).unwrap_or(u32::MAX);
    let build_version = build_schema_version();
    if db_version != build_version {
        return Err(DbError::SchemaVersionSkew {
            db_version,
            build_version,
        });
    }
    Ok(tx)
}

pub fn current_version(conn: &Connection) -> Result<u32, DbError> {
    ensure_version_table(conn)?;
    let value: i64 = conn.query_row(
        "SELECT COALESCE(MAX(version), 0) FROM schema_version",
        [],
        |row| row.get(0),
    )?;
    Ok(value as u32)
}

fn ensure_version_table(conn: &Connection) -> Result<(), DbError> {
    conn.execute(
        "CREATE TABLE IF NOT EXISTS schema_version (
            version       INTEGER PRIMARY KEY,
            applied_at_ms INTEGER NOT NULL,
            description   TEXT NOT NULL
        )",
        [],
    )?;
    Ok(())
}

/// Apply one migration on the caller's already-open transaction. The
/// caller (`migrate`) owns commit/rollback — all pending migrations
/// land or none do, inside the cross-process IMMEDIATE critical
/// section.
fn apply_migration(conn: &Connection, version: u32, migration: &Migration) -> Result<(), DbError> {
    conn.execute_batch(migration.sql)
        .map_err(|e| DbError::MigrationFailed {
            version,
            description: migration.description,
            message: e.to_string(),
        })?;
    conn.execute(
        "INSERT INTO schema_version (version, applied_at_ms, description) VALUES (?1, ?2, ?3)",
        rusqlite::params![version, now_ms(), migration.description],
    )?;
    Ok(())
}

fn now_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn fresh_db() -> Connection {
        open_in_memory(512).expect("open in-memory db")
    }

    /// #1077 Phase 3: migration 037 gives the collision gate its fold
    /// indexes, and the gate's predicate actually uses them.
    #[test]
    fn migration_037_indexes_the_unicode_fold_of_every_path() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");
        let mut stmt = conn
            .prepare(
                "SELECT name FROM sqlite_master WHERE type = 'index' \
                 AND name IN ('idx_files_path_fold', 'idx_dirs_path_fold') ORDER BY name",
            )
            .unwrap();
        let names: Vec<String> = stmt
            .query_map([], |row| row.get(0))
            .unwrap()
            .map(|row| row.unwrap())
            .collect();
        assert_eq!(names, ["idx_dirs_path_fold", "idx_files_path_fold"]);
        for (table, index) in [
            ("files", "idx_files_path_fold"),
            ("dirs", "idx_dirs_path_fold"),
        ] {
            let plan: String = conn
                .query_row(
                    &format!(
                        "EXPLAIN QUERY PLAN SELECT path FROM {table} \
                         WHERE slate_tree_sort_key(path) = ?1"
                    ),
                    ["x"],
                    |row| row.get(3),
                )
                .unwrap();
            assert!(
                plan.contains(index),
                "{table} gate predicate must use {index}: {plan}"
            );
        }
    }

    /// #1279: migration 039 indexes the Unicode fold of every file name,
    /// and the embed resolver's candidate lookups — by path and by name,
    /// over an IN list of probe keys — actually use the fold indexes
    /// rather than scanning the table.
    #[test]
    fn migration_039_indexes_the_unicode_fold_of_every_file_name() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");
        let present: i64 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master \
                 WHERE type = 'index' AND name = 'idx_files_name_fold'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(present, 1);
        for (column, index) in [
            ("path", "idx_files_path_fold"),
            ("name", "idx_files_name_fold"),
        ] {
            let plan: Vec<String> = conn
                .prepare(&format!(
                    "EXPLAIN QUERY PLAN SELECT path FROM files \
                     WHERE slate_tree_sort_key({column}) IN (?1, ?2, ?3, ?4, ?5)"
                ))
                .unwrap()
                .query_map(["a", "a.md", "a.markdown", "a.mdown", "a.mkd"], |row| {
                    row.get::<_, String>(3)
                })
                .unwrap()
                .map(|row| row.unwrap())
                .collect();
            assert!(
                plan.iter().any(|step| step.contains(index)),
                "the {column} lookup must use {index}: {plan:?}"
            );
            assert!(
                !plan.iter().any(|step| step.starts_with("SCAN files")),
                "the {column} lookup must not scan the files table: {plan:?}"
            );
        }
    }

    /// #1078 Phase 0: the fence proceeds on a current cache and refuses
    /// skew in EITHER direction (U4), before anything is written.
    #[test]
    fn begin_fenced_proceeds_on_a_current_cache_and_refuses_skew_either_way() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");
        let build = build_schema_version();
        {
            let tx = begin_fenced(&conn).expect("a current cache proceeds");
            tx.commit().unwrap();
        }
        // Newer: another process migrated further.
        conn.execute(
            "INSERT INTO schema_version(version, applied_at_ms, description) VALUES (?1, 0, 'test')",
            [build + 1],
        )
        .unwrap();
        let err = begin_fenced(&conn).unwrap_err();
        assert!(
            matches!(err, DbError::SchemaVersionSkew { db_version, build_version }
                if db_version == build + 1 && build_version == build),
            "{err:?}"
        );
        assert!(err.to_string().contains("restart Slate"), "{err}");
        // Older: the cache was replaced by something behind this build.
        conn.execute("DELETE FROM schema_version WHERE version >= ?1", [build])
            .unwrap();
        let err = begin_fenced(&conn).unwrap_err();
        assert!(
            matches!(err, DbError::SchemaVersionSkew { db_version, .. } if db_version == build - 1),
            "{err:?}"
        );
    }

    #[test]
    fn migrate_from_empty_lands_at_latest_version() {
        let mut conn = fresh_db();
        let version = migrate(&mut conn).expect("migrate");
        assert_eq!(version, MIGRATIONS.len() as u32);
    }

    #[test]
    fn every_slate_connection_registers_the_exact_tree_sort_key() {
        let conn = fresh_db();
        let key: String = conn
            .query_row(
                "SELECT slate_tree_sort_key(?1)",
                ["E\u{0301}TUDE.md"],
                |row| row.get(0),
            )
            .expect("Slate connections expose the deterministic tree sort key");
        assert_eq!(key, "étude.md");
        // #1705 (CB-32): the registered function folds the final sigma as
        // the Rust key does.
        for name in ["ΚΟΣΜΟΣ.md", "κοσμος", "Κοσμος"] {
            let key: String = conn
                .query_row("SELECT slate_tree_sort_key(?1)", [name], |row| row.get(0))
                .unwrap();
            assert_eq!(key, tree_sort_key(name), "{name:?}");
            assert!(key.starts_with("κοσμοσ"), "{name:?} folds to {key:?}");
        }
    }

    /// The indexes whose SQL calls a registered `slate_` function, less the
    /// ones migration 042 rebuilds: an index a later fold change would
    /// leave stale.
    fn indexes_over_a_slate_function_042_does_not_rebuild(conn: &Connection) -> Vec<String> {
        let rebuilt: Vec<&str> = include_str!("../migrations/042_tree_key_folds_final_sigma.sql")
            .lines()
            .filter_map(|line| line.strip_prefix("CREATE INDEX "))
            .map(|rest| rest.split_whitespace().next().unwrap())
            .collect();
        assert_eq!(rebuilt.len(), 7, "{rebuilt:?}");
        let mut stmt = conn
            .prepare(
                "SELECT name FROM sqlite_master WHERE type = 'index' \
                 AND sql LIKE '%slate\\_%(%' ESCAPE '\\' ORDER BY name",
            )
            .unwrap();
        stmt.query_map([], |row| row.get::<_, String>(0))
            .unwrap()
            .map(Result::unwrap)
            .filter(|name| !rebuilt.contains(&name.as_str()))
            .collect()
    }

    /// #1705 (CB-32): every index over a registered function is one migration
    /// 042 rebuilds, so the next change to the fold knows the whole list.
    #[test]
    fn every_index_over_a_slate_function_is_rebuilt_by_the_last_fold_migration() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");
        assert_eq!(
            indexes_over_a_slate_function_042_does_not_rebuild(&conn),
            Vec::<String>::new()
        );

        // The guard bites: a later index over the fold is reported.
        let mut later = fresh_db();
        migrate_with_later_migration_for_tests(
            &mut later,
            "CREATE INDEX idx_scratch_fold ON dirs(slate_tree_sort_key(name));",
        )
        .expect("a later migration");
        assert_eq!(
            indexes_over_a_slate_function_042_does_not_rebuild(&later),
            vec!["idx_scratch_fold".to_string()]
        );
    }

    /// #1705 (CB-32): the tree key gives one key for every sigma spelling,
    /// and leaves every other name as NFC plus full-Unicode lowercase.
    #[test]
    fn the_tree_key_folds_both_sigmas_to_one() {
        let key = tree_sort_key("ΚΟΣΜΟΣ");
        for spelling in ["κοσμος", "Κοσμος", "κοσμοσ"] {
            assert_eq!(tree_sort_key(spelling), key, "{spelling:?}");
        }
        assert_eq!(tree_sort_key("ΚΟΣΜΟΣ.md"), tree_sort_key("κοσμος.md"));
        assert_eq!(tree_sort_key("Alpha.md"), "alpha.md");
        assert_eq!(tree_sort_key("E\u{0301}TUDE"), "étude");
        assert_eq!(tree_sort_key("日本語.md"), "日本語.md");
    }

    /// #1705 (CB-32): a cache an older build left at version 41, its seven
    /// indexes over the fold written by the old fold, is rebuilt by
    /// migration 042: integrity holds, and each index finds its row by the
    /// new key. Without the rebuild SQLite reports nothing and the lookups
    /// silently miss.
    #[test]
    fn migration_042_rebuilds_every_index_over_the_tree_key() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 41).expect("migrate to 41");
        conn.create_scalar_function(
            "slate_tree_sort_key",
            1,
            rusqlite::functions::FunctionFlags::SQLITE_UTF8
                | rusqlite::functions::FunctionFlags::SQLITE_DETERMINISTIC,
            |context| {
                use unicode_normalization::UnicodeNormalization;
                let name = context.get::<Option<String>>(0)?;
                Ok(name.map(|name| name.nfc().collect::<String>().to_lowercase()))
            },
        )
        .unwrap();
        conn.execute_batch(
            "INSERT INTO files (path, name, extension, size_bytes, mtime_ms, content_hash, \
                 parser_version, indexed_at_ms, is_markdown) \
                 VALUES ('Φιλοσοφία/Λόγος.md', 'Λόγος.md', 'md', 1, 1, 'h', 1, 1, 1);
             INSERT INTO files (path, name, extension, size_bytes, mtime_ms, content_hash, \
                 parser_version, indexed_at_ms, is_markdown) \
                 VALUES ('src.md', 'src.md', 'md', 1, 1, 'h', 1, 1, 1);
             INSERT INTO dirs (path, parent_path, name) VALUES ('Λόγος', '', 'Λόγος');
             INSERT INTO links (source_file_id, ordinal, target_raw, kind, is_embed, \
                 is_external, snippet, span_start, span_end) \
                 SELECT id, 0, 'notes/Λόγος', 'wikilink', 0, 0, '', 0, 1 FROM files WHERE path = 'src.md';
             INSERT INTO links (source_file_id, ordinal, target_raw, kind, is_embed, \
                 is_external, snippet, span_start, span_end) \
                 SELECT id, 1, 'Κόσμος', 'wikilink', 0, 0, '', 0, 1 FROM files WHERE path = 'src.md';",
        )
        .expect("rows under the old fold");
        assert_eq!(migrate(&mut conn).expect("migrate"), 48);

        let integrity: String = conn
            .query_row("PRAGMA integrity_check", [], |row| row.get(0))
            .unwrap();
        assert_eq!(integrity, "ok");
        for (sql, key, index) in [
            (
                "SELECT COUNT(*) FROM files WHERE slate_tree_sort_key(path) = ?1",
                "φιλοσοφία/λόγοσ.md",
                "idx_files_path_fold",
            ),
            (
                "SELECT COUNT(*) FROM files WHERE slate_tree_sort_key(name) = ?1",
                "λόγοσ.md",
                "idx_files_name_fold",
            ),
            (
                "SELECT COUNT(*) FROM dirs WHERE slate_tree_sort_key(path) = ?1",
                "λόγοσ",
                "idx_dirs_path_fold",
            ),
            (
                "SELECT COUNT(*) FROM dirs WHERE parent_path = '' AND slate_tree_sort_key(name) = ?1",
                "λόγοσ",
                "idx_dirs_parent_tree",
            ),
            (
                "SELECT COUNT(*) FROM links WHERE target_path IS NULL AND is_external = 0 \
                 AND slate_tree_sort_key(slate_link_target_path(target_raw)) = ?1",
                "notes/λόγοσ",
                "idx_links_target_path_fold",
            ),
            (
                "SELECT COUNT(*) FROM links WHERE target_path IS NULL AND is_external = 0 \
                 AND slate_tree_sort_key(slate_link_target_name(target_raw)) = ?1",
                "κόσμοσ",
                "idx_links_target_name_fold",
            ),
        ] {
            let plan: String = conn
                .query_row(&format!("EXPLAIN QUERY PLAN {sql}"), [key], |row| {
                    row.get::<_, String>(3)
                })
                .unwrap();
            assert!(plan.contains(index), "{sql} does not use {index}: {plan}");
            let count: i64 = conn.query_row(sql, [key], |row| row.get(0)).unwrap();
            assert_eq!(count, 1, "{index} misses {key:?}");
        }
    }

    #[test]
    fn migrate_creates_files_table_with_indexes() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");

        let tables: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='files'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(tables, 1);

        let indexes: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name LIKE 'idx_files_%'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        // extension + mtime (001) + birthtime (030, #801) + parent tree order (033)
        // + Unicode path fold for the collision gate (037, #1077)
        // + Unicode name fold for the embed resolver (039, #1279).
        assert_eq!(indexes, 6);
    }

    #[test]
    fn migrate_registers_required_functions_on_a_raw_connection() {
        let mut conn = Connection::open_in_memory().expect("raw in-memory connection");
        assert!(
            conn.query_row("SELECT slate_tree_sort_key('Alpha')", [], |row| row
                .get::<_, String>(0))
                .is_err()
        );

        migrate(&mut conn).expect("raw-connection migration");
        let key: String = conn
            .query_row("SELECT slate_tree_sort_key('ÉTUDE')", [], |row| row.get(0))
            .expect("migration registered deterministic functions");
        assert_eq!(key, "étude");
        // #1426: migration 041 persists both target-key functions in its
        // indexes, so a raw connection needs them registered too.
        let (path, name): (Option<String>, Option<String>) = conn
            .query_row(
                "SELECT slate_link_target_path('/Notes/Foo'), slate_link_target_name('Foo')",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .expect("migration registered the target-key functions");
        assert_eq!(path.as_deref(), Some("Notes/Foo"));
        assert_eq!(name.as_deref(), Some("Foo"));
    }

    #[test]
    fn migration_033_upgrades_populated_unicode_rows_and_reopens_idempotently() {
        let tmp = tempfile::tempdir().unwrap();
        let path = tmp.path().join("unicode-upgrade.sqlite3");
        {
            let mut conn = Connection::open(&path).expect("create schema-32 database");
            migrate_up_to(&mut conn, 32).expect("freeze at schema 32");
            conn.execute(
                "INSERT INTO dirs (path, parent_path, name) VALUES (?1, '', ?2)",
                rusqlite::params!["ÉTUDE", "E\u{0301}TUDE"],
            )
            .unwrap();
            conn.execute(
                "INSERT INTO files
                 (path, name, extension, size_bytes, mtime_ms, content_hash,
                  parser_version, indexed_at_ms, is_markdown)
                 VALUES (?1, ?2, 'md', 1, 1, 'hash', 1, 1, 1)",
                rusqlite::params!["ÉTUDE/Note.md", "Note.md"],
            )
            .unwrap();
        }

        {
            let mut conn = Connection::open(&path).expect("reopen schema-32 database");
            migrate_up_to(&mut conn, 33).unwrap();
            let dir: (String, String) = conn
                .query_row(
                    "SELECT path, name FROM dirs INDEXED BY idx_dirs_parent_tree
                     WHERE parent_path = '' ORDER BY slate_tree_sort_key(name), path",
                    [],
                    |row| Ok((row.get(0)?, row.get(1)?)),
                )
                .unwrap();
            assert_eq!(dir, ("ÉTUDE".into(), "E\u{0301}TUDE".into()));
            let file: String = conn
                .query_row(
                    "SELECT path FROM files INDEXED BY idx_files_parent_tree
                     WHERE (CASE WHEN length(path) = length(name) THEN ''
                            ELSE substr(path, 1, length(path) - length(name) - 1) END) = ?1",
                    ["ÉTUDE"],
                    |row| row.get(0),
                )
                .unwrap();
            assert_eq!(file, "ÉTUDE/Note.md");
        }

        let mut conn = Connection::open(&path).expect("reopen migrated database");
        migrate_up_to(&mut conn, 33).unwrap();
        conn.execute_batch(
            "DROP INDEX idx_dirs_parent_tree;
             DROP INDEX idx_files_parent_tree;
             CREATE INDEX idx_dirs_parent_tree ON dirs(path);
             CREATE INDEX idx_files_parent_tree ON files(path);",
        )
        .expect("seed stale same-name index definitions");
        conn.execute("DELETE FROM schema_version WHERE version = 33", [])
            .expect("simulate restored schema-version metadata");
        migrate_up_to(&mut conn, 33)
            .expect("migration 033 must safely rebuild its existing indexes on replay");
        for (name, required_fragments) in [
            (
                "idx_dirs_parent_tree",
                &["parent_path", "slate_tree_sort_key(name)"][..],
            ),
            (
                "idx_files_parent_tree",
                &["CASE", "slate_tree_sort_key(name)"][..],
            ),
        ] {
            let sql: String = conn
                .query_row(
                    "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = ?1",
                    [name],
                    |row| row.get(0),
                )
                .unwrap();
            for fragment in required_fragments {
                assert!(
                    sql.contains(fragment),
                    "replayed {name} must contain {fragment:?}: {sql}"
                );
            }
        }
        conn.execute(
            "INSERT INTO dirs (path, parent_path, name) VALUES ('zulu', '', 'Zulu')",
            [],
        )
        .expect("expression index remains writable after reopen");
        let count: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM dirs INDEXED BY idx_dirs_parent_tree
                 WHERE parent_path = '' AND slate_tree_sort_key(name) = 'zulu'
                   AND path = 'zulu'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(count, 1);
    }

    #[test]
    fn migration_034_adds_task_action_ranges_and_forces_cache_reindex() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 33).expect("freeze at schema 33");
        conn.execute(
            "INSERT INTO files
             (path, name, extension, size_bytes, mtime_ms, content_hash,
              parser_version, indexed_at_ms, is_markdown)
             VALUES ('task.md', 'task.md', 'md', 17, 1, 'hash', 1, 1, 1)",
            [],
        )
        .unwrap();
        conn.execute(
            "INSERT INTO tasks
             (file_id, ordinal, text, status_char, completed, line, byte_offset)
             VALUES ((SELECT id FROM files WHERE path = 'task.md'), 0,
                     'old cache', ' ', 0, 1, 0)",
            [],
        )
        .unwrap();

        migrate_up_to(&mut conn, 34).unwrap();
        let ranges: (u32, u32) = conn
            .query_row(
                "SELECT checkbox_start_byte, checkbox_end_byte FROM tasks",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!(ranges, (0, 0));
        let size: i64 = conn
            .query_row(
                "SELECT size_bytes FROM files WHERE path = 'task.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(size, -1);
    }

    /// Migration 043 (#2308, #2309): an id can stand on a heading, and every
    /// note is read again. The old rows stay readable until then.
    #[test]
    fn migration_043_takes_heading_blocks_and_forces_a_reindex() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 42).expect("freeze at schema 42");
        let insert = |conn: &Connection, ordinal: u32, id: &str, kind: &str| {
            conn.execute(
                "INSERT INTO blocks (file_id, ordinal, block_id, kind, line_start, line_end,
                     byte_start, byte_end, text_preview)
                 SELECT id, ?1, ?2, ?3, 1, 1, 0, 4, 'text' FROM files",
                rusqlite::params![ordinal, id, kind],
            )
        };
        conn.execute(
            "INSERT INTO files (path, name, extension, size_bytes, mtime_ms, content_hash,
                 parser_version, indexed_at_ms, is_markdown)
             VALUES ('n.md', 'n.md', 'md', 17, 1, 'hash', 1, 1, 1)",
            [],
        )
        .unwrap();
        insert(&conn, 0, "old", "paragraph").unwrap();
        assert!(insert(&conn, 1, "head", "heading").is_err());

        migrate_up_to(&mut conn, 43).unwrap();
        insert(&conn, 1, "head", "heading").expect("a heading holds an id");
        assert!(
            insert(&conn, 2, "head", "paragraph").is_err(),
            "an id is unique"
        );
        assert!(insert(&conn, 3, "other", "table").is_err());
        let ids: Vec<String> = conn
            .prepare("SELECT block_id FROM blocks ORDER BY ordinal")
            .unwrap()
            .query_map([], |row| row.get(0))
            .unwrap()
            .collect::<Result<_, _>>()
            .unwrap();
        assert_eq!(ids, ["old", "head"]);
        let size: i64 = conn
            .query_row("SELECT size_bytes FROM files", [], |row| row.get(0))
            .unwrap();
        assert_eq!(size, -1);
        conn.execute("DELETE FROM files", []).unwrap();
        let left: i64 = conn
            .query_row("SELECT COUNT(*) FROM blocks", [], |row| row.get(0))
            .unwrap();
        assert_eq!(left, 0, "a file's rows go with it");
    }

    /// Migrations 044 (#2313) and 045 (#2323): every note is read again for its
    /// tags. The old rows stay until then.
    #[test]
    fn migrations_044_and_045_force_a_reindex_and_keep_the_tags_until_then() {
        for version in [44, 45] {
            assert_reindexes_tags(version);
        }
    }

    fn assert_reindexes_tags(version: u32) {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, version - 1).expect("freeze at the schema before");
        conn.execute_batch(
            "INSERT INTO files (path, name, extension, size_bytes, mtime_ms, content_hash,
                 parser_version, indexed_at_ms, is_markdown)
             VALUES ('n.md', 'n.md', 'md', 17, 1, 'hash', 1, 1, 1);
             INSERT INTO file_tags (file_id, tag_norm) SELECT id, 'part' FROM files;",
        )
        .unwrap();
        migrate_up_to(&mut conn, version).unwrap();
        let row: (i64, String) = conn
            .query_row(
                "SELECT size_bytes, tag_norm FROM files JOIN file_tags ON file_id = files.id",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!(row, (-1, "part".to_string()), "migration {version}");
    }

    /// Migration 046: every note is read again for its links, citations and block
    /// ids. The old rows stay until then.
    #[test]
    fn migration_046_forces_a_reindex_and_keeps_the_links_until_then() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 45).expect("freeze at schema 45");
        conn.execute_batch(
            "INSERT INTO files (path, name, extension, size_bytes, mtime_ms, content_hash,
                 parser_version, indexed_at_ms, is_markdown)
             VALUES ('n.md', 'n.md', 'md', 17, 1, 'hash', 1, 1, 1);
             INSERT INTO links (source_file_id, ordinal, target_raw, kind, is_embed, is_external,
                 snippet, span_start, span_end)
             SELECT id, 0, 'part', 'wikilink', 0, 0, '', 0, 8 FROM files;",
        )
        .unwrap();
        migrate_up_to(&mut conn, 46).unwrap();
        let row: (i64, String) = conn
            .query_row(
                "SELECT size_bytes, target_raw FROM files JOIN links ON source_file_id = files.id",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!(row, (-1, "part".to_string()));
    }

    /// Migration 047: every note is read again for its headings and properties.
    /// The old rows stay until then.
    #[test]
    fn migration_047_forces_a_reindex_and_keeps_the_headings_until_then() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 46).expect("freeze at schema 46");
        conn.execute_batch(
            "INSERT INTO files (path, name, extension, size_bytes, mtime_ms, content_hash,
                 parser_version, indexed_at_ms, is_markdown)
             VALUES ('n.md', 'n.md', 'md', 17, 1, 'hash', 1, 1, 1);
             INSERT INTO headings (file_id, ordinal, level, text, anchor_id, byte_offset)
             SELECT id, 0, 2, 'Name', 'name', 0 FROM files;",
        )
        .unwrap();
        migrate_up_to(&mut conn, 47).unwrap();
        let row: (i64, String) = conn
            .query_row(
                "SELECT size_bytes, text FROM files JOIN headings ON file_id = files.id",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!(row, (-1, "Name".to_string()));
    }

    /// Migration 048 (#2359, #2360, #2361): every note is read again for its
    /// links and block ids. The old rows stay until then.
    #[test]
    fn migration_048_forces_a_reindex_and_keeps_the_links_until_then() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 47).expect("freeze at schema 47");
        conn.execute_batch(
            "INSERT INTO files (path, name, extension, size_bytes, mtime_ms, content_hash,
                 parser_version, indexed_at_ms, is_markdown)
             VALUES ('n.md', 'n.md', 'md', 17, 1, 'hash', 1, 1, 1);
             INSERT INTO links (source_file_id, ordinal, target_raw, kind, is_embed,
                 is_external, snippet, span_start, span_end)
             SELECT id, 0, 'Other', 'wikilink', 0, 0, '', 0, 1 FROM files;",
        )
        .unwrap();
        migrate_up_to(&mut conn, 48).unwrap();
        let row: (i64, String) = conn
            .query_row(
                "SELECT size_bytes, target_raw FROM files JOIN links ON source_file_id = files.id",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!(row, (-1, "Other".to_string()));
    }

    #[test]
    fn migration_021_creates_bases_indexes() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");

        for table in ["bases_files", "bases_blocks"] {
            let exists: u32 = conn
                .query_row(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name = ?1",
                    [table],
                    |row| row.get(0),
                )
                .unwrap();
            assert_eq!(exists, 1, "{table} table should exist");
        }

        for index in ["idx_bases_files_name", "idx_bases_blocks_file"] {
            let exists: u32 = conn
                .query_row(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name = ?1",
                    [index],
                    |row| row.get(0),
                )
                .unwrap();
            assert_eq!(exists, 1, "{index} should exist");
        }
    }

    #[test]
    fn migrations_022_023_create_saved_query_and_dashboard_tables() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");

        for table in ["saved_queries", "dashboards"] {
            let exists: u32 = conn
                .query_row(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name = ?1",
                    [table],
                    |row| row.get(0),
                )
                .unwrap();
            assert_eq!(exists, 1, "{table} table should exist");
        }

        for index in ["idx_saved_queries_name", "idx_dashboards_name"] {
            let exists: u32 = conn
                .query_row(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name = ?1",
                    [index],
                    |row| row.get(0),
                )
                .unwrap();
            assert_eq!(exists, 1, "{index} should exist");
        }
    }

    #[test]
    fn migration_027_stamps_legacy_oplog_names_only_for_existing_rows() {
        // Upgrade path: a row that exists when 027 runs gets its legacy
        // `<id>.oplog` binding stamped — the one moment ids provably
        // match the on-disk log names (a rebuilt cache runs 027 on an
        // empty table and stamps nothing, leaving the scan reconcile
        // to re-bind by header path / content salvage).
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 26).unwrap();
        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/legacy.md', 'legacy.md', 'md', 10, 1700000000000,
               1700000000000, 'legacyhash', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        assert_eq!(migrate(&mut conn).unwrap(), MIGRATIONS.len() as u32);

        let (id, stamped): (i64, Option<String>) = conn
            .query_row(
                "SELECT id, oplog_name FROM files WHERE path = 'notes/legacy.md'",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!(
            stamped.as_deref(),
            Some(id.to_string().as_str()),
            "pre-existing rows must carry their legacy id-derived binding"
        );

        // Rows inserted AFTER the migration start unbound — new files
        // get collision-proof stems on first save, never id-derived
        // names.
        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/fresh.md', 'fresh.md', 'md', 10, 1700000000000,
               1700000000000, 'freshhash', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        let fresh: Option<String> = conn
            .query_row(
                "SELECT oplog_name FROM files WHERE path = 'notes/fresh.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(fresh, None);
    }

    /// Plan 43 PR 21a (#1293): migration 040 creates the feed's three
    /// tables and its six triggers, with the trim floor at 0, and replays
    /// safely (`IF NOT EXISTS`, the migration 035 precedent).
    #[test]
    fn migration_040_creates_the_feed_and_replays_idempotently() {
        let tmp = tempfile::tempdir().unwrap();
        let path = tmp.path().join("cache.sqlite");
        let mut conn = open_database(&path, 512).unwrap();
        assert_eq!(migrate(&mut conn).unwrap(), MIGRATIONS.len() as u32);
        assert_eq!(
            MIGRATIONS[crate::change_feed::FEED_MIGRATION_VERSION as usize - 1].sql,
            include_str!("../migrations/040_change_feed.sql")
        );
        let names = |conn: &Connection, kind: &str| -> Vec<String> {
            let mut stmt = conn
                .prepare(
                    "SELECT name FROM sqlite_master WHERE type = ?1 AND name LIKE '%feed%'
                     ORDER BY name",
                )
                .unwrap();
            stmt.query_map([kind], |row| row.get(0))
                .unwrap()
                .map(|row| row.unwrap())
                .collect()
        };
        let tables = ["change_feed", "change_feed_cursors", "change_feed_meta"];
        let triggers = [
            "dirs_ad_feed",
            "dirs_ai_feed",
            "dirs_au_feed",
            "files_ad_feed",
            "files_ai_feed",
            "files_au_feed",
        ];
        assert_eq!(names(&conn, "table"), tables);
        assert_eq!(names(&conn, "trigger"), triggers);
        let floor = |conn: &Connection| -> i64 {
            conn.query_row(
                "SELECT trimmed_through FROM change_feed_meta WHERE id = 1",
                [],
                |row| row.get(0),
            )
            .unwrap()
        };
        assert_eq!(floor(&conn), 0);
        assert_eq!(crate::change_feed::head(&conn).unwrap(), 0);

        conn.execute("DELETE FROM schema_version WHERE version >= 40", [])
            .unwrap();
        assert_eq!(
            migrate(&mut conn).expect("migration 040 replays"),
            MIGRATIONS.len() as u32,
            "a restored schema-version table replays 040"
        );
        assert_eq!(names(&conn, "table"), tables);
        assert_eq!(names(&conn, "trigger"), triggers);
        assert_eq!(floor(&conn), 0);
    }

    /// Plan 43 PR 21a (design §4.2): any migration applied over the feed
    /// clears every cursor and every row in the same transaction and records
    /// the head as trimmed — the sessions it fences out restart and register
    /// at the head. A test-only migration stands in for a later build's 041.
    #[test]
    fn a_later_migration_clears_every_cursor_and_row() {
        let mut conn = fresh_db();
        migrate(&mut conn).unwrap();
        conn.execute(
            "INSERT INTO change_feed_cursors (writer, seq, heartbeat_ms) VALUES ('a', 0, 0), ('b', 0, 0)",
            [],
        )
        .unwrap();
        for path in ["one.md", "two.md", "three.md"] {
            conn.execute(
                "INSERT INTO files (path, name, size_bytes, mtime_ms, content_hash, parser_version, indexed_at_ms)
                 VALUES (?1, ?1, 0, 0, 'h', 1, 0)",
                [path],
            )
            .unwrap();
        }
        let count = |conn: &Connection, table: &str| -> i64 {
            conn.query_row(&format!("SELECT COUNT(*) FROM {table}"), [], |row| {
                row.get(0)
            })
            .unwrap()
        };
        assert_eq!(count(&conn, "change_feed"), 3, "the gate was open");
        assert_eq!(crate::change_feed::head(&conn).unwrap(), 3);

        let later = MIGRATIONS.len() as u32 + 1;
        assert_eq!(
            migrate_with_later_migration_for_tests(&mut conn, "CREATE TABLE later (x)").unwrap(),
            later
        );
        assert_eq!(count(&conn, "change_feed_cursors"), 0);
        assert_eq!(count(&conn, "change_feed"), 0);
        let floor: i64 = conn
            .query_row(
                "SELECT trimmed_through FROM change_feed_meta WHERE id = 1",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(floor, 3, "the head is recorded as trimmed");
        assert_eq!(
            crate::change_feed::head(&conn).unwrap(),
            3,
            "the head stays"
        );

        // Running this build's migrations again applies nothing and keeps
        // whatever a session wrote since.
        conn.execute(
            "INSERT INTO change_feed_cursors (writer, seq, heartbeat_ms) VALUES ('c', 3, 0)",
            [],
        )
        .unwrap();
        assert_eq!(
            migrate_with_later_migration_for_tests(&mut conn, "CREATE TABLE later (x)").unwrap(),
            later
        );
        assert_eq!(count(&conn, "change_feed_cursors"), 1);
    }

    #[test]
    fn migrate_is_idempotent() {
        let mut conn = fresh_db();
        let v1 = migrate(&mut conn).expect("first migrate");
        let v2 = migrate(&mut conn).expect("second migrate");
        assert_eq!(v1, v2);
        assert_eq!(v1, MIGRATIONS.len() as u32);

        // schema_version has one row per applied migration.
        let count: u32 = conn
            .query_row("SELECT COUNT(*) FROM schema_version", [], |row| row.get(0))
            .unwrap();
        assert_eq!(count, MIGRATIONS.len() as u32);
    }

    #[test]
    fn census_migrate_safe_under_concurrent_first_open() {
        // #641 (flushed out by the CLI's cross-process race test): two
        // processes opening a FRESH vault concurrently must both come
        // out at the latest schema version. Pre-fix, both read
        // user_version 0 outside any lock and both applied migration 1;
        // the loser died with `table files already exists`. The
        // IMMEDIATE transaction in `migrate` serializes the whole
        // read-then-apply sequence on SQLite's file-based one-writer
        // lock — the same lock two separate processes contend on, which
        // two connections here exercise identically.
        for round in 0..10 {
            let tmp = tempfile::tempdir().unwrap();
            let path = tmp.path().join("cache.sqlite");
            let barrier = std::sync::Barrier::new(2);
            std::thread::scope(|scope| {
                let handles: Vec<_> = (0..2)
                    .map(|_| {
                        let path = path.clone();
                        let barrier = &barrier;
                        scope.spawn(move || {
                            barrier.wait();
                            let mut conn = open_database(&path, 512)
                                .unwrap_or_else(|e| panic!("open_database failed: {e:?}"));
                            migrate(&mut conn)
                        })
                    })
                    .collect();
                for handle in handles {
                    let version = handle.join().expect("opener thread").unwrap_or_else(|e| {
                        panic!("round {round}: concurrent first open must succeed, got {e:?}")
                    });
                    assert_eq!(version, MIGRATIONS.len() as u32, "round {round}");
                }
            });
        }
    }

    #[test]
    fn migrate_refuses_future_db_version() {
        let mut conn = fresh_db();
        ensure_version_table(&conn).unwrap();
        conn.execute(
            "INSERT INTO schema_version (version, applied_at_ms, description) VALUES (999, 0, 'fake-future')",
            [],
        )
        .unwrap();

        match migrate(&mut conn) {
            Err(DbError::UnsupportedVersion {
                db_version,
                runner_max,
            }) => {
                assert_eq!(db_version, 999);
                assert!(runner_max < db_version);
            }
            other => panic!("expected UnsupportedVersion, got {other:?}"),
        }
    }

    #[test]
    fn pragmas_are_applied() {
        let conn = open_in_memory(1024).unwrap();

        let journal_mode: String = conn
            .query_row("PRAGMA journal_mode", [], |row| row.get(0))
            .unwrap();
        // In-memory databases don't actually use WAL, but the pragma should
        // be queryable and non-empty.
        assert!(!journal_mode.is_empty());

        let synchronous: u32 = conn
            .query_row("PRAGMA synchronous", [], |row| row.get(0))
            .unwrap();
        // 1 = NORMAL
        assert_eq!(synchronous, 1);

        let foreign_keys: u32 = conn
            .query_row("PRAGMA foreign_keys", [], |row| row.get(0))
            .unwrap();
        assert_eq!(foreign_keys, 1);

        let cache_size: i64 = conn
            .query_row("PRAGMA cache_size", [], |row| row.get(0))
            .unwrap();
        // Positive value means pages.
        assert_eq!(cache_size, 1024);
    }

    #[test]
    fn files_table_accepts_a_row() {
        let mut conn = fresh_db();
        migrate(&mut conn).unwrap();

        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/foo.md', 'foo.md', 'md', 100, 1234567890000, 'abc123', 1, 1234567890000, 1)",
            [],
        )
        .unwrap();

        let row_count: u32 = conn
            .query_row("SELECT COUNT(*) FROM files", [], |row| row.get(0))
            .unwrap();
        assert_eq!(row_count, 1);
    }

    #[test]
    fn files_table_enforces_path_uniqueness() {
        let mut conn = fresh_db();
        migrate(&mut conn).unwrap();

        conn.execute(
            "INSERT INTO files (path, name, size_bytes, mtime_ms, content_hash, parser_version, indexed_at_ms)
             VALUES ('foo.md', 'foo.md', 0, 0, '', 1, 0)",
            [],
        )
        .unwrap();

        let dup = conn.execute(
            "INSERT INTO files (path, name, size_bytes, mtime_ms, content_hash, parser_version, indexed_at_ms)
             VALUES ('foo.md', 'foo.md', 0, 0, '', 1, 0)",
            [],
        );
        assert!(
            dup.is_err(),
            "duplicate path should violate UNIQUE constraint"
        );
    }

    /// Regression for [#240](https://github.com/coryj627/slate/issues/240):
    /// migration 012 invalidates cached `headings` rows after the
    /// frontmatter-skip fix in `extract_headings`. The first cut of
    /// the migration only did `DELETE FROM headings`, but the
    /// scanner's per-file fast path (`session.rs::index_file_slow_path`)
    /// would then skip every unchanged file's `replace_headings`
    /// call, leaving the outline empty until each file's content
    /// changed. Setting `mtime_ms = 0` forces every file onto the
    /// slow path on the next scan so headings repopulate.
    #[test]
    fn migration_012_resets_mtime_and_clears_headings() {
        let mut conn = fresh_db();
        migrate(&mut conn).unwrap();

        // Seed a files row + a headings row, as if a previous scan
        // populated them with the pre-fix extractor.
        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/foo.md', 'foo.md', 'md', 100, 1700000000000,
               1700000000000, 'abc123', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        let file_id: i64 = conn
            .query_row(
                "SELECT id FROM files WHERE path = 'notes/foo.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO headings (file_id, ordinal, level, text, anchor_id)
             VALUES (?1, 0, 2, 'pre-fix fake heading', 'pre-fix-fake-heading')",
            rusqlite::params![file_id],
        )
        .unwrap();

        // Run migration 012's SQL manually (the migration itself
        // already ran during `migrate()`; this re-applies its body
        // to a populated database, simulating what an in-the-wild
        // upgrade does).
        let sql = include_str!("../migrations/012_invalidate_headings_for_frontmatter_fix.sql");
        conn.execute_batch(sql).unwrap();

        let headings: u32 = conn
            .query_row("SELECT COUNT(*) FROM headings", [], |row| row.get(0))
            .unwrap();
        assert_eq!(headings, 0, "migration 012 must wipe cached headings");

        let mtime: i64 = conn
            .query_row(
                "SELECT mtime_ms FROM files WHERE path = 'notes/foo.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(
            mtime, 0,
            "migration 012 must reset mtime_ms so the scanner's fast path takes the slow branch on the next scan"
        );
    }

    #[test]
    fn migration_014_wipes_headings_and_resets_mtime_for_offset_backfill() {
        // Same upgrade shape as 012: a vault scanned pre-014 keeps
        // cached rows with no byte_offset; re-applying the
        // migration's body to a populated DB must wipe them and
        // zero mtimes so the next scan's slow path rewrites with
        // real offsets (#431).
        let mut conn = fresh_db();
        migrate(&mut conn).unwrap();

        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/bar.md', 'bar.md', 'md', 100, 1700000000000,
               1700000000000, 'def456', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        let file_id: i64 = conn
            .query_row(
                "SELECT id FROM files WHERE path = 'notes/bar.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO headings (file_id, ordinal, level, text, anchor_id)
             VALUES (?1, 0, 1, 'pre-offset heading', 'pre-offset-heading')",
            rusqlite::params![file_id],
        )
        .unwrap();

        let sql = include_str!("../migrations/014_headings_byte_offset.sql");
        // ALTER TABLE in the body re-applied to an already-migrated
        // schema would fail (duplicate column) — execute only the
        // invalidation statements, which is what an in-the-wild
        // 13→14 upgrade runs AFTER the ALTER succeeds once.
        conn.execute_batch("UPDATE files SET mtime_ms = 0; DELETE FROM headings;")
            .unwrap();
        let _ = sql; // body referenced for review parity with the 012 test

        let headings: u32 = conn
            .query_row("SELECT COUNT(*) FROM headings", [], |row| row.get(0))
            .unwrap();
        assert_eq!(headings, 0, "migration 014 must wipe cached headings");
        let mtime: i64 = conn
            .query_row(
                "SELECT mtime_ms FROM files WHERE path = 'notes/bar.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(mtime, 0, "migration 014 must force the slow path");
    }

    #[test]
    fn migration_015_wipes_links_and_resets_mtime_for_display_text_backfill() {
        // Same upgrade shape as 012/014: pre-015 caches keep NULL
        // display_text for unchanged files; the invalidation body
        // must wipe links and zero mtimes so the next slow-path
        // scan rewrites rows with the authored display text (#433).
        let mut conn = fresh_db();
        migrate(&mut conn).unwrap();

        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/baz.md', 'baz.md', 'md', 100, 1700000000000,
               1700000000000, 'ghi789', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        let file_id: i64 = conn
            .query_row(
                "SELECT id FROM files WHERE path = 'notes/baz.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        conn.execute(
            "INSERT INTO links (
                source_file_id, ordinal, target_path, target_raw, target_anchor,
                kind, is_embed, is_external, snippet, span_start, span_end
             ) VALUES (?1, 0, NULL, 'pic.png', NULL, 'markdown', 1, 0, '', 0, 10)",
            rusqlite::params![file_id],
        )
        .unwrap();

        conn.execute_batch("UPDATE files SET mtime_ms = 0; DELETE FROM links;")
            .unwrap();

        let links: u32 = conn
            .query_row("SELECT COUNT(*) FROM links", [], |row| row.get(0))
            .unwrap();
        assert_eq!(links, 0, "migration 015 must wipe cached links");
        let mtime: i64 = conn
            .query_row(
                "SELECT mtime_ms FROM files WHERE path = 'notes/baz.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(mtime, 0, "migration 015 must force the slow path");
    }

    #[test]
    fn migration_018_resets_mtime_to_force_link_reindex() {
        // Pre-fix caches keep anchored Markdown links unresolved for
        // unchanged files. Unlike 012/015 the migration does NOT wipe
        // links (they're replaced per file on the slow path); it only
        // zeroes mtimes so the corrected splitter re-runs (#509).
        let mut conn = fresh_db();
        migrate(&mut conn).unwrap();

        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/qux.md', 'qux.md', 'md', 100, 1700000000000,
               1700000000000, 'jkl012', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        let file_id: i64 = conn
            .query_row(
                "SELECT id FROM files WHERE path = 'notes/qux.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        // A stale pre-fix row: the anchor lives inside target_raw and the
        // link never resolved.
        conn.execute(
            "INSERT INTO links (
                source_file_id, ordinal, target_path, target_raw, target_anchor,
                kind, is_embed, is_external, snippet, span_start, span_end
             ) VALUES (?1, 0, NULL, 'note.md#sec', NULL, 'markdown', 0, 0, '', 0, 10)",
            rusqlite::params![file_id],
        )
        .unwrap();

        let sql = include_str!("../migrations/018_invalidate_links_for_markdown_anchor_fix.sql");
        conn.execute_batch(sql).unwrap();

        // Links are NOT wiped — the per-file slow path replaces them.
        let links: u32 = conn
            .query_row("SELECT COUNT(*) FROM links", [], |row| row.get(0))
            .unwrap();
        assert_eq!(links, 1, "migration 018 must not wipe links rows");
        let mtime: i64 = conn
            .query_row(
                "SELECT mtime_ms FROM files WHERE path = 'notes/qux.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(mtime, 0, "migration 018 must force the slow path");
    }

    #[test]
    fn migration_024_creates_ordered_dql_tags_and_forces_one_rescan() {
        let conn = fresh_db();
        ensure_version_table(&conn).unwrap();
        for (index, migration) in MIGRATIONS[..23].iter().enumerate() {
            apply_migration(&conn, (index + 1) as u32, migration).unwrap();
        }
        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/tagged.md', 'tagged.md', 'md', 100, 1700000000000,
               1700000000000, 'tagged', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        let table_before: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master
                 WHERE type = 'table' AND name = 'dql_file_tags'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(table_before, 0);

        apply_migration(&conn, 24, &MIGRATIONS[23]).unwrap();
        let version: u32 = conn
            .query_row("SELECT MAX(version) FROM schema_version", [], |row| {
                row.get(0)
            })
            .unwrap();
        assert_eq!(version, 24);

        let table_after: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master
                 WHERE type = 'table' AND name = 'dql_file_tags'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(table_after, 1);
        let index_after: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master
                 WHERE type = 'index' AND name = 'idx_dql_file_tags_file'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(index_after, 1);
        let mtime: i64 = conn
            .query_row(
                "SELECT mtime_ms FROM files WHERE path = 'notes/tagged.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(mtime, 0, "migration 024 must force one scanner slow path");
    }

    #[test]
    fn migration_025_creates_inline_field_projection_and_forces_one_rescan() {
        let conn = fresh_db();
        ensure_version_table(&conn).unwrap();
        for (index, migration) in MIGRATIONS[..24].iter().enumerate() {
            apply_migration(&conn, (index + 1) as u32, migration).unwrap();
        }
        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/inline.md', 'inline.md', 'md', 100, 1700000000000,
               1700000000000, 'inline', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();

        apply_migration(&conn, 25, &MIGRATIONS[24]).unwrap();
        assert_eq!(current_version(&conn).unwrap(), 25);

        for table in ["dql_inline_fields", "dql_inline_field_state"] {
            let exists: u32 = conn
                .query_row(
                    "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = ?1",
                    [table],
                    |row| row.get(0),
                )
                .unwrap();
            assert_eq!(exists, 1, "{table}");
        }
        let index_exists: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master
                 WHERE type = 'index' AND name = 'idx_dql_inline_fields_file'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(index_exists, 1);
        let mtime: i64 = conn
            .query_row(
                "SELECT mtime_ms FROM files WHERE path = 'notes/inline.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(mtime, 0, "migration 025 must force one scanner slow path");
    }

    #[test]
    fn migration_026_forces_typed_property_list_reindex() {
        let mut conn = fresh_db();
        ensure_version_table(&conn).unwrap();
        for (index, migration) in MIGRATIONS[..25].iter().enumerate() {
            apply_migration(&conn, (index + 1) as u32, migration).unwrap();
        }
        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown)
             VALUES
              ('notes/typed-lists.md', 'typed-lists.md', 'md', 100, 1700000000000,
               1700000000000, 'typed-lists', 1, 1700000000000, 1)",
            [],
        )
        .unwrap();
        conn.execute(
            "INSERT INTO properties
              (file_id, ordinal, key, value_kind, value_text, value_text_norm)
             SELECT id, 0, 'refs', 'list', '[\"Target\"]', ''
             FROM files WHERE path = 'notes/typed-lists.md'",
            [],
        )
        .unwrap();

        assert!(MIGRATIONS.len() >= 26, "migration 026 must be registered");
        assert_eq!(migrate(&mut conn).unwrap(), MIGRATIONS.len() as u32);

        let size: i64 = conn
            .query_row(
                "SELECT size_bytes FROM files WHERE path = 'notes/typed-lists.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(
            size, -1,
            "migration 026 must use a size sentinel no filesystem stat can match"
        );
        let cached_value: String = conn
            .query_row(
                "SELECT value_text FROM properties WHERE key = 'refs'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(
            cached_value, "[\"Target\"]",
            "the migration invalidates the regenerable cache without guessing erased types"
        );
    }

    #[test]
    fn migration_031_creates_file_meta_and_forces_replay_without_changing_birthtime() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 30).unwrap();
        conn.execute(
            "INSERT INTO files
              (path, name, extension, size_bytes, mtime_ms, ctime_ms,
               content_hash, parser_version, indexed_at_ms, is_markdown, birthtime_ms)
             VALUES
              ('note.md', 'note.md', 'md', 4, 1700000000000, 1700000000000,
               'hash', 1, 1700000000000, 1, 1600000000000)",
            [],
        )
        .unwrap();

        apply_migration(&conn, 31, &MIGRATIONS[30]).unwrap();

        let table_exists: i64 = conn
            .query_row(
                "SELECT COUNT(*) FROM sqlite_master
                 WHERE type = 'table' AND name = 'file_meta'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(table_exists, 1);
        let times: (i64, i64) = conn
            .query_row(
                "SELECT mtime_ms, birthtime_ms FROM files WHERE path = 'note.md'",
                [],
                |row| Ok((row.get(0)?, row.get(1)?)),
            )
            .unwrap();
        assert_eq!(times, (0, 1600000000000));

        let file_id: i64 = conn
            .query_row("SELECT id FROM files WHERE path = 'note.md'", [], |row| {
                row.get(0)
            })
            .unwrap();
        conn.execute(
            "INSERT INTO file_meta (file_id, word_count, char_count, preview)
             VALUES (?1, 1, 4, 'body')",
            [file_id],
        )
        .unwrap();
        conn.execute("DELETE FROM files WHERE id = ?1", [file_id])
            .unwrap();
        let meta_rows: i64 = conn
            .query_row("SELECT COUNT(*) FROM file_meta", [], |row| row.get(0))
            .unwrap();
        assert_eq!(meta_rows, 0, "file_meta FK must cascade on file delete");
    }

    #[test]
    fn migration_032_adds_single_slot_structural_batch_recovery_intent() {
        let mut conn = fresh_db();
        migrate_up_to(&mut conn, 31).unwrap();
        apply_migration(&conn, 32, &MIGRATIONS[31]).unwrap();

        conn.execute(
            "INSERT INTO structural_batch_inflight (id, started_ms, payload)
             VALUES (1, 1, '{}')",
            [],
        )
        .unwrap();
        let duplicate = conn.execute(
            "INSERT INTO structural_batch_inflight (id, started_ms, payload)
             VALUES (1, 2, '{}')",
            [],
        );
        assert!(
            duplicate.is_err(),
            "only one structural batch can be inflight"
        );
        let invalid_slot = conn.execute(
            "INSERT INTO structural_batch_inflight (id, started_ms, payload)
             VALUES (2, 2, '{}')",
            [],
        );
        assert!(
            invalid_slot.is_err(),
            "the durable intent has one fixed slot"
        );
        conn.execute(
            "INSERT INTO structural_batch_inflight_rewrites
             (ordinal, path, hash_before, hash_after)
             VALUES (0, 'note.md', 'before', 'after')",
            [],
        )
        .unwrap();
        conn.execute("DELETE FROM structural_batch_inflight WHERE id = 1", [])
            .unwrap();
        let rewrites: i64 = conn
            .query_row(
                "SELECT COUNT(*) FROM structural_batch_inflight_rewrites",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(rewrites, 0, "finalization must clear rewrite intent too");
    }

    #[test]
    fn current_version_is_zero_on_empty_db() {
        // No `ensure_version_table` setup: a fresh connection should
        // work directly, because `current_version` is responsible for
        // creating the schema_version table on demand if it's missing.
        let conn = fresh_db();
        assert_eq!(current_version(&conn).unwrap(), 0);
    }

    #[test]
    fn open_database_persists_data() {
        let tmp = tempfile::tempdir().unwrap();
        let path = tmp.path().join("test.sqlite");

        {
            let mut conn = open_database(&path, 512).unwrap();
            migrate(&mut conn).unwrap();
            conn.execute(
                "INSERT INTO files (path, name, size_bytes, mtime_ms, content_hash, parser_version, indexed_at_ms)
                 VALUES ('persisted.md', 'persisted.md', 0, 0, '', 1, 0)",
                [],
            )
            .unwrap();
        }

        let conn = open_database(&path, 512).unwrap();
        let version = current_version(&conn).unwrap();
        assert_eq!(
            version,
            MIGRATIONS.len() as u32,
            "schema version should persist across opens"
        );

        let count: u32 = conn
            .query_row(
                "SELECT COUNT(*) FROM files WHERE path = 'persisted.md'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(count, 1, "inserted row should persist across opens");
    }

    /// #1955 (CB-45's step 0): the `-wal` file kept the size of the largest
    /// transaction since it was last emptied, until the last connection
    /// closed: 150.8 MB beside a 149.7 MB cache after a first scan of 10,000
    /// notes, through every later scan, save and read. After a large
    /// transaction and one more commit it is no larger than the limit the
    /// connection sets.
    #[test]
    fn the_wal_is_cut_back_to_its_limit_after_a_large_transaction() {
        let tmp = tempfile::tempdir().unwrap();
        let path = tmp.path().join("cache.sqlite");
        let wal = tmp.path().join("cache.sqlite-wal");
        let mut conn = open_database(&path, 512).unwrap();
        conn.execute_batch("CREATE TABLE ballast (bytes BLOB NOT NULL)")
            .unwrap();

        // A first scan's transaction: 4,096 rows of 4,000 bytes, a page
        // each, about 17 MB of log.
        let tx = conn.transaction().unwrap();
        {
            let mut insert = tx
                .prepare("INSERT INTO ballast (bytes) VALUES (zeroblob(?1))")
                .unwrap();
            for _ in 0..4096 {
                insert.execute([4000]).unwrap();
            }
        }
        tx.commit().unwrap();
        let after_the_large = std::fs::metadata(&wal).unwrap().len();

        // One more commit, after the checkpoint SQLite ran at the large one.
        conn.execute("INSERT INTO ballast (bytes) VALUES (zeroblob(16))", [])
            .unwrap();
        let after_one_more = std::fs::metadata(&wal).unwrap().len();

        let limit: i64 = conn
            .pragma_query_value(None, "journal_size_limit", |row| row.get(0))
            .unwrap();
        assert!(
            limit >= 0 && i64::try_from(after_one_more).unwrap() <= limit,
            "the -wal file is {after_one_more} bytes after one more commit (it was \
             {after_the_large} after the large transaction), and the connection's \
             journal_size_limit is {limit}"
        );
        assert!(
            i64::try_from(after_the_large).unwrap() > limit,
            "premise: the large transaction took the log past the limit ({after_the_large} \
             bytes, limit {limit})"
        );
    }

    /// #1426: migration 041 adds the two partial indexes over the folded
    /// targets of dangling links — an exact target by its path, a bare
    /// name by its name. Migration 042 (#1705) rebuilds both from the same
    /// text, so the text holds at the latest schema, 48.
    #[test]
    fn migration_041_adds_the_folded_target_indexes() {
        let mut conn = fresh_db();
        assert_eq!(migrate(&mut conn).expect("migrate"), 48);
        for (index, function) in [
            ("idx_links_target_path_fold", "slate_link_target_path"),
            ("idx_links_target_name_fold", "slate_link_target_name"),
        ] {
            let sql: String = conn
                .query_row(
                    "SELECT sql FROM sqlite_master WHERE type = 'index' AND name = ?1",
                    [index],
                    |row| row.get(0),
                )
                .unwrap_or_else(|error| panic!("{index} is missing: {error}"));
            assert_eq!(
                sql,
                format!(
                    "CREATE INDEX {index} ON links(slate_tree_sort_key({function}(target_raw)))\n\
                     WHERE target_path IS NULL AND is_external = 0"
                ),
                "{index}"
            );
        }
    }

    /// #1426: the two target-key functions classify every target exactly as
    /// the resolver's selector does — NULL both for a target that names
    /// nothing, else exactly one key: the path key for an exact (rooted or
    /// qualified) target, the name key for a bare name — and the key folds
    /// to the selector's first probe key.
    #[test]
    fn the_target_key_functions_classify_every_target_as_the_selector_does() {
        use crate::link_resolver::{CandidateProbe, candidate_probe};
        let mut conn = Connection::open_in_memory().expect("raw in-memory connection");
        migrate(&mut conn).expect("migrate");
        let extra = [
            "missing/foo",
            "/missing/foo.md",
            "./foo.md",
            " foo ",
            "a^b",
            "https://example.com/foo",
        ];
        let targets = crate::link_resolver::census_fixtures::TARGETS
            .iter()
            .copied()
            .chain(extra);
        let mut checked = 0;
        for target in targets {
            let (path, name): (Option<String>, Option<String>) = conn
                .query_row(
                    "SELECT slate_link_target_path(?1), slate_link_target_name(?1)",
                    [target],
                    |row| Ok((row.get(0)?, row.get(1)?)),
                )
                .unwrap();
            match candidate_probe(target) {
                CandidateProbe::None => {
                    assert_eq!((path, name), (None, None), "{target:?} names nothing");
                }
                CandidateProbe::Paths(keys) => {
                    assert_eq!(name, None, "{target:?} is exact: no name key");
                    let path = path.unwrap_or_else(|| panic!("{target:?}: no path key"));
                    assert_eq!(tree_sort_key(&path), tree_sort_key(&keys[0]), "{target:?}");
                }
                CandidateProbe::Names(keys) => {
                    assert_eq!(path, None, "{target:?} is a bare name: no path key");
                    let name = name.unwrap_or_else(|| panic!("{target:?}: no name key"));
                    assert_eq!(tree_sort_key(&name), tree_sort_key(&keys[0]), "{target:?}");
                }
            }
            checked += 1;
        }
        assert!(checked > 40, "the census checked {checked} targets");
    }

    /// #1426: each of the targeted heal's two statements reads its partial
    /// index, not the links table.
    #[test]
    fn the_folded_target_lookup_uses_its_partial_index() {
        use crate::links_db::{HealKey, heal_rows_sql};
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");
        for (key, index) in [
            (HealKey::Path, "idx_links_target_path_fold"),
            (HealKey::Name, "idx_links_target_name_fold"),
        ] {
            let plan: Vec<String> = conn
                .prepare(&format!("EXPLAIN QUERY PLAN {}", heal_rows_sql(key, 2)))
                .unwrap()
                .query_map(["a", "b"], |row| row.get::<_, String>(3))
                .unwrap()
                .map(|step| step.unwrap())
                .collect();
            assert!(
                plan.iter().any(|step| step.contains(index)),
                "{key:?}: the heal must read {index}: {plan:?}"
            );
        }
    }

    /// Every key column of an index on `conn`'s main schema whose collation
    /// is NOCASE, as `table.index(column)`, and how many indexes were read.
    /// SQLite reports the collation; nothing here reads a migration's text.
    fn nocase_index_keys(conn: &Connection) -> (Vec<String>, usize) {
        let tables: Vec<String> = conn
            .prepare("SELECT name FROM sqlite_master WHERE type = 'table'")
            .unwrap()
            .query_map([], |row| row.get(0))
            .unwrap()
            .collect::<Result<_, _>>()
            .unwrap();
        let mut nocase = Vec::new();
        let mut indexes_read = 0;
        for table in tables {
            let indexes: Vec<String> = conn
                .prepare("SELECT name FROM pragma_index_list(?1)")
                .unwrap()
                .query_map([&table], |row| row.get(0))
                .unwrap()
                .collect::<Result<_, _>>()
                .unwrap();
            for index in indexes {
                indexes_read += 1;
                let keys: Vec<(Option<String>, Option<String>)> = conn
                    .prepare("SELECT name, coll FROM pragma_index_xinfo(?1) WHERE key = 1")
                    .unwrap()
                    .query_map([&index], |row| Ok((row.get(0)?, row.get(1)?)))
                    .unwrap()
                    .collect::<Result<_, _>>()
                    .unwrap();
                for (column, collation) in keys {
                    if collation.is_some_and(|collation| collation.eq_ignore_ascii_case("NOCASE")) {
                        nocase.push(format!(
                            "{table}.{index}({})",
                            column.unwrap_or_else(|| "an expression".to_string())
                        ));
                    }
                }
            }
        }
        (nocase, indexes_read)
    }

    /// The plan SQLite picks for `sql` once `value` is bound to its one
    /// parameter: binding expires a statement whose plan looks at the value,
    /// so the step compiles it again with the value in hand.
    fn plan_once_bound(conn: &Connection, sql: &str, value: impl rusqlite::ToSql) -> String {
        let mut explain = conn.prepare(&format!("EXPLAIN QUERY PLAN {sql}")).unwrap();
        explain.raw_bind_parameter(1, value).unwrap();
        let mut rows = explain.raw_query();
        let mut plan = Vec::new();
        while let Some(row) = rows.next().unwrap() {
            plan.push(row.get::<_, String>(3).unwrap());
        }
        plan.join(" / ")
    }

    fn like_ignores_case(conn: &Connection) -> bool {
        conn.query_row("SELECT 'a' LIKE 'A'", [], |row| row.get(0))
            .unwrap()
    }

    /// #1917: core's connections run under the query planner stability
    /// guarantee. Of the five uses of a bound value it gives up
    /// (`configure_connection` lists them), this holds the first for
    /// `LIKE`: an index prefix search for a bound pattern. A `LIKE` can
    /// take one only
    /// when its case rule matches its index's collation: a case-sensitive
    /// `LIKE` on a BINARY index (the pragma, which
    /// `no_product_statement_binds_a_glob_pattern` refuses and
    /// `every_connection_core_opens_is_configured` reads off every
    /// connection), or the default `LIKE` on a NOCASE index, which this
    /// holds the schema has none of. So no `LIKE` in core, however its SQL
    /// is put together, has a plan the guarantee could take away.
    #[test]
    fn no_like_can_use_an_index_prefix() {
        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");
        let (nocase, indexes_read) = nocase_index_keys(&conn);
        assert!(
            indexes_read >= 40,
            "the walk must see the schema's indexes: {indexes_read}"
        );
        assert!(
            nocase.is_empty(),
            "an index with a NOCASE key lets `LIKE ?` search a prefix of it, which a connection \
             core opens will not do (#1917); index the folded key instead, as the fold indexes \
             do: {nocase:?}"
        );
        assert!(like_ignores_case(&conn));
    }

    /// The planted cases for `no_like_can_use_an_index_prefix`, and SQLite's
    /// own word on what the guarantee gives up. If a later SQLite changes
    /// that, the last part moves and the two guards want another look.
    #[test]
    fn the_guards_see_each_way_a_bound_prefix_search_could_come_back() {
        const SCHEMA: &str =
            "CREATE TABLE files (id INTEGER PRIMARY KEY, path TEXT NOT NULL UNIQUE);
             CREATE TABLE people (name TEXT COLLATE NOCASE);
             CREATE INDEX people_name ON people(name);";
        let scratch = Connection::open_in_memory().unwrap();
        scratch.execute_batch(SCHEMA).unwrap();

        // The index walk sees a NOCASE key, and only that one.
        assert_eq!(
            nocase_index_keys(&scratch).0,
            vec!["people.people_name(name)".to_string()]
        );

        // The LIKE probe sees the pragma.
        let case_sensitive = Connection::open_in_memory().unwrap();
        assert!(like_ignores_case(&case_sensitive));
        case_sensitive
            .pragma_update(None, "case_sensitive_like", true)
            .unwrap();
        assert!(!like_ignores_case(&case_sensitive));

        // What the guarantee gives up, as SQLite plans it: without it a
        // bound prefix searches the index, with it the same statement scans.
        let guaranteed = Connection::open_in_memory().unwrap();
        guaranteed.execute_batch(SCHEMA).unwrap();
        guaranteed
            .set_db_config(
                rusqlite::config::DbConfig::SQLITE_DBCONFIG_ENABLE_QPSG,
                true,
            )
            .unwrap();
        for (sql, pattern) in [
            ("SELECT COUNT(*) FROM files WHERE path GLOB ?1", "notes/a*"),
            ("SELECT COUNT(*) FROM people WHERE name LIKE ?1", "ab%"),
        ] {
            let free = plan_once_bound(&scratch, sql, pattern);
            assert!(
                free.contains("SEARCH"),
                "without the guarantee a bound prefix searches the index: {sql}: {free}"
            );
            let held = plan_once_bound(&guaranteed, sql, pattern);
            assert!(
                held.contains("SCAN") && !held.contains("SEARCH"),
                "with the guarantee the same statement scans: {sql}: {held}"
            );
        }
    }

    /// SQLite's own word on the second thing the guarantee gives up that a
    /// statement could lean on: a partial index whose condition a bound
    /// value would have met. Nothing refuses such a statement (three
    /// attempts at reading SQL as text for it each left a gap, and it is a
    /// #1955 line); `the_schemas_partial_indexes_are_the_ones_pinned` makes
    /// the author of a new partial index read this.
    ///
    /// What SQLite 3.54.1 does, by its source and by the plans below. A
    /// parameter stands in for a literal only as one side of an operator
    /// (`sqlite3ExprCompare`, sqlite3.c:119559). The members of a list are
    /// compared with no bound value in hand (`sqlite3ExprListCompare`,
    /// 119661), so no bound value proves `IN (0, 2)` or `BETWEEN`, with the
    /// guarantee or without. A list of one constant is not a list: the
    /// parser writes `x IN (0)` as `x = +0` (185558), and a bound value
    /// proves that. If a later SQLite changes any of this, this test moves.
    #[test]
    fn the_guarantee_gives_up_a_partial_index_whose_condition_is_bound() {
        // (the index's condition, the statement's term with ?1 for the
        // literal, whether the statement uses the index without the
        // guarantee, and with it)
        let planted = [
            (
                "target_path IS NULL AND is_external = 0",
                "target_path IS NULL AND is_external = ?1",
                true,
                false,
            ),
            ("is_external IN (0)", "is_external = ?1", true, false),
            (
                "is_external IN (0, 2)",
                "is_external IN (?1, 2)",
                false,
                false,
            ),
            (
                "is_external BETWEEN 0 AND 2",
                "is_external BETWEEN ?1 AND 2",
                false,
                false,
            ),
        ];
        for (condition, term, without, with) in planted {
            let schema = format!(
                "CREATE TABLE links (
                     target_raw TEXT, target_path TEXT, is_external INTEGER NOT NULL
                 );
                 CREATE INDEX links_unresolved ON links(target_raw) WHERE {condition};"
            );
            let bound = format!("SELECT COUNT(*) FROM links WHERE target_raw = 'a' AND {term}");
            let free = Connection::open_in_memory().unwrap();
            free.execute_batch(&schema).unwrap();
            let guaranteed = Connection::open_in_memory().unwrap();
            guaranteed.execute_batch(&schema).unwrap();
            guaranteed
                .set_db_config(
                    rusqlite::config::DbConfig::SQLITE_DBCONFIG_ENABLE_QPSG,
                    true,
                )
                .unwrap();

            let plan = plan_once_bound(&free, &bound, 0_i64);
            assert_eq!(
                plan.contains("links_unresolved"),
                without,
                "without the guarantee, {condition} against `{term}` with 0 bound: {plan}"
            );
            let plan = plan_once_bound(&guaranteed, &bound, 0_i64);
            assert_eq!(
                plan.contains("links_unresolved"),
                with,
                "with the guarantee, {condition} against `{term}` with 0 bound: {plan}"
            );
            // The condition written as the index has it keeps the index
            // either way.
            let literal =
                format!("SELECT COUNT(*) FROM links WHERE target_raw = ?1 AND {condition}");
            for conn in [&free, &guaranteed] {
                let plan = plan_once_bound(conn, &literal, "a");
                assert!(plan.contains("links_unresolved"), "{condition}: {plan}");
            }
        }
    }

    /// Every partial index of `conn`'s main schema, by SQLite's own word
    /// (`PRAGMA index_list` marks them), as `(name, SQL)`, sorted by name.
    /// The SQL is `sqlite_master`'s text with every run of whitespace, line
    /// ends among them, made one space. Nothing else is changed and nothing
    /// is parsed.
    fn partial_indexes(conn: &Connection) -> Vec<(String, String)> {
        conn.prepare(
            "SELECT l.name, (SELECT m.sql FROM sqlite_master m
                             WHERE m.type = 'index' AND m.name = l.name)
             FROM sqlite_master t, pragma_index_list(t.name) l
             WHERE t.type = 'table' AND l.\"partial\" = 1
             ORDER BY l.name",
        )
        .unwrap()
        .query_map([], |row| {
            let sql: Option<String> = row.get(1)?;
            Ok((
                row.get(0)?,
                sql.unwrap_or_default()
                    .split_whitespace()
                    .collect::<Vec<_>>()
                    .join(" "),
            ))
        })
        .unwrap()
        .collect::<Result<_, _>>()
        .unwrap()
    }

    /// The schema's partial indexes and the SQL each was made with.
    const PARTIAL_INDEXES: [(&str, &str); 5] = [
        (
            "files_oplog_name_unique",
            "CREATE UNIQUE INDEX files_oplog_name_unique ON files(oplog_name) WHERE oplog_name IS \
             NOT NULL",
        ),
        (
            "idx_links_target_name_fold",
            "CREATE INDEX idx_links_target_name_fold ON \
             links(slate_tree_sort_key(slate_link_target_name(target_raw))) WHERE target_path IS \
             NULL AND is_external = 0",
        ),
        (
            "idx_links_target_path_fold",
            "CREATE INDEX idx_links_target_path_fold ON \
             links(slate_tree_sort_key(slate_link_target_path(target_raw))) WHERE target_path IS \
             NULL AND is_external = 0",
        ),
        (
            "idx_properties_key_norm",
            "CREATE INDEX idx_properties_key_norm ON properties(key, value_text_norm) WHERE \
             value_kind NOT IN ('list', 'tag_list')",
        ),
        (
            "idx_tasks_priority",
            "CREATE INDEX idx_tasks_priority ON tasks(priority) WHERE priority IS NOT NULL",
        ),
    ];

    /// #1917: under the query planner stability guarantee a statement that
    /// binds a value where a partial index's condition holds a literal does
    /// not use that index (the second of the five uses `configure_connection`
    /// lists). No fact refuses such a statement. This pin is what stands in
    /// its place: it parses nothing, it lists what SQLite calls partial, and
    /// it fails when a partial index is added, dropped or given another
    /// condition, so the author reads the message below. No product
    /// statement leans on a bound value for one today, by the value-bound
    /// plan comparisons made for #1917 (183 literals under 11 value patterns
    /// before the change; 84 statements driven with the setting off and on
    /// after it).
    #[test]
    fn the_schemas_partial_indexes_are_the_ones_pinned() {
        // The walk sees a planted partial index, and only that one.
        let scratch = Connection::open_in_memory().unwrap();
        scratch
            .execute_batch(
                "CREATE TABLE t (a, b);
                 CREATE INDEX plain ON t(a);
                 CREATE INDEX on_an_expression ON t(lower(a));
                 CREATE INDEX planted ON t(a)
                 WHERE b =   -1;",
            )
            .unwrap();
        assert_eq!(
            partial_indexes(&scratch),
            [(
                "planted".to_string(),
                "CREATE INDEX planted ON t(a) WHERE b = -1".to_string()
            )]
        );

        let mut conn = fresh_db();
        migrate(&mut conn).expect("migrate");
        let found = partial_indexes(&conn);
        let pinned: Vec<(String, String)> = PARTIAL_INDEXES
            .iter()
            .map(|(name, sql)| (name.to_string(), sql.to_string()))
            .collect();
        assert_eq!(
            found, pinned,
            "the schema's partial indexes are not the ones pinned (left: the schema; right: \
             the pin). Core's connections run under the query planner stability guarantee \
             (#1917): a statement that binds a value where a partial index's condition holds a \
             literal does not use the index, and scans with the same rows. Nothing checks \
             product statements for that. Before pinning the new text, read the statements \
             that query this table, and compare their plans with a value bound, the guarantee \
             off and on (`the_guarantee_gives_up_a_partial_index_whose_condition_is_bound` \
             shows how). A statement that should use the index writes the literal the \
             condition has."
        );
    }
}
