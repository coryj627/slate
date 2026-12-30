// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Core engine for Slate, an accessibility-first knowledge workspace.
//!
//! The full API surface is documented in
//! `docs/plans/05_locked_architecture_decisions.md`. This crate is currently
//! mid-bootstrap, building Milestone A: SQLite-backed metadata index (`db`
//! module) and the vault filesystem abstraction (`vault` module) plus the
//! pre-existing heading extraction used by the FFI smoke tests.
//!
//! # Diagnostics & the logging facade (#507)
//!
//! Non-fatal, degradation-only diagnostics in this crate route through the
//! [`log`] facade — `log::warn!` / `log::debug!` — never bare `eprintln!`.
//! (A `clippy.toml` `disallowed-macros` entry enforces this: `eprintln!` /
//! `println!` in slate-core is a lint error.) Every call is a **no-op unless
//! a host installs a `log::Log` sink**; that is deliberate. The Mac app
//! installs a stderr sink via `slate_uniffi::init_host_logging`; the `slate`
//! CLI installs none (its stdout/stderr split is a data contract — see that
//! crate's `main.rs`).
//!
//! **Privacy rule — the reason the facade exists.** A library must never
//! decide, on the host's behalf, that a vault-relative path or note name is
//! safe to emit: a `warn!` of `"…failed for notes/Salary negotiation.md"`
//! can leak note titles into host-app stderr or macOS unified logging. So:
//!
//! * **`warn!` messages carry only non-identifying facts** — file ids,
//!   counts, error *kinds*. Never a vault path, note name, or their
//!   `Debug` form.
//! * **When the path genuinely aids debugging, emit it on a *separate*
//!   `debug!` line.** Hosts don't enable debug in release builds, so the
//!   path stays out of shipped logs while remaining available to a
//!   developer who opts in (`init_host_logging(verbose: true)`).

pub mod a11y;
pub mod bases;
pub mod bases_db;
pub mod blocks;
pub mod blocks_db;
pub mod callout;
pub mod canvas;
pub mod canvas_db;
pub mod change_feed;
pub mod citations;
pub mod citations_db;
pub mod code;
pub mod commands;
mod comments;
pub mod db;
pub mod diagram;
pub mod diff;
pub mod doc_buffer;
mod dql_inline_fields_db;
pub mod editor_spans;
pub mod embeds;
mod empty_panels;
pub mod file_meta_db;
mod forward_scan;
pub mod frontmatter;
mod property_key;
pub use property_key::{
    PropertyKeyType, property_key_identity_for_type, property_key_label,
    string_property_key_identity,
};
pub mod graph;
pub mod graph_config;
pub mod graph_layout;
pub mod graph_metrics;
pub mod graph_queries;
pub mod graph_summary;
pub mod history_prefs;
pub mod hot_exit;
mod line_index;
pub mod link_resolver;
pub mod link_rewrite;
pub mod links;
pub mod links_db;
pub mod math;
mod more_panels;
mod name_fold;
pub mod note_syntax;
pub mod oplog;
pub mod oplog_compaction;
pub(crate) mod oplog_events;
pub mod palette;
pub mod properties_db;
pub mod reading;
pub mod search_db;
pub mod session;
pub mod sidebar_filter;
mod sidebar_sort;
pub mod structural;
pub mod structural_batch;
pub mod structured_diff;
pub mod switcher;
pub mod sync_detect;
pub mod tag_tree;
pub mod tags_db;
pub mod tasks;
pub mod tasks_db;
pub mod templates;
pub mod text_buffer;
pub mod trash_confirmation;
pub mod vault;
mod vault_config;
mod window_title;

pub use search_db::{
    QueryHit, QueryResultSet, SNIPPET_HIT_END, SNIPPET_HIT_START, SearchScope, full_text_search,
};
pub use structural_batch::{
    BatchFailureStage, BatchItemFailure, BatchMoveReport, BatchMoveRequest, BatchMoveState,
    BatchPathChange, BatchSkipReason, BatchSkippedItem, BatchTrashRemainder, BatchTrashReport,
    BatchTrashRequest, BatchTrashState, MAX_STRUCTURAL_BATCH_ITEMS, StructuralBatchEnvelope,
    StructuralBatchItem,
};

pub use blocks::{BlockAnchor, BlockKind, extract_blocks};
pub use canvas::CanvasLoadDisposition;
pub use change_feed::{
    CHANGE_FEED_CURSOR_LIVENESS_MS, CHANGE_FEED_MAX_PASSES, CHANGE_FEED_MAX_ROWS,
    CHANGE_FEED_WINDOW_ROW_LIMIT, ChangeCount, ChangeEffect, ChangeEntry, ChangeFeedGap,
    ChangeFeedPage, ChangeFeedStatus, ChangeFeedWindow, ChangeRecord, MAX_CHANGE_FEED_PAGE_LIMIT,
};
pub use citations::bibliography::{
    Author, BibEntry, BibFormat, BibIndex, BibLoadWarning, BibliographyChangeSink,
    BibliographySource, DEFAULT_DEBOUNCE, KeyCollision, LoadResult,
    load_source as load_bibliography_source, merge_sources as merge_bibliography_sources,
    spawn_debouncer as spawn_bibliography_debouncer,
    spawn_debouncer_with_callback as spawn_bibliography_debouncer_with_callback,
};
pub use citations::prefs::{CitationsPrefs, parse_citations_prefs, read_citations_prefs};
pub use citations::render::{
    CslStyle, RenderCache, RenderedCitation, load_style as load_csl_style, render_citation,
    style_from_xml as csl_style_from_xml,
};
pub use citations::{CitationMode, CitationReference, CitedItem, Locator, extract_citations};
pub use commands::{Command, CommandAction, CommandError, CommandRegistry, CommandSection};
pub use diff::diff_to_ops;
pub use embeds::{
    AttachmentBytes, EmbedPreviewResolution, EmbedReadingCard, EmbedResolution,
    EmbedUnresolvedReason, MAX_EMBED_DEPTH, MAX_EMBED_PREVIEW_IMAGE_BYTES, MAX_EMBED_PREVIEW_NODES,
    MAX_EMBED_PREVIEW_TEXT_BYTES, NestedEmbed,
};
pub use frontmatter::{
    NoteParts, NoteSplit, Property, PropertyParseWarning, PropertyValue, compose_note,
    extract_frontmatter, frontmatter_range, frontmatter_top_level_keys, set_property_in_source,
    split_note, split_note_with_offsets, validate_frontmatter_source,
};
pub use history_prefs::HistoryPrefs;
pub use link_resolver::{
    InMemoryVaultIndex, ResolvedLink, VaultIndex, format_wikilink_for_path, resolve_link,
};
pub use links::{LinkAnchor, LinkKind, ParsedLink, extract_links};
pub use links_db::{Backlink, OutgoingLink, UnresolvedLink};
pub use note_syntax::{NoteDialect, NoteSyntax, SyntaxItem, SyntaxKind, note_syntax};
pub use oplog::{
    EditOp, OpAnnotation, OpKind, OpLogEntry, OplogHeader, decode_annotated, decode_edit_batch,
    encode_annotated, encode_edit_batch, reconstruct_at_tail,
};
pub use properties_db::PropertyKeySummary;
pub use reading::{ReadingBlock, ReadingBlockKind, reading_blocks_source};
pub use structured_diff::{DiffOpClass, DiffOperation, StructuredDiff, structured_diff};
pub use sync_detect::{
    DetectedSyncProvider, LiveSyncConfig, LiveSyncConfigStatus, RiskLevel, SyncDetectionReport,
    SyncProviderKind, detect_sync_providers, read_livesync_config,
};
pub use tasks::{TaskItem, extract_tasks};
pub use tasks_db::{TaskFilter, TaskWithLocation};
pub use templates::{
    RenderedTemplate, TemplateContext, TemplateMetadata, TemplatePrompt, TemplateSummary,
    extract_template_metadata, render_template_source,
};
pub use text_buffer::TextBuffer;

pub use empty_panels::{EmptyPanel, EmptyPanelContext, empty_panel_line};
pub use more_panels::more_panels_name;
pub use session::{
    BaseFileSummary, BaseViewStatus, BaseViewSummary, BasesColumn, BasesGroup, BasesResultSet,
    BasesRow, BasesSummaryCell, BasesValue, CancelToken, CanvasApplyResult, CanvasEditorSeed,
    CanvasLoadWarning, CanvasLoadWarningKind, CanvasNeighbor, CanvasOpenInfo, CanvasOutlineRow,
    CanvasPlacement, CanvasRectArg, CanvasSceneEdge, CanvasSceneNode, CanvasSetPlacement,
    CanvasTableRow, CanvasTraceHop, CanvasWhereAmI, ChangesSinceOpen, ColumnRole,
    CreateExclusiveOutcome, CslStyleInfo, Dashboard, DashboardSection, DashboardSectionStatus,
    DashboardSummary, DbCacheStatus, DeletedFileEntry, DirListing, DirListingPage, DirNodeSummary,
    EventErrorCode, ExportFormat, FileChangeEvent, FileChangeKind, FileFilter, FileMetadata,
    FileSummary, IndexPhase, NoteLinkPanels, NoteLoadBundle, NotePartsBundle, NoteTasksPage,
    OpAnnotationSummary, OpenedBase, OutlinePage, Page, Paging, RecoverDeletedOutcome, RemnantLog,
    RenameAffected, RenameFailed, RenameFailureKind, RenameReport, RenameSkipReason, RenameSkipped,
    SaveReport, SavedQuery, SavedQuerySourceSyntax, SavedQuerySummary, ScanProgress,
    ScanProgressListener, ScanReport, SessionConfig, TaskIndexRepairOutcome, VaultEventListener,
    VaultRootIdentity, VaultSession, VersionSummary,
};
pub use session::{
    MARKDOWN_DOCUMENT_EXTENSIONS, MAX_INDEXED_HASH_PATHS, OPENABLE_DOCUMENT_EXTENSIONS,
    SCAN_ERROR_SAMPLES, SkippedFile, TagCount, TagEditReport, WATCH_REARM_ENABLED,
    WATCHER_SENTENCE_SPACING_MS, is_openable_document,
};
pub use sidebar_filter::{
    FilterParseError, SidebarFilterDateWindow, SidebarFilterNamedWindow, SidebarFilterQueryTerm,
    SidebarFilterTerm, SidebarTagFilterActivation, parse_sidebar_filter,
    sidebar_filter_audio_summary, sidebar_filter_date_requirements, sidebar_tag_filter_activation,
    validate_date_windows,
};
pub use sidebar_sort::{
    SIDEBAR_SORT_ORDERS, SidebarSortOrder, sidebar_sort_button_name, sidebar_sort_order_label,
};
pub use tag_tree::{TagTree, TagTreeNode, TagTreePage, TagTreePageEntry};
pub use vault::{
    DirEntry, EntryKind, FileEvent, FileEventSink, FileStat, FsVaultProvider, VaultProvider,
    WatchEnd, WatchHandle, content_hash, route_trash_to_scratch_bin_for_tests,
    scratch_trash_bin_for_tests,
};
pub use window_title::window_title;

use std::path::Path;
use thiserror::Error;

/// Errors produced by the Slate core library's vault-facing API.
#[derive(Debug, Error)]
pub enum VaultError {
    #[error("io error: {0}")]
    Io(#[from] std::io::Error),

    #[error("database error: {0}")]
    Db(#[from] db::DbError),

    #[error("invalid vault-relative path {path:?}: {reason}")]
    InvalidPath { path: String, reason: String },

    #[error("trash operation failed: {message}")]
    Trash { message: String },

    #[error("operation cancelled")]
    Cancelled,

    #[error("file at {path:?} is not valid UTF-8")]
    InvalidUtf8 { path: String },

    #[error("file at {path:?} is {size} bytes, larger than the configured refuse threshold")]
    FileTooLarge { path: String, size: u64 },

    /// A query string the caller supplied was refused. From
    /// `full_text_search` it is a query FTS5 refuses, kept apart from a
    /// corrupt cache (which surfaces as `Db`), and its message is core's
    /// plain sentence (`a11y::SEARCH_QUERY_UNREADABLE`). Other producers
    /// (the sidebar filter, tag edits) carry their own message.
    #[error("invalid search query: {message}")]
    InvalidQuery { message: String },

    /// Caller invoked a code path that isn't implemented in this
    /// build. Distinct from `Cancelled` so retry logic can stop
    /// looping and so logs don't conflate "user pressed Esc" with
    /// "feature not landed yet" (#93 item 2).
    #[error("operation not supported yet: {feature}")]
    Unsupported { feature: String },

    /// Caller passed an argument that doesn't make sense for the
    /// current vault state — e.g. an out-of-range `ordinal` to
    /// `toggle_task_status`, or a multi-character status char. The
    /// file is left untouched.
    #[error("invalid argument: {message}")]
    InvalidArgument { message: String },

    /// The checked Trash request refused before any filesystem mutation.
    #[error("{message}")]
    TrashConfirmationChanged { message: String },
    /// A structural operation changed files but could not complete or safely
    /// compensate. The host must refresh and discard its structural history.
    #[error("{message}")]
    StructuralMutationIncomplete { path: String, message: String },
    /// A structural mutation's destination already exists (case-insensitive
    /// on APFS). There is deliberately no overwrite path (DoD §F).
    #[error("destination already exists: {path}")]
    DestinationExists { path: String },

    /// Returned from `save_text` when an `expected_content_hash` was
    /// supplied and the on-disk file no longer matches it — i.e. an
    /// external writer changed the file between the editor's read
    /// and the editor's save. The current state is surfaced so the
    /// UI can offer "Keep mine / Reload from disk" without re-reading.
    #[error(
        "write conflict: file has been modified since it was read \
         (expected hash {expected_content_hash:?}, current hash {current_content_hash:?})"
    )]
    WriteConflict {
        current_content_hash: String,
        expected_content_hash: String,
        current_mtime_ms: i64,
    },

    /// The bytes LANDED on disk but a post-write step (stat, index
    /// row, intent clear, index commit) failed before the index
    /// committed (W6-1 §E TE-0, IE-6). The write is DURABLE — the
    /// durable write-intent marker repairs the index later — so a
    /// caller must treat this as a commit: retrying the write would
    /// apply the action twice, and recording nothing would lose a
    /// real change. `new_content_hash` is the landed bytes' hash.
    #[error("saved but not indexed: {detail} (new hash {new_content_hash:?})")]
    SavedButUnindexed {
        new_content_hash: String,
        detail: String,
    },

    /// A version operation refused to serve bytes whose hash doesn't
    /// match the requested version (O-3 #541): the log is corrupt or
    /// inconsistent, and the operation failed CLOSED rather than
    /// returning wrong content. Never a silent fallback.
    #[error("history for {path:?} is unavailable: {reason}")]
    HistoryUnavailable { path: String, reason: String },

    /// Returned from `set_property` / `delete_property` /
    /// `rename_property_across_vault` when a file's YAML frontmatter
    /// can't be parsed and we can't safely merge the requested edit.
    /// The user's broken YAML is preserved on disk; the UI can route
    /// the user to fix it manually before retrying.
    #[error("frontmatter at {path:?} is malformed: {reason}")]
    MalformedFrontmatter { path: String, reason: String },

    /// Returned from `citations::bibliography::load_source` when the
    /// configured bibliography source file can't be opened (missing,
    /// permission denied, IO error). Distinct from a successful load
    /// with parse warnings — this is a file-level failure, not a
    /// content-level one.
    #[error("bibliography source {path:?} is unreadable: {reason}")]
    BibSourceUnreadable { path: String, reason: String },

    /// Returned from `citations::render::load_style` when a CSL file
    /// can't be opened OR parsed. Both are user-facing failures that
    /// need the same "this style isn't usable" UI response, so they
    /// share one variant.
    #[error("CSL style {path:?} is unreadable: {reason}")]
    CslStyleUnreadable { path: String, reason: String },

    /// Returned from `citations::prefs::read_citations_prefs` when
    /// `<vault>/.slate/prefs.json` exists but can't be opened OR its
    /// JSON doesn't parse. A missing file is NOT an error — that
    /// path returns default prefs.
    #[error("preferences file {path:?} is unreadable: {reason}")]
    PrefsUnreadable { path: String, reason: String },
}

// Convenience: bare rusqlite errors flow through the `Db` variant so
// `?` works inside session code that calls SQLite directly.
impl From<rusqlite::Error> for VaultError {
    fn from(e: rusqlite::Error) -> Self {
        VaultError::Db(db::DbError::from(e))
    }
}

/// A heading parsed from a Markdown document.
///
/// `ordinal` is the heading's 0-based index within its source file.
/// `anchor_id` is a deterministic slug derived from `text`, deduped
/// within the file so each heading has a unique identifier the UI
/// (and future deep-link URLs) can target.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Heading {
    pub level: u8,
    pub text: String,
    pub ordinal: u32,
    pub anchor_id: String,
    /// Byte offset of the heading's start in the ORIGINAL source
    /// (frontmatter included), so UI surfaces can scroll/park by
    /// position instead of searching for the rendered text — which
    /// misses headings containing inline markup (`## A **bold**
    /// heading` renders as "A bold heading" and never matches the
    /// raw buffer; #431).
    pub byte_offset: u32,
}

/// Read a Markdown file from disk and return its headings in document order.
pub fn read_headings(path: impl AsRef<Path>) -> Result<Vec<Heading>, VaultError> {
    let source = std::fs::read_to_string(path)?;
    Ok(extract_headings(&source))
}

/// Extract headings from a Markdown source string in document order.
///
/// Assigns each heading an `ordinal` (0-based index) and a per-file-
/// unique `anchor_id` slug. Anchor IDs are case-folded ASCII with
/// non-alphanumerics collapsed to `-`; duplicates within a file get a
/// `-2`, `-3` … suffix; an empty slug (heading composed entirely of
/// punctuation, say) falls back to `section`.
///
/// They are the headings of the reading view: none is a table with `---`
/// under it (#2298), and what a comment says is no heading and in none. A
/// heading that holds only a comment is left out.
///
/// # Examples
///
/// ```
/// use slate_core::extract_headings;
///
/// let headings = extract_headings("# Hello\n\n## World");
/// assert_eq!(headings.len(), 2);
/// assert_eq!(headings[0].text, "Hello");
/// assert_eq!(headings[0].anchor_id, "hello");
/// assert_eq!(headings[1].level, 2);
/// ```
pub fn extract_headings(source: &str) -> Vec<Heading> {
    use pulldown_cmark::{Event, Options, Parser, Tag, TagEnd};

    // Skip the YAML frontmatter block so pulldown-cmark doesn't read
    // the closing `---` as a Setext H2 underline for the preceding
    // YAML lines (issue #227 — the outline picked up the entire
    // frontmatter content as a fake heading). `body_after_frontmatter`
    // is a no-op when the file has no detectable frontmatter, so the
    // common plain-Markdown path takes one extra branch and nothing
    // else.
    let body = crate::frontmatter::body_after_frontmatter(source);
    // Offsets from the parser are body-relative; headings live in
    // the original file, so add the frontmatter prefix length back.
    // `body_after_frontmatter` returns a tail slice of `source`.
    let frontmatter_len = source.len() - body.len();
    let hidden = crate::note_syntax::body_without_comments(body);
    let (comments, shown) = match &hidden {
        Some((ranges, plain)) => (ranges.as_slice(), plain.as_str()),
        None => (&[][..], body),
    };
    // Struck text keeps its `~~` here: links to such a heading name it so.
    let options = crate::reading::READING_PARSE_OPTIONS.difference(Options::ENABLE_STRIKETHROUGH);
    let parser = Parser::new_ext(shown, options).into_offset_iter();
    let mut raw: Vec<(u8, String, u32)> = Vec::new();
    let mut current_level: Option<u8> = None;
    let mut current_start: usize = 0;
    let mut current_text = String::new();

    for (event, range) in parser {
        match event {
            Event::Start(Tag::Heading { level, .. }) => {
                // Without its `#`, which a comment hides, the rest is plain text.
                let has_no_mark = shown[range.start..].starts_with('#')
                    && note_syntax::is_in(comments, range.start);
                current_level = (!has_no_mark).then(|| heading_level_to_u8(level));
                current_start = frontmatter_len + range.start;
                current_text.clear();
            }
            Event::End(TagEnd::Heading(_)) => {
                if let Some(level) = current_level.take() {
                    let mut text = std::mem::take(&mut current_text);
                    if !comments.is_empty() && text.contains(note_syntax::FILLER) {
                        text = note_syntax::text_without_filler(&text);
                        // `## #` is an empty heading too.
                        if text.trim_matches(['#', ' ']).is_empty() {
                            continue;
                        }
                    }
                    raw.push((
                        level,
                        text,
                        u32::try_from(current_start).unwrap_or(u32::MAX),
                    ));
                }
            }
            Event::Text(s) if current_level.is_some() && !comments.is_empty() => {
                current_text.push_str(&note_syntax::fill_comments(&s, range.start, comments));
            }
            Event::Text(s) | Event::Code(s) if current_level.is_some() => {
                current_text.push_str(&s);
            }
            Event::SoftBreak | Event::HardBreak if current_level.is_some() => {
                current_text.push(' ');
            }
            _ => {}
        }
    }

    let mut seen: std::collections::HashMap<String, u32> = std::collections::HashMap::new();
    raw.into_iter()
        .enumerate()
        .map(|(idx, (level, text, byte_offset))| {
            let base = slugify(&text);
            let counter = seen.entry(base.clone()).or_insert(0);
            *counter += 1;
            let anchor_id = if *counter == 1 {
                base
            } else {
                format!("{base}-{counter}")
            };
            Heading {
                level,
                text,
                ordinal: idx as u32,
                anchor_id,
                byte_offset,
            }
        })
        .collect()
}

/// Resolve a link anchor against the exact Markdown source a host opened.
///
/// Heading anchors accept either the generated unique slug or authored
/// heading text (case-insensitively); block anchors use the parser's exact
/// persisted block id. The returned offset is always a UTF-8 byte boundary.
pub fn resolve_link_anchor_byte_offset(source: &str, anchor: &LinkAnchor) -> Option<u32> {
    match anchor {
        LinkAnchor::Heading(authored) => {
            let authored = authored.trim();
            let authored_folded = authored.to_lowercase();
            extract_headings(source)
                .into_iter()
                .find(|heading| {
                    heading.anchor_id.eq_ignore_ascii_case(authored)
                        || heading.text.trim().to_lowercase() == authored_folded
                })
                .map(|heading| heading.byte_offset)
        }
        LinkAnchor::Block(block_id) => extract_blocks(source)
            .into_iter()
            .find(|block| block.block_id == *block_id)
            .map(|block| block.byte_start),
    }
}
/// Slugify heading text into an ASCII-only anchor id.
///
/// Lowercase ASCII alphanumerics pass through unchanged; everything
/// else (whitespace, punctuation, non-ASCII) collapses to single `-`
/// runs. Leading / trailing dashes are stripped. An empty result (a
/// heading composed entirely of non-alphanumeric content) falls back
/// to `section` so every heading still gets a usable anchor.
fn slugify(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut prev_dash = true; // suppress leading dash
    for c in text.chars() {
        if c.is_ascii_alphanumeric() {
            for lc in c.to_lowercase() {
                out.push(lc);
            }
            prev_dash = false;
        } else if !prev_dash {
            out.push('-');
            prev_dash = true;
        }
    }
    while out.ends_with('-') {
        out.pop();
    }
    if out.is_empty() {
        "section".to_string()
    } else {
        out
    }
}

fn heading_level_to_u8(level: pulldown_cmark::HeadingLevel) -> u8 {
    use pulldown_cmark::HeadingLevel::*;
    match level {
        H1 => 1,
        H2 => 2,
        H3 => 3,
        H4 => 4,
        H5 => 5,
        H6 => 6,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn h(level: u8, text: &str, ordinal: u32, anchor: &str) -> Heading {
        Heading {
            level,
            text: text.into(),
            ordinal,
            anchor_id: anchor.into(),
            byte_offset: 0,
        }
    }

    /// Zero out byte offsets for shape-comparisons against the
    /// `h()` fixtures — offset correctness has its own dedicated
    /// test below.
    fn sans_offsets(mut v: Vec<Heading>) -> Vec<Heading> {
        for heading in &mut v {
            heading.byte_offset = 0;
        }
        v
    }

    #[test]
    fn extract_headings_records_file_relative_byte_offsets() {
        // #431: offsets must locate the heading in the ORIGINAL
        // source — including inline-markup headings whose rendered
        // text never matches the raw buffer, and frontmatter-bearing
        // files where parser offsets are body-relative.
        let src = "# Plain\n\nbody\n\n## A **bold** heading\n";
        let hs = extract_headings(src);
        assert_eq!(hs.len(), 2);
        assert_eq!(hs[0].byte_offset, 0);
        let bold_at = src.find("## A **bold**").unwrap() as u32;
        assert_eq!(hs[1].byte_offset, bold_at);
        assert_eq!(hs[1].text, "A bold heading");

        let with_fm = "---\ntitle: X\n---\n\n# First\n";
        let hs2 = extract_headings(with_fm);
        assert_eq!(hs2.len(), 1);
        assert_eq!(
            hs2[0].byte_offset,
            with_fm.find("# First").unwrap() as u32,
            "frontmatter prefix must be added back to body-relative offsets"
        );
    }

    #[test]
    fn extracts_simple_headings() {
        let source = "# First\n\n## Second\n\n### Third\n";
        let headings = extract_headings(source);
        assert_eq!(
            sans_offsets(headings),
            vec![
                h(1, "First", 0, "first"),
                h(2, "Second", 1, "second"),
                h(3, "Third", 2, "third"),
            ]
        );
    }

    #[test]
    fn ignores_non_heading_content() {
        let source = "Some text.\n\n# Heading\n\nMore text.\n";
        let headings = extract_headings(source);
        assert_eq!(sans_offsets(headings), vec![h(1, "Heading", 0, "heading")]);
    }

    #[test]
    fn includes_inline_code_text_in_headings() {
        let source = "# Use `cargo test`\n";
        let headings = extract_headings(source);
        assert_eq!(
            sans_offsets(headings),
            vec![h(1, "Use cargo test", 0, "use-cargo-test")]
        );
    }

    #[test]
    fn handles_empty_input() {
        assert_eq!(extract_headings(""), Vec::<Heading>::new());
    }

    #[test]
    fn handles_all_heading_levels() {
        let source = "# h1\n## h2\n### h3\n#### h4\n##### h5\n###### h6\n";
        let headings = extract_headings(source);
        assert_eq!(headings.len(), 6);
        assert_eq!(headings[0].level, 1);
        assert_eq!(headings[5].level, 6);
        assert_eq!(headings[0].ordinal, 0);
        assert_eq!(headings[5].ordinal, 5);
    }

    #[test]
    fn duplicate_heading_text_gets_unique_anchor_ids() {
        let source = "# Notes\n\n# Notes\n\n## Notes\n";
        let headings = extract_headings(source);
        let anchors: Vec<&str> = headings.iter().map(|h| h.anchor_id.as_str()).collect();
        assert_eq!(anchors, vec!["notes", "notes-2", "notes-3"]);
    }

    #[test]
    fn punctuation_only_heading_falls_back_to_section_slug() {
        let source = "# !!!\n\n# ???\n";
        let headings = extract_headings(source);
        assert_eq!(headings[0].anchor_id, "section");
        assert_eq!(headings[1].anchor_id, "section-2");
    }

    #[test]
    fn slug_collapses_punctuation_and_strips_edges() {
        let source = "# Hello,  World!\n";
        let headings = extract_headings(source);
        assert_eq!(headings[0].anchor_id, "hello-world");
    }

    #[test]
    fn slug_lowercases_and_replaces_non_ascii() {
        let source = "# Café Résumé 2026\n";
        let headings = extract_headings(source);
        // Non-ASCII collapses to dashes; the year stays. Slug is
        // deterministic; that's all we promise here.
        assert_eq!(headings[0].anchor_id, "caf-r-sum-2026");
    }

    // --- Frontmatter handling (#227) -------------------------------

    #[test]
    fn skips_yaml_frontmatter_when_extracting_headings() {
        // Without skipping, pulldown-cmark reads the closing `---`
        // as a Setext H2 underline for the preceding YAML lines and
        // produces one giant fake heading containing the concatenated
        // frontmatter content.
        let source = "---\n\
            tags: goal\n\
            alias: Invest in startup\n\
            Type: Wealth\n\
            Progress: 0\n\
            ---\n\n\
            # Real Heading\n\n\
            body text\n";
        let headings = extract_headings(source);
        assert_eq!(
            sans_offsets(headings),
            vec![h(1, "Real Heading", 0, "real-heading")]
        );
    }

    #[test]
    fn frontmatter_skip_preserves_real_h2_setext_after_body_text() {
        // Setext H2 headings (text on one line, `---` underline on
        // the next, no blank line between) inside the body must still
        // extract. The frontmatter skip only affects the leading block.
        let source = "---\nkey: value\n---\n\n\
            Body Setext Heading\n\
            ---\n\n\
            paragraph after\n";
        let headings = extract_headings(source);
        assert_eq!(
            sans_offsets(headings),
            vec![h(2, "Body Setext Heading", 0, "body-setext-heading")]
        );
    }

    #[test]
    fn frontmatter_skip_noop_when_opening_delim_has_no_close() {
        // Degenerate / mid-edit shape: leading `---` with no closing
        // `---` later in the file. `body_after_frontmatter` is a no-op
        // here so we don't accidentally hide content. Today's
        // pulldown-cmark behaviour stands.
        let source = "---\nstill writing the frontmatter\n\n# Real Heading\n";
        let headings = extract_headings(source);
        // The leading `---` is an isolated horizontal rule from
        // pulldown-cmark's POV; the H1 still extracts cleanly.
        assert_eq!(
            sans_offsets(headings),
            vec![h(1, "Real Heading", 0, "real-heading")]
        );
    }

    #[test]
    fn frontmatter_skip_does_not_eat_body_thematic_breaks() {
        // `---` in the body (not part of a Setext underline because
        // a blank line separates it from prior text) is a horizontal
        // rule, not frontmatter. Must not be confused for either.
        let source = "---\nkey: value\n---\n\n\
            # First\n\n\
            ---\n\n\
            # Second\n";
        let headings = extract_headings(source);
        assert_eq!(
            sans_offsets(headings),
            vec![h(1, "First", 0, "first"), h(1, "Second", 1, "second"),]
        );
    }

    #[test]
    fn plain_markdown_without_frontmatter_unaffected() {
        // The fast path: no frontmatter, headings extract as before.
        let source = "# Just a heading\n\nbody\n## Sub\n";
        let headings = extract_headings(source);
        assert_eq!(
            sans_offsets(headings),
            vec![
                h(1, "Just a heading", 0, "just-a-heading"),
                h(2, "Sub", 1, "sub"),
            ]
        );
    }

    /// #2299: `---` on the first two lines is an empty block, with nothing below
    /// them in it.
    #[test]
    fn a_note_that_starts_with_two_delimiters_keeps_its_headings() {
        let source = "---\n---\n# Intro\nNote: keep\n\n---\n# Next\n";
        let headings = extract_headings(source);
        assert_eq!(
            headings[0].byte_offset as usize,
            source.find("# Intro").unwrap()
        );
        assert_eq!(
            sans_offsets(headings),
            vec![h(1, "Intro", 0, "intro"), h(1, "Next", 1, "next")]
        );
    }

    /// #2298: the line under a table is a rule, as the reading view shows it.
    #[test]
    fn a_table_with_dashes_under_it_is_no_heading() {
        for table in [
            "| Name | Score |\n| --- | --- |\n| Ann | 5 |\n---\n",
            "| Name |\n| --- |\n---\n",
            "A | B\n--- | ---\n1 | 2\n---\n",
            "| A |\n| --- |\n| 1 |\n===\n",
            "> | A |\n> | --- |\n> | 1 |\n> ---\n",
        ] {
            assert_eq!(extract_headings(table), vec![], "{table:?}");
        }
        let source = "| Methods |\n| --- |\n| x |\n---\n\n# Methods\n";
        let methods = LinkAnchor::Heading("methods".into());
        assert_eq!(
            sans_offsets(extract_headings(source)),
            vec![h(1, "Methods", 0, "methods")]
        );
        assert_eq!(
            resolve_link_anchor_byte_offset(source, &methods),
            source.find("# Methods").map(|at| at as u32)
        );
    }

    #[test]
    fn a_heading_over_two_lines_keeps_its_words_apart() {
        let headings = extract_headings("Research\nmethods\n===\n");
        assert_eq!(
            sans_offsets(headings),
            vec![h(1, "Research methods", 0, "research-methods")]
        );
    }

    #[test]
    fn a_heading_says_nothing_of_a_comment() {
        let text = |note: &str| -> Vec<String> {
            extract_headings(note).into_iter().map(|h| h.text).collect()
        };
        assert_eq!(text("%%\n# Hidden\n%%\n\n# Shown\n"), ["Shown"]);
        assert_eq!(text("# Head %%secret%% tail\n"), ["Head tail"]);
        assert_eq!(text("# Head %%secret%%\n"), ["Head"]);
        assert_eq!(text("# %%secret%% tail\n"), ["tail"]);
        assert_eq!(text("# one%%secret%%two\n"), ["onetwo"]);
        assert_eq!(text("# %%only%%\n\n# Top\n"), ["Top"]);
        assert_eq!(text("# A %%b ` c%% d `x`\n\n## Two\n"), ["A d x", "Two"]);
        assert_eq!(text("# Use `%%` and `%%`\n"), ["Use %% and %%"]);
        assert_eq!(text("#\n\n# Top %%c%%\n"), ["", "Top"]);
        assert_eq!(text("%%\n## #tag\n- x\n===\n%%\n"), [""; 0]);
        assert_eq!(text("%%\n# a%% b\n\n# Top\n"), ["Top"]);
        assert_eq!(text("## #%%tag%%\n\n# Top\n"), ["Top"]);
        assert_eq!(text("a %%x\ny%% b &amp; \\# c\n===\n"), ["a b & # c"]);
    }

    #[test]
    fn link_anchor_offset_matches_unicode_case_slug_punctuation_and_duplicates() {
        let source =
            "# Über View\n\nfirst\n\n# Hello, World!\n\nsecond\n\n# Destination\n\n# Destination\n";
        assert_eq!(
            resolve_link_anchor_byte_offset(source, &LinkAnchor::Heading("ÜBER VIEW".into())),
            source.find("# Über View").map(|offset| offset as u32)
        );
        assert_eq!(
            resolve_link_anchor_byte_offset(source, &LinkAnchor::Heading("hello-world".into())),
            source.find("# Hello, World!").map(|offset| offset as u32)
        );
        assert_eq!(
            resolve_link_anchor_byte_offset(source, &LinkAnchor::Heading("destination-2".into())),
            source.rfind("# Destination").map(|offset| offset as u32)
        );
    }

    #[test]
    fn link_anchor_offset_uses_exact_block_id_when_bodies_are_identical() {
        let source = "same body ^first\n\nsame body ^wanted\n";
        assert_eq!(
            resolve_link_anchor_byte_offset(source, &LinkAnchor::Block("wanted".into())),
            source.rfind("same body").map(|offset| offset as u32)
        );
    }
}

mod structural_identity;
pub use structural_identity::StructuralIdentity;
