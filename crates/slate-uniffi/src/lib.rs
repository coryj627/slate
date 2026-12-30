// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! FFI bindings for `slate-core` via `uniffi-rs`.
//!
//! This crate wraps the pure-Rust `slate-core` API with uniffi annotations
//! so it can be called from Swift (Mac, iOS) and Kotlin (Android) without
//! hand-written FFI glue.
//!
//! Bootstrap stage: only the heading-extraction primitives are exposed.
//! The full FFI surface (`VaultProvider` trait via callback interfaces,
//! `VaultSession`, operation log, query engine, etc.) will land
//! incrementally per `docs/plans/05_locked_architecture_decisions.md`.

use slate_core as core;

uniffi::setup_scaffolding!();

/// A heading parsed from a Markdown document.
///
/// Mirrored from `slate_core::Heading` so that uniffi can derive its
/// foreign-language bindings without coupling the core API surface to
/// uniffi annotations.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct Heading {
    pub level: u8,
    pub text: String,
    pub ordinal: u32,
    pub anchor_id: String,
    /// Byte offset of the heading's start in the original source
    /// (#431) — lets the UI scroll by position instead of searching
    /// for rendered text that may not match the raw buffer.
    pub byte_offset: u32,
}

impl From<core::Heading> for Heading {
    fn from(h: core::Heading) -> Self {
        Heading {
            level: h.level,
            text: h.text,
            ordinal: h.ordinal,
            anchor_id: h.anchor_id,
            byte_offset: h.byte_offset,
        }
    }
}

/// Errors that may be returned across the FFI boundary.
///
/// Mirrors `slate_core::VaultError` with the inner sources flattened into
/// strings so the FFI surface stays simple. Each variant maps 1:1 to a
/// core error variant.
#[derive(Debug, thiserror::Error, uniffi::Error)]
pub enum VaultError {
    #[error("io error: {message}")]
    Io { message: String },

    #[error("database error: {message}")]
    Db { message: String },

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

    /// User-supplied query string didn't parse as FTS5 syntax.
    /// Surfaced by `full_text_search` so the UI can render a
    /// "bad query" message without conflating it with a corrupt
    /// cache (which arrives as `Db`).
    #[error("invalid search query: {message}")]
    InvalidQuery { message: String },

    /// Distinct from `Cancelled` so retry logic can stop looping
    /// and so logs separate "user pressed Esc" from "feature not
    /// landed yet" (#93 item 2). Used today for the reserved
    /// `SearchScope::File` and `SearchScope::Tag` paths.
    #[error("operation not supported yet: {feature}")]
    Unsupported { feature: String },

    /// Caller passed an argument that doesn't fit the current vault
    /// state — e.g. a `toggle_task_status` with an out-of-range
    /// ordinal or a multi-character status string. The file is left
    /// untouched.
    #[error("invalid argument: {message}")]
    InvalidArgument { message: String },
    /// Checked Trash refused before any filesystem mutation.
    #[error("{message}")]
    TrashConfirmationChanged { message: String },
    /// A structural operation changed files but could not complete or safely
    /// compensate. The host must refresh and discard its structural history.
    #[error("{message}")]
    StructuralMutationIncomplete { path: String, message: String },
    #[error("destination already exists: {path}")]
    DestinationExists { path: String },

    /// Save failed because the on-disk file no longer matches the
    /// `expected_content_hash` the caller supplied. Surfaces the
    /// current state so the host can drive a "Keep mine / Reload
    /// from disk" resolution UI.
    #[error(
        "write conflict: file has been modified since it was read \
         (expected hash {expected_content_hash:?}, current hash {current_content_hash:?})"
    )]
    WriteConflict {
        current_content_hash: String,
        expected_content_hash: String,
        current_mtime_ms: i64,
    },

    /// The bytes LANDED but a post-write step failed before the index
    /// committed (W6-1 §E TE-0): the write is durable and must be
    /// treated as a commit — never retried.
    #[error("saved but not indexed: {detail} (new hash {new_content_hash:?})")]
    SavedButUnindexed {
        new_content_hash: String,
        detail: String,
    },

    /// A version operation refused to serve bytes whose hash doesn't
    /// match the requested version (O-3 #541) — history is corrupt or
    /// inconsistent and the operation failed closed.
    #[error("history for {path:?} is unavailable: {reason}")]
    HistoryUnavailable { path: String, reason: String },

    /// `set_property` / `delete_property` / `rename_property_across_vault`
    /// refused to merge the requested edit into a YAML block that
    /// doesn't parse. The user's broken YAML is left on disk.
    #[error("frontmatter at {path:?} is malformed: {reason}")]
    MalformedFrontmatter { path: String, reason: String },

    /// Bibliography source configured in `.slate/prefs.json` couldn't
    /// be opened (missing, permission denied, IO error). Distinct
    /// from a successful load with parse warnings.
    #[error("bibliography source {path:?} is unreadable: {reason}")]
    BibSourceUnreadable { path: String, reason: String },

    /// CSL style file couldn't be opened OR parsed. Both share the
    /// same UI response ("this style isn't usable") so they collapse
    /// to one FFI variant.
    #[error("CSL style {path:?} is unreadable: {reason}")]
    CslStyleUnreadable { path: String, reason: String },

    /// `.slate/prefs.json` exists but can't be opened OR its JSON
    /// doesn't parse. A missing file is NOT an error.
    #[error("preferences file {path:?} is unreadable: {reason}")]
    PrefsUnreadable { path: String, reason: String },
}

impl From<core::VaultError> for VaultError {
    fn from(e: core::VaultError) -> Self {
        match e {
            core::VaultError::Io(io) => VaultError::Io {
                message: io.to_string(),
            },
            core::VaultError::Db(db) => VaultError::Db {
                message: db.to_string(),
            },
            core::VaultError::InvalidPath { path, reason } => {
                VaultError::InvalidPath { path, reason }
            }
            core::VaultError::Trash { message } => VaultError::Trash { message },
            core::VaultError::Cancelled => VaultError::Cancelled,
            core::VaultError::InvalidUtf8 { path } => VaultError::InvalidUtf8 { path },
            core::VaultError::FileTooLarge { path, size } => {
                VaultError::FileTooLarge { path, size }
            }
            core::VaultError::InvalidQuery { message } => VaultError::InvalidQuery { message },
            core::VaultError::Unsupported { feature } => VaultError::Unsupported { feature },
            core::VaultError::InvalidArgument { message } => {
                VaultError::InvalidArgument { message }
            }
            core::VaultError::TrashConfirmationChanged { message } => {
                VaultError::TrashConfirmationChanged { message }
            }
            core::VaultError::StructuralMutationIncomplete { path, message } => {
                VaultError::StructuralMutationIncomplete { path, message }
            }
            core::VaultError::DestinationExists { path } => VaultError::DestinationExists { path },
            core::VaultError::WriteConflict {
                current_content_hash,
                expected_content_hash,
                current_mtime_ms,
            } => VaultError::WriteConflict {
                current_content_hash,
                expected_content_hash,
                current_mtime_ms,
            },
            core::VaultError::SavedButUnindexed {
                new_content_hash,
                detail,
            } => VaultError::SavedButUnindexed {
                new_content_hash,
                detail,
            },
            core::VaultError::HistoryUnavailable { path, reason } => {
                VaultError::HistoryUnavailable { path, reason }
            }
            core::VaultError::MalformedFrontmatter { path, reason } => {
                VaultError::MalformedFrontmatter { path, reason }
            }
            core::VaultError::BibSourceUnreadable { path, reason } => {
                VaultError::BibSourceUnreadable { path, reason }
            }
            core::VaultError::CslStyleUnreadable { path, reason } => {
                VaultError::CslStyleUnreadable { path, reason }
            }
            core::VaultError::PrefsUnreadable { path, reason } => {
                VaultError::PrefsUnreadable { path, reason }
            }
        }
    }
}

/// Extract headings from a Markdown source string.
///
/// Exposed as `extractHeadings(source:)` in Swift and `extractHeadings(source)`
/// in Kotlin after binding generation.
#[uniffi::export]
pub fn extract_headings(source: String) -> Vec<Heading> {
    core::extract_headings(&source)
        .into_iter()
        .map(Heading::from)
        .collect()
}

/// Resolve one heading/block link anchor against the exact opened source.
#[uniffi::export]
pub fn link_anchor_byte_offset(
    source: String,
    anchor_kind: String,
    anchor_text: String,
) -> Option<u32> {
    let anchor = match anchor_kind.as_str() {
        "heading" => core::LinkAnchor::Heading(anchor_text),
        "block" => core::LinkAnchor::Block(anchor_text),
        _ => return None,
    };
    core::resolve_link_anchor_byte_offset(&source, &anchor)
}
/// Parse one canonical frontmatter source string into the same property wire
/// records returned by indexed metadata queries. This is intentionally pure:
/// callers that have just read `NoteParts` can refresh conflict UI from those
/// authoritative bytes without rescanning the vault or trusting a stale index.
#[uniffi::export]
pub fn parse_frontmatter_properties(fm_source: String) -> Vec<Property> {
    let source = core::compose_note(&fm_source, "");
    core::extract_frontmatter(&source)
        .0
        .into_iter()
        .map(Into::into)
        .collect()
}

/// The whole-file text a composed save writes for `fm_source ⊕ body`:
/// core's own composer, the one `save_composed` runs before it writes.
///
/// #1147 (contract 32 I8): a host whose editor holds a note as a body plus
/// its frontmatter source, and must write it through another primitive —
/// mac's hashless save is an exclusive create (`create_exclusive_reporting`)
/// of exactly this text — asks for the bytes here rather than composing a
/// second copy of the rule (empty `fm_source` → `body` unchanged).
#[uniffi::export]
pub fn compose_note(fm_source: String, body: String) -> String {
    core::compose_note(&fm_source, &body)
}

/// A note split at its frontmatter boundary, with the body's place in the
/// whole text. Mirrors `slate_core::NoteSplit`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct NoteSplit {
    pub fm_source: String,
    pub body: String,
    /// Body start in the whole text, UTF-8 bytes.
    pub body_byte_offset: u64,
    /// Newlines before the body start.
    pub body_line_offset: u32,
}

/// Plan 43 PR 29 §5: the inverse of `compose_note` for kept text — the
/// parts and offsets `read_note_parts` gives for the same bytes, so a
/// host builds a restored body-only buffer the way it builds a loaded one
/// rather than composing a second split rule.
#[uniffi::export]
pub fn split_note(text: String) -> NoteSplit {
    let split = core::split_note_with_offsets(&text);
    NoteSplit {
        fm_source: split.fm_source,
        body: split.body,
        body_byte_offset: split.body_byte_offset,
        body_line_offset: split.body_line_offset,
    }
}

/// The TOP-LEVEL keys of a frontmatter block, in document order.
///
/// Add-property surfaces must collision-check against THIS, not against
/// parsed properties: property records flatten nested mappings
/// (`person: {name: …}` → `person.name`) and omit untypeable shapes, so a
/// flat `person` add would look non-colliding and then silently replace the
/// whole container on write (W4-4 adversarial round 6).
#[uniffi::export]
pub fn frontmatter_top_level_keys(fm_source: String) -> Vec<String> {
    core::frontmatter_top_level_keys(&core::compose_note(&fm_source, ""))
}

/// The kind a value would ACTUALLY have once stored under `key` and read
/// back — core's own emit-then-classify round trip, run in memory against a
/// scratch document. Pure, allocation-only, no vault access.
///
/// Hosts building "add property" surfaces must not mirror the classifier:
/// classification is key-sensitive (`tags:` is always a tag list, case
/// insensitively) and shape-sensitive (a `YYYY-MM-DD`-shaped string is a
/// date, `[[x]]` is a wikilink), and every host copy of those rules has
/// drifted (W4-4 adversarial rounds 3–5). Ask instead: build the candidate
/// value, call this, and refuse when the answer differs from what the user
/// picked. `None` means the value can't be stored at all (core rejects it —
/// e.g. an empty wikilink target or a non-finite float).
#[uniffi::export]
pub fn round_trip_property_kind(key: String, value: PropertyValue) -> Option<String> {
    let core_value: core::PropertyValue = value.into();
    let source = core::set_property_in_source("", &key, &core_value).ok()?;
    core::extract_frontmatter(&source)
        .0
        .into_iter()
        .find(|property| property.key == key)
        .map(|property| Property::from(property).kind)
}

/// The identity-aware counterpart used to validate an existing editor row.
#[uniffi::export]
pub fn round_trip_property_kind_by_identity(
    identity: String,
    value: PropertyValue,
) -> Option<String> {
    let source =
        core::frontmatter::set_property_by_identity_in_source("", &identity, &value.into()).ok()?;
    core::extract_frontmatter(&source)
        .0
        .into_iter()
        .find(|property| property.key_identity == identity)
        .map(|property| Property::from(property).kind)
}

/// Encode a literal new-property name, without interpreting it as a token.
#[uniffi::export]
pub fn string_property_key_identity(key: String) -> String {
    core::string_property_key_identity(&key)
}

/// Shared visible/spoken name; typed keys carry an explicit type suffix.
#[uniffi::export]
pub fn property_key_label(identity: String) -> String {
    core::property_key_label(&identity)
}

/// DS-12: the main window's title, `Note — Vault — Slate`, `Vault — Slate` or `Slate`.
#[uniffi::export]
pub fn window_title(note: Option<String>, vault: Option<String>) -> String {
    core::window_title(note.as_deref(), vault.as_deref())
}

/// DS-16: the rail's More panels button, `More panels` or `More panels, Tasks open`.
#[uniffi::export]
pub fn more_panels_name(open: Option<String>) -> String {
    core::more_panels_name(open.as_deref())
}

/// DS-17: an order the Files sidebar can sort by.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum SidebarSortOrder {
    NameAscending,
    NameDescending,
    ModifiedNewest,
    ModifiedOldest,
    CreatedNewest,
    CreatedOldest,
}

impl From<SidebarSortOrder> for core::SidebarSortOrder {
    fn from(order: SidebarSortOrder) -> Self {
        match order {
            SidebarSortOrder::NameAscending => Self::NameAscending,
            SidebarSortOrder::NameDescending => Self::NameDescending,
            SidebarSortOrder::ModifiedNewest => Self::ModifiedNewest,
            SidebarSortOrder::ModifiedOldest => Self::ModifiedOldest,
            SidebarSortOrder::CreatedNewest => Self::CreatedNewest,
            SidebarSortOrder::CreatedOldest => Self::CreatedOldest,
        }
    }
}

/// DS-17: an order's label, `Name (A to Z)`.
#[uniffi::export]
pub fn sidebar_sort_order_label(order: SidebarSortOrder) -> String {
    core::sidebar_sort_order_label(order.into()).to_owned()
}

/// DS-17: the Sort and group button's name, `Sort and group, Name (A to Z)`, with
/// `, grouped by date` when the dates group.
#[uniffi::export]
pub fn sidebar_sort_button_name(order: SidebarSortOrder, grouped_by_date: bool) -> String {
    core::sidebar_sort_button_name(order.into(), grouped_by_date)
}

/// Plan 47 CB-23 (#1800, CD15): a right-pane panel a host offers before it has a body
/// for it. Windows shows Math, Code and Diagrams this way; the Mac has a body for each.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum EmptyPanel {
    Math,
    Code,
    Diagrams,
}

impl From<EmptyPanel> for core::EmptyPanel {
    fn from(panel: EmptyPanel) -> Self {
        match panel {
            EmptyPanel::Math => Self::Math,
            EmptyPanel::Code => Self::Code,
            EmptyPanel::Diagrams => Self::Diagrams,
        }
    }
}

/// Plan 47 CB-23: where the reader is while such a panel is open: no note in view, a
/// note in its editor, or a note in its reading view.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum EmptyPanelContext {
    NoNote,
    NoteInEditor,
    NoteInReadingView,
}

impl From<EmptyPanelContext> for core::EmptyPanelContext {
    fn from(context: EmptyPanelContext) -> Self {
        match context {
            EmptyPanelContext::NoNote => Self::NoNote,
            EmptyPanelContext::NoteInEditor => Self::NoteInEditor,
            EmptyPanelContext::NoteInReadingView => Self::NoteInReadingView,
        }
    }
}

/// Plan 47 CB-23: the panel's line, what it will show and where that is read today, for
/// example `Math for this note isn't listed here yet. Open the note in the reading view
/// (Ctrl+Shift+E) to read its math.` `reading_view_chord` is the host's own shortcut for
/// the reading view, in the form the line is shown or spoken in (program decision 12); a
/// blank one is left out.
#[uniffi::export]
pub fn empty_panel_line(
    panel: EmptyPanel,
    context: EmptyPanelContext,
    reading_view_chord: String,
) -> String {
    core::empty_panel_line(panel.into(), context.into(), &reading_view_chord)
}

/// Plan 47 CB-16 (#1830, CD10): the line a host shows while an import runs
/// ("Importing…", "Cancelling import…"), in core's words.
#[uniffi::export]
pub fn import_status_line(phase: ImportPhase) -> String {
    core::a11y::import_status_line(phase.into())
}

/// YAML source-key type (separate from the property's value kind).
#[derive(Debug, Clone, Copy, uniffi::Enum)]
pub enum PropertyKeyType {
    String,
    Integer,
    Boolean,
    Null,
    Real,
}

#[uniffi::export]
pub fn property_key_identity_for_type(
    name: String,
    kind: PropertyKeyType,
) -> Result<String, VaultError> {
    let kind = match kind {
        PropertyKeyType::String => core::PropertyKeyType::String,
        PropertyKeyType::Integer => core::PropertyKeyType::Integer,
        PropertyKeyType::Boolean => core::PropertyKeyType::Boolean,
        PropertyKeyType::Null => core::PropertyKeyType::Null,
        PropertyKeyType::Real => core::PropertyKeyType::Real,
    };
    core::property_key_identity_for_type(&name, kind).map_err(|error| VaultError::InvalidArgument {
        message: error.to_string(),
    })
}

/// Read a Markdown file from disk and return its headings.
///
/// The host platform supplies the absolute path. On sandboxed platforms
/// (iOS, Android) the path must come from a security-scoped resource the
/// host already has permission for. (Full vault-provider abstraction with
/// host-implemented file access lands in a later iteration.)
#[uniffi::export]
pub fn read_headings(path: String) -> Result<Vec<Heading>, VaultError> {
    core::read_headings(&path)
        .map(|hs| hs.into_iter().map(Heading::from).collect())
        .map_err(VaultError::from)
}

// =====================================================================
// Host logging sink (#507)
// =====================================================================

mod host_logging;

/// Install a minimal stderr sink for slate-core's `log` facade diagnostics.
///
/// slate-core routes its non-fatal, degradation-only diagnostics through the
/// [`log`] facade (`log::warn!` / `log::debug!`), which is a **no-op unless a
/// host installs a `log::Log` sink** (#507). This is that sink for the desktop
/// host: it writes each record to `stderr`, at `warn` level by default, or
/// `debug` level when `verbose` is `true`.
///
/// The privacy split is deliberate. slate-core keeps vault-relative paths and
/// note names off `warn`-level messages and emits them only on `debug` lines,
/// so a default (`verbose: false`) install never surfaces a note title in host
/// stderr / macOS unified logging. A developer who opts into `verbose: true`
/// (e.g. a debug build) gets the paths back.
///
/// **Idempotent.** `log::set_logger` can only succeed once per process; a
/// second call — or a race with another installer — is swallowed, and the
/// `verbose` argument of the first successful call wins. Safe to call
/// unconditionally at app startup.
///
/// An `os_log` bridge (routing through the macOS unified logging system with
/// its own subsystem/category and privacy qualifiers instead of raw stderr) is
/// explicitly deferred; see #507. Raw stderr is enough for the current
/// bring-up and keeps the sink dependency-free.
///
/// Exposed as `initHostLogging(verbose:)` in Swift.
#[uniffi::export]
pub fn init_host_logging(verbose: bool) {
    host_logging::init(verbose);
}

/// **Test processes only (#1455).** Route the Trash of every vault this
/// process opens afterwards into `bin_path` instead of the system Trash, so a
/// host's test suite never moves its fixtures into the `~/.Trash`, Trash or
/// Recycle Bin of whoever runs it. `bin_path` is an existing folder the test
/// process made and keeps, on the volume that holds its test vaults; each
/// deleted entry lands in it under its own name (a same-named one with a
/// number added).
///
/// A host's test bundle calls this once as it loads, before any test runs:
/// the mac suite's `SlateMacTestBootstrap` and the Windows suite's module
/// initializer. Shipping code never calls it; a source census in each host
/// fails if one does. The routing cannot be undone or moved: a second call
/// naming the same folder changes nothing, one naming another is refused, and
/// a session opened before the first call keeps the system Trash. Not a
/// product surface.
///
/// Exposed as `routeTrashToScratchBinForTests(binPath:)` in Swift and
/// `SlateUniffiMethods.RouteTrashToScratchBinForTests` in C#.
#[uniffi::export]
pub fn route_trash_to_scratch_bin_for_tests(bin_path: String) -> Result<(), VaultError> {
    core::route_trash_to_scratch_bin_for_tests(std::path::Path::new(&bin_path))
        .map_err(VaultError::from)
}

/// **Test processes only (#1455).** The folder this process routed its Trash
/// into ([`route_trash_to_scratch_bin_for_tests`]), or nil while it uses the
/// system Trash. The hosts' test censuses ask before they trash anything.
#[uniffi::export]
pub fn scratch_trash_bin_for_tests() -> Option<String> {
    core::scratch_trash_bin_for_tests().map(|bin| bin.to_string_lossy().into_owned())
}

/// Census support (w0_spec §W0-3 item 2, #715): deterministically raise
/// any `VaultError` arm so foreign-binding censuses can prove every
/// discriminant's mapping end-to-end — native raise → typed foreign
/// exception with structured fields — instead of trusting generated-code
/// inspection. Field values are fixed by contract; censuses assert them
/// exactly. An unknown arm name returns `Ok(())`, keeping the function
/// inert outside census use. Not a product surface.
#[uniffi::export]
pub fn census_synthesize_vault_error(arm: String) -> Result<(), VaultError> {
    Err(match arm.as_str() {
        "Io" => VaultError::Io {
            message: "census io".into(),
        },
        "Db" => VaultError::Db {
            message: "census db".into(),
        },
        "InvalidPath" => VaultError::InvalidPath {
            path: "census/path.md".into(),
            reason: "census reason".into(),
        },
        "Trash" => VaultError::Trash {
            message: "census trash".into(),
        },
        "Cancelled" => VaultError::Cancelled,
        "InvalidUtf8" => VaultError::InvalidUtf8 {
            path: "census/utf8.md".into(),
        },
        "FileTooLarge" => VaultError::FileTooLarge {
            path: "census/large.md".into(),
            size: 42,
        },
        "InvalidQuery" => VaultError::InvalidQuery {
            message: "census query".into(),
        },
        "Unsupported" => VaultError::Unsupported {
            feature: "census feature".into(),
        },
        "InvalidArgument" => VaultError::InvalidArgument {
            message: "census argument".into(),
        },
        "TrashConfirmationChanged" => VaultError::TrashConfirmationChanged {
            message: "census trash confirmation".into(),
        },
        "StructuralMutationIncomplete" => VaultError::StructuralMutationIncomplete {
            path: "census/structural".into(),
            message: "census partial mutation".into(),
        },
        "DestinationExists" => VaultError::DestinationExists {
            path: "census/dest.md".into(),
        },
        "WriteConflict" => VaultError::WriteConflict {
            current_content_hash: "census-current".into(),
            expected_content_hash: "census-expected".into(),
            current_mtime_ms: 42,
        },
        "SavedButUnindexed" => VaultError::SavedButUnindexed {
            new_content_hash: "census-new".into(),
            detail: "census detail".into(),
        },
        "HistoryUnavailable" => VaultError::HistoryUnavailable {
            path: "census/history.md".into(),
            reason: "census reason".into(),
        },
        "MalformedFrontmatter" => VaultError::MalformedFrontmatter {
            path: "census/frontmatter.md".into(),
            reason: "census reason".into(),
        },
        "BibSourceUnreadable" => VaultError::BibSourceUnreadable {
            path: "census/bib.json".into(),
            reason: "census reason".into(),
        },
        "CslStyleUnreadable" => VaultError::CslStyleUnreadable {
            path: "census/style.csl".into(),
            reason: "census reason".into(),
        },
        "PrefsUnreadable" => VaultError::PrefsUnreadable {
            path: "census/prefs.json".into(),
            reason: "census reason".into(),
        },
        _ => return Ok(()),
    })
}

/// Census live-object counters (w0_spec §W0-3 item 2, #715): every
/// `uniffi::Object` carries an RAII [`census_live::Marker`] that counts
/// it live from construction until its `Drop` — i.e. until the last
/// foreign reference is released and the native allocation actually
/// freed. [`census_live_object_counts`] exposes the counters so binding
/// censuses can assert native release (a collected foreign wrapper with
/// a broken finalizer would leave the counter high), not merely managed
/// collection. Not a product surface.
mod census_live {
    use std::sync::atomic::{AtomicI64, Ordering};

    pub static SESSIONS: AtomicI64 = AtomicI64::new(0);
    pub static BUFFERS: AtomicI64 = AtomicI64::new(0);
    pub static CANCEL_TOKENS: AtomicI64 = AtomicI64::new(0);
    pub static REGISTRIES: AtomicI64 = AtomicI64::new(0);
    pub static LAYOUT_SESSIONS: AtomicI64 = AtomicI64::new(0);
    pub static HOT_EXIT_STORES: AtomicI64 = AtomicI64::new(0);
    pub static HOT_EXIT_HOLDS: AtomicI64 = AtomicI64::new(0);

    /// RAII marker: one live native object of its kind.
    pub struct Marker(&'static AtomicI64);

    impl Marker {
        pub fn count(counter: &'static AtomicI64) -> Self {
            counter.fetch_add(1, Ordering::AcqRel);
            Marker(counter)
        }
    }

    impl Drop for Marker {
        fn drop(&mut self) {
            self.0.fetch_sub(1, Ordering::AcqRel);
        }
    }
}

/// Live native object counts per bound `uniffi::Object` type.
#[derive(uniffi::Record)]
pub struct LiveObjectCounts {
    pub sessions: i64,
    pub buffers: i64,
    pub cancel_tokens: i64,
    pub registries: i64,
    pub layout_sessions: i64,
    pub hot_exit_stores: i64,
    pub hot_exit_holds: i64,
}

/// Snapshot the census live-object counters (see [`census_live`]).
#[uniffi::export]
pub fn census_live_object_counts() -> LiveObjectCounts {
    use std::sync::atomic::Ordering;
    LiveObjectCounts {
        sessions: census_live::SESSIONS.load(Ordering::Acquire),
        buffers: census_live::BUFFERS.load(Ordering::Acquire),
        cancel_tokens: census_live::CANCEL_TOKENS.load(Ordering::Acquire),
        registries: census_live::REGISTRIES.load(Ordering::Acquire),
        layout_sessions: census_live::LAYOUT_SESSIONS.load(Ordering::Acquire),
        hot_exit_stores: census_live::HOT_EXIT_STORES.load(Ordering::Acquire),
        hot_exit_holds: census_live::HOT_EXIT_HOLDS.load(Ordering::Acquire),
    }
}

// =====================================================================
// VaultSession FFI surface (Milestone A subset)
// =====================================================================

use std::path::PathBuf;
use std::sync::Arc;

/// Allowlist for `toggle_task_status`'s `new_status_char` argument.
///
/// **Printable ASCII (0x20..=0x7E)** minus `[` and `]` (would
/// unbalance the bracket pair) and any whitespace control codes
/// that aren't space. Tabs / newlines / carriage returns would
/// split the task line into two and corrupt the on-disk file —
/// the file would re-parse with the task gone (see red-team L4
/// probe results: `"\n"` rewrites `- [\n] body` which the line
/// scanner then loses entirely).
///
/// The space character (0x20) is explicitly allowed because it's
/// the canonical "unchecked" status. The remaining excluded ASCII
/// — control chars (0x00..=0x1F, 0x7F) — aren't 0x20..=0x7E so
/// they're already rejected by the range check.
fn is_allowed_status_char(c: char) -> bool {
    let b = c as u32;
    (0x20..=0x7E).contains(&b) && c != '[' && c != ']' && c != '\t' // 0x09 — already outside the range, but the
    // intent here is to be explicit about WHY
    // it's rejected so a future widening of the
    // range doesn't accidentally re-admit it.
}

/// Physical identity of the vault root, read from the root the session
/// holds open (FL-06 round-27; widened losslessly by plan 44 WB-28, WD22).
/// Hosts compare their per-surface root observations against this
/// anchor so a path swapped A→B→A around the open cannot bind surfaces
/// to different vaults. Nil when no filesystem root backs the session;
/// hosts fail closed.
///
/// `persistent` is true when the id is the file system's own (Unix
/// `st_dev`/`st_ino` as `volume`/`id_low` with `id_high` 0; Windows
/// `FileIdInfo`'s 64-bit serial and 128-bit id). It is false for the
/// weaker read a FAT, FAT32 or exFAT volume answers instead (WD24): that
/// id changes when the folder is renamed or moved, and two volumes can
/// repeat it, so it is never a key that outlives the session.
#[derive(uniffi::Record)]
pub struct VaultRootIdentity {
    pub volume: u64,
    pub id_high: u64,
    pub id_low: u64,
    pub persistent: bool,
}

/// FL4-1 (#662): one host-validated half-open UTC window for a required
/// date term.
#[derive(uniffi::Record)]
pub struct SidebarFilterDateWindow {
    pub term: String,
    pub start_ms: i64,
    pub end_ms: i64,
}

/// FL4-1 result page: shared file summaries plus the normative
/// pre-rendered VoiceOver summary.
#[derive(uniffi::Record)]
pub struct SidebarFilterPage {
    pub files: Vec<FileSummary>,
    pub next_cursor: Option<String>,
    pub total: u64,
    pub audio_summary: String,
}

/// FL5-1 (#664): one pre-order entry of the nested tag tree. The core
/// tree is recursive; the FFI carries a flattened pre-order projection
/// (records cannot self-reference across the bindings) — `depth`
/// reconstructs the hierarchy exactly, and pre-order matches the
/// rendered outline order.
#[derive(uniffi::Record)]
pub struct TagTreeEntry {
    /// Display segment, e.g. `reading`.
    pub segment: String,
    /// Normalized full tag, e.g. `projects/reading`.
    pub full: String,
    /// Distinct files with this tag OR any descendant.
    pub file_count: u32,
    /// Distinct files with exactly this tag.
    pub direct_count: u32,
    /// 0 for roots; parent is the nearest prior entry with depth-1.
    pub depth: u32,
}

/// FL5-1 tag tree: flattened entries plus untagged count and the
/// normative pre-rendered summary.
#[derive(uniffi::Record)]
pub struct TagTree {
    pub entries: Vec<TagTreeEntry>,
    pub untagged_count: u32,
    pub audio_summary: String,
}

/// WB-25 (#1290; locked decision 05 §9.3.1): one page of the flattened tag
/// tree, the same rows as [`TagTree::entries`] in the same order.
/// `next_cursor` is opaque: pass it back unread; `None` on the last page.
/// `total_entries` counts every row of the whole tree; the untagged count
/// and the summary ride every page.
#[derive(uniffi::Record)]
pub struct TagTreePage {
    pub entries: Vec<TagTreeEntry>,
    pub next_cursor: Option<String>,
    pub total_entries: u32,
    pub untagged_count: u32,
    pub audio_summary: String,
}

impl From<core::TagTreePageEntry> for TagTreeEntry {
    fn from(entry: core::TagTreePageEntry) -> Self {
        TagTreeEntry {
            segment: entry.segment,
            full: entry.full,
            file_count: entry.file_count,
            direct_count: entry.direct_count,
            depth: entry.depth,
        }
    }
}

impl From<core::TagTreePage> for TagTreePage {
    fn from(page: core::TagTreePage) -> Self {
        TagTreePage {
            entries: page.entries.into_iter().map(TagTreeEntry::from).collect(),
            next_cursor: page.next_cursor,
            total_entries: page.total_entries,
            untagged_count: page.untagged_count,
            audio_summary: page.audio_summary,
        }
    }
}

/// FL5-3b (#666): one tag carried by a file selection, with its
/// distinct-file count — the Remove Tag editor's choice row.
#[derive(uniffi::Record)]
pub struct TagCount {
    pub tag: String,
    pub file_count: u32,
}

/// FL5-3a (refs #666): one refused file in a batch tag edit.
#[derive(uniffi::Record)]
pub struct SkippedFile {
    pub path: String,
    pub reason: String,
}

/// FL5-3a batch tag-edit report: `inline_remainder` counts processed
/// files still carrying the tag inline after a remove (adds report 0).
#[derive(uniffi::Record)]
pub struct TagEditReport {
    pub changed: u32,
    pub skipped: Vec<SkippedFile>,
    pub inline_remainder: u32,
    pub audio_summary: String,
}

impl From<core::TagEditReport> for TagEditReport {
    fn from(report: core::TagEditReport) -> Self {
        TagEditReport {
            changed: report.changed,
            skipped: report
                .skipped
                .into_iter()
                .map(|skip| SkippedFile {
                    path: skip.path,
                    reason: skip.reason,
                })
                .collect(),
            inline_remainder: report.inline_remainder,
            audio_summary: report.audio_summary,
        }
    }
}

fn flatten_tag_tree(tree: core::TagTree) -> TagTree {
    // WB-25: core's one pre-order flattening, shared with the paged walk.
    TagTree {
        entries: core::tag_tree::flatten_preorder(&tree)
            .into_iter()
            .map(TagTreeEntry::from)
            .collect(),
        untagged_count: tree.untagged_count,
        audio_summary: tree.audio_summary,
    }
}

/// FFI-exposed vault session. Wraps `slate_core::VaultSession`.
///
/// Constructed via `VaultSession.openFilesystem(rootPath:)` on the
/// foreign side. Acquired sessions are reference-counted; releasing the
/// last reference closes the underlying SQLite cache.
#[derive(uniffi::Object)]
pub struct VaultSession {
    inner: core::VaultSession,
    _census: census_live::Marker,
}

#[uniffi::export]
impl VaultSession {
    /// Open or create a vault rooted at `root_path` using the desktop
    /// filesystem-backed provider. The cache database lives at
    /// `<root_path>/.slate/cache.sqlite`.
    #[uniffi::constructor]
    pub fn open_filesystem(root_path: String) -> Result<Arc<Self>, VaultError> {
        let inner = core::VaultSession::from_filesystem(PathBuf::from(root_path))?;
        Ok(Arc::new(Self {
            inner,
            _census: census_live::Marker::count(&census_live::SESSIONS),
        }))
    }

    /// The physical root identity observed inside this session's open,
    /// or nil when the platform cannot observe one. Hosts compare their
    /// own per-surface root observations (e.g. the sidebar preference
    /// store's descriptor-bound fstat) against this anchor and refuse
    /// to run surfaces that cannot prove they share it.
    pub fn root_identity(&self) -> Option<VaultRootIdentity> {
        self.inner.root_identity().map(|id| VaultRootIdentity {
            volume: id.volume,
            id_high: id.id_high,
            id_low: id.id_low,
            persistent: id.persistent,
        })
    }

    /// Plan 43 PR 22a (#940; owner decision Q4): the vault folder's display
    /// path. On macOS and Linux it is the current path of the root this
    /// session holds open, accepted only while that path still names it, so
    /// a vault folder renamed while open shows its new path; otherwise, and
    /// on Windows until Milestone W, the path the session opened. Nil when
    /// no filesystem root backs the session. For display only: hosts never
    /// resolve a file through it.
    pub fn root_display_path(&self) -> Option<String> {
        self.inner
            .root_display_path()
            .map(|path| path.to_string_lossy().into_owned())
    }

    /// Plan 44 WB-28 (22W): a duplicate of the vault root handle this
    /// session holds, as its raw value. The caller owns it and closes it
    /// (the Windows host wraps it in a `SafeFileHandle`). Off Windows, and
    /// for a session no folder backs, `Unsupported`; Swift never calls it.
    pub fn duplicate_root_handle(&self) -> Result<u64, VaultError> {
        #[cfg(windows)]
        {
            use std::os::windows::io::IntoRawHandle as _;
            let handle = self.inner.duplicate_root_handle()?;
            Ok(handle.into_raw_handle() as usize as u64)
        }
        #[cfg(not(windows))]
        {
            Err(core::VaultError::Unsupported {
                feature: "a vault root handle off Windows".into(),
            }
            .into())
        }
    }

    /// Walk the vault and index every file into the metadata cache.
    /// Synchronous; callers should dispatch off the UI thread.
    ///
    /// The supplied `cancel` token can be cancelled from another thread
    /// (typically the UI) to abort an in-progress scan. A pre-cancelled
    /// token returns `VaultError::Cancelled` without touching the cache.
    pub fn scan_initial(&self, cancel: Arc<CancelToken>) -> Result<ScanReport, VaultError> {
        let report = self.inner.scan_initial(&cancel.inner)?;
        Ok(report.into())
    }

    /// FL4-1 (#662): the canonical unique date-term requirements for a
    /// sidebar filter query, first-occurrence order. Parse errors carry
    /// the offending term through `VaultError::InvalidQuery`.
    pub fn sidebar_filter_date_requirements(
        &self,
        query: String,
    ) -> Result<Vec<String>, VaultError> {
        self.inner
            .sidebar_filter_date_requirements(&query)
            .map_err(Into::into)
    }

    /// FL4-1 (#662): one deterministic parameterized filter/scoped-listing
    /// statement per page. Empty queries are valid only with a normalized
    /// vault-contained `scope_dir`; date terms need exactly one validated
    /// half-open UTC window each.
    pub fn filter_files(
        &self,
        query: String,
        scope_dir: Option<String>,
        scope_tag: Option<String>,
        date_windows: Vec<SidebarFilterDateWindow>,
        paging: Paging,
    ) -> Result<SidebarFilterPage, VaultError> {
        let windows: Vec<core::SidebarFilterDateWindow> = date_windows
            .into_iter()
            .map(|window| core::SidebarFilterDateWindow {
                term: window.term,
                start_ms: window.start_ms,
                end_ms: window.end_ms,
            })
            .collect();
        let page = self.inner.filter_files(
            &query,
            scope_dir.as_deref(),
            scope_tag.as_deref(),
            &windows,
            paging.into(),
        )?;
        Ok(SidebarFilterPage {
            files: page.files.into_iter().map(Into::into).collect(),
            next_cursor: page.next_cursor,
            total: page.total,
            audio_summary: page.audio_summary,
        })
    }

    /// FL5-1 (#664): the nested tag tree over the honest tag dimension
    /// (inline + frontmatter), flattened pre-order for the bindings.
    pub fn tag_tree(&self) -> Result<TagTree, VaultError> {
        Ok(flatten_tag_tree(self.inner.tag_tree()?))
    }

    /// WB-25 (#1290; locked decision 05 §9.3.1): the tag tree a page at a
    /// time under `cancel` — the same rows as `tag_tree`, never the whole
    /// projection in one call. A cancellation is `Cancelled`, never a
    /// partial page; a limit of 0 or over 10,000 is refused.
    pub fn tag_tree_page(
        &self,
        paging: Paging,
        cancel: Arc<CancelToken>,
    ) -> Result<TagTreePage, VaultError> {
        Ok(self
            .inner
            .tag_tree_page(paging.into(), &cancel.inner)?
            .into())
    }

    /// FL5-2 (#665): the reserved Untagged scope through the one shared
    /// filter execution pipeline (identical ordering, pagination, and
    /// summary semantics).
    pub fn untagged_files(&self, paging: Paging) -> Result<SidebarFilterPage, VaultError> {
        let page = self.inner.untagged_files(paging.into())?;
        Ok(SidebarFilterPage {
            files: page.files.into_iter().map(Into::into).collect(),
            next_cursor: page.next_cursor,
            total: page.total,
            audio_summary: page.audio_summary,
        })
    }

    /// FL5-3b (#666): the distinct tags carried by the given files with
    /// distinct-file counts, alphabetical.
    pub fn tags_for_files(&self, paths: Vec<String>) -> Result<Vec<TagCount>, VaultError> {
        Ok(self
            .inner
            .tags_for_files(paths)?
            .into_iter()
            .map(|count| TagCount {
                tag: count.tag,
                file_count: count.file_count,
            })
            .collect())
    }

    /// FL5-3a (refs #666): add a tag to each file's frontmatter
    /// `tags:` list through the shared serializer; conflict-checked per
    /// file, one report for the whole batch.
    pub fn add_tag_to_files(
        &self,
        paths: Vec<String>,
        tag: String,
    ) -> Result<TagEditReport, VaultError> {
        Ok(self.inner.add_tag_to_files(paths, tag)?.into())
    }

    /// FL5-3a (refs #666): remove a tag (normalized compare) from each
    /// file's frontmatter `tags:` list only; inline occurrences are
    /// counted into `inline_remainder`, never edited.
    pub fn remove_tag_from_files(
        &self,
        paths: Vec<String>,
        tag: String,
    ) -> Result<TagEditReport, VaultError> {
        Ok(self.inner.remove_tag_from_files(paths, tag)?.into())
    }

    /// Return a page of indexed files matching `filter`. W7-7 PR 7: the
    /// query honours `cancel` (checked first, polled inside the statement
    /// and between rows); a cancellation is `Cancelled`, never a partial
    /// page.
    pub fn list_files(
        &self,
        filter: FileFilter,
        paging: Paging,
        cancel: Arc<CancelToken>,
    ) -> Result<FileSummaryPage, VaultError> {
        let page = self
            .inner
            .list_files(filter.into(), paging.into(), &cancel.inner)?;
        Ok(page.into())
    }

    /// WB-25 stage 2 (#1290): Quick Open's bounded rank against the
    /// index — `switcher_rank_top`'s rows and exact `total` over the
    /// openable documents, at most `limit` rows marshalled, no file list
    /// from the host — under `cancel`.
    pub fn switcher_rank_top_indexed(
        &self,
        query: String,
        recent_paths: Vec<String>,
        limit: u32,
        cancel: Arc<CancelToken>,
    ) -> Result<SwitcherRankPage, VaultError> {
        let page = self.inner.switcher_rank_top_indexed(
            &query,
            &recent_paths,
            limit as usize,
            &cancel.inner,
        )?;
        Ok(SwitcherRankPage {
            rows: page.rows.into_iter().map(Into::into).collect(),
            total: page.total as u64,
        })
    }

    /// Return one indexed file's enriched sidebar summary by exact
    /// vault-relative path, or `None` when the file is not indexed.
    pub fn get_file_summary(&self, path: String) -> Result<Option<FileSummary>, VaultError> {
        Ok(self.inner.get_file_summary(&path)?.map(Into::into))
    }

    /// Return a complete resolver-correct wikilink for a live indexed
    /// Markdown file, or `None` when the target cannot round-trip safely.
    pub fn wikilink_for_path(&self, path: String) -> Result<Option<String>, VaultError> {
        Ok(self.inner.wikilink_for_path(&path)?)
    }

    pub fn list_tags(&self) -> Result<Vec<String>, VaultError> {
        Ok(self.inner.list_tags()?)
    }

    /// List one level of the file tree: `parent_path`'s child directories
    /// (each with immediate child-dir / child-file counts) then a page of
    /// its child files. `parent_path = ""` lists the root. Directories
    /// come first, then files, each sorted case-insensitively (#459).
    /// U2-2 (#460): structural mutations. Semantics in
    /// `docs/plans/08_ui_parity/specs/u2_spec.md` §U2-2.
    pub fn create_folder(&self, path: String) -> Result<StructuralReport, VaultError> {
        Ok(self.inner.create_folder(&path)?.into())
    }

    /// Create one import destination directory without merging an occupant or
    /// adding a standalone structural-history entry.
    pub fn create_folder_exclusive(&self, path: String) -> Result<(), VaultError> {
        Ok(self.inner.create_folder_exclusive(&path)?)
    }

    pub fn rename_folder(
        &self,
        path: String,
        new_name: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self.inner.rename_folder(&path, &new_name)?.into())
    }

    /// FL6-1 (#667): rename a folder AND its `<Folder>/<Folder>.md`
    /// note as one core compound operation — complete preflight,
    /// rollback on second-step failure (reported honestly; the pair is
    /// not crash-atomic), one merged report mapping the note
    /// original → final.
    pub fn rename_folder_with_note(
        &self,
        path: String,
        new_name: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self.inner.rename_folder_with_note(&path, &new_name)?.into())
    }

    pub fn capture_structural_identity(
        &self,
        path: String,
        include_folder_note: bool,
    ) -> Result<StructuralIdentity, VaultError> {
        let identity = self
            .inner
            .capture_structural_identity(&path, include_folder_note)?;
        Ok(StructuralIdentity {
            entry: identity.entry,
            folder_note: identity.folder_note,
        })
    }

    pub fn rename_folder_with_note_if_identity(
        &self,
        path: String,
        new_name: String,
        identity: StructuralIdentity,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self
            .inner
            .rename_folder_with_note_if_identity(
                &path,
                &new_name,
                &core::StructuralIdentity {
                    entry: identity.entry,
                    folder_note: identity.folder_note,
                },
            )?
            .into())
    }

    pub fn rename_file_if_identity(
        &self,
        path: String,
        new_name: String,
        identity: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self
            .inner
            .rename_file_if_identity(&path, &new_name, &identity)?
            .into())
    }

    pub fn move_folder_if_identity(
        &self,
        path: String,
        new_parent: String,
        identity: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self
            .inner
            .move_folder_if_identity(&path, &new_parent, &identity)?
            .into())
    }

    pub fn move_file_if_identity(
        &self,
        path: String,
        new_parent: String,
        identity: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self
            .inner
            .move_file_if_identity(&path, &new_parent, &identity)?
            .into())
    }

    pub fn structural_identities_match(
        &self,
        identities: std::collections::HashMap<String, String>,
    ) -> Result<bool, VaultError> {
        Ok(self.inner.structural_identities_match(identities)?)
    }

    pub fn capture_batch_move_identities(
        &self,
        items: Vec<StructuralBatchItem>,
    ) -> Result<std::collections::HashMap<String, String>, VaultError> {
        Ok(self
            .inner
            .capture_batch_move_identities(items.into_iter().map(Into::into).collect())?)
    }

    pub fn undo_batch_move_if_identities(
        &self,
        op_id: i64,
        identities: std::collections::HashMap<String, String>,
    ) -> Result<BatchMoveReport, VaultError> {
        Ok(self
            .inner
            .undo_batch_move_if_identities(op_id, identities)?
            .into())
    }

    pub fn move_folder(
        &self,
        path: String,
        new_parent: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self.inner.move_folder(&path, &new_parent)?.into())
    }

    pub fn delete_folder(&self, path: String) -> Result<(), VaultError> {
        Ok(self.inner.delete_folder(&path)?)
    }

    /// Prepare a single-use confirmation, stopping cooperatively before more I/O.
    pub fn stage_trash_cancellable(
        &self,
        request: BatchTrashRequest,
        cancel: Arc<CancelToken>,
    ) -> Result<StagedTrash, VaultError> {
        Ok(self
            .inner
            .stage_trash_cancellable(request.into(), &cancel.inner)?
            .into())
    }

    /// Discard only the named confirmation, preserving any newer stage.
    pub fn discard_staged_trash(&self, token: u64) {
        self.inner.discard_staged_trash(token);
    }

    pub fn delete_file_staged_cancellable(
        &self,
        path: String,
        token: u64,
        cancel: Arc<CancelToken>,
    ) -> Result<(), VaultError> {
        Ok(self
            .inner
            .delete_file_staged_cancellable(&path, token, &cancel.inner)?)
    }

    pub fn delete_folder_staged_cancellable(
        &self,
        path: String,
        token: u64,
        cancel: Arc<CancelToken>,
    ) -> Result<(), VaultError> {
        Ok(self
            .inner
            .delete_folder_staged_cancellable(&path, token, &cancel.inner)?)
    }

    /// Stop before the next item, retaining the ledger for completed attempts.
    pub fn batch_trash_staged_cancellable(
        &self,
        request: BatchTrashRequest,
        token: u64,
        cancel: Arc<CancelToken>,
    ) -> Result<BatchTrashReport, VaultError> {
        Ok(self
            .inner
            .batch_trash_staged_cancellable(request.into(), token, &cancel.inner)?
            .into())
    }

    pub fn stage_trash(&self, request: BatchTrashRequest) -> Result<StagedTrash, VaultError> {
        Ok(self.inner.stage_trash(request.into())?.into())
    }

    pub fn delete_file_staged(&self, path: String, token: u64) -> Result<(), VaultError> {
        Ok(self.inner.delete_file_staged(&path, token)?)
    }

    pub fn delete_folder_staged(&self, path: String, token: u64) -> Result<(), VaultError> {
        Ok(self.inner.delete_folder_staged(&path, token)?)
    }

    pub fn batch_trash_staged(
        &self,
        request: BatchTrashRequest,
        token: u64,
    ) -> Result<BatchTrashReport, VaultError> {
        Ok(self.inner.batch_trash_staged(request.into(), token)?.into())
    }

    pub fn rename_file(
        &self,
        path: String,
        new_name: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self.inner.rename_file(&path, &new_name)?.into())
    }

    pub fn move_file(
        &self,
        path: String,
        new_parent: String,
    ) -> Result<StructuralReport, VaultError> {
        Ok(self.inner.move_file(&path, &new_parent)?.into())
    }

    pub fn delete_file(&self, path: String) -> Result<(), VaultError> {
        Ok(self.inner.delete_file(&path)?)
    }

    pub fn undo_structural(&self, op_id: i64) -> Result<StructuralReport, VaultError> {
        Ok(self.inner.undo_structural(op_id)?.into())
    }

    pub fn batch_move(&self, request: BatchMoveRequest) -> Result<BatchMoveReport, VaultError> {
        Ok(self.inner.batch_move(request.into())?.into())
    }

    pub fn batch_trash(&self, request: BatchTrashRequest) -> Result<BatchTrashReport, VaultError> {
        Ok(self.inner.batch_trash(request.into())?.into())
    }

    pub fn undo_batch_move(&self, op_id: i64) -> Result<BatchMoveReport, VaultError> {
        Ok(self.inner.undo_batch_move(op_id)?.into())
    }

    pub fn list_dir_children(
        &self,
        parent_path: String,
        paging: Paging,
    ) -> Result<DirListing, VaultError> {
        let listing = self.inner.list_dir_children(&parent_path, paging.into())?;
        Ok(listing.into())
    }

    /// Bounded dirs-first directory page (W1-RT-14).
    ///
    /// Continuations are parent/snapshot-bound and fail closed after an index
    /// mutation instead of combining rows from two directory states.
    pub fn list_dir_children_page(
        &self,
        parent_path: String,
        paging: Paging,
        cancel: Arc<CancelToken>,
    ) -> Result<DirListingPage, VaultError> {
        let page = self
            .inner
            .list_dir_children_page(&parent_path, paging.into(), &cancel.inner)?;
        Ok(page.into())
    }

    /// Bounded file-only directory page (W1-RT-14).
    ///
    /// Seeks directly into the file segment without enumerating sibling
    /// directories; cursors remain session/scope/parent/snapshot-bound.
    pub fn list_dir_files_page(
        &self,
        parent_path: String,
        paging: Paging,
        cancel: Arc<CancelToken>,
    ) -> Result<DirListingPage, VaultError> {
        let page = self
            .inner
            .list_dir_files_page(&parent_path, paging.into(), &cancel.inner)?;
        Ok(page.into())
    }

    /// Fetch full per-file metadata (basic columns + headings).
    ///
    /// Returns `nil` if the path isn't in the index yet — call
    /// `scan_initial` first, or pass a path the scanner has visited.
    pub fn get_file_metadata(&self, path: String) -> Result<Option<FileMetadata>, VaultError> {
        Ok(self.inner.get_file_metadata(&path)?.map(Into::into))
    }

    /// Read the given vault file's bytes as UTF-8 text.
    ///
    /// Refuses files larger than the configured large-file refuse
    /// threshold with `FileTooLarge` (no IO on the file itself), and
    /// surfaces non-UTF-8 content as `InvalidUtf8` rather than
    /// silently substituting replacement characters.
    pub fn read_text(&self, path: String) -> Result<String, VaultError> {
        Ok(self.inner.read_text(&path)?)
    }

    /// Plan 44 WB-29 §7: `read_text` with the text's hash and the identity
    /// of the one file version it was read from (same handle).
    pub fn read_text_identified(&self, path: String) -> Result<IdentifiedText, VaultError> {
        let read = self.inner.read_text_identified(&path)?;
        Ok(IdentifiedText {
            text: read.text,
            content_hash: read.content_hash,
            file_identity: read.file_identity,
        })
    }

    /// #1077: the spelling the filesystem stores for an EXISTING
    /// vault-relative entry, or null when nothing exists there. Hosts
    /// re-seat a missing-from-disk tab with it when its file comes back
    /// under another spelling (`Ghost.md` → `ghost.md`).
    pub fn canonical_path(&self, path: String) -> Result<Option<String>, VaultError> {
        Ok(self.inner.canonical_path(&path)?)
    }

    /// Save UTF-8 text to a vault path, refresh the index, and append a
    /// fine-grained `EditBatch` (or a `WholeFileReplace` snapshot) to the
    /// file's op-log (#378).
    ///
    /// Pass `expected_content_hash = Some(hash)` to detect external
    /// changes between read and save: if the on-disk file no longer
    /// matches `hash`, the call returns `WriteConflict` and leaves the
    /// file untouched so the UI can drive a "Keep mine / Reload from
    /// disk" resolution. Pass `None` for an unconditional save (the
    /// CLI path).
    pub fn save_text(
        &self,
        path: String,
        contents: String,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        let report = self
            .inner
            .save_text(&path, &contents, expected_content_hash.as_deref())?;
        Ok(report.into())
    }

    /// Plan 44 WB-29a §3: `save_text` with a second precondition — with
    /// `expected_content_hash` given, the file at `path` must also have
    /// `expected_file_identity`, checked in the same step; a different
    /// file at the path returns `WriteConflict`. A restored hot-exit
    /// buffer saves through this until a save lands.
    pub fn save_text_checked(
        &self,
        path: String,
        contents: String,
        expected_content_hash: Option<String>,
        expected_file_identity: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        let report = self.inner.save_text_checked(
            &path,
            &contents,
            expected_content_hash.as_deref(),
            expected_file_identity.as_deref(),
        )?;
        Ok(report.into())
    }

    /// Plan 44 WB-29a §1: this vault's hot-exit store key, or core's
    /// reason there is none. Plain data the host passes to the store.
    pub fn hot_exit_key(&self) -> HotExitKeyResult {
        match self.inner.hot_exit_key() {
            core::hot_exit::HotExitKeyResult::Key(key) => HotExitKeyResult::Key {
                key: HotExitVaultKey { text: key.text },
            },
            core::hot_exit::HotExitKeyResult::Unavailable { reason } => {
                HotExitKeyResult::Unavailable {
                    reason: reason.to_string(),
                }
            }
        }
    }

    /// Plan 44 WB-29a §3: the note's file identity, kept beside a buffer's
    /// baseline; nil where the platform gives none or nothing is there.
    pub fn note_file_identity(&self, path: String) -> Result<Option<String>, VaultError> {
        Ok(self.inner.note_file_identity(&path)?)
    }

    /// Plan 44 WB-29a §3: how each kept entry comes back into this vault.
    pub fn classify_hot_exit_entries(&self, entries: Vec<HotExitEntry>) -> Vec<HotExitRestore> {
        let core_entries: Vec<core::hot_exit::HotExitEntry> =
            entries.into_iter().map(Into::into).collect();
        self.inner
            .classify_hot_exit_entries(&core_entries)
            .into_iter()
            .map(Into::into)
            .collect()
    }

    /// Plan 43 PR 29 §7: how a snapshot's entries come back into a
    /// workspace whose layout's markdown tabs have `layout_entry_ids` —
    /// each entry classified and peers reconciled by core, so both hosts
    /// restore alike. Peers are entries whose paths name one file by the
    /// filesystem's stored spelling, never a case rule.
    pub fn plan_hot_exit_restore(
        &self,
        snapshot: HotExitSnapshot,
        layout_entry_ids: Vec<String>,
    ) -> HotExitRestorePlan {
        self.inner
            .plan_hot_exit_restore(&snapshot.into(), &layout_entry_ids)
            .into()
    }

    /// Read a note split into `{ fm_source, body }` plus the whole-file
    /// content hash and mtime — the U3 tab-open call (#469, U3-5).
    ///
    /// The body-only editor buffer is populated from `body`; the
    /// properties widget from `fm_source`. The hash is over the WHOLE
    /// file, so a later `save_composed` conflict-detects an external edit
    /// to either half. One read, one hash.
    pub fn read_note_parts(&self, path: String) -> Result<NotePartsBundle, VaultError> {
        Ok(self.inner.read_note_parts(&path)?.into())
    }

    /// Compose `fm_source ⊕ body` and save through the same machinery as
    /// `save_text` — conflict detection, atomic write, index refresh,
    /// op-log append (#469, U3-5).
    ///
    /// The body-only editor's save: the widget hands the current
    /// frontmatter source, the editor hands the body.
    /// `expected_content_hash` is the whole-file hash from
    /// `read_note_parts` (or a prior `SaveReport`), so an external edit to
    /// either half since the read is caught as `WriteConflict`. Empty
    /// `fm_source` writes the body with no `---` block.
    pub fn save_composed(
        &self,
        path: String,
        fm_source: String,
        body: String,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        let report = self
            .inner
            .save_composed(&path, &fm_source, &body, expected_content_hash)?;
        Ok(report.into())
    }

    /// Replace a note's frontmatter source wholesale — the U3-4
    /// show-source YAML commit path.
    ///
    /// `fm_source` must be empty or parse as a YAML mapping, else
    /// `MalformedFrontmatter` is returned with a line/column message and
    /// nothing is written (the UI keeps the user's draft). On success the
    /// current body is read fresh and recomposed with the new
    /// frontmatter, so an in-flight body edit isn't clobbered. Unlike
    /// `set_property`, the frontmatter is stored verbatim — comments and
    /// formatting survive.
    pub fn set_frontmatter_source(
        &self,
        path: String,
        fm_source: String,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        let report = self
            .inner
            .set_frontmatter_source(&path, &fm_source, expected_content_hash)?;
        Ok(report.into())
    }

    /// Return every well-formed op-log entry recorded for `path`.
    ///
    /// Empty result if the path isn't indexed yet or has never been
    /// saved. A torn trailing entry is silently dropped and the
    /// well-formed prefix is returned.
    pub fn read_oplog(&self, path: String) -> Result<Vec<OpLogEntry>, VaultError> {
        Ok(self
            .inner
            .read_oplog(&path)?
            .into_iter()
            .map(OpLogEntry::from)
            .collect())
    }

    /// Walk + index the vault while emitting incremental progress
    /// events to the supplied listener. The listener always sees
    /// `Started`, one `FileIndexed` per file, and exactly one
    /// terminal event (`Finished` or `Cancelled`).
    pub fn scan_initial_with_progress(
        &self,
        cancel: Arc<CancelToken>,
        listener: Arc<dyn ScanProgressListener>,
    ) -> Result<ScanReport, VaultError> {
        let adapter: Arc<dyn core::ScanProgressListener> =
            Arc::new(ScanProgressListenerAdapter { foreign: listener });
        let report = self
            .inner
            .scan_initial_with_progress(&cancel.inner, Some(adapter))?;
        Ok(report.into())
    }

    /// W7-7 PR 7 (#1252, R-9): rescan the OPEN vault — the same
    /// incremental walk as the open scan. It retains nothing: the host
    /// re-synchronizes its surfaces from the index afterwards (AR-18's
    /// fallback), comparing open documents through
    /// `indexed_content_hashes`.
    pub fn rescan_with_progress(
        &self,
        cancel: Arc<CancelToken>,
        listener: Arc<dyn ScanProgressListener>,
    ) -> Result<ScanReport, VaultError> {
        let adapter: Arc<dyn core::ScanProgressListener> =
            Arc::new(ScanProgressListenerAdapter { foreign: listener });
        let report = self
            .inner
            .rescan_with_progress(&cancel.inner, Some(adapter))?;
        Ok(report.into())
    }

    /// The listener-less rescan (a foreground rescan shows no progress).
    pub fn rescan(&self, cancel: Arc<CancelToken>) -> Result<ScanReport, VaultError> {
        Ok(self.inner.rescan_with_progress(&cancel.inner, None)?.into())
    }

    /// W7-7 PR 7 (#1252, R-9): the index's committed content hash for
    /// each path, in order — `None` where the index holds no such path.
    /// Bounded (refused beyond `max_indexed_hash_paths()` paths) and
    /// cancellable: a host asks for its open documents after a rescan.
    pub fn indexed_content_hashes(
        &self,
        paths: Vec<String>,
        cancel: Arc<CancelToken>,
    ) -> Result<Vec<Option<String>>, VaultError> {
        Ok(self.inner.indexed_content_hashes(&paths, &cancel.inner)?)
    }

    /// Plan 43 PR 20a (#1267): arm the vault watcher. While it is live,
    /// files changed outside this session reach every registered
    /// listener's `on_external_change` — at most once per coalesced burst,
    /// from the watcher's own thread, with no session lock held — and the
    /// host answers with a Watcher-reason rescan. Slate's own writes are
    /// echoes and call nothing. Call it on the open worker right before
    /// the initial scan; idempotent while live. Returns false — and
    /// changes nothing the user hears or sees — when no watch can start
    /// (an unsupported volume, a platform limit, a root that no longer
    /// names the opened folder, a watch that already ended, or
    /// `SLATE_TEST_DISABLE_VAULT_WATCHER` set). Refresh and the
    /// foreground rescan stay the baseline either way.
    pub fn start_watching(&self) -> bool {
        self.inner.start_watching()
    }

    /// Plan 43 PR 20a (#1267): disarm the vault watcher; no
    /// `on_external_change` call runs after this returns. Call it first
    /// when closing a vault. Idempotent.
    pub fn stop_watching(&self) {
        self.inner.stop_watching();
    }

    /// Plan 43 PR 21a (#1293): register this session's change-feed cursor
    /// at the feed's head and return the head. Call it on the open worker
    /// right after the open scan and before the initial reads, so the open
    /// scan's own changes (which `VaultScanFinished` speaks) stay out of the
    /// first window. Speaks nothing. While no session holds a cursor the
    /// feed writes nothing.
    pub fn register_change_feed(&self) -> Result<u64, VaultError> {
        Ok(self.inner.register_change_feed()?)
    }

    /// Plan 43 PR 21a (#1293): open a window of the change feed from
    /// `after` (this session's cursor when nil; a run's later pass passes
    /// the previous window's `to_seq`) to the head, in one read snapshot.
    /// `Exact` carries records (read with `change_feed_page`) and counts
    /// from the cursor; `TooLarge` and `Gap` carry neither, and the host
    /// runs its full re-sync with the uncounted sentence. Replaces the
    /// session's previous window. Honours `cancel`; call it on the rescan
    /// worker with the run's token.
    pub fn change_feed_window(
        &self,
        after: Option<u64>,
        cancel: Arc<CancelToken>,
    ) -> Result<ChangeFeedWindow, VaultError> {
        Ok(self.inner.change_feed_window(after, &cancel.inner)?.into())
    }

    /// Plan 43 PR 21a (#1293): one bounded page of the session's current
    /// window — at most `limit` records (1 to
    /// `max_change_feed_page_limit()`, refused otherwise): renames first in
    /// `seq` order, then removals by path, then the rest by path, resumed
    /// from `cursor`. A replaced window's token is refused. Honours
    /// `cancel`.
    pub fn change_feed_page(
        &self,
        window: String,
        cursor: Option<String>,
        limit: u32,
        cancel: Arc<CancelToken>,
    ) -> Result<ChangeFeedPage, VaultError> {
        Ok(self
            .inner
            .change_feed_page(&window, cursor, limit, &cancel.inner)?
            .into())
    }

    /// Plan 43 PR 21a (#1293): the feed's head, one read. A run reads it
    /// after its last publication: a head past the window's `to_seq` means
    /// another session committed meanwhile, and the run opens a further
    /// window from that target, at most `change_feed_max_passes()` passes
    /// in all (AR-31).
    pub fn change_feed_head(&self, cancel: Arc<CancelToken>) -> Result<u64, VaultError> {
        Ok(self.inner.change_feed_head(&cancel.inner)?)
    }

    /// Plan 43 PR 21a (#1293): acknowledge the session's current (last)
    /// window when its run completes, including a run whose re-sync
    /// operations failed (the host's retry set owns those). Not when the
    /// run was cancelled or a feed read failed: the next run then reads the
    /// same window again. A cancelled acknowledgment changes nothing; a
    /// failed one is one error for the run.
    pub fn acknowledge_change_feed(
        &self,
        window: String,
        cancel: Arc<CancelToken>,
    ) -> Result<(), VaultError> {
        Ok(self.inner.acknowledge_change_feed(&window, &cancel.inner)?)
    }

    /// Register a session-event listener (O-2 #540). Returns an opaque
    /// token for `unregister_event_listener`. Events arrive on
    /// background worker threads — marshal to the main actor inside
    /// the listener.
    pub fn register_event_listener(&self, listener: Arc<dyn VaultEventListener>) -> u64 {
        let adapter: Arc<dyn core::VaultEventListener> =
            Arc::new(VaultEventListenerAdapter { foreign: listener });
        self.inner.register_event_listener(adapter)
    }

    /// Remove a previously registered session-event listener. Unknown
    /// tokens are a no-op.
    pub fn unregister_event_listener(&self, token: u64) {
        self.inner.unregister_event_listener(token);
    }

    /// The live history prefs (O-5 #543) — always what the session is
    /// actually enforcing.
    pub fn history_prefs(&self) -> HistoryPrefs {
        self.inner.history_prefs().into()
    }

    /// Persist (`.slate/prefs.json`, unknown keys preserved) AND
    /// live-apply history prefs (O-5 #543). `retention_days == 0` and
    /// an unparseable existing prefs file are typed errors; on any
    /// error the running session keeps its previous setting.
    pub fn set_history_prefs(&self, prefs: HistoryPrefs) -> Result<(), VaultError> {
        Ok(self.inner.set_history_prefs(prefs.into())?)
    }

    /// Page through a file's version history, newest first (O-3
    /// #541). A compaction between pages invalidates the cursor with
    /// `InvalidArgument("history changed, restart paging")` — reload
    /// page one.
    pub fn list_versions(
        &self,
        path: String,
        paging: Paging,
    ) -> Result<VersionSummaryPage, VaultError> {
        Ok(self.inner.list_versions(&path, paging.into())?.into())
    }

    /// The exact bytes of one version, integrity-verified — wrong
    /// bytes are never served (`HistoryUnavailable` instead).
    pub fn version_content(
        &self,
        path: String,
        version_hash: String,
    ) -> Result<String, VaultError> {
        Ok(self.inner.version_content(&path, &version_hash)?)
    }

    /// Restore a (verified) version through the standard save
    /// machinery — conflict-detected, atomic, itself versioned.
    /// History is never rewritten.
    pub fn restore_version(
        &self,
        path: String,
        version_hash: String,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        Ok(self
            .inner
            .restore_version(&path, &version_hash, expected_content_hash.as_deref())?
            .into())
    }

    /// The recoverable deleted files (newest per path, journal
    /// timestamps where known, `deleted_at_ms` descending).
    pub fn list_deleted_files(&self, paging: Paging) -> Result<DeletedFilePage, VaultError> {
        Ok(self.inner.list_deleted_files(paging.into())?.into())
    }

    /// Recover a deleted file to its pre-deletion bytes; the recovered
    /// file keeps its history. Occupied destination →
    /// `DestinationExists`, nothing written. A recovery whose bytes landed
    /// and whose index step failed is `PublishedUnindexed`, not an error
    /// (#2238).
    pub fn recover_deleted_file(&self, path: String) -> Result<RecoverDeletedOutcome, VaultError> {
        Ok(self.inner.recover_deleted_file(&path)?.into())
    }

    /// Create-if-absent write: existing destination (on disk or in the
    /// index) → `DestinationExists`; else the standard save machinery.
    /// Restore As… (#795): recover a deleted file's tail content to
    /// a CALLER-CHOSEN destination (no-clobber; the remnant log
    /// re-binds to the new path, history following the file). Its outcome
    /// is `recover_deleted_file`'s (#2238).
    pub fn recover_deleted_file_as(
        &self,
        path: String,
        destination: String,
    ) -> Result<RecoverDeletedOutcome, VaultError> {
        Ok(self
            .inner
            .recover_deleted_file_as(&path, &destination)?
            .into())
    }

    pub fn create_exclusive(
        &self,
        path: String,
        content: String,
    ) -> Result<SaveReport, VaultError> {
        Ok(self.inner.create_exclusive(&path, &content)?.into())
    }

    /// `create_exclusive` with the typed post-publish outcome (#1123):
    /// `Err` is a REFUSAL (nothing landed); `PublishedUnindexed` means
    /// the no-replace write landed and the index/commit then failed —
    /// the bytes are on disk (the hash is reported) and the next scan
    /// indexes them, so a host finishes its flow as a create and never
    /// retries under another name. Additive: `create_exclusive` keeps
    /// its one-error shape for callers that have not adopted this.
    pub fn create_exclusive_reporting(
        &self,
        path: String,
        content: String,
    ) -> Result<CreateExclusiveOutcome, VaultError> {
        Ok(self
            .inner
            .create_exclusive_reporting(&path, &content)?
            .into())
    }

    /// Create-if-absent BYTES write (#910): the binary / non-UTF-8 sibling
    /// of `create_exclusive`. Same no-clobber contract — an occupied
    /// destination (on disk or in the case-insensitive index) is
    /// `DestinationExists`, nothing written — so a host's file-drop import
    /// funnel can copy an image / PDF / arbitrary binary byte-for-byte
    /// with the identical collision surface the text path uses.
    pub fn create_exclusive_bytes(
        &self,
        path: String,
        bytes: Vec<u8>,
    ) -> Result<SaveReport, VaultError> {
        Ok(self.inner.create_exclusive_bytes(&path, &bytes)?.into())
    }

    /// The byte ceiling above which a write is refused (`FileTooLarge`).
    /// A host reads this to PRE-CHECK a dropped file's size and refuse an
    /// oversized import gracefully BEFORE reading it into memory and
    /// lowering it across the FFI — where a >2 GiB `Data`/`String` would
    /// otherwise trap in the generated `Int32(count)` converter (#910).
    pub fn large_file_refuse_bytes(&self) -> u64 {
        self.inner.large_file_refuse_bytes()
    }

    /// Structured diff between two (verified) versions (O-4 #542) —
    /// named operations in document order, never a side-by-side dump.
    pub fn diff_versions(
        &self,
        path: String,
        from_hash: String,
        to_hash: String,
    ) -> Result<StructuredDiff, VaultError> {
        Ok(self
            .inner
            .diff_versions(&path, &from_hash, &to_hash)?
            .into())
    }

    /// What changed since the last recorded open. Hosts MUST call this
    /// BEFORE `mark_opened` (the pinned funnel order — marking first
    /// always reports Unchanged).
    pub fn changes_since_last_open(&self, path: String) -> Result<ChangesSinceOpen, VaultError> {
        Ok(self.inner.changes_since_last_open(&path)?.into())
    }

    /// Record "opened now, at this content" into `open_marks`.
    pub fn mark_opened(&self, path: String) -> Result<(), VaultError> {
        self.inner.mark_opened(&path)?;
        Ok(())
    }

    /// All outgoing links from `path` in document order, including
    /// resolved (internal-and-found), unresolved (internal-and-missing),
    /// and external links. UI uses `kind` + `is_external` +
    /// `is_unresolved` to render each in its own style.
    pub fn outgoing_links(&self, path: String) -> Result<Vec<OutgoingLink>, VaultError> {
        Ok(self
            .inner
            .outgoing_links(&path)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Paged inbound-link query: every file that links TO `path`,
    /// with the context core cached around the link (±60 bytes),
    /// trimmed when read to start and end on whole words with "…"
    /// where it was cut (#1782). External links never appear here.
    pub fn backlinks(&self, path: String, paging: Paging) -> Result<BacklinkPage, VaultError> {
        let page = self.inner.backlinks(&path, paging.into())?;
        Ok(page.into())
    }

    /// Bundle of backlinks + outgoing links + properties for `path`,
    /// fetched under a single mutex acquisition. The host UI's note-
    /// load handler should prefer this over three separate calls
    /// (#92 item 4) — same total work, one contiguous lock-hold
    /// instead of three races against the scanner transaction.
    pub fn note_load_bundle(
        &self,
        path: String,
        backlinks_paging: Paging,
    ) -> Result<NoteLoadBundle, VaultError> {
        let bundle = self
            .inner
            .note_load_bundle(&path, backlinks_paging.into())?;
        Ok(bundle.into())
    }

    /// The bounded panel twin of `note_load_bundle` (W4-2 round 10):
    /// limits apply in core SQL before anything crosses FFI.
    pub fn note_link_panels(
        &self,
        path: String,
        backlinks_paging: Paging,
        outgoing_limit: u32,
        embed_limit: u32,
    ) -> Result<NoteLinkPanels, VaultError> {
        let panels = self.inner.note_link_panels(
            &path,
            backlinks_paging.into(),
            outgoing_limit,
            embed_limit,
        )?;
        Ok(panels.into())
    }

    /// Bounded outline read (W4-2 round 10); unknown paths return an
    /// empty page.
    pub fn note_outline(&self, path: String, limit: u32) -> Result<OutlinePage, VaultError> {
        Ok(self.inner.note_outline(&path, limit)?.into())
    }

    /// Paged vault-wide audit of unresolved internal links.
    pub fn list_unresolved_links(&self, paging: Paging) -> Result<UnresolvedLinkPage, VaultError> {
        let page = self.inner.list_unresolved_links(paging.into())?;
        Ok(page.into())
    }

    /// Filtered whole-graph projection (Milestone P #552). Sync —
    /// the host dispatches off-main per the AppState pattern.
    pub fn graph_snapshot(&self, filter: GraphFilter) -> Result<GraphSnapshot, VaultError> {
        Ok(self.inner.graph_snapshot(filter.into())?.into())
    }

    /// `graph_snapshot` under a cancel token (W7-7 PR 7, codex PR 7 round 4
    /// finding 5): polled per node and edge; the index build and the mtime
    /// read are interrupted inside SQLite.
    pub fn graph_snapshot_cancellable(
        &self,
        filter: GraphFilter,
        cancel: Arc<CancelToken>,
    ) -> Result<GraphSnapshot, VaultError> {
        Ok(self
            .inner
            .graph_snapshot_cancellable(filter.into(), &cancel.inner)?
            .into())
    }

    /// Depth-limited (1..=3, clamped) undirected neighborhood of one
    /// note (#552). The filter applies before traversal.
    pub fn graph_neighborhood(
        &self,
        path: String,
        depth: u32,
        filter: GraphFilter,
    ) -> Result<GraphNeighborhood, VaultError> {
        Ok(self
            .inner
            .graph_neighborhood(&path, depth, filter.into())?
            .into())
    }

    /// Cheap graph-change probe (#552): bumps once per applied
    /// mutation batch; 0 until the first graph query builds the
    /// index. The refresh contract: re-query on VaultEventListener
    /// file-change / scan-finished events, refresh surfaces on change.
    pub fn graph_generation(&self) -> u64 {
        self.inner.graph_generation()
    }

    /// The visible set under a query (W6-2 PR 0b, contracts doc 0b-6):
    /// the ids that pass the needle and the kind overlay, the
    /// label-priority subset, the total under the backend filter, and the
    /// generation read (0b-2b — discard on mismatch).
    pub fn graph_visibility(
        &self,
        query: GraphVisibilityQuery,
    ) -> Result<GraphVisibility, VaultError> {
        Ok(self.inner.graph_visibility(&query.into())?.into())
    }

    /// The topology under a query and a config (0b-6b, design B): every
    /// visible node with its key, label, kind, in-links, diameter, group,
    /// label slot and visible neighbours — one crossing per rebuild.
    pub fn graph_topology(
        &self,
        query: GraphVisibilityQuery,
        config: GraphConfig,
    ) -> Result<GraphTopology, VaultError> {
        Ok(self
            .inner
            .graph_topology(&query.into(), &config.into())?
            .into())
    }

    /// `graph_topology` under a cancel token (W7-7 PR 7).
    pub fn graph_topology_cancellable(
        &self,
        query: GraphVisibilityQuery,
        config: GraphConfig,
        cancel: Arc<CancelToken>,
    ) -> Result<GraphTopology, VaultError> {
        Ok(self
            .inner
            .graph_topology_cancellable(&query.into(), &config.into(), &cancel.inner)?
            .into())
    }

    /// The VISIBLE neighbours of `id` under a query (0b-6b): both
    /// directions, unique, in the snapshot's edge order.
    pub fn graph_neighbors(
        &self,
        query: GraphVisibilityQuery,
        id: u64,
    ) -> Result<GraphNeighbors, VaultError> {
        Ok(self.inner.graph_neighbors(&query.into(), id)?.into())
    }

    /// The Connections tree for `path` (0b-4): flat pre-order rows, split
    /// by centre incidence, ordered by core's label order, nested
    /// `depth - 1` further levels, ids built from stable keys.
    pub fn graph_connections_tree(
        &self,
        path: String,
        depth: u32,
        filter: GraphFilter,
    ) -> Result<GraphConnectionsTree, VaultError> {
        Ok(self
            .inner
            .graph_connections_tree(&path, depth, filter.into())?
            .into())
    }

    /// `graph_connections_tree` under a cancel token (W7-7 PR 7).
    pub fn graph_connections_tree_cancellable(
        &self,
        path: String,
        depth: u32,
        filter: GraphFilter,
        cancel: Arc<CancelToken>,
    ) -> Result<GraphConnectionsTree, VaultError> {
        Ok(self
            .inner
            .graph_connections_tree_cancellable(&path, depth, filter.into(), &cancel.inner)?
            .into())
    }

    /// The table rows under a query, core-formatted (nine cells) and in
    /// `sort`'s order (0b-7).
    pub fn graph_table_rows(
        &self,
        query: GraphVisibilityQuery,
        sort: GraphTableSort,
    ) -> Result<GraphTableRows, VaultError> {
        Ok(self
            .inner
            .graph_table_rows(&query.into(), sort.into())?
            .into())
    }

    /// `graph_table_rows` under a cancel token (W7-7 PR 7).
    pub fn graph_table_rows_cancellable(
        &self,
        query: GraphVisibilityQuery,
        sort: GraphTableSort,
        cancel: Arc<CancelToken>,
    ) -> Result<GraphTableRows, VaultError> {
        Ok(self
            .inner
            .graph_table_rows_cancellable(&query.into(), sort.into(), &cancel.inner)?
            .into())
    }

    /// Cheap discriminator for interaction caches backed by indexed content.
    pub fn interaction_generation(&self) -> u64 {
        self.inner.interaction_generation()
    }

    /// Snapshot the current graph under `filter` and seed a
    /// [`LayoutSession`] (#558). The session keeps the force-directed
    /// layout state pointer-side; only flat position buffers cross the
    /// FFI. All of its methods are off-main-callable — the host drives
    /// ticks from a background task. Builds the graph index on first use.
    pub fn start_graph_layout(
        self: Arc<Self>,
        filter: GraphFilter,
        forces: LayoutForces,
        config: LayoutConfig,
    ) -> Result<Arc<LayoutSession>, VaultError> {
        let core_filter: core::graph::GraphFilter = filter.into();
        let core_config: core::graph_layout::LayoutConfig = config.into();
        let (engine, topology) =
            self.inner
                .start_layout(core_filter, forces.into(), core_config)?;
        let state = LayoutState::new(engine, topology, core_config.max_iterations);
        Ok(Arc::new(LayoutSession {
            session: Arc::clone(&self),
            filter: core_filter,
            state: std::sync::Mutex::new(state),
            _census: census_live::Marker::count(&census_live::LAYOUT_SESSIONS),
        }))
    }

    /// Paged list of files whose frontmatter contains property `key`
    /// with a value matching `value` (case-insensitive). For list /
    /// tag_list properties, each element is searched independently.
    pub fn files_with_property(
        &self,
        key: String,
        value: String,
        paging: Paging,
    ) -> Result<FileSummaryPage, VaultError> {
        let page = self
            .inner
            .files_with_property(&key, &value, paging.into())?;
        Ok(page.into())
    }

    /// Every distinct frontmatter property key in the vault, key-sorted,
    /// each with the count of files that carry it and the sorted distinct
    /// value kinds observed for it (m_spec §M-5). For the app's future
    /// property browser.
    pub fn list_property_keys(&self) -> Result<Vec<PropertyKeySummary>, VaultError> {
        let keys = self.inner.list_property_keys()?;
        Ok(keys.into_iter().map(Into::into).collect())
    }

    /// Paged list of files carrying property `key` with any value
    /// (m_spec §M-5) — the key-only companion to `files_with_property`.
    pub fn files_with_property_key(
        &self,
        key: String,
        paging: Paging,
    ) -> Result<FileSummaryPage, VaultError> {
        let page = self.inner.files_with_property_key(&key, paging.into())?;
        Ok(page.into())
    }

    /// Full-text search. Cancellable via the supplied `cancel`
    /// token. `Vault`, `Folder`, and `Tag` scopes are live (`Tag`
    /// lists all tagged files on an empty query); the reserved
    /// `File` scope returns `VaultError::Unsupported` — see
    /// `SearchScope`.
    pub fn full_text_search(
        &self,
        query: String,
        scope: SearchScope,
        cancel: Arc<CancelToken>,
    ) -> Result<QueryResultSet, VaultError> {
        let scope: core::SearchScope = scope.into();
        let result = self.inner.full_text_search(&query, &scope, &cancel.inner)?;
        Ok(result.into())
    }

    /// Enumerate templates under the vault's templates folder
    /// (defaults to `Templates/`, configurable via `SessionConfig`).
    ///
    /// Returns an empty list when the selected templates folder is absent or
    /// vanished after session open. Returns `Cancelled` when the supplied token
    /// is signalled. Only `.md` files are included; results are sorted
    /// alphabetically by name (case-insensitive).
    pub fn list_templates(
        &self,
        cancel: Arc<CancelToken>,
    ) -> Result<Vec<TemplateSummary>, VaultError> {
        Ok(self
            .inner
            .list_templates(&cancel.inner)?
            .into_iter()
            .map(TemplateSummary::from)
            .collect())
    }

    /// Every task parsed from `path`, in document order. Empty result
    /// when the file isn't indexed yet or has no tasks. Used by the
    /// Mac per-file Tasks panel.
    pub fn tasks_for_file(&self, path: String) -> Result<Vec<TaskItem>, VaultError> {
        Ok(self
            .inner
            .tasks_for_file(&path)?
            .into_iter()
            .map(TaskItem::from)
            .collect())
    }

    /// Bounded per-note task read (W4-3): the panel twin of
    /// `tasks_for_file`, limited in SQL with true totals alongside.
    pub fn note_tasks(&self, path: String, limit: u32) -> Result<NoteTasksPage, VaultError> {
        Ok(self.inner.note_tasks(&path, limit)?.into())
    }

    /// Repair one path's index after a post-write failure
    /// (adversarial round 12): `save_text` writes the file before
    /// the index commit, so a failure in between leaves disk newer
    /// than the index — hosts call this before re-querying task
    /// surfaces so the stale index cannot resurrect ghost rows.
    pub fn reindex_path(&self, path: String) -> Result<(), VaultError> {
        Ok(self.inner.reindex_path(&path)?)
    }

    /// Repair-or-contain for the host repair coordinator (W4-3
    /// adversarial round 31). `Repaired`: index is disk truth.
    /// `Contained`: a persistent file condition (unreadable,
    /// non-UTF-8, oversize) was contained honest-empty with a
    /// self-healing durable marker — task queries are safe, the
    /// host may release its gate. `Declined`: another process
    /// committed mid-attempt; retry. Database failures throw.
    pub fn repair_or_contain_path(
        &self,
        path: String,
    ) -> Result<TaskIndexRepairOutcome, VaultError> {
        Ok(self.inner.repair_or_contain_path(&path)?.into())
    }

    /// Cross-process-aware revision for paged index snapshots
    /// (adversarial round 14): the session-local generation cannot
    /// see another process committing to the shared cache database;
    /// this folds SQLite's `data_version` in so paging drift checks
    /// stay honest across sessions and processes.
    pub fn tasks_index_revision(&self) -> u64 {
        self.inner.tasks_index_revision()
    }

    /// Paged vault-wide task query. Used by the Mac TasksReviewView
    /// to render filtered overdue / today / soon views without
    /// loading every task into memory.
    pub fn tasks_in_vault(
        &self,
        filter: TaskFilter,
        paging: Paging,
    ) -> Result<TaskWithLocationPage, VaultError> {
        let page = self.inner.tasks_in_vault(filter.into(), paging.into())?;
        Ok(page.into())
    }

    /// Replace one task's `[X]` status character in place, routed
    /// through `save_text` so the index, op-log, and conflict
    /// detection stay consistent with editor saves.
    ///
    /// `new_status_char` must be **exactly one printable ASCII
    /// character**, excluding `[`, `]`, `\n`, `\r`, `\t`. This is
    /// narrower than "any Unicode scalar" by design:
    ///
    /// - `\n` / `\r` would split the task line in two and corrupt
    ///   the file (re-parse would lose the task entirely).
    /// - `[` / `]` would unbalance the `[X]` bracket pair and
    ///   confuse downstream parsing.
    /// - Non-ASCII / control characters either don't render as a
    ///   task in any consumer or break the GFM checkbox convention.
    ///
    /// The Mac UI today only emits `' '` / `'x'` / `'/'` / `'-'`,
    /// well inside the allowlist. Scripted callers and tester
    /// explorations get a clean `InvalidArgument` instead of
    /// silent file corruption (#147 / red-team L4).
    pub fn toggle_task_status(
        &self,
        path: String,
        ordinal: u32,
        new_status_char: String,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        let mut chars = new_status_char.chars();
        let c = chars.next().ok_or(VaultError::InvalidArgument {
            message:
                "new_status_char must be exactly one printable ASCII character (got empty string)"
                    .to_string(),
        })?;
        if chars.next().is_some() {
            return Err(VaultError::InvalidArgument {
                message: format!(
                    "new_status_char must be exactly one printable ASCII character (got {new_status_char:?} — multiple scalars / grapheme cluster)"
                ),
            });
        }
        if !is_allowed_status_char(c) {
            return Err(VaultError::InvalidArgument {
                message: format!(
                    "new_status_char {c:?} is not allowed — must be printable ASCII (0x20..=0x7E), excluding `[`, `]`, `\\n`, `\\r`, `\\t`"
                ),
            });
        }
        let report =
            self.inner
                .toggle_task_status(&path, ordinal, c, expected_content_hash.as_deref())?;
        Ok(report.into())
    }

    /// Insert or replace a YAML frontmatter property. Routes through
    /// the same atomic-write + reindex + op-log pipeline as
    /// `save_text` so the host UI can reuse the conflict dialog and
    /// op-log surface without special-casing.
    ///
    /// Existing keys keep their position in the frontmatter block; a
    /// brand-new key appends at the end. The body of the note is
    /// byte-identical to its pre-edit state.
    pub fn set_property(
        &self,
        path: String,
        key: String,
        value: PropertyValue,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        let report =
            self.inner
                .set_property(&path, &key, value.into(), expected_content_hash.as_deref())?;
        Ok(report.into())
    }

    /// Remove a YAML frontmatter property. When the deletion empties
    /// the frontmatter, the `---` shell is removed too.
    ///
    /// When the key isn't present (or the file has no frontmatter),
    /// the call short-circuits: no write, no op-log entry — but
    /// `expected_content_hash` is still validated so callers don't
    /// silently miss a stale-read race.
    pub fn delete_property(
        &self,
        path: String,
        key: String,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        let report = self
            .inner
            .delete_property(&path, &key, expected_content_hash.as_deref())?;
        Ok(report.into())
    }

    /// Set the exact typed key published by the property read surface.
    pub fn set_property_by_identity(
        &self,
        path: String,
        identity: String,
        value: PropertyValue,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        Ok(self
            .inner
            .set_property_by_identity(
                &path,
                &identity,
                value.into(),
                expected_content_hash.as_deref(),
            )?
            .into())
    }

    /// Delete the exact typed key published by the property read surface.
    pub fn delete_property_by_identity(
        &self,
        path: String,
        identity: String,
        expected_content_hash: Option<String>,
    ) -> Result<SaveReport, VaultError> {
        Ok(self
            .inner
            .delete_property_by_identity(&path, &identity, expected_content_hash.as_deref())?
            .into())
    }

    /// Rename one typed identity to a literal string name across the vault.
    pub fn rename_property_by_identity_across_vault(
        &self,
        identity: String,
        new_key: String,
        dry_run: bool,
        cancel: Arc<CancelToken>,
    ) -> Result<RenameReport, VaultError> {
        Ok(self
            .inner
            .rename_property_by_identity_across_vault(&identity, &new_key, dry_run, &cancel.inner)?
            .into())
    }

    /// Rename a YAML frontmatter property across every file in the
    /// vault that currently carries `old_key`. `dry_run = true`
    /// returns the per-file diff without writing; `dry_run = false`
    /// iterates per-file with atomic save_text calls.
    ///
    /// Per-file `WriteConflict` from external mid-rename modification
    /// becomes a `RenameFailed` entry; the rest of the vault still
    /// processes.
    pub fn rename_property_across_vault(
        &self,
        old_key: String,
        new_key: String,
        dry_run: bool,
        cancel: Arc<CancelToken>,
    ) -> Result<RenameReport, VaultError> {
        let report =
            self.inner
                .rename_property_across_vault(&old_key, &new_key, dry_run, &cancel.inner)?;
        Ok(report.into())
    }

    /// Resolve one `![[…]]` embed into the text or bytes the UI
    /// needs to render. Note targets recurse up to depth 3; deeper
    /// embeds surface as `Unresolved { DepthLimitReached }`.
    ///
    /// `cancel` (#1287, locked decision 05 §4) is the caller's batch or
    /// request token: the host cancels it when the walk's task is cancelled
    /// or its note's selection changes, and the walk stops at its next node
    /// with `VaultError::Cancelled`.
    pub fn resolve_embed(
        &self,
        host_path: String,
        target: String,
        alt: Option<String>,
        cancel: Arc<CancelToken>,
    ) -> Result<EmbedResolution, VaultError> {
        // #433: `alt` is the authored display text of the link being
        // resolved (image embeds: the alt text). Threading it from
        // the caller's OutgoingLink replaces the per-image host
        // re-read #419 shipped with.
        let resolution = self
            .inner
            .resolve_embed(&host_path, &target, alt, &cancel.inner)?;
        Ok(resolution.into())
    }

    /// Resolve a transient editor preview under core-owned cumulative bounds.
    ///
    /// `cancel` (#1279, locked decision 05 §4) is the preview request's:
    /// the host cancels it when the preview is closed, superseded,
    /// invalidated or disposed, and the walk stops at its next node with
    /// `VaultError::Cancelled`.
    pub fn resolve_embed_preview(
        &self,
        host_path: String,
        target: String,
        alt: Option<String>,
        cancel: Arc<CancelToken>,
    ) -> Result<EmbedPreviewResolution, VaultError> {
        Ok(self
            .inner
            .resolve_embed_preview(&host_path, &target, alt, &cancel.inner)?
            .into())
    }

    /// Pool-clamped preview (W4-2 round 11): image payloads past the
    /// caller's remaining note-wide pool never cross the FFI. `cancel`
    /// (#1279) is the panel load's: the host cancels it when the note
    /// changes or the panel shuts down.
    pub fn resolve_embed_preview_pooled(
        &self,
        host_path: String,
        target: String,
        alt: Option<String>,
        image_pool_bytes: u64,
        cancel: Arc<CancelToken>,
    ) -> Result<EmbedPreviewResolution, VaultError> {
        Ok(self
            .inner
            .resolve_embed_preview_pooled(
                &host_path,
                &target,
                alt,
                image_pool_bytes,
                &cancel.inner,
            )?
            .into())
    }

    /// Resolve one READING-CARD embed (W3-5): preview budgets, nested
    /// image payloads never marshalled, root image included only when
    /// it fits `image_budget_bytes` — with its true size reported so
    /// the caller charges its note-wide pool honestly. `cancel` (#1279)
    /// is the reading refresh's: the host cancels it when the refresh is
    /// superseded, detached or disposed.
    pub fn resolve_embed_reading_card(
        &self,
        host_path: String,
        target: String,
        alt: Option<String>,
        image_budget_bytes: u64,
        cancel: Arc<CancelToken>,
    ) -> Result<EmbedReadingCard, VaultError> {
        Ok(self
            .inner
            .resolve_embed_reading_card(
                &host_path,
                &target,
                alt,
                image_budget_bytes,
                &cancel.inner,
            )?
            .into())
    }
    /// Read a binary attachment from the vault. Used by the read-
    /// pane image preview + future "open original" / copy flows.
    /// Returns the raw bytes alongside an inferred MIME type.
    pub fn read_attachment(&self, path: String) -> Result<AttachmentBytes, VaultError> {
        let attachment = self.inner.read_attachment(&path)?;
        Ok(attachment.into())
    }

    /// Render the template at `template_path` against `context`. The
    /// host reads `body` and parks the editor's cursor at
    /// `cursor_byte_offset` if it's `Some(_)`.
    ///
    /// Variable allowlist (per `docs/plans/05` §8.2): `{{date}}`,
    /// `{{date:FMT}}`, `{{time}}`, `{{time:FMT}}`, `{{title}}`,
    /// `{{vault}}`, `{{cursor}}`, `{{prompt:Label}}`. Anything else
    /// (including unknown chrono format specifiers) survives verbatim
    /// in the output, so a typo can never blow up the create-from-
    /// template flow.
    pub fn render_template(
        &self,
        template_path: String,
        context: TemplateContext,
    ) -> Result<RenderedTemplate, VaultError> {
        let rendered = self.inner.render_template(&template_path, context.into())?;
        Ok(rendered.into())
    }

    // --- Milestone K content pipelines (#217 / #218 / #219) -------

    /// Extract + render math blocks in `path` via MathCAT. Honors
    /// the session's `math_prefs`.
    pub fn get_math_blocks(&self, path: String) -> Result<Vec<MathBlock>, VaultError> {
        Ok(self
            .inner
            .get_math_blocks(&path)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Extract + highlight code blocks in `path` via tree-sitter.
    /// Unknown languages fall back to a single `Other` token.
    pub fn get_syntax_tokens(&self, path: String) -> Result<Vec<CodeBlock>, VaultError> {
        Ok(self
            .inner
            .get_syntax_tokens(&path)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Extract + render Mermaid diagrams in `path`. Render failures
    /// surface as typed status; structured description is always
    /// populated.
    pub fn get_diagram_blocks(&self, path: String) -> Result<Vec<DiagramBlock>, VaultError> {
        Ok(self
            .inner
            .get_diagram_blocks(&path)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Ordered whole-document block segmentation for the reading view
    /// (U3-1, #465). Reads `path`, returns each top-level block in
    /// document order with whole-source byte offsets + the exact slice.
    /// The pure `reading_blocks_source` free function is the live-buffer
    /// variant (U3-2) — this one is the initial disk read.
    pub fn reading_blocks(&self, path: String) -> Result<Vec<ReadingBlock>, VaultError> {
        Ok(self
            .inner
            .reading_blocks(&path)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Swap the session's math preferences at runtime. Settings UI
    /// (#224) drives this when the user changes a Picker — the
    /// next `get_math_blocks` call renders with the new prefs.
    /// Audit #259 — the missing FFI surface that left Settings
    /// changes UI-only.
    pub fn set_math_prefs(&self, prefs: MathPrefs) -> Result<(), VaultError> {
        self.inner.set_math_prefs(prefs.into())?;
        Ok(())
    }

    // --- Milestone L citations + bibliography (#278) -------------

    /// Replace the active bibliography sources, reload entries, and
    /// bump the renderer's `BibIndex` version so any cached renders
    /// are invalidated implicitly.
    /// The session's effective citations prefs (#411): the merged
    /// view across `.slate/prefs.json` and the vault-root
    /// `slate.json`, exactly as `from_filesystem` resolved them.
    /// Passive data — pushing sources into the bibliography index
    /// still happens via `set_bibliography_sources`.
    pub fn citations_prefs(&self) -> CitationsPrefs {
        let p = &self.inner.config().citations_prefs;
        CitationsPrefs {
            sources: p.sources.iter().cloned().map(Into::into).collect(),
            default_style: p.default_style.clone(),
            additional_styles: p.additional_styles.clone(),
        }
    }

    pub fn set_bibliography_sources(
        &self,
        sources: Vec<BibliographySource>,
    ) -> Result<Vec<BibLoadWarning>, VaultError> {
        let core_sources: Vec<core::BibliographySource> =
            sources.into_iter().map(Into::into).collect();
        let warnings = self.inner.set_bibliography_sources(core_sources)?;
        Ok(warnings.into_iter().map(Into::into).collect())
    }

    pub fn get_bibliography_entries(&self) -> Result<Vec<BibEntry>, VaultError> {
        Ok(self
            .inner
            .get_bibliography_entries()?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    pub fn get_bibliography_entry(&self, key: String) -> Result<Option<BibEntry>, VaultError> {
        Ok(self.inner.get_bibliography_entry(&key)?.map(Into::into))
    }

    pub fn search_bibliography(&self, query: String) -> Result<Vec<BibEntry>, VaultError> {
        Ok(self
            .inner
            .search_bibliography(&query)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    pub fn list_files_citing(&self, citation_key: String) -> Result<Vec<String>, VaultError> {
        Ok(self
            .inner
            .list_files_citing(&citation_key)?
            .into_iter()
            .map(|f| f.path)
            .collect())
    }

    pub fn list_unresolved_citations(&self) -> Result<Vec<UnresolvedCitation>, VaultError> {
        Ok(self
            .inner
            .list_unresolved_citations()?
            .into_iter()
            .map(|(path, key)| UnresolvedCitation { path, key })
            .collect())
    }

    pub fn list_citations_in_file(
        &self,
        path: String,
    ) -> Result<Vec<CitationReference>, VaultError> {
        Ok(self
            .inner
            .list_citations_in_file(&path)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    pub fn render_citation(
        &self,
        reference: CitationReference,
        style_id: String,
    ) -> Result<RenderedCitation, VaultError> {
        let core_ref: core::CitationReference = reference.into();
        let rendered = self.inner.render_citation(&core_ref, &style_id)?;
        Ok(rendered.into())
    }

    pub fn list_csl_styles(&self) -> Result<Vec<CslStyleInfo>, VaultError> {
        Ok(self
            .inner
            .list_csl_styles()?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Detect external sync systems managing this vault (M-1, #532).
    ///
    /// Filesystem-probe based (sync markers never reach the index).
    /// Sessions without a filesystem root return a report with
    /// `supported == false` rather than an error. Synchronous and
    /// cheap; dispatch off the UI thread like any FFI call.
    pub fn detect_sync(&self) -> Result<SyncDetectionReport, VaultError> {
        Ok(self.inner.detect_sync()?.into())
    }

    /// Read the LiveSync plugin's config, credential-free (M-2, #533).
    ///
    /// Same no-fs-root rule as `detect_sync`: `NotPresent`, never an
    /// error. Only the six allow-listed fields are ever read out of
    /// the plugin's JSON.
    pub fn livesync_config(&self) -> Result<LiveSyncConfigStatus, VaultError> {
        Ok(self.inner.livesync_config()?.into())
    }
}

/// Cooperative cancellation token exposed to foreign callers.
///
/// Construct one with `CancelToken()`, hand it to a long-running call
/// like `scan_initial`, and call `cancel()` from another thread (or
/// dispatch queue) to abort. The token is reference-counted via
/// `Arc` so the foreground UI and the worker can share the same
/// instance without cloning state.
#[derive(uniffi::Object)]
pub struct CancelToken {
    inner: core::CancelToken,
    _census: census_live::Marker,
}

#[uniffi::export]
impl CancelToken {
    #[uniffi::constructor]
    pub fn new() -> Arc<Self> {
        Arc::new(Self {
            inner: core::CancelToken::new(),
            _census: census_live::Marker::count(&census_live::CANCEL_TOKENS),
        })
    }

    /// Signal cancellation. Subsequent checks inside running operations
    /// (e.g. `scan_initial`) will return `VaultError::Cancelled`.
    pub fn cancel(&self) {
        self.inner.cancel();
    }

    /// Whether cancellation has been signalled. Useful for callers that
    /// want to short-circuit work before invoking an FFI call.
    pub fn is_cancelled(&self) -> bool {
        self.inner.is_cancelled()
    }
}

// --- Milestone M sync detection (M-1, #532) ---------------------------

/// Mirrors `slate_core::sync_detect::SyncProviderKind`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum SyncProviderKind {
    LiveSync,
    ICloudDrive,
    Dropbox,
    OneDrive,
    GoogleDrive,
    Git,
    Syncthing,
}

impl From<core::sync_detect::SyncProviderKind> for SyncProviderKind {
    fn from(k: core::sync_detect::SyncProviderKind) -> Self {
        use core::sync_detect::SyncProviderKind as K;
        match k {
            K::LiveSync => Self::LiveSync,
            K::ICloudDrive => Self::ICloudDrive,
            K::Dropbox => Self::Dropbox,
            K::OneDrive => Self::OneDrive,
            K::GoogleDrive => Self::GoogleDrive,
            K::Git => Self::Git,
            K::Syncthing => Self::Syncthing,
        }
    }
}

/// Mirrors `slate_core::TaskIndexRepairOutcome` (W4-3 round 31).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum TaskIndexRepairOutcome {
    Repaired,
    Contained,
    Declined,
}

impl From<core::TaskIndexRepairOutcome> for TaskIndexRepairOutcome {
    fn from(o: core::TaskIndexRepairOutcome) -> Self {
        use core::TaskIndexRepairOutcome as O;
        match o {
            O::Repaired => Self::Repaired,
            O::Contained => Self::Contained,
            O::Declined => Self::Declined,
        }
    }
}

/// Mirrors `slate_core::sync_detect::RiskLevel`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum RiskLevel {
    Low,
    Medium,
    High,
}

impl From<core::sync_detect::RiskLevel> for RiskLevel {
    fn from(r: core::sync_detect::RiskLevel) -> Self {
        use core::sync_detect::RiskLevel as R;
        match r {
            R::Low => Self::Low,
            R::Medium => Self::Medium,
            R::High => Self::High,
        }
    }
}

/// Mirrors `slate_core::sync_detect::DetectedSyncProvider`, plus the
/// pre-rendered `display_name` — uniffi enums can't carry methods, and
/// the normative display-name table must stay in core (single source
/// for the M-3 row labels and CLI output).
#[derive(Debug, Clone, uniffi::Record)]
pub struct DetectedSyncProvider {
    pub kind: SyncProviderKind,
    pub display_name: String,
    /// Vault-relative when the marker is inside the vault; absolute
    /// when it is an ancestor/location signal.
    pub evidence_paths: Vec<String>,
    pub risk_level: RiskLevel,
    /// Full recommendation sentence(s) — exact user-facing copy.
    pub recommendation: String,
}

impl From<core::sync_detect::DetectedSyncProvider> for DetectedSyncProvider {
    fn from(p: core::sync_detect::DetectedSyncProvider) -> Self {
        Self {
            display_name: p.kind.display_name().to_string(),
            kind: p.kind.into(),
            evidence_paths: p.evidence_paths,
            risk_level: p.risk_level.into(),
            recommendation: p.recommendation,
        }
    }
}

/// Mirrors `slate_core::sync_detect::SyncDetectionReport`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct SyncDetectionReport {
    /// Detector-table order, deterministic.
    pub providers: Vec<DetectedSyncProvider>,
    /// `Some(copy)` when ≥ 2 providers with risk ≥ Medium are detected.
    pub multi_sync_warning: Option<String>,
    /// Pre-rendered VoiceOver summary.
    pub audio_summary: String,
    /// `false` when the session has no filesystem root: detection
    /// unsupported, `providers` empty.
    pub supported: bool,
}

impl From<core::sync_detect::SyncDetectionReport> for SyncDetectionReport {
    fn from(r: core::sync_detect::SyncDetectionReport) -> Self {
        Self {
            providers: r.providers.into_iter().map(Into::into).collect(),
            multi_sync_warning: r.multi_sync_warning,
            audio_summary: r.audio_summary,
            supported: r.supported,
        }
    }
}

/// Mirrors `slate_core::sync_detect::LiveSyncConfig` (M-2, #533) —
/// the credential-free allow-listed subset of the plugin's data.json.
#[derive(Debug, Clone, uniffi::Record)]
pub struct LiveSyncConfig {
    /// Host (+ optional port) only — never userinfo/path/query/fragment.
    pub server_host: Option<String>,
    pub database: Option<String>,
    pub live_sync_enabled: Option<bool>,
    pub sync_on_save: Option<bool>,
    pub sync_on_start: Option<bool>,
    pub end_to_end_encryption: Option<bool>,
}

impl From<core::sync_detect::LiveSyncConfig> for LiveSyncConfig {
    fn from(c: core::sync_detect::LiveSyncConfig) -> Self {
        Self {
            server_host: c.server_host,
            database: c.database,
            live_sync_enabled: c.live_sync_enabled,
            sync_on_save: c.sync_on_save,
            sync_on_start: c.sync_on_start,
            end_to_end_encryption: c.end_to_end_encryption,
        }
    }
}

/// Mirrors `slate_core::sync_detect::LiveSyncConfigStatus`.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum LiveSyncConfigStatus {
    NotPresent,
    Parsed { config: LiveSyncConfig },
    Malformed { reason: String },
}

impl From<core::sync_detect::LiveSyncConfigStatus> for LiveSyncConfigStatus {
    fn from(s: core::sync_detect::LiveSyncConfigStatus) -> Self {
        use core::sync_detect::LiveSyncConfigStatus as S;
        match s {
            S::NotPresent => Self::NotPresent,
            S::Parsed(config) => Self::Parsed {
                config: config.into(),
            },
            S::Malformed { reason } => Self::Malformed { reason },
        }
    }
}

/// Filter passed to `list_files`.
#[derive(uniffi::Enum)]
pub enum FileFilter {
    All,
    MarkdownOnly,
    /// Markdown notes plus `.canvas` files (Milestone T, #361) — the
    /// openable-document set for quick open / the file tree (#369).
    MarkdownAndCanvas,
    /// Markdown notes plus `.canvas` and `.base` files (Milestone N, #702).
    OpenableDocuments,
}

impl From<FileFilter> for core::FileFilter {
    fn from(f: FileFilter) -> Self {
        match f {
            FileFilter::All => core::FileFilter::All,
            FileFilter::MarkdownOnly => core::FileFilter::MarkdownOnly,
            FileFilter::MarkdownAndCanvas => core::FileFilter::MarkdownAndCanvas,
            FileFilter::OpenableDocuments => core::FileFilter::OpenableDocuments,
        }
    }
}

/// Caller-supplied paging request.
#[derive(uniffi::Record)]
pub struct Paging {
    pub cursor: Option<String>,
    pub limit: u32,
}

impl From<Paging> for core::Paging {
    fn from(p: Paging) -> Self {
        Self {
            cursor: p.cursor,
            limit: p.limit,
        }
    }
}

/// Light-weight per-file row.
#[derive(uniffi::Record)]
pub struct FileSummary {
    pub path: String,
    pub name: String,
    pub mtime_ms: i64,
    pub size_bytes: u64,
    pub is_markdown: bool,
    pub display_name: Option<String>,
    pub created_date: Option<String>,
    pub created_ms: Option<i64>,
    pub word_count: Option<u32>,
    pub preview: Option<String>,
    pub task_total: u32,
    pub task_open: u32,
}

/// One frontmatter property as exposed across the FFI boundary.
///
/// `kind` is one of `"text"`, `"number"`, `"boolean"`, `"date"`,
/// `"datetime"`, `"wikilink"`, `"list"`, `"tag_list"`. `value_json`
/// is the JSON-encoded value the storage layer round-trips through
/// SQLite — atomic kinds get the literal form (`"foo"`, `42`, `true`,
/// `"2024-01-02"`), list / tag_list get JSON arrays. The Swift /
/// Kotlin side decodes via the platform's JSON parser, which keeps
/// the FFI surface trivially-derived and avoids re-implementing
/// recursive enums across uniffi.
#[derive(uniffi::Record)]
pub struct Property {
    pub key: String,
    pub kind: String,
    pub value_json: String,
    pub key_identity: String,
}

impl From<core::Property> for Property {
    fn from(p: core::Property) -> Self {
        let (kind, value_json) = encode_property(&p.value);
        Self {
            key: p.key,
            key_identity: p.key_identity,
            kind: kind.to_string(),
            value_json,
        }
    }
}

/// Discriminated `PropertyValue` for the write-side API
/// (`set_property`, `rename_property_across_vault`).
///
/// Read-side (`get_file_metadata`, `note_load_bundle`, etc.) keeps
/// returning the `(kind, value_json)` encoding on `Property` — the
/// two surfaces aren't unified because callers reading bulk metadata
/// don't pay the cost of a tagged union per row, while callers
/// writing one edit at a time get a clean discriminated value they
/// can pattern-match instead of dispatching on a kind string.
#[derive(Debug, Clone, PartialEq, uniffi::Enum)]
pub enum PropertyValue {
    Text { value: String },
    Integer { value: i64 },
    Float { value: f64 },
    Boolean { value: bool },
    Date { value: String },
    Datetime { value: String },
    Wikilink { target: String },
    List { items: Vec<PropertyValue> },
    TagList { tags: Vec<String> },
}

impl From<PropertyValue> for core::PropertyValue {
    fn from(v: PropertyValue) -> Self {
        match v {
            PropertyValue::Text { value } => core::PropertyValue::Text(value),
            PropertyValue::Integer { value } => core::PropertyValue::Integer(value),
            PropertyValue::Float { value } => core::PropertyValue::Float(value),
            PropertyValue::Boolean { value } => core::PropertyValue::Boolean(value),
            PropertyValue::Date { value } => core::PropertyValue::Date(value),
            PropertyValue::Datetime { value } => core::PropertyValue::Datetime(value),
            PropertyValue::Wikilink { target } => core::PropertyValue::Wikilink(target),
            PropertyValue::List { items } => {
                core::PropertyValue::List(items.into_iter().map(Into::into).collect())
            }
            PropertyValue::TagList { tags } => core::PropertyValue::TagList(tags),
        }
    }
}

/// FFI-side encoder. Mirrors the SQLite encoding in
/// `properties_db::serialize_value` so a property loaded from the
/// DB and a property freshly parsed at boundary-crossing time
/// produce identical wire-format strings.
fn encode_property(value: &core::PropertyValue) -> (&'static str, String) {
    use core::PropertyValue;
    use serde_json::Value as J;
    let v: J = match value {
        PropertyValue::Text(s) => J::String(s.clone()),
        PropertyValue::Integer(i) => J::from(*i),
        PropertyValue::Float(f) => {
            if f.is_finite() {
                J::from(*f)
            } else {
                J::String(f.to_string())
            }
        }
        PropertyValue::Boolean(b) => J::Bool(*b),
        PropertyValue::Date(s) | PropertyValue::Datetime(s) | PropertyValue::Wikilink(s) => {
            J::String(s.clone())
        }
        PropertyValue::List(items) => J::Array(items.iter().map(encode_inner).collect()),
        PropertyValue::TagList(tags) => J::Array(tags.iter().cloned().map(J::String).collect()),
    };
    let kind = match value {
        PropertyValue::Text(_) => "text",
        PropertyValue::Integer(_) | PropertyValue::Float(_) => "number",
        PropertyValue::Boolean(_) => "boolean",
        PropertyValue::Date(_) => "date",
        PropertyValue::Datetime(_) => "datetime",
        PropertyValue::Wikilink(_) => "wikilink",
        PropertyValue::List(_) => "list",
        PropertyValue::TagList(_) => "tag_list",
    };
    (kind, v.to_string())
}

fn encode_inner(value: &core::PropertyValue) -> serde_json::Value {
    use core::PropertyValue;
    use serde_json::Value as J;
    match value {
        PropertyValue::Text(s) => J::String(s.clone()),
        PropertyValue::Integer(i) => J::from(*i),
        PropertyValue::Float(f) => {
            if f.is_finite() {
                J::from(*f)
            } else {
                J::String(f.to_string())
            }
        }
        PropertyValue::Boolean(b) => J::Bool(*b),
        PropertyValue::Date(s) | PropertyValue::Datetime(s) | PropertyValue::Wikilink(s) => {
            J::String(s.clone())
        }
        PropertyValue::List(items) => J::Array(items.iter().map(encode_inner).collect()),
        PropertyValue::TagList(tags) => J::Array(tags.iter().cloned().map(J::String).collect()),
    }
}

/// Full per-file metadata returned by `get_file_metadata`.
#[derive(uniffi::Record)]
pub struct FileMetadata {
    pub path: String,
    pub name: String,
    pub mtime_ms: i64,
    pub size_bytes: u64,
    pub is_markdown: bool,
    pub content_hash: String,
    pub headings: Vec<Heading>,
    pub properties: Vec<Property>,
}

impl From<core::FileMetadata> for FileMetadata {
    fn from(m: core::FileMetadata) -> Self {
        Self {
            path: m.path,
            name: m.name,
            mtime_ms: m.mtime_ms,
            size_bytes: m.size_bytes,
            is_markdown: m.is_markdown,
            content_hash: m.content_hash,
            headings: m.headings.into_iter().map(Into::into).collect(),
            properties: m.properties.into_iter().map(Into::into).collect(),
        }
    }
}

impl From<core::FileSummary> for FileSummary {
    fn from(s: core::FileSummary) -> Self {
        Self {
            path: s.path,
            name: s.name,
            mtime_ms: s.mtime_ms,
            size_bytes: s.size_bytes,
            is_markdown: s.is_markdown,
            display_name: s.display_name,
            created_date: s.created_date,
            created_ms: s.created_ms,
            word_count: s.word_count,
            preview: s.preview,
            task_total: s.task_total,
            task_open: s.task_open,
        }
    }
}

/// One distinct property key, the count of files that carry it, and its
/// sorted distinct value kinds (m_spec §M-5). Mirrors
/// `core::PropertyKeySummary` across the FFI boundary for the app's
/// future property browser.
#[derive(uniffi::Record)]
pub struct PropertyKeySummary {
    pub key: String,
    pub file_count: u64,
    pub value_kinds: Vec<String>,
}

impl From<core::PropertyKeySummary> for PropertyKeySummary {
    fn from(s: core::PropertyKeySummary) -> Self {
        Self {
            key: s.key,
            file_count: s.file_count,
            value_kinds: s.value_kinds,
        }
    }
}

/// A page of `FileSummary`. uniffi doesn't take generics, so this is the
/// concrete instantiation of `Page<FileSummary>` for the FFI boundary.
#[derive(uniffi::Record)]
pub struct FileSummaryPage {
    pub items: Vec<FileSummary>,
    pub next_cursor: Option<String>,
    pub total_filtered: u64,
}

impl From<core::Page<core::FileSummary>> for FileSummaryPage {
    fn from(p: core::Page<core::FileSummary>) -> Self {
        Self {
            items: p.items.into_iter().map(Into::into).collect(),
            next_cursor: p.next_cursor,
            total_filtered: p.total_filtered,
        }
    }
}

/// One child directory row in a [`DirListing`] (#459). `child_dir_count`
/// / `child_file_count` are the immediate (non-recursive) child counts so
/// the UI can announce a collapsed folder's item count without a second
/// fetch. `id` is stable across rescans and serves as the tree node id.
#[derive(uniffi::Record)]
pub struct DirNodeSummary {
    pub id: i64,
    pub path: String,
    pub name: String,
    pub child_dir_count: u32,
    pub child_file_count: u32,
    /// FL6-1 (#667): this folder contains `<name>/<name>.md` (exact
    /// stem, byte compare — the one folder-note convention).
    pub has_folder_note: bool,
}

/// U2-2 (#460): structural-mutation report mirrors.
#[derive(uniffi::Record)]
pub struct StructuralReport {
    pub op_id: i64,
    /// FL6-1: the journal rows this report wrote, newest first — a
    /// compound folder+note rename journals two and single ops carry
    /// `[op_id]`. The RECORD, not an executable sequence (#1127):
    /// `undo_structural` admits only the latest row and journals
    /// itself, so hosts reverse a compound by re-running the forward
    /// FFI with inverse arguments; `undo_structural(undo_op_ids[0])`
    /// is the single-op path.
    pub undo_op_ids: Vec<i64>,
    pub moved: Vec<MovedPath>,
    pub rewritten: Vec<RewriteOutcome>,
    pub failed: Vec<RewriteFailure>,
}

/// Tuple structs don't cross uniffi; `(old, new)` becomes a record.
#[derive(uniffi::Record)]
pub struct MovedPath {
    pub old_path: String,
    pub new_path: String,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct RewriteOutcome {
    pub path: String,
    pub hash_before: String,
    pub hash_after: String,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct RewriteFailure {
    pub path: String,
    pub kind: RewriteFailureKind,
}

/// Flattened (uniffi enums carry no per-variant payload here; the detail
/// string rides alongside).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct RewriteFailureKind {
    pub kind: String,
    pub detail: String,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct StructuralBatchItem {
    pub path: String,
    pub is_directory: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchMoveRequest {
    pub items: Vec<StructuralBatchItem>,
    pub new_parent: String,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchTrashRequest {
    pub items: Vec<StructuralBatchItem>,
}

/// Expected native identities captured before a forward structural operation.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct StructuralIdentity {
    pub entry: String,
    pub folder_note: Option<String>,
}

/// Counts and a single-use token from core's captured Trash inventory.
#[derive(Clone, Debug, uniffi::Record)]
pub struct StagedTrash {
    pub token: u64,
    pub items: Vec<StagedTrashItem>,
}

#[derive(Clone, Debug, uniffi::Record)]
pub struct StagedTrashItem {
    pub item: StructuralBatchItem,
    pub item_count: u64,
}

impl From<core::trash_confirmation::StagedTrash> for StagedTrash {
    fn from(staged: core::trash_confirmation::StagedTrash) -> Self {
        Self {
            token: staged.token,
            items: staged
                .items
                .into_iter()
                .map(|entry| StagedTrashItem {
                    item: entry.item.into(),
                    item_count: entry.item_count,
                })
                .collect(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchPathChange {
    pub old_path: String,
    pub new_path: String,
    pub is_directory: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchSkippedItem {
    pub item: StructuralBatchItem,
    pub reason: BatchSkipReason,
    pub detail: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum BatchSkipReason {
    Duplicate,
    CoveredBySelectedFolder,
    AlreadyInDestination,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchItemFailure {
    pub item: Option<StructuralBatchItem>,
    pub stage: BatchFailureStage,
    pub message: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum BatchFailureStage {
    Preflight,
    Move,
    Index,
    LinkRewrite,
    LinkRewriteRestore,
    Journal,
    Rollback,
    Trash,
    Reconciliation,
    RecoveryBarrier,
    Cancelled,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct StructuralBatchEnvelope {
    pub planned: Vec<StructuralBatchItem>,
    pub skipped: Vec<BatchSkippedItem>,
    pub preflight_failures: Vec<BatchItemFailure>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum BatchMoveState {
    Rejected,
    NoOp,
    Succeeded,
    RolledBack,
    RollbackIncomplete,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchMoveReport {
    pub envelope: StructuralBatchEnvelope,
    pub state: BatchMoveState,
    pub op_id: Option<i64>,
    pub standing: Vec<BatchPathChange>,
    pub rolled_back: Vec<BatchPathChange>,
    pub failure: Option<BatchItemFailure>,
    pub rollback_failures: Vec<BatchItemFailure>,
    pub rewritten: Vec<RewriteOutcome>,
    pub rewrite_failures: Vec<RewriteFailure>,
    pub requires_rescan: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum BatchTrashState {
    Rejected,
    NoOp,
    Succeeded,
    Partial,
    Failed,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchTrashRemainder {
    pub item: StructuralBatchItem,
    pub failure: BatchItemFailure,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BatchTrashReport {
    pub envelope: StructuralBatchEnvelope,
    pub state: BatchTrashState,
    pub op_id: Option<i64>,
    pub trashed: Vec<StructuralBatchItem>,
    pub untrashed: Vec<BatchTrashRemainder>,
    pub unknown: Vec<BatchTrashRemainder>,
    pub bookkeeping_failures: Vec<BatchItemFailure>,
    pub requires_rescan: bool,
}

impl From<core::structural::StructuralReport> for StructuralReport {
    fn from(r: core::structural::StructuralReport) -> Self {
        Self {
            op_id: r.op_id,
            undo_op_ids: r.undo_op_ids,
            moved: r
                .moved
                .into_iter()
                .map(|(old_path, new_path)| MovedPath { old_path, new_path })
                .collect(),
            rewritten: r.rewritten.into_iter().map(Into::into).collect(),
            failed: r.failed.into_iter().map(Into::into).collect(),
        }
    }
}

impl From<core::structural::RewriteOutcome> for RewriteOutcome {
    fn from(r: core::structural::RewriteOutcome) -> Self {
        Self {
            path: r.path,
            hash_before: r.hash_before,
            hash_after: r.hash_after,
        }
    }
}

impl From<core::structural::RewriteFailure> for RewriteFailure {
    fn from(f: core::structural::RewriteFailure) -> Self {
        let (kind, detail) = match f.kind {
            core::structural::RewriteFailureKind::WriteConflict => {
                ("write_conflict".to_string(), String::new())
            }
            core::structural::RewriteFailureKind::MalformedFrontmatter => {
                ("malformed_frontmatter".to_string(), String::new())
            }
            core::structural::RewriteFailureKind::Cancelled => {
                ("cancelled".to_string(), String::new())
            }
            core::structural::RewriteFailureKind::Other(detail) => ("other".to_string(), detail),
        };
        Self {
            path: f.path,
            kind: RewriteFailureKind { kind, detail },
        }
    }
}

impl From<StructuralBatchItem> for core::structural_batch::StructuralBatchItem {
    fn from(item: StructuralBatchItem) -> Self {
        Self {
            path: item.path,
            is_directory: item.is_directory,
        }
    }
}

impl From<core::structural_batch::StructuralBatchItem> for StructuralBatchItem {
    fn from(item: core::structural_batch::StructuralBatchItem) -> Self {
        Self {
            path: item.path,
            is_directory: item.is_directory,
        }
    }
}

impl From<BatchMoveRequest> for core::structural_batch::BatchMoveRequest {
    fn from(request: BatchMoveRequest) -> Self {
        Self {
            items: request.items.into_iter().map(Into::into).collect(),
            new_parent: request.new_parent,
        }
    }
}

impl From<BatchTrashRequest> for core::structural_batch::BatchTrashRequest {
    fn from(request: BatchTrashRequest) -> Self {
        Self {
            items: request.items.into_iter().map(Into::into).collect(),
        }
    }
}

impl From<core::structural_batch::BatchPathChange> for BatchPathChange {
    fn from(change: core::structural_batch::BatchPathChange) -> Self {
        Self {
            old_path: change.old_path,
            new_path: change.new_path,
            is_directory: change.is_directory,
        }
    }
}

impl From<core::structural_batch::BatchSkippedItem> for BatchSkippedItem {
    fn from(skipped: core::structural_batch::BatchSkippedItem) -> Self {
        Self {
            item: skipped.item.into(),
            reason: skipped.reason.into(),
            detail: skipped.detail,
        }
    }
}

impl From<core::structural_batch::BatchSkipReason> for BatchSkipReason {
    fn from(reason: core::structural_batch::BatchSkipReason) -> Self {
        use core::structural_batch::BatchSkipReason as C;
        match reason {
            C::Duplicate => Self::Duplicate,
            C::CoveredBySelectedFolder => Self::CoveredBySelectedFolder,
            C::AlreadyInDestination => Self::AlreadyInDestination,
        }
    }
}

impl From<core::structural_batch::BatchItemFailure> for BatchItemFailure {
    fn from(failure: core::structural_batch::BatchItemFailure) -> Self {
        Self {
            item: failure.item.map(Into::into),
            stage: failure.stage.into(),
            message: failure.message,
        }
    }
}

impl From<core::structural_batch::BatchFailureStage> for BatchFailureStage {
    fn from(stage: core::structural_batch::BatchFailureStage) -> Self {
        use core::structural_batch::BatchFailureStage as C;
        match stage {
            C::Preflight => Self::Preflight,
            C::Move => Self::Move,
            C::Index => Self::Index,
            C::LinkRewrite => Self::LinkRewrite,
            C::LinkRewriteRestore => Self::LinkRewriteRestore,
            C::Journal => Self::Journal,
            C::Rollback => Self::Rollback,
            C::Trash => Self::Trash,
            C::Reconciliation => Self::Reconciliation,
            C::RecoveryBarrier => Self::RecoveryBarrier,
            C::Cancelled => Self::Cancelled,
        }
    }
}

impl From<core::structural_batch::StructuralBatchEnvelope> for StructuralBatchEnvelope {
    fn from(envelope: core::structural_batch::StructuralBatchEnvelope) -> Self {
        Self {
            planned: envelope.planned.into_iter().map(Into::into).collect(),
            skipped: envelope.skipped.into_iter().map(Into::into).collect(),
            preflight_failures: envelope
                .preflight_failures
                .into_iter()
                .map(Into::into)
                .collect(),
        }
    }
}

impl From<core::structural_batch::BatchMoveState> for BatchMoveState {
    fn from(state: core::structural_batch::BatchMoveState) -> Self {
        use core::structural_batch::BatchMoveState as C;
        match state {
            C::Rejected => Self::Rejected,
            C::NoOp => Self::NoOp,
            C::Succeeded => Self::Succeeded,
            C::RolledBack => Self::RolledBack,
            C::RollbackIncomplete => Self::RollbackIncomplete,
        }
    }
}

impl From<core::structural_batch::BatchMoveReport> for BatchMoveReport {
    fn from(report: core::structural_batch::BatchMoveReport) -> Self {
        Self {
            envelope: report.envelope.into(),
            state: report.state.into(),
            op_id: report.op_id,
            standing: report.standing.into_iter().map(Into::into).collect(),
            rolled_back: report.rolled_back.into_iter().map(Into::into).collect(),
            failure: report.failure.map(Into::into),
            rollback_failures: report
                .rollback_failures
                .into_iter()
                .map(Into::into)
                .collect(),
            rewritten: report.rewritten.into_iter().map(Into::into).collect(),
            rewrite_failures: report
                .rewrite_failures
                .into_iter()
                .map(Into::into)
                .collect(),
            requires_rescan: report.requires_rescan,
        }
    }
}

impl From<core::structural_batch::BatchTrashState> for BatchTrashState {
    fn from(state: core::structural_batch::BatchTrashState) -> Self {
        use core::structural_batch::BatchTrashState as C;
        match state {
            C::Rejected => Self::Rejected,
            C::NoOp => Self::NoOp,
            C::Succeeded => Self::Succeeded,
            C::Partial => Self::Partial,
            C::Failed => Self::Failed,
        }
    }
}

impl From<core::structural_batch::BatchTrashRemainder> for BatchTrashRemainder {
    fn from(remainder: core::structural_batch::BatchTrashRemainder) -> Self {
        Self {
            item: remainder.item.into(),
            failure: remainder.failure.into(),
        }
    }
}

impl From<core::structural_batch::BatchTrashReport> for BatchTrashReport {
    fn from(report: core::structural_batch::BatchTrashReport) -> Self {
        Self {
            envelope: report.envelope.into(),
            state: report.state.into(),
            op_id: report.op_id,
            trashed: report.trashed.into_iter().map(Into::into).collect(),
            untrashed: report.untrashed.into_iter().map(Into::into).collect(),
            unknown: report.unknown.into_iter().map(Into::into).collect(),
            bookkeeping_failures: report
                .bookkeeping_failures
                .into_iter()
                .map(Into::into)
                .collect(),
            requires_rescan: report.requires_rescan,
        }
    }
}

impl From<core::DirNodeSummary> for DirNodeSummary {
    fn from(d: core::DirNodeSummary) -> Self {
        Self {
            id: d.id,
            path: d.path,
            name: d.name,
            child_dir_count: d.child_dir_count,
            child_file_count: d.child_file_count,
            has_folder_note: d.has_folder_note,
        }
    }
}

/// One level of the file tree: the child directories of a parent (already
/// sorted, dirs-first) followed by a page of its child files (#459).
#[derive(uniffi::Record)]
pub struct DirListing {
    pub dirs: Vec<DirNodeSummary>,
    pub files: FileSummaryPage,
}

impl From<core::DirListing> for DirListing {
    fn from(l: core::DirListing) -> Self {
        Self {
            dirs: l.dirs.into_iter().map(Into::into).collect(),
            files: l.files.into(),
        }
    }
}

/// One bounded slice of a directory level in dirs-first order (W1-RT-14).
#[derive(uniffi::Record)]
pub struct DirListingPage {
    /// Directory rows; empty for the files-only endpoint.
    pub dirs: Vec<DirNodeSummary>,
    /// File rows in deterministic tree order.
    pub files: Vec<FileSummary>,
    /// Ephemeral opaque continuation bound to session/scope/parent/snapshot.
    pub next_cursor: Option<String>,
    /// True exactly when `next_cursor` is present.
    pub truncated: bool,
    /// Diagnostic snapshot identity, not a continuation token.
    pub snapshot_id: String,
}

impl From<core::DirListingPage> for DirListingPage {
    fn from(page: core::DirListingPage) -> Self {
        Self {
            dirs: page.dirs.into_iter().map(Into::into).collect(),
            files: page.files.into_iter().map(Into::into).collect(),
            next_cursor: page.next_cursor,
            truncated: page.truncated,
            snapshot_id: page.snapshot_id,
        }
    }
}

/// Anchor suffix on a wikilink target as exposed across FFI.
///
/// Kept simple (kind + text) so foreign callers don't have to model a
/// tagged-union — the kind string is one of `"heading"` or `"block"`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct LinkAnchor {
    pub kind: String,
    pub text: String,
}

/// Single outgoing link from a source file, as returned by
/// `outgoing_links`.
#[derive(uniffi::Record)]
pub struct OutgoingLink {
    pub target_path: Option<String>,
    pub target_raw: String,
    pub target_anchor: Option<LinkAnchor>,
    pub kind: String,
    pub is_embed: bool,
    pub is_external: bool,
    pub is_unresolved: bool,
    pub snippet: String,
    pub ordinal: u32,
    /// Exact authored source range in whole-file UTF-8 bytes.
    pub span_start: u32,
    pub span_end: u32,
    /// Authored display text (`![alt](src)` → the alt; `[[t|d]]` → d).
    pub display_text: Option<String>,
}

impl From<core::OutgoingLink> for OutgoingLink {
    fn from(l: core::OutgoingLink) -> Self {
        Self {
            target_path: l.target_path,
            target_raw: l.target_raw,
            target_anchor: l
                .target_anchor
                .map(|(kind, text)| LinkAnchor { kind, text }),
            kind: l.kind,
            is_embed: l.is_embed,
            is_external: l.is_external,
            is_unresolved: l.is_unresolved,
            snippet: l.snippet,
            ordinal: l.ordinal,
            span_start: l.span_start,
            span_end: l.span_end,
            display_text: l.display_text,
        }
    }
}

/// One backlink — a file that links TO the queried path.
#[derive(uniffi::Record)]
pub struct Backlink {
    pub source_path: String,
    pub snippet: String,
    pub ordinal: u32,
    pub kind: String,
    pub is_embed: bool,
}

impl From<core::Backlink> for Backlink {
    fn from(b: core::Backlink) -> Self {
        Self {
            source_path: b.source_path,
            snippet: b.snippet,
            ordinal: b.ordinal,
            kind: b.kind,
            is_embed: b.is_embed,
        }
    }
}

/// Paged backlinks result.
#[derive(uniffi::Record)]
pub struct BacklinkPage {
    pub items: Vec<Backlink>,
    pub next_cursor: Option<String>,
    pub total_filtered: u64,
}

impl From<core::Page<core::Backlink>> for BacklinkPage {
    fn from(p: core::Page<core::Backlink>) -> Self {
        Self {
            items: p.items.into_iter().map(Into::into).collect(),
            next_cursor: p.next_cursor,
            total_filtered: p.total_filtered,
        }
    }
}

/// A note split into frontmatter source + body plus the whole-file
/// content hash and mtime — the U3 tab-open payload (#469, U3-5).
/// Mirrors `slate_core::NotePartsBundle`. The Swift side maps this to
/// `NoteDocument.fmSource` / `bodyText`.
#[derive(uniffi::Record)]
pub struct NotePartsBundle {
    pub fm_source: String,
    pub body: String,
    pub content_hash: String,
    pub mtime_ms: i64,
    /// Body start in the whole file, UTF-8 bytes (U3-3 offset rebase).
    pub body_byte_offset: u64,
    /// Newlines before the body start (file line → body line delta).
    pub body_line_offset: u32,
    /// Plan 44 WB-29 §7: the identity of the file read, same handle.
    pub file_identity: Option<String>,
}

/// Plan 44 WB-29 §7: a note's text, its hash and the identity of the file
/// version it came from. Mirrors `slate_core::IdentifiedText`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct IdentifiedText {
    pub text: String,
    pub content_hash: String,
    pub file_identity: Option<String>,
}

impl From<core::NotePartsBundle> for NotePartsBundle {
    fn from(b: core::NotePartsBundle) -> Self {
        Self {
            fm_source: b.fm_source,
            body: b.body,
            content_hash: b.content_hash,
            mtime_ms: b.mtime_ms,
            body_byte_offset: b.body_byte_offset,
            body_line_offset: b.body_line_offset,
            file_identity: b.file_identity,
        }
    }
}

/// Combined backlinks + outgoing-links + properties bundle for a
/// single note, fetched under one mutex acquisition by
/// `VaultSession::note_load_bundle` (#92 item 4).
#[derive(uniffi::Record)]
pub struct NoteLoadBundle {
    pub backlinks: BacklinkPage,
    pub outgoing_links: Vec<OutgoingLink>,
    pub properties: Vec<Property>,
}

impl From<core::NoteLoadBundle> for NoteLoadBundle {
    fn from(b: core::NoteLoadBundle) -> Self {
        Self {
            backlinks: b.backlinks.into(),
            outgoing_links: b.outgoing_links.into_iter().map(Into::into).collect(),
            properties: b.properties.into_iter().map(Into::into).collect(),
        }
    }
}

/// FFI mirror of `slate_core::NoteLinkPanels` (W4-2 round 10): the
/// BOUNDED panel feed — every collection SQL-limited before it
/// crosses FFI, true totals alongside, no properties.
#[derive(uniffi::Record)]
pub struct NoteLinkPanels {
    pub backlinks: BacklinkPage,
    pub outgoing_links: Vec<OutgoingLink>,
    pub outgoing_total: u32,
    pub embed_links: Vec<OutgoingLink>,
    pub embed_total: u32,
}

impl From<core::NoteLinkPanels> for NoteLinkPanels {
    fn from(p: core::NoteLinkPanels) -> Self {
        Self {
            backlinks: p.backlinks.into(),
            outgoing_links: p.outgoing_links.into_iter().map(Into::into).collect(),
            outgoing_total: p.outgoing_total,
            embed_links: p.embed_links.into_iter().map(Into::into).collect(),
            embed_total: p.embed_total,
        }
    }
}

/// FFI mirror of `slate_core::OutlinePage`.
#[derive(uniffi::Record)]
pub struct OutlinePage {
    pub headings: Vec<Heading>,
    pub total: u32,
}

impl From<core::OutlinePage> for OutlinePage {
    fn from(p: core::OutlinePage) -> Self {
        Self {
            headings: p.headings.into_iter().map(Into::into).collect(),
            total: p.total,
        }
    }
}

/// FFI mirror of `slate_core::NoteTasksPage` (W4-3): the bounded
/// per-note task read with true totals for the panel header, plus
/// the file's content hash at read time so snapshot rows can prove
/// their ordinals still name the same tasks before a toggle
/// (adversarial round 2).
#[derive(uniffi::Record)]
pub struct NoteTasksPage {
    pub tasks: Vec<TaskItem>,
    pub total: u32,
    pub open_total: u32,
    pub content_hash: String,
}

impl From<core::NoteTasksPage> for NoteTasksPage {
    fn from(p: core::NoteTasksPage) -> Self {
        Self {
            tasks: p.tasks.into_iter().map(Into::into).collect(),
            total: p.total,
            open_total: p.open_total,
            content_hash: p.content_hash,
        }
    }
}

/// One row in the vault-wide unresolved-links audit.
#[derive(uniffi::Record)]
pub struct UnresolvedLink {
    pub source_path: String,
    pub target_raw: String,
    pub ordinal: u32,
    pub snippet: String,
}

impl From<core::UnresolvedLink> for UnresolvedLink {
    fn from(u: core::UnresolvedLink) -> Self {
        Self {
            source_path: u.source_path,
            target_raw: u.target_raw,
            ordinal: u.ordinal,
            snippet: u.snippet,
        }
    }
}

/// Paged unresolved-link audit result.
#[derive(uniffi::Record)]
pub struct UnresolvedLinkPage {
    pub items: Vec<UnresolvedLink>,
    pub next_cursor: Option<String>,
    pub total_filtered: u64,
}

impl From<core::Page<core::UnresolvedLink>> for UnresolvedLinkPage {
    fn from(p: core::Page<core::UnresolvedLink>) -> Self {
        Self {
            items: p.items.into_iter().map(Into::into).collect(),
            next_cursor: p.next_cursor,
            total_filtered: p.total_filtered,
        }
    }
}

/// Scope of a `full_text_search` call. `Vault`, `Folder`, and `Tag`
/// are live; `File` (single-file find-in-page) is reserved and
/// returns `VaultError::Unsupported`. `Tag` also lists all tagged
/// files on an empty query — see `slate_core::SearchScope::Tag`.
#[derive(uniffi::Enum)]
pub enum SearchScope {
    Vault,
    Folder { path: String },
    File { path: String },
    Tag { name: String },
}

impl From<SearchScope> for core::SearchScope {
    fn from(s: SearchScope) -> Self {
        match s {
            SearchScope::Vault => core::SearchScope::Vault,
            SearchScope::Folder { path } => core::SearchScope::Folder(path),
            SearchScope::File { path } => core::SearchScope::File(path),
            SearchScope::Tag { name } => core::SearchScope::Tag(name),
        }
    }
}

/// One full-text-search hit.
///
/// No `line_number` field — the line is derived UI-side at result-
/// activation time so we don't pull `body_text` through SQLite for
/// every hit at search time. See `slate_core::search_db` module
/// docs (#92 item 1).
#[derive(uniffi::Record)]
pub struct QueryHit {
    pub path: String,
    /// Snippet of ±60 chars around the match. STX (`\u{0002}`) and
    /// ETX (`\u{0003}`) wrap the matched tokens — the host UI
    /// replaces those with attributed-string emphasis.
    pub snippet: String,
    pub score: f64,
}

impl From<core::QueryHit> for QueryHit {
    fn from(h: core::QueryHit) -> Self {
        Self {
            path: h.path,
            snippet: h.snippet,
            score: h.score,
        }
    }
}

/// Result set returned by `full_text_search`.
#[derive(uniffi::Record)]
pub struct QueryResultSet {
    pub rows: Vec<QueryHit>,
    pub summary: String,
}

impl From<core::QueryResultSet> for QueryResultSet {
    fn from(r: core::QueryResultSet) -> Self {
        Self {
            rows: r.rows.into_iter().map(Into::into).collect(),
            summary: r.summary,
        }
    }
}

/// Incremental scan progress events emitted to a `ScanProgressListener`.
///
/// Mirrors `slate_core::ScanProgress`. Listeners always observe
/// `Started` first, one `FileIndexed` per visited file, and exactly
/// one terminal event (`Finished` or `Cancelled`).
#[derive(uniffi::Enum)]
pub enum ScanProgress {
    Started {
        total_files: u64,
    },
    FileIndexed {
        path: String,
        indexed: u64,
        total: u64,
    },
    Finished {
        report: ScanReport,
    },
    Cancelled,
    Failed {
        message: String,
    },
}

impl From<core::ScanProgress> for ScanProgress {
    fn from(p: core::ScanProgress) -> Self {
        match p {
            core::ScanProgress::Started { total_files } => ScanProgress::Started { total_files },
            core::ScanProgress::FileIndexed {
                path,
                indexed,
                total,
            } => ScanProgress::FileIndexed {
                path,
                indexed,
                total,
            },
            core::ScanProgress::Finished { report } => ScanProgress::Finished {
                report: report.into(),
            },
            core::ScanProgress::Cancelled => ScanProgress::Cancelled,
            core::ScanProgress::Failed { message } => ScanProgress::Failed { message },
        }
    }
}

/// Foreign-implementable listener for scan progress events.
///
/// On the Swift side this becomes a `protocol ScanProgressListener`
/// the host can implement on a class. Methods are invoked from the
/// scanner's thread; implementations must be cheap and non-blocking
/// (marshal back to the main actor asynchronously rather than block
/// inside `onProgress`).
#[uniffi::export(with_foreign)]
pub trait ScanProgressListener: Send + Sync {
    fn on_progress(&self, event: ScanProgress);
}

/// Bridges core::ScanProgressListener calls (in Rust) into the
/// foreign-implemented uniffi ScanProgressListener (which the Swift
/// app provides). Each event is converted from the core enum to the
/// FFI enum before forwarding.
struct ScanProgressListenerAdapter {
    foreign: Arc<dyn ScanProgressListener>,
}

impl core::ScanProgressListener for ScanProgressListenerAdapter {
    fn on_progress(&self, event: core::ScanProgress) {
        self.foreign.on_progress(event.into());
    }
}

/// What went wrong in a session-event error (O-2 #540). Mirrors
/// `slate_core::EventErrorCode`; additive-only — hosts must tolerate
/// unknown codes.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum EventErrorCode {
    CompactionFailed,
}

impl From<core::EventErrorCode> for EventErrorCode {
    fn from(c: core::EventErrorCode) -> Self {
        match c {
            core::EventErrorCode::CompactionFailed => EventErrorCode::CompactionFailed,
        }
    }
}

/// One Slate-originated file mutation (#802). Mirrors
/// `slate_core::FileChangeEvent`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct FileChangeEvent {
    pub kind: FileChangeKind,
    /// Vault-relative. For `Renamed`, the NEW path.
    pub path: String,
    /// `Renamed` only: the path moved away from.
    pub previous_path: Option<String>,
}

/// What happened to the file (#802). Additive-only — hosts must
/// tolerate unknown kinds (the `EventErrorCode` convention).
#[derive(Debug, Clone, uniffi::Enum)]
pub enum FileChangeKind {
    Created,
    Modified,
    Deleted,
    Renamed,
}

// --- Graph surface (Milestone P #552) ----------------------------------

/// Node kind in the link graph. Mirrors `slate_core::graph::NodeKind`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphNodeKind {
    Note,
    Attachment,
    Ghost,
}

impl From<core::graph::NodeKind> for GraphNodeKind {
    fn from(k: core::graph::NodeKind) -> Self {
        match k {
            core::graph::NodeKind::Note => GraphNodeKind::Note,
            core::graph::NodeKind::Attachment => GraphNodeKind::Attachment,
            core::graph::NodeKind::Ghost => GraphNodeKind::Ghost,
        }
    }
}

/// The reverse direction (W6-2 PR 0a, #746): a host constructs the
/// a11y row copy from the kind it was handed, so the kind must travel
/// back into core without a second enum (contracts doc 0aD-4).
impl From<GraphNodeKind> for core::graph::NodeKind {
    fn from(k: GraphNodeKind) -> Self {
        match k {
            GraphNodeKind::Note => core::graph::NodeKind::Note,
            GraphNodeKind::Attachment => core::graph::NodeKind::Attachment,
            GraphNodeKind::Ghost => core::graph::NodeKind::Ghost,
        }
    }
}

/// Edge kind in the link graph. Mirrors `slate_core::graph::EdgeKind`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphEdgeKind {
    Link,
    Embed,
}

impl From<core::graph::EdgeKind> for GraphEdgeKind {
    fn from(k: core::graph::EdgeKind) -> Self {
        match k {
            core::graph::EdgeKind::Link => GraphEdgeKind::Link,
            core::graph::EdgeKind::Embed => GraphEdgeKind::Embed,
        }
    }
}

/// One graph node with its metrics (#552). `id` is stable while the
/// snapshot's `generation` is unchanged — a generation change may
/// reassign ids, so re-fetch instead of caching ids across
/// generations; never stable across sessions. Mirrors
/// `slate_core::graph::GraphNode`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct GraphNode {
    pub id: u64,
    /// The cross-projection, cross-generation identity (W6-2 PR 0b,
    /// 0b-3): `p:` + the path or `g:` + the percent-encoded ghost key.
    pub stable_key: String,
    /// `None` for ghosts.
    pub path: Option<String>,
    pub label: String,
    pub kind: GraphNodeKind,
    pub in_links: u32,
    pub out_links: u32,
    pub in_embeds: u32,
    pub out_embeds: u32,
    pub component: u32,
    pub is_orphan: bool,
    pub pagerank: f64,
    /// `files.mtime_ms`; `None` for ghosts.
    pub modified_ms: Option<i64>,
}

impl From<core::graph::GraphNode> for GraphNode {
    fn from(n: core::graph::GraphNode) -> Self {
        GraphNode {
            id: n.id,
            stable_key: n.stable_key,
            path: n.path,
            label: n.label,
            kind: n.kind.into(),
            in_links: n.in_links,
            out_links: n.out_links,
            in_embeds: n.in_embeds,
            out_embeds: n.out_embeds,
            component: n.component,
            is_orphan: n.is_orphan,
            pagerank: n.pagerank,
            modified_ms: n.modified_ms,
        }
    }
}

/// One collapsed edge (#552): parallel references share an edge with
/// a reference count. Mirrors `slate_core::graph::GraphEdge`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphEdge {
    pub source_id: u64,
    pub target_id: u64,
    pub kind: GraphEdgeKind,
    pub count: u32,
}

impl From<core::graph::GraphEdge> for GraphEdge {
    fn from(e: core::graph::GraphEdge) -> Self {
        GraphEdge {
            source_id: e.source_id,
            target_id: e.target_id,
            kind: e.kind.into(),
            count: e.count,
        }
    }
}

/// Projection filter (#552). Defaults: attachments off, ghosts on,
/// all notes. Mirrors `slate_core::graph::GraphFilter`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct GraphFilter {
    pub include_attachments: bool,
    pub include_ghosts: bool,
    pub orphans_only: bool,
}

impl From<GraphFilter> for core::graph::GraphFilter {
    fn from(f: GraphFilter) -> Self {
        core::graph::GraphFilter {
            include_attachments: f.include_attachments,
            include_ghosts: f.include_ghosts,
            orphans_only: f.orphans_only,
        }
    }
}

/// FFI mirror of [`core::graph::GraphSnapshotCounts`] (W6-2 PR 0a,
/// #746): the counts the whole-graph summary speaks, exported so a host
/// raises `GraphA11yEvent::GraphSnapshotSummary` from the record it was
/// handed and counts nothing itself (contracts doc 0a-7). Both
/// directions: core fills it, a host hands it back inside the event.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct GraphSnapshotCounts {
    pub notes: u64,
    pub links: u64,
    pub orphans: u64,
    pub unresolved: u64,
    pub filtered: bool,
}

impl From<core::graph::GraphSnapshotCounts> for GraphSnapshotCounts {
    fn from(c: core::graph::GraphSnapshotCounts) -> Self {
        GraphSnapshotCounts {
            notes: c.notes,
            links: c.links,
            orphans: c.orphans,
            unresolved: c.unresolved,
            filtered: c.filtered,
        }
    }
}

impl From<GraphSnapshotCounts> for core::graph::GraphSnapshotCounts {
    fn from(c: GraphSnapshotCounts) -> Self {
        core::graph::GraphSnapshotCounts {
            notes: c.notes,
            links: c.links,
            orphans: c.orphans,
            unresolved: c.unresolved,
            filtered: c.filtered,
        }
    }
}

/// FFI mirror of [`core::graph::GraphNeighborhoodCounts`] (W6-2 PR 0a).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphNeighborhoodCounts {
    pub center_label: String,
    pub in_links: u32,
    pub out_links: u32,
    pub note_count: u64,
    pub depth: u32,
}

impl From<core::graph::GraphNeighborhoodCounts> for GraphNeighborhoodCounts {
    fn from(c: core::graph::GraphNeighborhoodCounts) -> Self {
        GraphNeighborhoodCounts {
            center_label: c.center_label,
            in_links: c.in_links,
            out_links: c.out_links,
            note_count: c.note_count,
            depth: c.depth,
        }
    }
}

impl From<GraphNeighborhoodCounts> for core::graph::GraphNeighborhoodCounts {
    fn from(c: GraphNeighborhoodCounts) -> Self {
        core::graph::GraphNeighborhoodCounts {
            center_label: c.center_label,
            in_links: c.in_links,
            out_links: c.out_links,
            note_count: c.note_count,
            depth: c.depth,
        }
    }
}

/// Whole-graph projection under a filter (#552). Node order is
/// key-sorted; edge order is (source, target, kind) — deterministic.
#[derive(Debug, Clone, uniffi::Record)]
pub struct GraphSnapshot {
    pub nodes: Vec<GraphNode>,
    pub edges: Vec<GraphEdge>,
    pub generation: u64,
    /// Pre-rendered VoiceOver summary, e.g. `"247 notes, 1,032 links.
    /// 12 orphans, 3 unresolved targets."` (format normative in
    /// p0_spec §P0-3) — rendered from `summary_counts`.
    pub audio_summary: String,
    /// The counts `audio_summary` was rendered from (W6-2 PR 0a).
    pub summary_counts: GraphSnapshotCounts,
}

impl From<core::graph::GraphSnapshot> for GraphSnapshot {
    fn from(s: core::graph::GraphSnapshot) -> Self {
        GraphSnapshot {
            nodes: s.nodes.into_iter().map(Into::into).collect(),
            edges: s.edges.into_iter().map(Into::into).collect(),
            generation: s.generation,
            audio_summary: s.audio_summary,
            summary_counts: s.summary_counts.into(),
        }
    }
}

/// Depth-limited neighborhood of one note (#552).
#[derive(Debug, Clone, uniffi::Record)]
pub struct GraphNeighborhood {
    pub center_id: u64,
    pub depth: u32,
    pub nodes: Vec<GraphNode>,
    pub edges: Vec<GraphEdge>,
    pub audio_summary: String,
    /// The counts `audio_summary` was rendered from (W6-2 PR 0a).
    pub summary_counts: GraphNeighborhoodCounts,
}

impl From<core::graph::GraphNeighborhood> for GraphNeighborhood {
    fn from(n: core::graph::GraphNeighborhood) -> Self {
        GraphNeighborhood {
            center_id: n.center_id,
            depth: n.depth,
            nodes: n.nodes.into_iter().map(Into::into).collect(),
            edges: n.edges.into_iter().map(Into::into).collect(),
            audio_summary: n.audio_summary,
            summary_counts: n.summary_counts.into(),
        }
    }
}

// --- Graph structural queries (W6-2 PR 0b, #746) -----------------------
// 1:1 with `slate_core::graph_queries` and `graph_config` (contracts doc
// 35_graph_contracts.md §PR 0b). No logic here — every conversion is a
// field-for-field move; the free functions delegate. The record field
// lists are pinned against core's by
// `the_ffi_records_mirror_core_field_for_field`.

/// FFI mirror of [`core::graph_queries::GraphConstants`] (0b-8).
#[derive(Debug, Clone, Copy, PartialEq, uniffi::Record)]
pub struct GraphConstants {
    pub tier_b_threshold: u32,
    pub label_cap: u32,
    pub connections_depth_min: u32,
    pub connections_depth_max: u32,
    pub node_diameter_min: f64,
    pub node_diameter_max: f64,
    pub neighbor_label_cap: u32,
}

impl From<core::graph_queries::GraphConstants> for GraphConstants {
    fn from(c: core::graph_queries::GraphConstants) -> Self {
        GraphConstants {
            tier_b_threshold: c.tier_b_threshold,
            label_cap: c.label_cap,
            connections_depth_min: c.connections_depth_min,
            connections_depth_max: c.connections_depth_max,
            node_diameter_min: c.node_diameter_min,
            node_diameter_max: c.node_diameter_max,
            neighbor_label_cap: c.neighbor_label_cap,
        }
    }
}

/// The constants with accessible meaning (0b-8). Handle-free.
#[uniffi::export]
pub fn graph_constants() -> GraphConstants {
    core::graph_queries::constants().into()
}

/// Node diameter in layout units: `8 + 6·ln(1 + in_links)`, clamped 8..=28.
#[uniffi::export]
pub fn graph_node_diameter(in_links: u32) -> f64 {
    core::graph_queries::node_diameter(in_links)
}

/// The `p:` stable key for a path the host holds without a node (0b-3).
#[uniffi::export]
pub fn graph_stable_key_for_path(path: String) -> String {
    core::graph_queries::stable_key_for_path(&path)
}

/// The one name predicate (0b-6): the folded label contains the folded,
/// trimmed needle; an empty needle matches everything.
#[uniffi::export]
pub fn graph_label_matches(label: String, query: String) -> bool {
    core::graph_queries::label_matches(&label, &query)
}

/// The Connections leaf's fixed local filter (W6-2 PR B, B-15) —
/// attachments ON, ghosts on, orphans off. Handle-free; the record is
/// built field by field because the mirror converts FFI → core only.
#[uniffi::export]
pub fn graph_connections_filter() -> GraphFilter {
    let filter = core::graph_queries::connections_filter();
    GraphFilter {
        include_attachments: filter.include_attachments,
        include_ghosts: filter.include_ghosts,
        orphans_only: filter.orphans_only,
    }
}

/// The Connections depth clamp (W6-2 PR B, B-15): core's window,
/// exported so no host reimplements it.
#[uniffi::export]
pub fn graph_clamp_connections_depth(depth: u32) -> u32 {
    core::graph_queries::clamp_connections_depth(depth)
}

/// FFI mirror of [`core::graph_queries::GraphVisibilityQuery`] (0b-2).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphVisibilityQuery {
    pub filter: GraphFilter,
    pub name_query: String,
    pub kind_only: Option<GraphNodeKind>,
}

impl From<GraphVisibilityQuery> for core::graph_queries::GraphVisibilityQuery {
    fn from(q: GraphVisibilityQuery) -> Self {
        core::graph_queries::GraphVisibilityQuery {
            filter: q.filter.into(),
            name_query: q.name_query,
            kind_only: q.kind_only.map(Into::into),
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphPreset`] (W6-2 PR C, C-2):
/// the mac's Swift enum is generated from this one (0a-18's precedent).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphPreset {
    Orphans,
    Unresolved,
    MostLinked,
}

impl From<GraphPreset> for core::graph_queries::GraphPreset {
    fn from(p: GraphPreset) -> Self {
        use GraphPreset as F;
        use core::graph_queries::GraphPreset as C;
        match p {
            F::Orphans => C::Orphans,
            F::Unresolved => C::Unresolved,
            F::MostLinked => C::MostLinked,
        }
    }
}

/// The visibility query a preset writes (W6-2 PR C, C-2): the mac's two
/// Swift rules as one core call. Built field by field — the query
/// mirror converts FFI → core only (`graph_connections_filter`'s shape).
#[uniffi::export]
pub fn graph_preset_query(preset: GraphPreset) -> GraphVisibilityQuery {
    let query = core::graph_queries::preset_query(preset.into());
    GraphVisibilityQuery {
        filter: GraphFilter {
            include_attachments: query.filter.include_attachments,
            include_ghosts: query.filter.include_ghosts,
            orphans_only: query.filter.orphans_only,
        },
        name_query: query.name_query,
        kind_only: query.kind_only.map(Into::into),
    }
}

/// The headline a preset speaks from the published result (W6-2 PR C,
/// C-2): the count for Orphans and Unresolved, row zero for MostLinked,
/// `NoNotesToRank` when there is none. Called once per successful
/// publication of a current preset token — never on a failure or a
/// supersession (C-2's crossing counts).
#[uniffi::export]
pub fn graph_preset_outcome(
    preset: GraphPreset,
    shown: u64,
    first: Option<GraphTableRow>,
) -> GraphPresetOutcome {
    let first = first.map(core::graph_queries::GraphTableRow::from);
    core::graph_queries::preset_outcome(preset.into(), shown, first.as_ref()).into()
}

/// FFI mirror of [`core::graph_queries::GraphVisibility`] (0b-6, 0b-2b).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphVisibility {
    pub generation: u64,
    pub total: u64,
    pub ids: Vec<u64>,
    pub labeled: Vec<u64>,
}

impl From<core::graph_queries::GraphVisibility> for GraphVisibility {
    fn from(v: core::graph_queries::GraphVisibility) -> Self {
        GraphVisibility {
            generation: v.generation,
            total: v.total,
            ids: v.ids,
            labeled: v.labeled,
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphNeighbor`] (0b-6b).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphNeighbor {
    pub id: u64,
    pub stable_key: String,
    pub label: String,
}

/// FFI mirror of [`core::graph_queries::GraphNeighbors`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphNeighbors {
    pub generation: u64,
    pub neighbors: Vec<GraphNeighbor>,
}

impl From<core::graph_queries::GraphNeighbors> for GraphNeighbors {
    fn from(n: core::graph_queries::GraphNeighbors) -> Self {
        GraphNeighbors {
            generation: n.generation,
            neighbors: n
                .neighbors
                .into_iter()
                .map(|x| GraphNeighbor {
                    id: x.id,
                    stable_key: x.stable_key,
                    label: x.label,
                })
                .collect(),
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphTopologyNode`] (0b-6b).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct GraphTopologyNode {
    pub id: u64,
    pub stable_key: String,
    pub label: String,
    pub path: Option<String>,
    pub kind: GraphNodeKind,
    pub in_links: u32,
    pub out_links: u32,
    pub in_embeds: u32,
    pub out_embeds: u32,
    pub component: u32,
    pub is_orphan: bool,
    pub diameter: f64,
    pub group: Option<u32>,
    pub labeled: bool,
    pub neighbors: Vec<GraphNeighbor>,
}

/// FFI mirror of [`core::graph_queries::GraphTopology`] — one record per
/// semantic epoch (design B): the visible nodes and the visible edges.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct GraphTopology {
    pub generation: u64,
    pub total: u64,
    pub nodes: Vec<GraphTopologyNode>,
    pub edges: Vec<GraphEdge>,
}

impl From<core::graph_queries::GraphTopology> for GraphTopology {
    fn from(t: core::graph_queries::GraphTopology) -> Self {
        GraphTopology {
            generation: t.generation,
            total: t.total,
            edges: t.edges.into_iter().map(Into::into).collect(),
            nodes: t
                .nodes
                .into_iter()
                .map(|n| GraphTopologyNode {
                    id: n.id,
                    stable_key: n.stable_key,
                    label: n.label,
                    path: n.path,
                    kind: n.kind.into(),
                    in_links: n.in_links,
                    out_links: n.out_links,
                    in_embeds: n.in_embeds,
                    out_embeds: n.out_embeds,
                    component: n.component,
                    is_orphan: n.is_orphan,
                    diameter: n.diameter,
                    group: n.group,
                    labeled: n.labeled,
                    neighbors: n
                        .neighbors
                        .into_iter()
                        .map(|x| GraphNeighbor {
                            id: x.id,
                            stable_key: x.stable_key,
                            label: x.label,
                        })
                        .collect(),
                })
                .collect(),
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphRowAction`] (0b-9).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphRowAction {
    Open,
    OpenInNewTab,
    ShowConnections,
    Reveal,
    CreateNote,
}

impl From<core::graph_queries::GraphRowAction> for GraphRowAction {
    fn from(a: core::graph_queries::GraphRowAction) -> Self {
        use core::graph_queries::GraphRowAction as C;
        match a {
            C::Open => GraphRowAction::Open,
            C::OpenInNewTab => GraphRowAction::OpenInNewTab,
            C::ShowConnections => GraphRowAction::ShowConnections,
            C::Reveal => GraphRowAction::Reveal,
            C::CreateNote => GraphRowAction::CreateNote,
        }
    }
}

impl From<GraphRowAction> for core::graph_queries::GraphRowAction {
    fn from(a: GraphRowAction) -> Self {
        use core::graph_queries::GraphRowAction as C;
        match a {
            GraphRowAction::Open => C::Open,
            GraphRowAction::OpenInNewTab => C::OpenInNewTab,
            GraphRowAction::ShowConnections => C::ShowConnections,
            GraphRowAction::Reveal => C::Reveal,
            GraphRowAction::CreateNote => C::CreateNote,
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphRowActionSpec`] (0b-9,
/// design B): the action and its title.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphRowActionSpec {
    pub action: GraphRowAction,
    pub title: String,
}

/// The ordered actions a node of `kind` is eligible for, with their
/// titles (0b-9): a host builds its menus, custom actions and `allCases`
/// from these vectors.
#[uniffi::export]
pub fn graph_row_actions(kind: GraphNodeKind) -> Vec<GraphRowActionSpec> {
    core::graph_queries::row_actions(kind.into())
        .into_iter()
        .map(|s| GraphRowActionSpec {
            action: s.action.into(),
            title: s.title,
        })
        .collect()
}

/// A ghost target's note path (0b-11). Handle-free.
#[uniffi::export]
pub fn graph_ghost_note_path(target_raw: String) -> String {
    core::graph_queries::ghost_note_path(&target_raw)
}

/// FFI mirror of [`core::graph_queries::GraphPoint`].
#[derive(Debug, Clone, Copy, PartialEq, uniffi::Record)]
pub struct GraphPoint {
    pub id: u64,
    pub x: f64,
    pub y: f64,
}

impl From<GraphPoint> for core::graph_queries::GraphPoint {
    fn from(p: GraphPoint) -> Self {
        core::graph_queries::GraphPoint {
            id: p.id,
            x: p.x,
            y: p.y,
        }
    }
}

/// Arrow-key spatial navigation over host positions (0b-10): neighbours
/// first, then every other point; the scoring is core's.
#[uniffi::export]
pub fn graph_spatial_step(
    points: Vec<GraphPoint>,
    neighbors: Vec<u64>,
    from: u64,
    dx: f64,
    dy: f64,
) -> Option<u64> {
    let points: Vec<core::graph_queries::GraphPoint> = points.into_iter().map(Into::into).collect();
    core::graph_queries::spatial_step(&points, &neighbors, from, dx, dy)
}

/// Tab / Shift-Tab over the visible order, wrapping (0b-10).
#[uniffi::export]
pub fn graph_structural_step(visible: Vec<u64>, from: Option<u64>, forward: bool) -> Option<u64> {
    core::graph_queries::structural_step(&visible, from, forward)
}

/// FFI mirror of [`core::graph_queries::GraphTableColumn`] (0b-7).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphTableColumn {
    Note,
    LinksIn,
    LinksOut,
    EmbedsIn,
    EmbedsOut,
    Component,
    Modified,
    Folder,
    Kind,
}

impl From<GraphTableColumn> for core::graph_queries::GraphTableColumn {
    fn from(c: GraphTableColumn) -> Self {
        use core::graph_queries::GraphTableColumn as C;
        match c {
            GraphTableColumn::Note => C::Note,
            GraphTableColumn::LinksIn => C::LinksIn,
            GraphTableColumn::LinksOut => C::LinksOut,
            GraphTableColumn::EmbedsIn => C::EmbedsIn,
            GraphTableColumn::EmbedsOut => C::EmbedsOut,
            GraphTableColumn::Component => C::Component,
            GraphTableColumn::Modified => C::Modified,
            GraphTableColumn::Folder => C::Folder,
            GraphTableColumn::Kind => C::Kind,
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphTableSort`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct GraphTableSort {
    pub column: GraphTableColumn,
    pub ascending: bool,
}

impl From<GraphTableSort> for core::graph_queries::GraphTableSort {
    fn from(s: GraphTableSort) -> Self {
        core::graph_queries::GraphTableSort {
            column: s.column.into(),
            ascending: s.ascending,
        }
    }
}

impl From<core::graph_queries::GraphTableSort> for GraphTableSort {
    fn from(s: core::graph_queries::GraphTableSort) -> Self {
        GraphTableSort {
            column: s.column.into(),
            ascending: s.ascending,
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphTableColumnSpec`] (0b-7):
/// the ordered column model a grid is built from.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphTableColumnSpec {
    pub column: GraphTableColumn,
    pub header: String,
}

impl From<core::graph_queries::GraphTableColumn> for GraphTableColumn {
    fn from(c: core::graph_queries::GraphTableColumn) -> Self {
        use core::graph_queries::GraphTableColumn as C;
        match c {
            C::Note => GraphTableColumn::Note,
            C::LinksIn => GraphTableColumn::LinksIn,
            C::LinksOut => GraphTableColumn::LinksOut,
            C::EmbedsIn => GraphTableColumn::EmbedsIn,
            C::EmbedsOut => GraphTableColumn::EmbedsOut,
            C::Component => GraphTableColumn::Component,
            C::Modified => GraphTableColumn::Modified,
            C::Folder => GraphTableColumn::Folder,
            C::Kind => GraphTableColumn::Kind,
        }
    }
}

/// The nine columns in display order with their headers (0b-7). Handle-free.
#[uniffi::export]
pub fn graph_table_columns() -> Vec<GraphTableColumnSpec> {
    core::graph_queries::table_columns()
        .into_iter()
        .map(|s| GraphTableColumnSpec {
            column: s.column.into(),
            header: s.header,
        })
        .collect()
}

/// The preset-free default sort (W6-2 PR A, AD-1): fetched by both hosts,
/// typed by neither. Handle-free.
#[uniffi::export]
pub fn graph_table_default_sort() -> GraphTableSort {
    core::graph_queries::table_default_sort().into()
}

/// FFI mirror of [`core::graph_queries::GraphTableRow`] (0b-7): the nine
/// cells in column order plus the raw values.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphTableRow {
    pub stable_key: String,
    pub node_id: u64,
    pub label: String,
    pub path: Option<String>,
    pub kind: GraphNodeKind,
    pub cells: Vec<String>,
    pub links_in: u32,
    pub links_out: u32,
    pub embeds_in: u32,
    pub embeds_out: u32,
    pub component: u32,
    pub modified_ms: Option<i64>,
}

/// FFI → core for the row a host hands back (W6-2 PR C, C-2:
/// `graph_preset_outcome` takes the published row zero).
impl From<GraphTableRow> for core::graph_queries::GraphTableRow {
    fn from(r: GraphTableRow) -> Self {
        core::graph_queries::GraphTableRow {
            stable_key: r.stable_key,
            node_id: r.node_id,
            label: r.label,
            path: r.path,
            kind: r.kind.into(),
            cells: r.cells,
            links_in: r.links_in,
            links_out: r.links_out,
            embeds_in: r.embeds_in,
            embeds_out: r.embeds_out,
            component: r.component,
            modified_ms: r.modified_ms,
        }
    }
}

impl From<core::graph_queries::GraphTableRow> for GraphTableRow {
    fn from(r: core::graph_queries::GraphTableRow) -> Self {
        GraphTableRow {
            stable_key: r.stable_key,
            node_id: r.node_id,
            label: r.label,
            path: r.path,
            kind: r.kind.into(),
            cells: r.cells,
            links_in: r.links_in,
            links_out: r.links_out,
            embeds_in: r.embeds_in,
            embeds_out: r.embeds_out,
            component: r.component,
            modified_ms: r.modified_ms,
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphTableRows`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphTableRows {
    pub generation: u64,
    pub total: u64,
    pub rows: Vec<GraphTableRow>,
}

impl From<core::graph_queries::GraphTableRows> for GraphTableRows {
    fn from(r: core::graph_queries::GraphTableRows) -> Self {
        GraphTableRows {
            generation: r.generation,
            total: r.total,
            rows: r.rows.into_iter().map(Into::into).collect(),
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphConnectionRow`] (0b-4).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphConnectionRow {
    pub id: String,
    pub level: u32,
    pub parent_id: Option<String>,
    pub node_id: u64,
    pub stable_key: String,
    pub label: String,
    pub path: Option<String>,
    pub target_raw: String,
    pub kind: GraphNodeKind,
    pub embed_only: bool,
    pub in_links: u32,
    pub out_links: u32,
    pub references: u32,
}

impl From<core::graph_queries::GraphConnectionRow> for GraphConnectionRow {
    fn from(r: core::graph_queries::GraphConnectionRow) -> Self {
        GraphConnectionRow {
            id: r.id,
            level: r.level,
            parent_id: r.parent_id,
            node_id: r.node_id,
            stable_key: r.stable_key,
            label: r.label,
            path: r.path,
            target_raw: r.target_raw,
            kind: r.kind.into(),
            embed_only: r.embed_only,
            in_links: r.in_links,
            out_links: r.out_links,
            references: r.references,
        }
    }
}

/// FFI mirror of [`core::graph_queries::GraphConnectionsTree`] (0b-4):
/// the rows AND the neighbourhood's counts, one record per load.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphConnectionsTree {
    pub generation: u64,
    pub center_id: u64,
    pub center_key: String,
    pub depth: u32,
    pub summary_counts: GraphNeighborhoodCounts,
    pub incoming: Vec<GraphConnectionRow>,
    pub outgoing: Vec<GraphConnectionRow>,
}

impl From<core::graph_queries::GraphConnectionsTree> for GraphConnectionsTree {
    fn from(t: core::graph_queries::GraphConnectionsTree) -> Self {
        GraphConnectionsTree {
            generation: t.generation,
            center_id: t.center_id,
            center_key: t.center_key,
            depth: t.depth,
            summary_counts: t.summary_counts.into(),
            incoming: t.incoming.into_iter().map(Into::into).collect(),
            outgoing: t.outgoing.into_iter().map(Into::into).collect(),
        }
    }
}

// --- The config schema (0b-12) ---

/// FFI mirror of [`core::graph_config::GraphColorToken`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphColorToken {
    Red,
    Orange,
    Yellow,
    Green,
    Teal,
    Blue,
    Purple,
    Pink,
}

impl From<core::graph_config::GraphColorToken> for GraphColorToken {
    fn from(t: core::graph_config::GraphColorToken) -> Self {
        use core::graph_config::GraphColorToken as C;
        match t {
            C::Red => GraphColorToken::Red,
            C::Orange => GraphColorToken::Orange,
            C::Yellow => GraphColorToken::Yellow,
            C::Green => GraphColorToken::Green,
            C::Teal => GraphColorToken::Teal,
            C::Blue => GraphColorToken::Blue,
            C::Purple => GraphColorToken::Purple,
            C::Pink => GraphColorToken::Pink,
        }
    }
}

impl From<GraphColorToken> for core::graph_config::GraphColorToken {
    fn from(t: GraphColorToken) -> Self {
        use core::graph_config::GraphColorToken as C;
        match t {
            GraphColorToken::Red => C::Red,
            GraphColorToken::Orange => C::Orange,
            GraphColorToken::Yellow => C::Yellow,
            GraphColorToken::Green => C::Green,
            GraphColorToken::Teal => C::Teal,
            GraphColorToken::Blue => C::Blue,
            GraphColorToken::Purple => C::Purple,
            GraphColorToken::Pink => C::Pink,
        }
    }
}

/// FFI mirror of [`core::graph_config::GraphRingStyle`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphRingStyle {
    Solid,
    Dashed,
    Double,
    Dotted,
}

impl From<core::graph_config::GraphRingStyle> for GraphRingStyle {
    fn from(s: core::graph_config::GraphRingStyle) -> Self {
        use core::graph_config::GraphRingStyle as C;
        match s {
            C::Solid => GraphRingStyle::Solid,
            C::Dashed => GraphRingStyle::Dashed,
            C::Double => GraphRingStyle::Double,
            C::Dotted => GraphRingStyle::Dotted,
        }
    }
}

impl From<GraphRingStyle> for core::graph_config::GraphRingStyle {
    fn from(s: GraphRingStyle) -> Self {
        use core::graph_config::GraphRingStyle as C;
        match s {
            GraphRingStyle::Solid => C::Solid,
            GraphRingStyle::Dashed => C::Dashed,
            GraphRingStyle::Double => C::Double,
            GraphRingStyle::Dotted => C::Dotted,
        }
    }
}

/// FFI mirror of [`core::graph_config::GraphColorTokenSpec`] (0b-12,
/// design B): one entry of the ordered palette.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphColorTokenSpec {
    pub token: GraphColorToken,
    pub tag: String,
    pub title: String,
}

/// FFI mirror of [`core::graph_config::GraphRingStyleSpec`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphRingStyleSpec {
    pub style: GraphRingStyle,
    pub tag: String,
    pub title: String,
}

/// The ordered palette with tags and titles (T71): a host builds its
/// picker and its `allCases` from this vector.
#[uniffi::export]
pub fn graph_color_tokens() -> Vec<GraphColorTokenSpec> {
    core::graph_config::color_tokens()
        .into_iter()
        .map(|s| GraphColorTokenSpec {
            token: s.token.into(),
            tag: s.tag,
            title: s.title,
        })
        .collect()
}

/// The ordered ring styles with tags and titles (T72).
#[uniffi::export]
pub fn graph_ring_styles() -> Vec<GraphRingStyleSpec> {
    core::graph_config::ring_styles()
        .into_iter()
        .map(|s| GraphRingStyleSpec {
            style: s.style.into(),
            tag: s.tag,
            title: s.title,
        })
        .collect()
}

/// FFI mirror of [`core::graph_config::GraphSurfaceModeSpec`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphSurfaceModeSpec {
    pub mode: GraphSurfaceMode,
    pub tag: String,
    pub title: String,
}

/// FFI mirror of [`core::graph_config::GraphVerbositySpec`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphVerbositySpec {
    pub verbosity: GraphVerbosity,
    pub tag: String,
    pub title: String,
}

/// The ordered surface modes with their `graph.json` tags and switcher
/// titles (0b-12): a host's mode switcher iterates this vector.
#[uniffi::export]
pub fn graph_surface_modes() -> Vec<GraphSurfaceModeSpec> {
    core::graph_config::surface_modes()
        .into_iter()
        .map(|s| GraphSurfaceModeSpec {
            mode: s.mode.into(),
            tag: s.tag,
            title: s.title,
        })
        .collect()
}

/// The ordered verbosity levels with their tags and menu titles (0b-12):
/// a host's Verbosity menu iterates this vector.
#[uniffi::export]
pub fn graph_verbosities() -> Vec<GraphVerbositySpec> {
    core::graph_config::verbosities()
        .into_iter()
        .map(|s| GraphVerbositySpec {
            verbosity: s.verbosity.into(),
            tag: s.tag,
            title: s.title,
        })
        .collect()
}

/// FFI mirror of [`core::graph_config::GraphFilterConfig`].
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct GraphFilterConfig {
    pub include_attachments: bool,
    pub include_ghosts: bool,
    pub orphans_only: bool,
    pub name_query: String,
}

/// FFI mirror of [`core::graph_config::GraphGroup`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphGroup {
    pub query: String,
    pub color_token: GraphColorToken,
    pub ring_style: GraphRingStyle,
}

/// FFI mirror of [`core::graph_config::GraphDisplay`].
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct GraphDisplay {
    pub arrows: bool,
    pub text_fade_zoom: f64,
    pub node_size_multiplier: f64,
    pub link_thickness: f64,
}

/// FFI mirror of [`core::graph_config::GraphForcesConfig`].
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct GraphForcesConfig {
    pub center: f64,
    pub repel: f64,
    pub link: f64,
    pub link_distance: f64,
}

/// FFI mirror of [`core::graph_config::GraphConfig`] — schema v1 plus
/// `verbosity` (0aD-6).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct GraphConfig {
    pub filters: GraphFilterConfig,
    pub groups: Vec<GraphGroup>,
    pub display: GraphDisplay,
    pub forces: GraphForcesConfig,
    pub mode: GraphSurfaceMode,
    pub connections_depth: u32,
    pub verbosity: GraphVerbosity,
}

impl From<core::graph_config::GraphConfig> for GraphConfig {
    fn from(c: core::graph_config::GraphConfig) -> Self {
        GraphConfig {
            filters: GraphFilterConfig {
                include_attachments: c.filters.include_attachments,
                include_ghosts: c.filters.include_ghosts,
                orphans_only: c.filters.orphans_only,
                name_query: c.filters.name_query,
            },
            groups: c
                .groups
                .into_iter()
                .map(|g| GraphGroup {
                    query: g.query,
                    color_token: g.color_token.into(),
                    ring_style: g.ring_style.into(),
                })
                .collect(),
            display: GraphDisplay {
                arrows: c.display.arrows,
                text_fade_zoom: c.display.text_fade_zoom,
                node_size_multiplier: c.display.node_size_multiplier,
                link_thickness: c.display.link_thickness,
            },
            forces: GraphForcesConfig {
                center: c.forces.center,
                repel: c.forces.repel,
                link: c.forces.link,
                link_distance: c.forces.link_distance,
            },
            mode: c.mode.into(),
            connections_depth: c.connections_depth,
            verbosity: c.verbosity.into(),
        }
    }
}

impl From<GraphConfig> for core::graph_config::GraphConfig {
    fn from(c: GraphConfig) -> Self {
        core::graph_config::GraphConfig {
            filters: core::graph_config::GraphFilterConfig {
                include_attachments: c.filters.include_attachments,
                include_ghosts: c.filters.include_ghosts,
                orphans_only: c.filters.orphans_only,
                name_query: c.filters.name_query,
            },
            groups: c
                .groups
                .into_iter()
                .map(|g| core::graph_config::GraphGroup {
                    query: g.query,
                    color_token: g.color_token.into(),
                    ring_style: g.ring_style.into(),
                })
                .collect(),
            display: core::graph_config::GraphDisplay {
                arrows: c.display.arrows,
                text_fade_zoom: c.display.text_fade_zoom,
                node_size_multiplier: c.display.node_size_multiplier,
                link_thickness: c.display.link_thickness,
            },
            forces: core::graph_config::GraphForcesConfig {
                center: c.forces.center,
                repel: c.forces.repel,
                link: c.forces.link,
                link_distance: c.forces.link_distance,
            },
            mode: c.mode.into(),
            connections_depth: c.connections_depth,
            verbosity: c.verbosity.into(),
        }
    }
}

/// FFI mirror of [`core::graph_config::GraphConfigError`].
#[derive(Debug, Clone, PartialEq, Eq, thiserror::Error, uniffi::Error)]
pub enum GraphConfigError {
    #[error("graph.json is unparseable: {reason}")]
    Unparseable { reason: String },
    #[error("graph.json is a newer version ({version}); not downgrading")]
    NewerVersion { version: u64 },
}

impl From<core::graph_config::GraphConfigError> for GraphConfigError {
    fn from(e: core::graph_config::GraphConfigError) -> Self {
        use core::graph_config::GraphConfigError as C;
        match e {
            C::Unparseable { reason } => GraphConfigError::Unparseable { reason },
            C::NewerVersion { version } => GraphConfigError::NewerVersion { version },
        }
    }
}

/// FFI mirror of [`core::graph_config::GraphConfigRead`].
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct GraphConfigRead {
    pub config: GraphConfig,
    pub unknown_json: String,
}

/// The default config — what a missing `graph.json` means (0b-12).
#[uniffi::export]
pub fn graph_config_default() -> GraphConfig {
    core::graph_config::default().into()
}

/// Decode a `graph.json` text (0b-12): defaults, clamps, the version
/// rule, the unknown keys preserved for the next write.
#[uniffi::export]
pub fn graph_config_decode(json: String) -> Result<GraphConfigRead, GraphConfigError> {
    let read = core::graph_config::decode(&json)?;
    Ok(GraphConfigRead {
        config: read.config.into(),
        unknown_json: read.unknown_json,
    })
}

/// Encode a config over the existing file text (0b-12): refuses an
/// unparseable or newer existing file, preserves unknown top-level keys,
/// writes canonical bytes.
#[uniffi::export]
pub fn graph_config_encode(
    config: GraphConfig,
    existing_json: Option<String>,
) -> Result<String, GraphConfigError> {
    Ok(core::graph_config::encode(
        &config.into(),
        existing_json.as_deref(),
    )?)
}

/// The first group whose query matches `label` (0b-12), as an index.
#[uniffi::export]
pub fn graph_config_matching_group(config: GraphConfig, label: String) -> Option<u32> {
    core::graph_config::matching_group(&config.into(), &label).map(|i| i as u32)
}

/// FFI mirror of [`core::graph_config::GraphGroupStyle`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct GraphGroupStyle {
    pub color_token: GraphColorToken,
    pub ring_style: GraphRingStyle,
}

/// The style a new group takes, by its index (0b-12).
#[uniffi::export]
pub fn graph_config_next_group_style(group_count: u32) -> GraphGroupStyle {
    let s = core::graph_config::next_group_style(group_count as usize);
    GraphGroupStyle {
        color_token: s.color_token.into(),
        ring_style: s.ring_style.into(),
    }
}

// --- Layout surface (Milestone P #558) ---------------------------------

/// The four Obsidian-parity force sliders (each `0.0..=1.0`, default
/// `0.5`), mapped 1:1 to `slate_core::graph_layout::LayoutForces`. The
/// mapping to physical constants is normative in p2_spec §P2-1.
#[derive(Debug, Clone, Copy, uniffi::Record)]
pub struct LayoutForces {
    /// Gravity toward the origin (frames disconnected components).
    #[uniffi(default = 0.5)]
    pub center: f32,
    /// Pairwise repulsion strength.
    #[uniffi(default = 0.5)]
    pub repel: f32,
    /// Per-edge attraction strength.
    #[uniffi(default = 0.5)]
    pub link: f32,
    /// Ideal edge length (maps to `k`).
    #[uniffi(default = 0.5)]
    pub link_distance: f32,
}

/// A non-finite slider value from the foreign side would poison the
/// whole force pass (NaN `link_distance` ⇒ NaN `k` ⇒ every position NaN,
/// breaking P2-1's no-NaN/Inf invariant), so we defensively fold NaN/±∞
/// back to the `0.5` default at the boundary. Finite out-of-range values
/// are left for the kernel's own `clamp(0.0, 1.0)`.
fn finite_or_default(v: f32) -> f32 {
    if v.is_finite() { v } else { 0.5 }
}

impl From<LayoutForces> for core::graph_layout::LayoutForces {
    fn from(f: LayoutForces) -> Self {
        core::graph_layout::LayoutForces {
            center: finite_or_default(f.center),
            repel: finite_or_default(f.repel),
            link: finite_or_default(f.link),
            link_distance: finite_or_default(f.link_distance),
        }
    }
}

/// Solve budgets and the deterministic jitter seed, mirroring
/// `slate_core::graph_layout::LayoutConfig`. Defaults match the kernel:
/// seed 0, 300 cold iterations, 60 warm.
#[derive(Debug, Clone, Copy, uniffi::Record)]
pub struct LayoutConfig {
    /// Same seed ⇒ same layout (jitter derivation only).
    #[uniffi(default = 0)]
    pub seed: u64,
    /// Cold-solve iteration budget; also the per-call ceiling on extra
    /// iterations `run_to_convergence` will spend.
    #[uniffi(default = 300)]
    pub max_iterations: u32,
    /// Warm-start budget after a `refresh` re-seats nodes.
    #[uniffi(default = 60)]
    pub warm_iterations: u32,
}

impl From<LayoutConfig> for core::graph_layout::LayoutConfig {
    fn from(c: LayoutConfig) -> Self {
        core::graph_layout::LayoutConfig {
            seed: c.seed,
            max_iterations: c.max_iterations,
            warm_iterations: c.warm_iterations,
        }
    }
}

/// One position frame from a [`LayoutSession`] (#558). `positions` is
/// interleaved `x0,y0,x1,y1…` in `node_ids()` order — length is exactly
/// `2 × node count`; `f32` at the boundary, `f64` inside the kernel.
/// `generation` tags the graph the positions' ids belong to; a change
/// means `node_ids()`/`edges()` must be re-fetched (a `refresh` reported
/// topology churn).
#[derive(Debug, Clone, uniffi::Record)]
pub struct LayoutFrame {
    pub positions: Vec<f32>,
    pub iteration: u32,
    pub converged: bool,
    pub generation: u64,
}

/// A running force-directed layout over one filtered graph projection
/// (#558). The heavy state — positions, velocities, quadtree — lives
/// here on the Rust side; the FFI hands back only flat `LayoutFrame`
/// buffers. Every method is internally synchronized (one `Mutex`) and
/// safe to call from any thread, so the host can drive `tick`s from a
/// background task while the UI thread reads the last frame.
#[derive(uniffi::Object)]
pub struct LayoutSession {
    /// Kept alive so `refresh` can re-read the live graph under the core
    /// session's lock order (conn → graph).
    session: Arc<VaultSession>,
    /// The projection this layout is bound to; re-applied on `refresh`.
    filter: core::graph::GraphFilter,
    state: std::sync::Mutex<LayoutState>,
    _census: census_live::Marker,
}

/// Mutable layout state behind the session's mutex. `ids`/`edges`/
/// `generation` are the last-synced topology; `id_to_slot` maps a
/// backend node id to its position slot for `pin_node`/`unpin_node`.
struct LayoutState {
    engine: core::graph_layout::LayoutEngine,
    ids: Vec<u64>,
    id_to_slot: std::collections::HashMap<u64, usize>,
    edges: Vec<GraphEdge>,
    /// Full node metadata in `ids` order, computed atomically with the
    /// topology under one graph lock (#559) — so the diagram's labels
    /// can never come from a different generation than its ids.
    nodes: Vec<GraphNode>,
    generation: u64,
    /// Result of the most recent step; reset to `false` whenever the
    /// layout is perturbed (forces changed, node pinned, topology
    /// re-synced) so a frame never claims convergence it hasn't earned.
    converged: bool,
    /// Per-call ceiling on extra iterations `run_to_convergence` spends
    /// (the config's cold budget) — bounds work whether the engine is
    /// cold (iteration 0) or warm (iteration already high after a
    /// refresh).
    max_iterations: u32,
    /// Test-only seam: when set, `run_to_convergence` fires a cancel
    /// exactly once, AFTER a top-of-loop cancel check has already passed,
    /// so a test can deterministically exercise the "a cancel that arrives
    /// mid-flight still lets at most one ≤10 chunk finish" bound without
    /// racing an unsynchronized thread.
    #[cfg(test)]
    cancel_after_next_check: bool,
}

impl LayoutState {
    fn new(
        engine: core::graph_layout::LayoutEngine,
        topology: core::graph_layout::LayoutTopology,
        max_iterations: u32,
    ) -> Self {
        let mut state = LayoutState {
            engine,
            ids: Vec::new(),
            id_to_slot: std::collections::HashMap::new(),
            edges: Vec::new(),
            nodes: Vec::new(),
            generation: 0,
            converged: false,
            max_iterations,
            #[cfg(test)]
            cancel_after_next_check: false,
        };
        state.apply_topology(topology);
        state
    }

    fn apply_topology(&mut self, topology: core::graph_layout::LayoutTopology) {
        self.id_to_slot = topology
            .ids
            .iter()
            .enumerate()
            .map(|(slot, &id)| (id, slot))
            .collect();
        self.ids = topology.ids;
        self.edges = topology.edges.into_iter().map(GraphEdge::from).collect();
        self.nodes = topology.nodes.into_iter().map(GraphNode::from).collect();
        self.generation = topology.generation;
    }

    fn frame(&self) -> LayoutFrame {
        let mut positions = Vec::with_capacity(self.engine.node_count() * 2);
        for &[x, y] in self.engine.positions() {
            positions.push(x as f32);
            positions.push(y as f32);
        }
        LayoutFrame {
            positions,
            iteration: self.engine.iteration(),
            converged: self.converged,
            generation: self.generation,
        }
    }
}

#[uniffi::export]
impl LayoutSession {
    /// Backend node ids in position order — `node_ids()[i]` names the
    /// node whose coordinates are `positions[2i], positions[2i+1]` in
    /// every frame. Fetch once and cache; re-fetch only after a
    /// `refresh` reports topology change (the frame's `generation`
    /// moved).
    pub fn node_ids(&self) -> Vec<u64> {
        self.state.lock().expect("layout state mutex").ids.clone()
    }

    /// The collapsed edges of this projection (deterministic order).
    /// Same caching contract as [`Self::node_ids`].
    pub fn edges(&self) -> Vec<GraphEdge> {
        self.state.lock().expect("layout state mutex").edges.clone()
    }

    /// Full node metadata (labels, link counts, kind, path, metrics) in
    /// `node_ids()` order — computed ATOMICALLY with the topology under
    /// one graph lock at build/refresh, so the host never has to pair it
    /// with a separately-fetched snapshot that could belong to a
    /// different generation (#559). Same fetch-once/re-fetch-on-change
    /// contract as [`Self::node_ids`].
    pub fn node_metadata(&self) -> Vec<GraphNode> {
        self.state.lock().expect("layout state mutex").nodes.clone()
    }

    /// The graph generation the current `node_ids()`/`edges()`/
    /// `node_metadata()` belong to. The host tags its model with this so
    /// it can drop stale frames after a `refresh` reassigns ids.
    pub fn generation(&self) -> u64 {
        self.state.lock().expect("layout state mutex").generation
    }

    /// Advance the simulation `iterations` steps and return the new
    /// frame. The host's interactive cadence is `tick(20)` per display
    /// frame while sliders are engaged or a settle animation runs,
    /// stopping once `converged`.
    pub fn tick(&self, iterations: u32) -> LayoutFrame {
        let mut state = self.state.lock().expect("layout state mutex");
        let report = state.engine.step(iterations);
        state.converged = report.converged;
        state.frame()
    }

    /// Run until the deterministic convergence predicate holds, `cancel`
    /// fires, or the per-call iteration ceiling is reached — checking
    /// `cancel` every 10 iterations. This is the Reduce-Motion path: one
    /// settled frame instead of an animated drift.
    pub fn run_to_convergence(&self, cancel: Arc<CancelToken>) -> LayoutFrame {
        let mut state = self.state.lock().expect("layout state mutex");
        let start = state.engine.iteration();
        let cap = state.max_iterations;
        loop {
            if cancel.inner.is_cancelled() {
                break;
            }
            // Test seam: simulate a cancel that lands the instant AFTER the
            // check above passed. The in-flight chunk must still complete
            // (≤10), then the next top-of-loop check stops the run.
            #[cfg(test)]
            if state.cancel_after_next_check {
                state.cancel_after_next_check = false;
                cancel.inner.cancel();
            }
            // Size the chunk to the remaining budget FIRST, so the total
            // never overshoots `cap` (a `cap` not divisible by 10 — or 0,
            // or 1 — must still be honored exactly), while never stepping
            // more than 10 between cancel checks.
            let elapsed = state.engine.iteration().saturating_sub(start);
            let remaining = cap.saturating_sub(elapsed);
            if remaining == 0 {
                break;
            }
            let report = state.engine.step(remaining.min(10));
            state.converged = report.converged;
            if report.converged {
                break;
            }
        }
        state.frame()
    }

    /// Retune the forces live and re-heat to the warm temperature (the
    /// slider-drag path). The next `tick`s settle into the new field.
    pub fn set_forces(&self, forces: LayoutForces) {
        let mut state = self.state.lock().expect("layout state mutex");
        state.engine.set_forces(forces.into());
        state.converged = false;
    }

    /// Pin `id` at `(x, y)`: it stops accumulating displacement but
    /// still repels its neighbors. Unknown ids (e.g. filtered out, or
    /// from a stale generation) are ignored, as are non-finite
    /// coordinates — pinning to NaN/∞ would plant that value directly in
    /// the next frame and contaminate neighbors through the force pass.
    pub fn pin_node(&self, id: u64, x: f32, y: f32) {
        if !x.is_finite() || !y.is_finite() {
            return;
        }
        let mut state = self.state.lock().expect("layout state mutex");
        if let Some(&slot) = state.id_to_slot.get(&id) {
            state.engine.pin(slot, f64::from(x), f64::from(y));
            state.converged = false;
        }
    }

    /// Release a previously pinned `id`. Unknown ids are ignored.
    pub fn unpin_node(&self, id: u64) {
        let mut state = self.state.lock().expect("layout state mutex");
        if let Some(&slot) = state.id_to_slot.get(&id) {
            state.engine.unpin(slot);
            state.converged = false;
        }
    }

    /// Re-sync with the live `GraphIndex`. Returns `None` when the graph
    /// generation is unchanged (a cheap probe — no work done), otherwise
    /// carries surviving nodes' positions over, seats newcomers, re-heats
    /// the changed neighborhood, and returns the post-`warm_update`
    /// frame. On any change the caller MUST re-fetch `node_ids()` /
    /// `edges()`: the returned frame's `generation` moved and ids may
    /// have been reassigned.
    pub fn refresh(&self) -> Result<Option<LayoutFrame>, VaultError> {
        self.refresh_cancellable(CancelToken::new())
    }

    /// `refresh` under a cancel token (W7-7 PR 7, codex PR 7 round 4
    /// finding 5): a cancelled refresh leaves the layout as it was.
    pub fn refresh_cancellable(
        &self,
        cancel: Arc<CancelToken>,
    ) -> Result<Option<LayoutFrame>, VaultError> {
        let mut state = self.state.lock().expect("layout state mutex");
        let last_generation = state.generation;
        match self.session.inner.refresh_layout_cancellable(
            &mut state.engine,
            self.filter,
            last_generation,
            &cancel.inner,
        )? {
            None => Ok(None),
            Some((topology, _warm)) => {
                state.apply_topology(topology);
                state.converged = false;
                Ok(Some(state.frame()))
            }
        }
    }
}

#[cfg(test)]
impl LayoutSession {
    /// Arm the one-shot cancel seam (see `LayoutState::cancel_after_next_check`).
    fn arm_cancel_after_next_check(&self) {
        self.state
            .lock()
            .expect("layout state mutex")
            .cancel_after_next_check = true;
    }
}

impl From<core::FileChangeEvent> for FileChangeEvent {
    fn from(e: core::FileChangeEvent) -> Self {
        Self {
            kind: match e.kind {
                core::FileChangeKind::Created => FileChangeKind::Created,
                core::FileChangeKind::Modified => FileChangeKind::Modified,
                core::FileChangeKind::Deleted => FileChangeKind::Deleted,
                core::FileChangeKind::Renamed => FileChangeKind::Renamed,
            },
            path: e.path,
            previous_path: e.previous_path,
        }
    }
}

/// Index lifecycle phases (#802). Additive-only.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum IndexPhase {
    ScanStarted,
    ReconcileStarted,
    ReconcileFinished,
    ScanFinished,
}

impl From<core::IndexPhase> for IndexPhase {
    fn from(p: core::IndexPhase) -> Self {
        match p {
            core::IndexPhase::ScanStarted => IndexPhase::ScanStarted,
            core::IndexPhase::ReconcileStarted => IndexPhase::ReconcileStarted,
            core::IndexPhase::ReconcileFinished => IndexPhase::ReconcileFinished,
            core::IndexPhase::ScanFinished => IndexPhase::ScanFinished,
        }
    }
}

/// Session events: errors (O-2 #540) plus, since #802, file-change and
/// index-phase deliveries, and since plan 43 PR 20a the vault watcher's
/// `on_external_change`. Invoked on a background worker thread — and
/// the #802 methods may arrive with session locks held — so
/// implementations must be cheap and non-blocking, marshal to their
/// main actor themselves, and NEVER call session APIs synchronously
/// from a callback (the `ScanProgressListener` contract). `message` is
/// user-facing copy and may name the vault path.
///
/// File-change events cover Slate's own write paths only. External
/// edits never arrive as file-change events: the vault watcher, while
/// a host keeps it live (`start_watching`), only asks the host to
/// reconcile through `on_external_change`, and the reconciliation is
/// the rescan (locked 05 §4.4).
#[uniffi::export(with_foreign)]
pub trait VaultEventListener: Send + Sync {
    fn on_error(&self, code: EventErrorCode, path: String, message: String);
    fn on_file_change(&self, event: FileChangeEvent);
    fn on_index_phase(&self, phase: IndexPhase, files_seen: u64);
    /// Plan 43 PR 20a (#1267): files changed outside this session — one
    /// call per coalesced burst, from the watcher's thread, no session
    /// lock held, no paths. Both hosts answer with a Watcher-reason rescan:
    /// mac through `VaultEventAdapter.onExternalChange` (PR 20c), Windows
    /// through `UiVaultEventListener.OnExternalChange` (PR 20b, #1507).
    fn on_external_change(&self);
}

/// Bridges core::VaultEventListener calls into the foreign-implemented
/// uniffi trait, converting payloads at the boundary.
struct VaultEventListenerAdapter {
    foreign: Arc<dyn VaultEventListener>,
}

impl core::VaultEventListener for VaultEventListenerAdapter {
    fn on_error(&self, code: core::EventErrorCode, path: String, message: String) {
        self.foreign.on_error(code.into(), path, message);
    }
    fn on_file_change(&self, event: core::FileChangeEvent) {
        self.foreign.on_file_change(event.into());
    }
    fn on_index_phase(&self, phase: core::IndexPhase, files_seen: u64) {
        self.foreign.on_index_phase(phase.into(), files_seen);
    }
    fn on_external_change(&self) {
        self.foreign.on_external_change();
    }
}

/// Result of a successful `save_text`. Mirrors
/// `slate_core::SaveReport`.
#[derive(Debug, uniffi::Record)]
pub struct SaveReport {
    pub new_content_hash: String,
    pub new_size_bytes: u64,
    pub new_mtime_ms: i64,
    /// Plan 44 WB-29 §7: the identity of the file the save published.
    pub file_identity: Option<String>,
}

/// The typed outcome of `create_exclusive_reporting` (#1123). `Committed`
/// is the ordinary success; `PublishedUnindexed` is the post-publish
/// failure — bytes on disk at `path` with `content_hash`, not indexed,
/// `error_message` the failure core saw. The file is REAL: hosts must
/// not recreate it or pick another name; the next scan indexes it.
#[derive(uniffi::Enum)]
pub enum CreateExclusiveOutcome {
    Committed {
        report: SaveReport,
    },
    PublishedUnindexed {
        path: String,
        content_hash: String,
        /// Plan 44 WB-29 §7: the created file's identity.
        file_identity: Option<String>,
        error_message: String,
    },
}

impl From<core::CreateExclusiveOutcome> for CreateExclusiveOutcome {
    fn from(outcome: core::CreateExclusiveOutcome) -> Self {
        match outcome {
            core::CreateExclusiveOutcome::Committed(report) => Self::Committed {
                report: report.into(),
            },
            core::CreateExclusiveOutcome::PublishedUnindexed {
                path,
                content_hash,
                file_identity,
                error,
            } => Self::PublishedUnindexed {
                path,
                content_hash,
                file_identity,
                error_message: error.to_string(),
            },
        }
    }
}

/// The typed outcome of `recover_deleted_file` and
/// `recover_deleted_file_as` (#2238), the shape of
/// `CreateExclusiveOutcome`. `Committed` is the ordinary success;
/// `PublishedUnindexed` is the post-publish failure: the recovered bytes
/// are on disk at `path` with `content_hash`, not indexed, the note is
/// off the Deleted list, and `error_message` is the failure core saw. The
/// recovery HAPPENED: hosts finish it as one and never recover it again.
#[derive(uniffi::Enum)]
pub enum RecoverDeletedOutcome {
    Committed {
        report: SaveReport,
    },
    PublishedUnindexed {
        path: String,
        content_hash: String,
        /// The recovered file's identity.
        file_identity: Option<String>,
        error_message: String,
    },
}

impl From<core::RecoverDeletedOutcome> for RecoverDeletedOutcome {
    fn from(outcome: core::RecoverDeletedOutcome) -> Self {
        match outcome {
            core::RecoverDeletedOutcome::Committed(report) => Self::Committed {
                report: report.into(),
            },
            core::RecoverDeletedOutcome::PublishedUnindexed {
                path,
                content_hash,
                file_identity,
                error,
            } => Self::PublishedUnindexed {
                path,
                content_hash,
                file_identity,
                error_message: error.to_string(),
            },
        }
    }
}

impl From<core::SaveReport> for SaveReport {
    fn from(r: core::SaveReport) -> Self {
        Self {
            new_content_hash: r.new_content_hash,
            new_size_bytes: r.new_size_bytes,
            new_mtime_ms: r.new_mtime_ms,
            file_identity: r.file_identity,
        }
    }
}

/// Outcome of a `rename_property_across_vault` call. Mirrors
/// `slate_core::RenameReport`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct RenameReport {
    pub affected: Vec<RenameAffected>,
    pub skipped: Vec<RenameSkipped>,
    pub failed: Vec<RenameFailed>,
}

impl From<core::RenameReport> for RenameReport {
    fn from(r: core::RenameReport) -> Self {
        Self {
            affected: r.affected.into_iter().map(Into::into).collect(),
            skipped: r.skipped.into_iter().map(Into::into).collect(),
            failed: r.failed.into_iter().map(Into::into).collect(),
        }
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct RenameAffected {
    pub path: String,
    pub before_excerpt: String,
    pub after_excerpt: String,
    /// `false` for dry-run results, `true` for successful applies.
    pub applied: bool,
    pub new_content_hash: Option<String>,
}

impl From<core::RenameAffected> for RenameAffected {
    fn from(a: core::RenameAffected) -> Self {
        Self {
            path: a.path,
            before_excerpt: a.before_excerpt,
            after_excerpt: a.after_excerpt,
            applied: a.applied,
            new_content_hash: a.new_content_hash,
        }
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct RenameSkipped {
    pub path: String,
    pub reason: RenameSkipReason,
}

impl From<core::RenameSkipped> for RenameSkipped {
    fn from(s: core::RenameSkipped) -> Self {
        Self {
            path: s.path,
            reason: s.reason.into(),
        }
    }
}

#[derive(Debug, Clone, uniffi::Enum)]
pub enum RenameSkipReason {
    NoSuchKey,
    KeyCollision,
    /// Rename would cross the `tags` key boundary with a list-shaped
    /// value, which would flip the type discriminator between `List`
    /// and `TagList` on round-trip. UI can offer a manual-edit
    /// fallback. Audit #180.
    TagsKeyTypeDrift,
}

impl From<core::RenameSkipReason> for RenameSkipReason {
    fn from(r: core::RenameSkipReason) -> Self {
        match r {
            core::RenameSkipReason::NoSuchKey => RenameSkipReason::NoSuchKey,
            core::RenameSkipReason::KeyCollision => RenameSkipReason::KeyCollision,
            core::RenameSkipReason::TagsKeyTypeDrift => RenameSkipReason::TagsKeyTypeDrift,
        }
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct RenameFailed {
    pub path: String,
    pub kind: RenameFailureKind,
    pub message: String,
}

impl From<core::RenameFailed> for RenameFailed {
    fn from(f: core::RenameFailed) -> Self {
        Self {
            path: f.path,
            kind: f.kind.into(),
            message: f.message,
        }
    }
}

/// Coarse classification of a per-file rename failure. The full
/// error text is in `RenameFailed::message`; this enum lets the UI
/// route to specific recovery flows (e.g. the conflict dialog)
/// without pattern-matching on display strings.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum RenameFailureKind {
    WriteConflict,
    MalformedFrontmatter,
    Cancelled,
    Other,
}

impl From<core::RenameFailureKind> for RenameFailureKind {
    fn from(k: core::RenameFailureKind) -> Self {
        match k {
            core::RenameFailureKind::WriteConflict => RenameFailureKind::WriteConflict,
            core::RenameFailureKind::MalformedFrontmatter => {
                RenameFailureKind::MalformedFrontmatter
            }
            core::RenameFailureKind::Cancelled => RenameFailureKind::Cancelled,
            core::RenameFailureKind::Other => RenameFailureKind::Other,
        }
    }
}

// --- Embed resolution (Milestone J / #185) ---------------------------

/// Raw bytes returned by `read_attachment`. Mirrors
/// `slate_core::AttachmentBytes`. `bytes` crosses FFI as `Data`
/// (Swift) / `ByteArray` (Kotlin); UI uses it directly for image
/// rendering.
#[derive(Debug, Clone, uniffi::Record)]
pub struct AttachmentBytes {
    pub bytes: Vec<u8>,
    pub mime: String,
}

impl From<core::AttachmentBytes> for AttachmentBytes {
    fn from(a: core::AttachmentBytes) -> Self {
        Self {
            bytes: a.bytes,
            mime: a.mime,
        }
    }
}

/// One core-bounded editor preview. `truncated` covers text, nested-node,
/// and cumulative image-byte limits reached anywhere in the tree.
#[derive(Debug, Clone, uniffi::Record)]
pub struct EmbedPreviewResolution {
    pub resolution: EmbedResolution,
    pub truncated: bool,
}

impl From<core::EmbedPreviewResolution> for EmbedPreviewResolution {
    fn from(preview: core::EmbedPreviewResolution) -> Self {
        Self {
            resolution: preview.resolution.into(),
            truncated: preview.truncated,
        }
    }
}

/// One reading-card resolution (W3-5): nested image payloads are
/// never marshalled; `image_elided`/`image_len` report the root
/// payload's budget outcome and true size.
#[derive(Debug, Clone, uniffi::Record)]
pub struct EmbedReadingCard {
    pub resolution: EmbedResolution,
    pub truncated: bool,
    pub image_elided: bool,
    pub image_len: u64,
}

impl From<core::EmbedReadingCard> for EmbedReadingCard {
    fn from(card: core::EmbedReadingCard) -> Self {
        Self {
            resolution: card.resolution.into(),
            truncated: card.truncated,
            image_elided: card.image_elided,
            image_len: card.image_len,
        }
    }
}
/// FFI mirror of `slate_core::EmbedResolution`. Variants carry the
/// same data the resolver produces — including the pre-resolved
/// `nested` tree on `FullNote` / `Section` so the UI never needs
/// to recurse manually. Recursive via `NestedEmbed`, the same
/// pattern `PropertyValue::List` validated for UniFFI.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum EmbedResolution {
    FullNote {
        target_path: String,
        text: String,
        nested: Vec<NestedEmbed>,
    },
    Section {
        target_path: String,
        heading: String,
        text: String,
        nested: Vec<NestedEmbed>,
    },
    Block {
        target_path: String,
        block_id: String,
        text: String,
    },
    Image {
        target_path: String,
        bytes: Vec<u8>,
        mime: String,
        alt: Option<String>,
    },
    Unresolved {
        reason: EmbedUnresolvedReason,
    },
}

impl From<core::EmbedResolution> for EmbedResolution {
    fn from(r: core::EmbedResolution) -> Self {
        match r {
            core::EmbedResolution::FullNote {
                target_path,
                text,
                nested,
            } => EmbedResolution::FullNote {
                target_path,
                text,
                nested: nested.into_iter().map(Into::into).collect(),
            },
            core::EmbedResolution::Section {
                target_path,
                heading,
                text,
                nested,
            } => EmbedResolution::Section {
                target_path,
                heading,
                text,
                nested: nested.into_iter().map(Into::into).collect(),
            },
            core::EmbedResolution::Block {
                target_path,
                block_id,
                text,
            } => EmbedResolution::Block {
                target_path,
                block_id,
                text,
            },
            core::EmbedResolution::Image {
                target_path,
                bytes,
                mime,
                alt,
            } => EmbedResolution::Image {
                target_path,
                bytes,
                mime,
                alt,
            },
            core::EmbedResolution::Unresolved { reason } => EmbedResolution::Unresolved {
                reason: reason.into(),
            },
        }
    }
}

#[derive(Debug, Clone, uniffi::Record)]
pub struct NestedEmbed {
    pub raw_target: String,
    pub byte_offset_in_parent: u32,
    pub byte_end_in_parent: u32,
    pub resolution: EmbedResolution,
}

impl From<core::NestedEmbed> for NestedEmbed {
    fn from(n: core::NestedEmbed) -> Self {
        Self {
            raw_target: n.raw_target,
            byte_offset_in_parent: n.byte_offset_in_parent,
            byte_end_in_parent: n.byte_end_in_parent,
            resolution: n.resolution.into(),
        }
    }
}

// PartialEq/Eq: the reason rides inside `A11yEvent` (W7-7, #1251),
// which derives both.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum EmbedUnresolvedReason {
    TargetNotFound {
        target: String,
    },
    HeadingNotFound {
        target_path: String,
        heading: String,
    },
    BlockNotFound {
        target_path: String,
        block_id: String,
    },
    DepthLimitReached,
    ReadError {
        message: String,
    },
}

impl From<core::EmbedUnresolvedReason> for EmbedUnresolvedReason {
    fn from(r: core::EmbedUnresolvedReason) -> Self {
        match r {
            core::EmbedUnresolvedReason::TargetNotFound { target } => {
                EmbedUnresolvedReason::TargetNotFound { target }
            }
            core::EmbedUnresolvedReason::HeadingNotFound {
                target_path,
                heading,
            } => EmbedUnresolvedReason::HeadingNotFound {
                target_path,
                heading,
            },
            core::EmbedUnresolvedReason::BlockNotFound {
                target_path,
                block_id,
            } => EmbedUnresolvedReason::BlockNotFound {
                target_path,
                block_id,
            },
            core::EmbedUnresolvedReason::DepthLimitReached => {
                EmbedUnresolvedReason::DepthLimitReached
            }
            core::EmbedUnresolvedReason::ReadError { message } => {
                EmbedUnresolvedReason::ReadError { message }
            }
        }
    }
}

/// The host hands a resolution's reason BACK to core when it announces
/// an unavailable embed preview (W7-7, #1251: `A11yEvent::
/// EmbedPreviewUnavailable`), so core renders the sentence from the
/// reason rather than wrapping the host's card text.
impl From<EmbedUnresolvedReason> for core::EmbedUnresolvedReason {
    fn from(r: EmbedUnresolvedReason) -> Self {
        match r {
            EmbedUnresolvedReason::TargetNotFound { target } => Self::TargetNotFound { target },
            EmbedUnresolvedReason::HeadingNotFound {
                target_path,
                heading,
            } => Self::HeadingNotFound {
                target_path,
                heading,
            },
            EmbedUnresolvedReason::BlockNotFound {
                target_path,
                block_id,
            } => Self::BlockNotFound {
                target_path,
                block_id,
            },
            EmbedUnresolvedReason::DepthLimitReached => Self::DepthLimitReached,
            EmbedUnresolvedReason::ReadError { message } => Self::ReadError { message },
        }
    }
}

/// What a resolved embed card shows (#1278): the resolution's kind and
/// identifying fields, mirrored from `slate_core::a11y::ResolvedEmbed`.
/// The host builds it from the resolution it received and hands it back
/// to core, which words the card title from it — in `A11yEvent::
/// EmbedPreviewShown` and through `resolved_embed_title` for the visible
/// header — so no host sentence crosses the boundary.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum ResolvedEmbed {
    Note {
        target_path: String,
    },
    Section {
        target_path: String,
        heading: String,
    },
    Block {
        target_path: String,
    },
    Image {
        target_path: String,
        alt: Option<String>,
    },
    Base {
        target_path: String,
    },
}

impl From<ResolvedEmbed> for core::a11y::ResolvedEmbed {
    fn from(resolved: ResolvedEmbed) -> Self {
        match resolved {
            ResolvedEmbed::Note { target_path } => Self::Note { target_path },
            ResolvedEmbed::Section {
                target_path,
                heading,
            } => Self::Section {
                target_path,
                heading,
            },
            ResolvedEmbed::Block { target_path } => Self::Block { target_path },
            ResolvedEmbed::Image { target_path, alt } => Self::Image { target_path, alt },
            ResolvedEmbed::Base { target_path } => Self::Base { target_path },
        }
    }
}

/// Mirrors `slate_core::a11y::EmbedTargetKind` (#1288): what an embed's
/// resolved target is for its card's title.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum EmbedTargetKind {
    Note,
    Base,
}

impl From<core::a11y::EmbedTargetKind> for EmbedTargetKind {
    fn from(kind: core::a11y::EmbedTargetKind) -> Self {
        match kind {
            core::a11y::EmbedTargetKind::Note => Self::Note,
            core::a11y::EmbedTargetKind::Base => Self::Base,
        }
    }
}

/// Kind of operation recorded in an op-log entry (#378, #372, O-1 #539).
///
/// `WholeFileReplace`'s `payload_bytes` is the full file; `EditBatch`'s
/// is the encoded fine-grained Insert/Delete/Replace op-vector for one
/// save; `Annotated` wraps one of those plus the save's semantic
/// annotations. Hosts decode `EditBatch` payloads with
/// [`decode_edit_batch_ops`] and `Annotated` payloads with
/// [`decode_annotated_payload`] (O-1's per-op accessors). `CanvasApply`
/// payloads (the JSON `{name, action, inverse}` record) remain opaque.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum OpKind {
    WholeFileReplace,
    EditBatch,
    /// One committed canvas action (Milestone T #372): payload is the
    /// JSON `{name, action, inverse}` record. Opaque to hosts.
    CanvasApply,
    /// An annotated wrapper around a single inner snapshot/batch entry
    /// (O-1 #539) — one atomic entry per save, intent attached. Decode
    /// with [`decode_annotated_payload`].
    Annotated,
}

impl From<core::OpKind> for OpKind {
    fn from(k: core::OpKind) -> Self {
        match k {
            core::OpKind::WholeFileReplace => OpKind::WholeFileReplace,
            core::OpKind::EditBatch => OpKind::EditBatch,
            core::OpKind::CanvasApply => OpKind::CanvasApply,
            core::OpKind::Annotated => OpKind::Annotated,
        }
    }
}

/// One fine-grained edit within an `EditBatch` payload. Mirrors
/// `slate_core::EditOp`; offsets are UTF-8 **byte** offsets in the
/// OLD-content space (usize → u64 for the FFI).
#[derive(Debug, Clone, uniffi::Enum)]
pub enum EditOp {
    Insert { pos: u64, text: String },
    Delete { start: u64, end: u64 },
    Replace { start: u64, end: u64, text: String },
}

impl From<core::EditOp> for EditOp {
    fn from(op: core::EditOp) -> Self {
        match op {
            core::EditOp::Insert { pos, text } => EditOp::Insert {
                pos: pos as u64,
                text,
            },
            core::EditOp::Delete { start, end } => EditOp::Delete {
                start: start as u64,
                end: end as u64,
            },
            core::EditOp::Replace { start, end, text } => EditOp::Replace {
                start: start as u64,
                end: end as u64,
                text,
            },
        }
    }
}

/// Semantic intent recorded alongside a save (O-1 #539). Mirrors
/// `slate_core::OpAnnotation`; `new_status` is a one-scalar String
/// (uniffi has no char primitive — the `TaskItem::status` precedent).
#[derive(Debug, Clone, uniffi::Enum)]
pub enum OpAnnotation {
    SetProperty {
        key: String,
        key_identity: Option<String>,
        value_json: String,
    },
    RemoveProperty {
        key: String,
        key_identity: Option<String>,
    },
    ToggleTask {
        ordinal: u32,
        new_status: String,
    },
    FrontmatterReplace,
    PathChanged {
        from: String,
        to: String,
    },
}

impl From<core::OpAnnotation> for OpAnnotation {
    fn from(a: core::OpAnnotation) -> Self {
        match a {
            core::OpAnnotation::SetProperty {
                key,
                key_identity,
                value_json,
            } => OpAnnotation::SetProperty {
                key,
                key_identity,
                value_json,
            },
            core::OpAnnotation::RemoveProperty { key, key_identity } => {
                OpAnnotation::RemoveProperty { key, key_identity }
            }
            core::OpAnnotation::ToggleTask {
                ordinal,
                new_status,
            } => OpAnnotation::ToggleTask {
                ordinal,
                new_status: new_status.to_string(),
            },
            core::OpAnnotation::FrontmatterReplace => OpAnnotation::FrontmatterReplace,
            core::OpAnnotation::PathChanged { from, to } => OpAnnotation::PathChanged { from, to },
        }
    }
}

/// A decoded `Annotated` payload: the wrapped inner entry plus its
/// annotations. `inner_payload` is interpreted per `inner_kind`
/// exactly like a bare entry's payload (a wrapped `EditBatch` feeds
/// [`decode_edit_batch_ops`]).
/// Operation classes for structured diffs (O-4 #542). Mirrors
/// `slate_core::DiffOpClass`.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum DiffOpClass {
    HeadingAdded,
    HeadingRemoved,
    HeadingEdited,
    PropertySet,
    PropertyRemoved,
    ParagraphAdded,
    ParagraphRemoved,
    ParagraphEdited,
    ListItemAdded,
    ListItemRemoved,
    ListItemEdited,
    TaskStatusChanged,
    CodeBlockEdited,
    MathBlockEdited,
    DiagramEdited,
    TableEdited,
    Other,
}

impl From<core::DiffOpClass> for DiffOpClass {
    fn from(k: core::DiffOpClass) -> Self {
        use core::DiffOpClass as C;
        match k {
            C::HeadingAdded => DiffOpClass::HeadingAdded,
            C::HeadingRemoved => DiffOpClass::HeadingRemoved,
            C::HeadingEdited => DiffOpClass::HeadingEdited,
            C::PropertySet => DiffOpClass::PropertySet,
            C::PropertyRemoved => DiffOpClass::PropertyRemoved,
            C::ParagraphAdded => DiffOpClass::ParagraphAdded,
            C::ParagraphRemoved => DiffOpClass::ParagraphRemoved,
            C::ParagraphEdited => DiffOpClass::ParagraphEdited,
            C::ListItemAdded => DiffOpClass::ListItemAdded,
            C::ListItemRemoved => DiffOpClass::ListItemRemoved,
            C::ListItemEdited => DiffOpClass::ListItemEdited,
            C::TaskStatusChanged => DiffOpClass::TaskStatusChanged,
            C::CodeBlockEdited => DiffOpClass::CodeBlockEdited,
            C::MathBlockEdited => DiffOpClass::MathBlockEdited,
            C::DiagramEdited => DiffOpClass::DiagramEdited,
            C::TableEdited => DiffOpClass::TableEdited,
            C::Other => DiffOpClass::Other,
        }
    }
}

/// One named diff operation (O-4 #542). Mirrors
/// `slate_core::DiffOperation`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct DiffOperation {
    pub kind: DiffOpClass,
    pub line: u32,
    pub line_end: u32,
    pub semantic_description: String,
    pub detail: Option<String>,
}

impl From<core::DiffOperation> for DiffOperation {
    fn from(op: core::DiffOperation) -> Self {
        Self {
            kind: op.kind.into(),
            line: op.line,
            line_end: op.line_end,
            semantic_description: op.semantic_description,
            detail: op.detail,
        }
    }
}

/// One structured diff (O-4 #542). Mirrors `slate_core::StructuredDiff`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct StructuredDiff {
    pub file_path: String,
    pub from_hash: String,
    pub to_hash: String,
    pub operations: Vec<DiffOperation>,
    pub audio_summary: String,
}

impl From<core::StructuredDiff> for StructuredDiff {
    fn from(d: core::StructuredDiff) -> Self {
        Self {
            file_path: d.file_path,
            from_hash: d.from_hash,
            to_hash: d.to_hash,
            operations: d.operations.into_iter().map(Into::into).collect(),
            audio_summary: d.audio_summary,
        }
    }
}

/// The changes-since-last-open verdict (O-4 #542). Mirrors
/// `slate_core::ChangesSinceOpen`.
#[derive(Debug, Clone, uniffi::Enum)]
pub enum ChangesSinceOpen {
    NoBaseline,
    Unchanged,
    Diff { diff: StructuredDiff },
    BaselineCompacted,
}

impl From<core::ChangesSinceOpen> for ChangesSinceOpen {
    fn from(c: core::ChangesSinceOpen) -> Self {
        match c {
            core::ChangesSinceOpen::NoBaseline => ChangesSinceOpen::NoBaseline,
            core::ChangesSinceOpen::Unchanged => ChangesSinceOpen::Unchanged,
            core::ChangesSinceOpen::Diff(diff) => ChangesSinceOpen::Diff { diff: diff.into() },
            core::ChangesSinceOpen::BaselineCompacted => ChangesSinceOpen::BaselineCompacted,
        }
    }
}

#[derive(Debug, uniffi::Record)]
pub struct AnnotatedPayload {
    pub inner_kind: OpKind,
    pub inner_payload: Vec<u8>,
    pub annotations: Vec<OpAnnotation>,
}

/// Decode an `EditBatch` payload into its typed ops (O-1 #539's
/// per-op accessor — `EditBatch` payloads are no longer host-opaque).
/// A malformed/truncated payload is `InvalidArgument`, never a panic.
#[uniffi::export]
pub fn decode_edit_batch_ops(payload: Vec<u8>) -> Result<Vec<EditOp>, VaultError> {
    core::decode_edit_batch(&payload)
        .map(|ops| ops.into_iter().map(EditOp::from).collect())
        .map_err(|message| VaultError::InvalidArgument { message })
}

/// One annotation on a version row (O-3 #541). Mirrors
/// `slate_core::OpAnnotationSummary`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct OpAnnotationSummary {
    pub kind: String,
    pub display: String,
}

impl From<core::OpAnnotationSummary> for OpAnnotationSummary {
    fn from(a: core::OpAnnotationSummary) -> Self {
        Self {
            kind: a.kind,
            display: a.display,
        }
    }
}

/// One version-history row (O-3 #541). Mirrors
/// `slate_core::VersionSummary` — `position_from_tail` is the ROW
/// identity (hashes repeat across A→B→A histories);
/// `content_hash_after` is the CONTENT identity used for
/// `version_content`/`restore_version`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct VersionSummary {
    pub position_from_tail: u32,
    pub content_hash_after: String,
    pub timestamp_ms: i64,
    pub op_kind: OpKind,
    pub op_count: u32,
    pub byte_delta: i64,
    pub annotations: Vec<OpAnnotationSummary>,
    pub is_marker: bool,
    pub audio_fragment: String,
}

impl From<core::VersionSummary> for VersionSummary {
    fn from(v: core::VersionSummary) -> Self {
        Self {
            position_from_tail: v.position_from_tail,
            content_hash_after: v.content_hash_after,
            timestamp_ms: v.timestamp_ms,
            op_kind: v.op_kind.into(),
            op_count: v.op_count,
            byte_delta: v.byte_delta,
            annotations: v.annotations.into_iter().map(Into::into).collect(),
            is_marker: v.is_marker,
            audio_fragment: v.audio_fragment,
        }
    }
}

/// The `.slate/prefs.json` `history` section (O-5 #543). Mirrors
/// `slate_core::HistoryPrefs`.
#[derive(Debug, Clone, Copy, uniffi::Record)]
pub struct HistoryPrefs {
    /// Op-log retention window in days (UI offers 30/90/180/365;
    /// any non-zero value is accepted).
    pub retention_days: u32,
}

impl From<core::HistoryPrefs> for HistoryPrefs {
    fn from(p: core::HistoryPrefs) -> Self {
        Self {
            retention_days: p.retention_days,
        }
    }
}

impl From<HistoryPrefs> for core::HistoryPrefs {
    fn from(p: HistoryPrefs) -> Self {
        Self {
            retention_days: p.retention_days,
        }
    }
}

/// One page of version history (uniffi doesn't take generics — the
/// concrete `Page<VersionSummary>` instantiation).
#[derive(Debug, uniffi::Record)]
pub struct VersionSummaryPage {
    pub items: Vec<VersionSummary>,
    pub next_cursor: Option<String>,
    pub total_filtered: u64,
}

impl From<core::Page<core::VersionSummary>> for VersionSummaryPage {
    fn from(p: core::Page<core::VersionSummary>) -> Self {
        Self {
            items: p.items.into_iter().map(Into::into).collect(),
            next_cursor: p.next_cursor,
            total_filtered: p.total_filtered,
        }
    }
}

/// One recoverable deleted file (O-3 #541). Mirrors
/// `slate_core::DeletedFileEntry`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct DeletedFileEntry {
    pub path: String,
    pub deleted_at_ms: Option<i64>,
    pub recoverable: bool,
    pub size_bytes: Option<u64>,
}

impl From<core::DeletedFileEntry> for DeletedFileEntry {
    fn from(e: core::DeletedFileEntry) -> Self {
        Self {
            path: e.path,
            deleted_at_ms: e.deleted_at_ms,
            recoverable: e.recoverable,
            size_bytes: e.size_bytes,
        }
    }
}

/// One page of deleted files (concrete `Page<DeletedFileEntry>`).
#[derive(Debug, uniffi::Record)]
pub struct DeletedFilePage {
    pub items: Vec<DeletedFileEntry>,
    pub next_cursor: Option<String>,
    pub total_filtered: u64,
}

impl From<core::Page<core::DeletedFileEntry>> for DeletedFilePage {
    fn from(p: core::Page<core::DeletedFileEntry>) -> Self {
        Self {
            items: p.items.into_iter().map(Into::into).collect(),
            next_cursor: p.next_cursor,
            total_filtered: p.total_filtered,
        }
    }
}

/// Decode an `Annotated` payload into its inner entry + annotations
/// (O-1 #539). A malformed/truncated payload is `InvalidArgument`,
/// never a panic; unknown annotation tags were already skipped by the
/// decoder (forward-extensible vocabulary).
#[uniffi::export]
pub fn decode_annotated_payload(payload: Vec<u8>) -> Result<AnnotatedPayload, VaultError> {
    core::decode_annotated(&payload)
        .map(
            |(inner_kind, inner_payload, annotations)| AnnotatedPayload {
                inner_kind: inner_kind.into(),
                inner_payload,
                annotations: annotations.into_iter().map(OpAnnotation::from).collect(),
            },
        )
        .map_err(|message| VaultError::InvalidArgument { message })
}

/// One recorded op-log entry. Mirrors `slate_core::OpLogEntry`.
#[derive(Debug, uniffi::Record)]
pub struct OpLogEntry {
    pub timestamp_ms: i64,
    pub user_actor_id: String,
    pub op_kind: OpKind,
    pub content_hash_before: String,
    pub content_hash_after: String,
    pub payload_bytes: Vec<u8>,
}

impl From<core::OpLogEntry> for OpLogEntry {
    fn from(e: core::OpLogEntry) -> Self {
        Self {
            timestamp_ms: e.timestamp_ms,
            user_actor_id: e.user_actor_id,
            op_kind: e.op_kind.into(),
            content_hash_before: e.content_hash_before,
            content_hash_after: e.content_hash_after,
            payload_bytes: e.payload_bytes,
        }
    }
}

// =====================================================================
// Tasks FFI surface (Milestone G)
// =====================================================================

/// One parsed Markdown task. Mirrors `slate_core::TaskItem` with the
/// status char encoded as a String (uniffi has no char primitive).
#[derive(Debug, Clone, uniffi::Record)]
pub struct TaskItem {
    pub ordinal: u32,
    pub text: String,
    /// Raw status character between `[` and `]` (e.g. `" "`, `"x"`,
    /// `"/"`). Always exactly one Unicode scalar; modelled as a
    /// String so foreign languages without a `char` type don't have
    /// to invent one.
    pub status_char: String,
    pub completed: bool,
    pub due_ms: Option<i64>,
    pub scheduled_ms: Option<i64>,
    pub priority: Option<i32>,
    pub recurrence: Option<String>,
    /// 1-based line number in the source.
    pub line: u32,
    /// Byte offset of the task's line start.
    pub byte_offset: u32,
    /// Exact `[<status>]` action range in whole-source UTF-8 bytes.
    pub checkbox_start_byte: u32,
    pub checkbox_end_byte: u32,
}

impl From<core::TaskItem> for TaskItem {
    fn from(t: core::TaskItem) -> Self {
        Self {
            ordinal: t.ordinal,
            text: t.text,
            status_char: t.status_char.to_string(),
            completed: t.completed,
            due_ms: t.due_ms,
            scheduled_ms: t.scheduled_ms,
            priority: t.priority,
            recurrence: t.recurrence,
            line: t.line,
            byte_offset: t.byte_offset,
            checkbox_start_byte: t.checkbox_start_byte,
            checkbox_end_byte: t.checkbox_end_byte,
        }
    }
}

/// Task plus the file it lives in, for the vault-wide review view.
#[derive(Debug, Clone, uniffi::Record)]
pub struct TaskWithLocation {
    pub task: TaskItem,
    pub path: String,
    pub file_name: String,
    /// Snapshot content hash (W4-3): a review toggle passes this as
    /// the expected hash so a stale ordinal can never silently
    /// toggle a different task.
    pub content_hash: String,
}

impl From<core::TaskWithLocation> for TaskWithLocation {
    fn from(t: core::TaskWithLocation) -> Self {
        Self {
            task: t.task.into(),
            path: t.path,
            file_name: t.file_name,
            content_hash: t.content_hash,
        }
    }
}

/// Filter shape for `tasks_in_vault`. `None` fields mean "no
/// restriction on this axis."
#[derive(Debug, Clone, uniffi::Record)]
pub struct TaskFilter {
    /// `None` = both open and done; `Some(false)` = only open;
    /// `Some(true)` = only done.
    pub completed: Option<bool>,
    /// Inclusive lower bound for `due_ms`.
    pub due_from_ms: Option<i64>,
    /// Exclusive upper bound for `due_ms`.
    pub due_to_ms: Option<i64>,
    /// Tasks with priority `>= this` (NULL priorities are excluded
    /// when this is `Some`).
    pub priority_at_least: Option<i32>,
}

impl From<TaskFilter> for core::TaskFilter {
    fn from(f: TaskFilter) -> Self {
        Self {
            completed: f.completed,
            due_from_ms: f.due_from_ms,
            due_to_ms: f.due_to_ms,
            priority_at_least: f.priority_at_least,
        }
    }
}

/// Paged result of `tasks_in_vault`. uniffi can't generate generic
/// `Page<T>`, so this is the concrete instantiation.
#[derive(Debug, Clone, uniffi::Record)]
pub struct TaskWithLocationPage {
    pub items: Vec<TaskWithLocation>,
    pub next_cursor: Option<String>,
    pub total_filtered: u64,
}

impl From<core::Page<core::TaskWithLocation>> for TaskWithLocationPage {
    fn from(p: core::Page<core::TaskWithLocation>) -> Self {
        Self {
            items: p.items.into_iter().map(Into::into).collect(),
            next_cursor: p.next_cursor,
            total_filtered: p.total_filtered,
        }
    }
}

/// The most error messages a scan report carries across the FFI (W7-7
/// PR 7, rounds 25-26; locked decision 05's memory-bounded rule): a
/// degraded provider can fail every file of the vault, at open and on
/// every rescan. The count crosses in full, the messages only as samples;
/// core's log keeps the whole list.
pub const SCAN_ERROR_SAMPLES: usize = core::SCAN_ERROR_SAMPLES;

/// Summary of a scan operation — the open scan's and every rescan's.
#[derive(uniffi::Record)]
pub struct ScanReport {
    pub files_seen: u64,
    /// Files the scanner read and hashed this pass — a READ count, never
    /// copy (W7-7 PR 7): use `files_changed` for "new or changed".
    pub files_indexed: u64,
    pub files_skipped: u64,
    pub bytes_processed: u64,
    /// Every error the scan recorded, counted (what
    /// `VaultRescanIncomplete` speaks).
    pub error_count: u64,
    /// The first of them, never more than [`SCAN_ERROR_SAMPLES`].
    pub error_samples: Vec<String>,
    /// New rows plus rows whose committed content hash differs (R-9).
    pub files_changed: u64,
    /// Rows removed because their files left the disk.
    pub files_removed: u64,
    /// False when the walk was partial or any error was recorded.
    pub complete: bool,
}

impl From<core::ScanReport> for ScanReport {
    fn from(r: core::ScanReport) -> Self {
        Self {
            files_seen: r.files_seen,
            files_indexed: r.files_indexed,
            files_skipped: r.files_skipped,
            bytes_processed: r.bytes_processed,
            error_count: r.error_count,
            error_samples: r.error_samples,
            files_changed: r.files_changed,
            files_removed: r.files_removed,
            complete: r.complete,
        }
    }
}

/// The extensions of core's openable documents (W7-7 PR 7, round 26):
/// the set `FileFilter::OpenableDocuments` lists, lowercase and without
/// the dot. A host's own list is pinned equal to it.
#[uniffi::export]
pub fn openable_document_extensions() -> Vec<String> {
    core::OPENABLE_DOCUMENT_EXTENSIONS
        .iter()
        .map(|extension| (*extension).to_string())
        .collect()
}

/// The Markdown extensions core's index marks `is_markdown` (W7-7 PR 7,
/// round 27), lowercase and without the dot. A host's own Markdown
/// classification (the Bases dependents) is pinned equal to it.
#[uniffi::export]
pub fn markdown_document_extensions() -> Vec<String> {
    core::MARKDOWN_DOCUMENT_EXTENSIONS
        .iter()
        .map(|extension| (*extension).to_string())
        .collect()
}

/// The most paths one `indexed_content_hashes` call answers (W7-7 PR 7).
#[uniffi::export]
pub fn max_indexed_hash_paths() -> u32 {
    core::MAX_INDEXED_HASH_PATHS as u32
}

/// Plan 43 PR 21a (#1293, design §4.3, Q5): the most records one
/// `change_feed_page` call returns. Core's one number, so both hosts page
/// alike.
#[uniffi::export]
pub fn max_change_feed_page_limit() -> u32 {
    core::MAX_CHANGE_FEED_PAGE_LIMIT
}

/// Plan 43 PR 21a (#1293, design §4.6, Q5): the most change-feed passes one
/// rescan makes. After its last window's publications a run reads the head;
/// while it moved, the run opens a further window from that window's target,
/// up to this many windows in all.
#[uniffi::export]
pub fn change_feed_max_passes() -> u32 {
    core::CHANGE_FEED_MAX_PASSES
}

// --- The change feed (plan 43 PR 21a, #1293) ---

/// Why a change-feed window could not be read exactly — 1:1 mirror of
/// `slate_core::ChangeFeedGap`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ChangeFeedGap {
    /// This session holds no cursor (never registered, reaped after 24
    /// hours, or the cache was rebuilt or migrated under it).
    NoCursor,
    /// Rows the window needs were trimmed (the 100,000-row cap).
    Trimmed,
    /// The window starts above the head (a cache restored from a backup).
    Reset,
    /// The full re-sync a gap started has not been acknowledged yet.
    ResyncPending,
}

impl From<core::ChangeFeedGap> for ChangeFeedGap {
    fn from(gap: core::ChangeFeedGap) -> Self {
        match gap {
            core::ChangeFeedGap::NoCursor => Self::NoCursor,
            core::ChangeFeedGap::Trimmed => Self::Trimmed,
            core::ChangeFeedGap::Reset => Self::Reset,
            core::ChangeFeedGap::ResyncPending => Self::ResyncPending,
        }
    }
}

/// What a change-feed window is — 1:1 mirror of
/// `slate_core::ChangeFeedStatus`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ChangeFeedStatus {
    /// Its records and counts are exact.
    Exact,
    /// More than 10,000 rows not all this session's own: nothing was read;
    /// the host runs its full re-sync.
    TooLarge,
    /// The feed cannot answer: the host runs its full re-sync.
    Gap { reason: ChangeFeedGap },
}

impl From<core::ChangeFeedStatus> for ChangeFeedStatus {
    fn from(status: core::ChangeFeedStatus) -> Self {
        match status {
            core::ChangeFeedStatus::Exact => Self::Exact,
            core::ChangeFeedStatus::TooLarge => Self::TooLarge,
            core::ChangeFeedStatus::Gap(reason) => Self::Gap {
                reason: reason.into(),
            },
        }
    }
}

/// One opened change-feed window (plan 43 PR 21a, design §4.3). The run
/// speaks its last window's counts when it says `counted`, and the
/// uncounted sentence otherwise; under the owner's decision Q2 the counts
/// are spoken only on an explicit Refresh.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct ChangeFeedWindow {
    /// Opaque; pass it to `change_feed_page` and `acknowledge_change_feed`.
    pub token: String,
    pub from_seq: u64,
    /// The window's target; a later pass starts after it.
    pub to_seq: u64,
    pub status: ChangeFeedStatus,
    pub counted: bool,
    /// New or changed files from the session's cursor (the run's
    /// cumulative count).
    pub changed: u64,
    /// Removed files from the session's cursor.
    pub removed: u64,
    pub record_count: u64,
}

impl From<core::ChangeFeedWindow> for ChangeFeedWindow {
    fn from(window: core::ChangeFeedWindow) -> Self {
        Self {
            token: window.token,
            from_seq: window.from_seq,
            to_seq: window.to_seq,
            status: window.status.into(),
            counted: window.counted,
            changed: window.changed,
            removed: window.removed,
            record_count: window.record_count,
        }
    }
}

/// What a change record names — 1:1 mirror of `slate_core::ChangeEntry`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ChangeEntry {
    File,
    Directory,
}

/// What a change record asks the host to do — 1:1 mirror of
/// `slate_core::ChangeEffect`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ChangeEffect {
    /// Move the open tabs at `renamed_from` whose saved baseline equals
    /// `from_hash` to `path`; a dirty one keeps its buffer.
    Renamed,
    /// `path` is absent from the index at the window's target.
    Removed,
    /// `path` is present at the target, with `content_hash` and `summary`.
    Present,
}

/// How a record's path counts from the session's cursor — 1:1 mirror of
/// `slate_core::ChangeCount`. Directories are never counted.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ChangeCount {
    Created,
    Modified,
    Removed,
    Uncounted,
}

/// One per-path record of a change-feed window (plan 43 PR 21a, design
/// §4.3), applied through the rescan's per-path primitives.
#[derive(uniffi::Record)]
pub struct ChangeRecord {
    /// Vault-relative.
    pub path: String,
    pub entry: ChangeEntry,
    pub effect: ChangeEffect,
    /// `Renamed` only: the origin path.
    pub renamed_from: Option<String>,
    /// `Renamed` only: the baseline the host's tabs at the origin hold.
    pub from_hash: Option<String>,
    pub counted: ChangeCount,
    /// `Present` files: the content hash at the window's target.
    pub content_hash: Option<String>,
    /// `Present` files: the `list_files` row as of the target.
    pub summary: Option<FileSummary>,
    /// Core's openable-document classification of `path`.
    pub openable: bool,
    /// The path's last row in the window, for diagnostics.
    pub seq: u64,
}

impl From<core::ChangeRecord> for ChangeRecord {
    fn from(record: core::ChangeRecord) -> Self {
        Self {
            path: record.path,
            entry: match record.entry {
                core::ChangeEntry::File => ChangeEntry::File,
                core::ChangeEntry::Directory => ChangeEntry::Directory,
            },
            effect: match record.effect {
                core::ChangeEffect::Renamed => ChangeEffect::Renamed,
                core::ChangeEffect::Removed => ChangeEffect::Removed,
                core::ChangeEffect::Present => ChangeEffect::Present,
            },
            renamed_from: record.renamed_from,
            from_hash: record.from_hash,
            counted: match record.counted {
                core::ChangeCount::Created => ChangeCount::Created,
                core::ChangeCount::Modified => ChangeCount::Modified,
                core::ChangeCount::Removed => ChangeCount::Removed,
                core::ChangeCount::Uncounted => ChangeCount::Uncounted,
            },
            content_hash: record.content_hash,
            summary: record.summary.map(Into::into),
            openable: record.openable,
            seq: record.seq,
        }
    }
}

/// One bounded page of a change-feed window's records.
#[derive(uniffi::Record)]
pub struct ChangeFeedPage {
    pub records: Vec<ChangeRecord>,
    /// Pass back to read the next page; nil on the last.
    pub next_cursor: Option<String>,
}

impl From<core::ChangeFeedPage> for ChangeFeedPage {
    fn from(page: core::ChangeFeedPage) -> Self {
        Self {
            records: page.records.into_iter().map(Into::into).collect(),
            next_cursor: page.next_cursor,
        }
    }
}

/// Plan 43 PR 20 (#1267, design §4.5; owner decision Q2): at most one
/// watcher sentence per this many milliseconds per vault. A Watcher run
/// whose sentence would fall inside the window posts nothing, and its
/// counts are not carried. Core's one number, so both hosts' speech
/// policies agree.
#[uniffi::export]
pub fn watcher_sentence_spacing_ms() -> u64 {
    core::WATCHER_SENTENCE_SPACING_MS
}

/// Plan 43 PR 22a (#940; design §4.3): whether core's vault watch re-arms
/// after a legitimate rename of the vault folder. It is off until #1513 (the
/// owner's decision on #1518): a renamed vault folder ends the watch, as PR
/// 20 decided, and Refresh and the foreground rescan remain. This is core's
/// one switch, so the hosts' re-arm witnesses follow it.
#[uniffi::export]
pub fn vault_watch_rearm_enabled() -> bool {
    core::WATCH_REARM_ENABLED
}

// =====================================================================
// Templates FFI surface (Milestone H)
// =====================================================================

use std::collections::HashMap;

/// Row in the template picker — what `list_templates` returns.
#[derive(Debug, Clone, uniffi::Record)]
pub struct TemplateSummary {
    /// Vault-relative path, e.g. `"Templates/Daily.md"`.
    pub path: String,
    /// File stem, e.g. `"Daily"`.
    pub name: String,
    /// Picker subtitle: frontmatter `description:`, else first non-blank
    /// non-frontmatter line, trimmed and truncated to 120 chars. `nil`
    /// when neither source produced any text.
    pub description: Option<String>,
}

impl From<core::TemplateSummary> for TemplateSummary {
    fn from(t: core::TemplateSummary) -> Self {
        Self {
            path: t.path,
            name: t.name,
            description: t.description,
        }
    }
}

/// A single prompt extracted from a template by
/// `extract_template_metadata`. The picker labels its text field with
/// `label` and uses `key` to stuff the user's response back into
/// `TemplateContext::prompt_values`.
#[derive(Debug, Clone, uniffi::Record)]
pub struct TemplatePrompt {
    pub key: String,
    pub label: String,
}

impl From<core::TemplatePrompt> for TemplatePrompt {
    fn from(p: core::TemplatePrompt) -> Self {
        Self {
            key: p.key,
            label: p.label,
        }
    }
}

/// Everything the UI needs to know up front about a template, before
/// it starts rendering. V1.H ships with `prompts` only; the struct
/// shape leaves room for additive fields without breaking foreign
/// callers.
#[derive(Debug, Clone, uniffi::Record)]
pub struct TemplateMetadata {
    pub prompts: Vec<TemplatePrompt>,
}

impl From<core::TemplateMetadata> for TemplateMetadata {
    fn from(m: core::TemplateMetadata) -> Self {
        Self {
            prompts: m.prompts.into_iter().map(TemplatePrompt::from).collect(),
        }
    }
}

/// Variable values supplied to `render_template`. Construct one per
/// render call. `prompt_values` is keyed by [`TemplatePrompt::key`],
/// not the raw label — the same dedup logic
/// `extract_template_metadata` ran is what produced those keys.
#[derive(Debug, Clone, uniffi::Record)]
pub struct TemplateContext {
    /// Reference time (Unix epoch millis) used for `{{date}}` /
    /// `{{time}}` and their `:FMT` variants. Always interpreted as UTC.
    pub now_ms: i64,
    /// Substituted for `{{title}}` — the new note's title.
    pub title: String,
    /// Substituted for `{{vault}}` — the vault root's basename.
    pub vault_name: String,
    /// Prompt responses keyed by [`TemplatePrompt::key`]. A missing key
    /// leaves the corresponding `{{prompt:Label}}` marker literal.
    pub prompt_values: HashMap<String, String>,
}

impl From<TemplateContext> for core::TemplateContext {
    fn from(c: TemplateContext) -> Self {
        Self {
            now_ms: c.now_ms,
            title: c.title,
            vault_name: c.vault_name,
            prompt_values: c.prompt_values,
        }
    }
}

/// Result of rendering a template.
#[derive(Debug, Clone, uniffi::Record)]
pub struct RenderedTemplate {
    /// Rendered template body, with allowlisted variables substituted
    /// and `{{cursor}}` markers stripped (their byte position is
    /// captured in `cursor_byte_offset`).
    pub body: String,
    /// Byte offset inside `body` where the editor should park the
    /// cursor. `nil` when the template carried no `{{cursor}}` marker.
    /// Indexed in bytes so the host can scan with byte-precise APIs;
    /// the offset always falls on a UTF-8 char boundary.
    pub cursor_byte_offset: Option<u64>,
}

impl From<core::RenderedTemplate> for RenderedTemplate {
    fn from(r: core::RenderedTemplate) -> Self {
        Self {
            body: r.body,
            cursor_byte_offset: r.cursor_byte_offset.map(|n| n as u64),
        }
    }
}

/// Extract prompt metadata from a template source.
///
/// The Mac UI's create-from-template flow is: read the template source
/// (via [`VaultSession::read_text`]), call this to learn which
/// `{{prompt:Label}}` markers to ask the user about, collect the
/// responses, then call [`VaultSession::render_template`] with a
/// [`TemplateContext`] carrying those responses keyed by
/// [`TemplatePrompt::key`].
///
/// Exposed as `extractTemplateMetadata(source:)` in Swift.
#[uniffi::export]
pub fn extract_template_metadata(source: String) -> TemplateMetadata {
    core::extract_template_metadata(&source).into()
}

// --- Milestone K content pipelines (#217 / #218 / #219) ---------------

// Math pipeline mirror.

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum MathDisplayStyle {
    Inline,
    Block,
}

impl From<core::math::MathDisplayStyle> for MathDisplayStyle {
    fn from(v: core::math::MathDisplayStyle) -> Self {
        match v {
            core::math::MathDisplayStyle::Inline => MathDisplayStyle::Inline,
            core::math::MathDisplayStyle::Block => MathDisplayStyle::Block,
        }
    }
}

/// The two speech styles MathCAT actually implements (#1056). The
/// `MathSpeak` variant this enum carried before was never shipped
/// upstream and silently produced ClearSpeak; hosts migrate a stored
/// `mathSpeak` tag to `ClearSpeak` — what those users were hearing.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum MathSpeechStyle {
    ClearSpeak,
    SimpleSpeak,
}

impl From<MathSpeechStyle> for core::math::MathSpeechStyle {
    fn from(v: MathSpeechStyle) -> Self {
        match v {
            MathSpeechStyle::ClearSpeak => core::math::MathSpeechStyle::ClearSpeak,
            MathSpeechStyle::SimpleSpeak => core::math::MathSpeechStyle::SimpleSpeak,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum MathVerbosity {
    Terse,
    Medium,
    Verbose,
}

impl From<MathVerbosity> for core::math::MathVerbosity {
    fn from(v: MathVerbosity) -> Self {
        match v {
            MathVerbosity::Terse => core::math::MathVerbosity::Terse,
            MathVerbosity::Medium => core::math::MathVerbosity::Medium,
            MathVerbosity::Verbose => core::math::MathVerbosity::Verbose,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum BrailleCode {
    Nemeth,
    Ueb,
}

impl From<BrailleCode> for core::math::BrailleCode {
    fn from(v: BrailleCode) -> Self {
        match v {
            BrailleCode::Nemeth => core::math::BrailleCode::Nemeth,
            BrailleCode::Ueb => core::math::BrailleCode::Ueb,
        }
    }
}

/// FFI mirror of `slate_core::math::MathPrefs`. Settings panel
/// (#224) drives this; `VaultSession::set_math_prefs` consumes it.
/// Audit #259.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct MathPrefs {
    pub speech_style: MathSpeechStyle,
    pub verbosity: MathVerbosity,
    pub braille_code: BrailleCode,
}

impl From<MathPrefs> for core::math::MathPrefs {
    fn from(p: MathPrefs) -> Self {
        core::math::MathPrefs {
            speech_style: p.speech_style.into(),
            verbosity: p.verbosity.into(),
            braille_code: p.braille_code.into(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct MathBlock {
    pub source: String,
    pub display_style: MathDisplayStyle,
    pub mathml: String,
    pub speech: String,
    pub braille: Vec<u8>,
    pub line: u32,
    pub byte_offset: u32,
}

impl From<core::math::MathBlock> for MathBlock {
    fn from(b: core::math::MathBlock) -> Self {
        Self {
            source: b.source,
            display_style: b.display_style.into(),
            mathml: b.mathml,
            speech: b.speech,
            braille: b.braille,
            line: b.line,
            byte_offset: b.byte_offset,
        }
    }
}

// Code pipeline mirror.

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum TokenKind {
    Keyword,
    String,
    Number,
    Comment,
    Identifier,
    Type,
    Function,
    Operator,
    Punctuation,
    Other { label: String },
}

impl From<core::code::TokenKind> for TokenKind {
    fn from(k: core::code::TokenKind) -> Self {
        match k {
            core::code::TokenKind::Keyword => TokenKind::Keyword,
            core::code::TokenKind::String => TokenKind::String,
            core::code::TokenKind::Number => TokenKind::Number,
            core::code::TokenKind::Comment => TokenKind::Comment,
            core::code::TokenKind::Identifier => TokenKind::Identifier,
            core::code::TokenKind::Type => TokenKind::Type,
            core::code::TokenKind::Function => TokenKind::Function,
            core::code::TokenKind::Operator => TokenKind::Operator,
            core::code::TokenKind::Punctuation => TokenKind::Punctuation,
            core::code::TokenKind::Other(s) => TokenKind::Other { label: s },
        }
    }
}

/// WB-21b: the reverse, so a host can hand core back the tokens it read.
impl From<TokenKind> for core::code::TokenKind {
    fn from(k: TokenKind) -> Self {
        match k {
            TokenKind::Keyword => core::code::TokenKind::Keyword,
            TokenKind::String => core::code::TokenKind::String,
            TokenKind::Number => core::code::TokenKind::Number,
            TokenKind::Comment => core::code::TokenKind::Comment,
            TokenKind::Identifier => core::code::TokenKind::Identifier,
            TokenKind::Type => core::code::TokenKind::Type,
            TokenKind::Function => core::code::TokenKind::Function,
            TokenKind::Operator => core::code::TokenKind::Operator,
            TokenKind::Punctuation => core::code::TokenKind::Punctuation,
            TokenKind::Other { label } => core::code::TokenKind::Other(label),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SyntaxToken {
    pub start_byte: u32,
    pub end_byte: u32,
    pub kind: TokenKind,
}

impl From<core::code::SyntaxToken> for SyntaxToken {
    fn from(t: core::code::SyntaxToken) -> Self {
        Self {
            start_byte: t.start_byte,
            end_byte: t.end_byte,
            kind: t.kind.into(),
        }
    }
}

impl From<SyntaxToken> for core::code::SyntaxToken {
    fn from(t: SyntaxToken) -> Self {
        Self {
            start_byte: t.start_byte,
            end_byte: t.end_byte,
            kind: t.kind.into(),
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum SemanticKind {
    Function,
    Type,
    Variable,
}

impl From<core::code::SemanticKind> for SemanticKind {
    fn from(k: core::code::SemanticKind) -> Self {
        match k {
            core::code::SemanticKind::Function => SemanticKind::Function,
            core::code::SemanticKind::Type => SemanticKind::Type,
            core::code::SemanticKind::Variable => SemanticKind::Variable,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SemanticSpan {
    pub start_byte: u32,
    pub end_byte: u32,
    pub kind: SemanticKind,
    pub name: String,
}

impl From<core::code::SemanticSpan> for SemanticSpan {
    fn from(s: core::code::SemanticSpan) -> Self {
        Self {
            start_byte: s.start_byte,
            end_byte: s.end_byte,
            kind: s.kind.into(),
            name: s.name,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct CodeBlock {
    pub source: String,
    pub language: Option<String>,
    pub tokens: Vec<SyntaxToken>,
    pub semantic_spans: Vec<SemanticSpan>,
    pub line: u32,
    pub byte_offset: u32,
}

impl From<core::code::CodeBlock> for CodeBlock {
    fn from(b: core::code::CodeBlock) -> Self {
        Self {
            source: b.source,
            language: b.language,
            tokens: b.tokens.into_iter().map(Into::into).collect(),
            semantic_spans: b.semantic_spans.into_iter().map(Into::into).collect(),
            line: b.line,
            byte_offset: b.byte_offset,
        }
    }
}

// Editor syntax-span mirror (#377).

/// Classifies one editor highlight span. Payload variants carry the
/// heading level / inner code token; the rest are unit variants.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum EditorSpanKind {
    Heading { level: u8 },
    Emphasis,
    Strong,
    Strikethrough,
    InlineCode,
    CodeFence,
    Link,
    Image,
    BlockQuote,
    Wikilink,
    Embed,
    Tag,
    Citation,
    Comment,
    Frontmatter,
    Code { token: TokenKind },
}

impl From<core::editor_spans::EditorSpanKind> for EditorSpanKind {
    fn from(k: core::editor_spans::EditorSpanKind) -> Self {
        use core::editor_spans::EditorSpanKind as K;
        match k {
            K::Heading(level) => EditorSpanKind::Heading { level },
            K::Emphasis => EditorSpanKind::Emphasis,
            K::Strong => EditorSpanKind::Strong,
            K::Strikethrough => EditorSpanKind::Strikethrough,
            K::InlineCode => EditorSpanKind::InlineCode,
            K::CodeFence => EditorSpanKind::CodeFence,
            K::Link => EditorSpanKind::Link,
            K::Image => EditorSpanKind::Image,
            K::BlockQuote => EditorSpanKind::BlockQuote,
            K::Wikilink => EditorSpanKind::Wikilink,
            K::Embed => EditorSpanKind::Embed,
            K::Tag => EditorSpanKind::Tag,
            K::Citation => EditorSpanKind::Citation,
            K::Comment => EditorSpanKind::Comment,
            K::Frontmatter => EditorSpanKind::Frontmatter,
            K::Code(token) => EditorSpanKind::Code {
                token: token.into(),
            },
        }
    }
}

/// One editor highlight span over the note's UTF-8 byte offsets.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct EditorSpan {
    pub start_byte: u32,
    pub end_byte: u32,
    pub kind: EditorSpanKind,
}

impl From<core::editor_spans::EditorSpan> for EditorSpan {
    fn from(s: core::editor_spans::EditorSpan) -> Self {
        Self {
            start_byte: s.start_byte,
            end_byte: s.end_byte,
            kind: s.kind.into(),
        }
    }
}

/// Compute the canonical editor highlight spans for a Markdown source
/// (#377, `05` §1.1/§1.2). Pure — no vault/session needed; the editor
/// calls this off the main thread (debounced) and stamps the spans as
/// temporary attributes. Offsets are UTF-8 byte offsets into `text`;
/// `Code` tokens may nest inside their `CodeFence` span. A ranged /
/// incremental variant is tracked as #379.
#[uniffi::export]
pub fn editor_highlight_spans(text: String) -> Vec<EditorSpan> {
    core::editor_spans::highlight_spans(&text)
        .into_iter()
        .map(Into::into)
        .collect()
}

/// Highlight spans recomputed for a window around an edit (#379, `05`
/// §1.1/§1.2). `spans` authoritatively cover **all** of
/// `[applied_start, applied_end)` in whole-document UTF-8 byte offsets —
/// the caller must remove its temporary attributes over that range before
/// re-adding these. When the window can't be parsed equivalently in
/// isolation (frontmatter / a straddled fence or `%%` comment / a `---`
/// at the window head), the core falls back to a whole-document parse and
/// signals it by returning `applied_start == 0 && applied_end ==
/// text.len()` with the full span set, so the consumer's apply path stays
/// uniform. `dirty_*` are UTF-8 byte offsets into the **post-edit** `text`
/// and are clamped + char-boundary-snapped by the core.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct RangedHighlight {
    pub applied_start: u32,
    pub applied_end: u32,
    pub spans: Vec<EditorSpan>,
}

#[uniffi::export]
pub fn editor_highlight_spans_in_range(
    text: String,
    dirty_start: u32,
    dirty_end: u32,
) -> RangedHighlight {
    let ranged = core::editor_spans::highlight_spans_in_range(
        &text,
        dirty_start as usize..dirty_end as usize,
    );
    RangedHighlight {
        applied_start: ranged.applied_range.start as u32,
        applied_end: ranged.applied_range.end as u32,
        spans: ranged.spans.into_iter().map(Into::into).collect(),
    }
}

/// Canonical content hash for an editor-owned text snapshot.
///
/// Hosts compare this with [`DocumentBuffer::content_hash`] on the automatic
/// idle/highlight cadence and before every save. Keeping both sides behind the
/// same Rust implementation prevents a platform host from re-implementing the
/// BLAKE3/lowercase-hex contract.
#[uniffi::export]
pub fn editor_text_content_hash(text: String) -> String {
    core::content_hash(text.as_bytes())
}

/// Stateful editor document buffer (#404). Holds the note's text as a rope
/// across edits so the macOS editor feeds **edit deltas** (not the whole
/// string) per keystroke and gets O(log n) UTF-16 ↔ byte conversions + a
/// windowed highlight without re-marshalling the document. Wraps
/// [`core::doc_buffer::DocBufferState`] in a `Mutex`: uniffi does **not**
/// serialize `&self` Object calls, so the lock is what makes a concurrent
/// `apply_edit` (main thread) and `highlight_in_range` (background Task) safe.
/// `highlight_in_range` clones the rope (O(1) — `ropey` shares chunks via
/// `Arc`) under a short lock, then parses the snapshot lock-free, preserving
/// the editor's immutable-snapshot semantics.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct EditorInteractionRange {
    pub start_byte: u32,
    pub end_byte: u32,
}
#[derive(uniffi::Object)]
pub struct DocumentBuffer {
    inner: std::sync::Mutex<core::doc_buffer::DocBufferState>,
    _census: census_live::Marker,
}

#[uniffi::export]
impl DocumentBuffer {
    /// Build from the full document text (initial load / note switch).
    #[uniffi::constructor]
    pub fn new(text: String) -> Arc<Self> {
        Arc::new(Self {
            inner: std::sync::Mutex::new(core::doc_buffer::DocBufferState::new(&text)),
            _census: census_live::Marker::count(&census_live::BUFFERS),
        })
    }

    /// Apply one UTF-16 edit delta (AppKit `editedRange` + `changeInLength`):
    /// replace `old_len_utf16` units at `start_utf16` with `new_text`.
    pub fn apply_edit(&self, start_utf16: u32, old_len_utf16: u32, new_text: String) {
        self.inner.lock().unwrap().apply_edit(
            start_utf16 as usize,
            old_len_utf16 as usize,
            &new_text,
        );
    }

    /// Replace the whole document (reload / programmatic `string =` swap) —
    /// keeps the buffer in lockstep when the host can't express a single delta.
    pub fn reset(&self, text: String) {
        self.inner.lock().unwrap().reset(&text);
    }

    /// Document length in UTF-16 code units — the host's cheap drift guard: a
    /// mismatch with the text view's length means a delta was missed, so the
    /// host re-`reset`s and falls back to a whole-document highlight.
    pub fn len_utf16(&self) -> u32 {
        self.inner.lock().unwrap().len_utf16() as u32
    }

    /// Materialise a consistent full-text snapshot.
    ///
    /// This is an integrity/diagnostic surface, not a per-keystroke path.
    /// Hosts normally compare hashes and request the text only when they need
    /// an exact snapshot after a suspected mismatch.
    pub fn text(&self) -> String {
        self.inner.lock().unwrap().text()
    }

    /// Canonical BLAKE3 hash of the current rope bytes.
    ///
    /// The core hashes rope chunks directly, so this does not first allocate a
    /// contiguous document copy. The result is lowercase 64-character hex and
    /// matches [`editor_text_content_hash`] for identical text.
    pub fn content_hash(&self) -> String {
        self.inner.lock().unwrap().content_hash()
    }

    /// Convert a whole-document UTF-8 byte offset to a UTF-16 offset on the
    /// live rope (O(log n)) — the host maps an `applied_range` back to UTF-16.
    pub fn byte_to_utf16(&self, byte: u32) -> u32 {
        self.inner.lock().unwrap().byte_to_utf16(byte as usize) as u32
    }

    /// Convert a UTF-16 offset to a whole-document UTF-8 byte offset on the
    /// live rope (O(log n)), without copying the document into a String.
    pub fn utf16_to_byte(&self, utf16: u32) -> u32 {
        self.inner.lock().unwrap().utf16_to_byte(utf16 as usize) as u32
    }
    /// Whole-document display-math ranges for discrete editor interactions.
    /// The O(1) rope snapshot happens under the mutex; materialization and
    /// parsing happen after releasing it so edits never wait on a full parse.
    pub fn editor_interaction_math_ranges(&self) -> Vec<EditorInteractionRange> {
        let snapshot = self.inner.lock().unwrap().interaction_math_snapshot();
        snapshot
            .display_math_ranges()
            .into_iter()
            .map(|range| EditorInteractionRange {
                start_byte: range.start as u32,
                end_byte: range.end as u32,
            })
            .collect()
    }

    /// Windowed highlight around a dirty range (UTF-16 in). Snapshots the rope
    /// under a short lock, then parses lock-free. Returns whole-document UTF-8
    /// byte offsets in the same [`RangedHighlight`] shape as the stateless
    /// `editor_highlight_spans_in_range`, with the same fallback contract
    /// (`applied_start == 0 && applied_end == len` ⇒ whole-document parse).
    pub fn highlight_in_range(
        &self,
        dirty_start_utf16: u32,
        dirty_end_utf16: u32,
    ) -> RangedHighlight {
        let snapshot = self.inner.lock().unwrap().clone();
        let ranged =
            snapshot.highlight_in_range(dirty_start_utf16 as usize, dirty_end_utf16 as usize);
        RangedHighlight {
            applied_start: ranged.applied_range.start as u32,
            applied_end: ranged.applied_range.end as u32,
            spans: ranged.spans.into_iter().map(Into::into).collect(),
        }
    }
}

// Editor text-buffer conversions (#378, `05` §7.1).
//
// Stateless wrappers over the canonical rope `TextBuffer`. They build a
// rope from `text`, convert, and return the UTF-16 / line integer the
// host needs — replacing the Mac app's hand-rolled O(n) `String` walks
// (`scrollToLine`, `placeCursorAtByteOffset`, `oneBasedLineForUTF16Offset`)
// with one O(log n) definition shared with the rest of the backend.
// These run at human-action cadence (jump-to-line, cursor placement),
// not per keystroke, so rebuilding the rope per call is well under a
// frame even at the large-file ceiling. A stateful `DocumentBuffer`
// holding the rope across edits is the later step (#378 PR 2; it also
// subsumes the per-keystroke conversion path).

/// UTF-16 code-unit offset into `text` → 1-based line number. Past-the-
/// end offsets clamp to the last line. Backs the Cmd+E line cue.
#[uniffi::export]
pub fn text_utf16_to_line(text: String, utf16_offset: u32) -> u32 {
    core::TextBuffer::from_str(&text).utf16_to_line(utf16_offset as usize) as u32
}

/// 1-based line number → UTF-16 code-unit offset of that line's first
/// character (the `NSRange.location` a "jump to line" scroll needs). A
/// line past the end parks at the buffer end; a line `< 1` clamps to
/// line 1. Backs `scrollToLine`.
#[uniffi::export]
pub fn text_line_to_utf16(text: String, one_based_line: u32) -> u32 {
    let buffer = core::TextBuffer::from_str(&text);
    buffer.byte_to_utf16(buffer.line_to_byte(one_based_line as usize)) as u32
}

/// UTF-8 byte offset into `text` → UTF-16 code-unit offset (the
/// `NSRange.location` for parking the caret at e.g. a template's
/// `{{cursor}}`). Past-the-end clamps to the buffer length. Backs
/// `placeCursorAtByteOffset`.
#[uniffi::export]
pub fn text_byte_to_utf16(text: String, byte_offset: u32) -> u32 {
    core::TextBuffer::from_str(&text).byte_to_utf16(byte_offset as usize) as u32
}

/// UTF-16 code-unit offset into `text` → UTF-8 byte offset (the inverse
/// of [`text_byte_to_utf16`]). The ranged highlighter (#379 PR 2) needs
/// it to turn NSTextView's UTF-16 edited range into the byte `dirty`
/// range `editor_highlight_spans_in_range` expects. Past-the-end clamps
/// to the buffer length; an offset that lands on the trailing half of a
/// surrogate pair snaps to the character boundary (see
/// `TextBuffer::utf16_to_byte`).
#[uniffi::export]
pub fn text_utf16_to_byte(text: String, utf16_offset: u32) -> u32 {
    core::TextBuffer::from_str(&text).utf16_to_byte(utf16_offset as usize) as u32
}

// Diagram pipeline mirror.

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum DiagramDialect {
    Mermaid,
}

impl From<core::diagram::DiagramDialect> for DiagramDialect {
    fn from(d: core::diagram::DiagramDialect) -> Self {
        match d {
            core::diagram::DiagramDialect::Mermaid => DiagramDialect::Mermaid,
        }
    }
}

/// Markdown link/image spans for a source slice — the CommonMark
/// structure `editor_highlight_spans` intentionally omits (the editor
/// never colours links; see `highlight_spans`' doc). The reading-mode
/// inline mapper (U3-1, #465) uses these to keep Slate-token splicing
/// out of markdown-link syntax it doesn't own: `[t](#intro)`'s
/// destination also classifies as a tag, and splicing inside the link
/// would corrupt the destination the native markdown parse is about to
/// consume. Same authority as everywhere else — `pulldown-cmark`'s
/// event stream via `editor_spans::markdown_spans`; wikilinks are NOT
/// in this set (the highlight classifier already carries those).
#[uniffi::export]
pub fn markdown_link_spans(text: String) -> Vec<EditorSpan> {
    core::editor_spans::markdown_spans(&text)
        .into_iter()
        .filter(|s| {
            matches!(
                s.kind,
                core::editor_spans::EditorSpanKind::Link
                    | core::editor_spans::EditorSpanKind::Image
            )
        })
        .map(Into::into)
        .collect()
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum DiagramRenderStatus {
    Ok,
    UnsupportedDialect { reason: String },
    RenderFailed { message: String },
}

impl From<core::diagram::DiagramRenderStatus> for DiagramRenderStatus {
    fn from(s: core::diagram::DiagramRenderStatus) -> Self {
        match s {
            core::diagram::DiagramRenderStatus::Ok => DiagramRenderStatus::Ok,
            core::diagram::DiagramRenderStatus::UnsupportedDialect { reason } => {
                DiagramRenderStatus::UnsupportedDialect { reason }
            }
            core::diagram::DiagramRenderStatus::RenderFailed { message } => {
                DiagramRenderStatus::RenderFailed { message }
            }
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct DiagramBlock {
    pub source: String,
    pub dialect: DiagramDialect,
    pub svg: Option<Vec<u8>>,
    pub png_fallback: Option<Vec<u8>>,
    pub structured_description: String,
    pub render_status: DiagramRenderStatus,
    pub line: u32,
    pub byte_offset: u32,
}

impl From<core::diagram::DiagramBlock> for DiagramBlock {
    fn from(b: core::diagram::DiagramBlock) -> Self {
        Self {
            source: b.source,
            dialect: b.dialect.into(),
            svg: b.svg,
            png_fallback: b.png_fallback,
            structured_description: b.structured_description,
            render_status: b.render_status.into(),
            line: b.line,
            byte_offset: b.byte_offset,
        }
    }
}

// --- Reading-view block segmentation mirror (U3-1, #465) --------------

/// FFI mirror of [`core::reading::ReadingBlockKind`]. Payload variants
/// flatten to named fields per the uniffi enum-mirror convention (same
/// shape as `EditorSpanKind` / `DiagramRenderStatus`). `task` is the
/// list-item status char as a `String` — uniffi has no `char` type, and
/// a 1-char string is what Swift wants for the checkbox glyph anyway;
/// `None` (not a task) maps to an absent optional.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum ReadingBlockKind {
    Heading {
        level: u8,
    },
    Paragraph,
    ListItem {
        depth: u8,
        ordered: bool,
        task: Option<String>,
    },
    BlockQuote {
        depth: u8,
    },
    /// Plan 47 CB-26 (#1775): a callout's title line. A host takes every
    /// following block whose `byte_start` is below `end` as its body.
    Callout {
        kind: CalloutKind,
        type_name: String,
        title_is_default: bool,
        fold: CalloutFold,
        depth: u8,
        level: u8,
        end: u64,
    },
    CodeFence {
        language: String,
        interior: String,
    },
    MathBlock,
    Diagram {
        dialect: String,
        interior: String,
    },
    Table,
    ThematicBreak,
    Html,
}

/// FFI mirror of [`core::callout::CalloutKind`] (plan 47 CB-26): Obsidian's
/// kinds with their aliases folded in, for host styling; speech uses the
/// type as written.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CalloutKind {
    Note,
    Abstract,
    Info,
    Todo,
    Tip,
    Success,
    Question,
    Warning,
    Failure,
    Danger,
    Bug,
    Example,
    Quote,
    Custom,
}

impl From<core::callout::CalloutKind> for CalloutKind {
    fn from(kind: core::callout::CalloutKind) -> Self {
        use core::callout::CalloutKind as K;
        match kind {
            K::Note => Self::Note,
            K::Abstract => Self::Abstract,
            K::Info => Self::Info,
            K::Todo => Self::Todo,
            K::Tip => Self::Tip,
            K::Success => Self::Success,
            K::Question => Self::Question,
            K::Warning => Self::Warning,
            K::Failure => Self::Failure,
            K::Danger => Self::Danger,
            K::Bug => Self::Bug,
            K::Example => Self::Example,
            K::Quote => Self::Quote,
            K::Custom => Self::Custom,
        }
    }
}

/// FFI mirror of [`core::callout::CalloutFold`] (plan 47 CB-26): `None` does
/// not fold, `Expanded` is `+`, `Collapsed` is `-`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CalloutFold {
    None,
    Expanded,
    Collapsed,
}

impl From<core::callout::CalloutFold> for CalloutFold {
    fn from(fold: core::callout::CalloutFold) -> Self {
        use core::callout::CalloutFold as F;
        match fold {
            F::None => Self::None,
            F::Expanded => Self::Expanded,
            F::Collapsed => Self::Collapsed,
        }
    }
}

/// FFI mirror of [`core::callout::CalloutLinePart`] (plan 47 CB-26): one
/// part of a callout's title line, in the order a reader meets it.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CalloutLinePart {
    VisibleType { text: String },
    Hidden { text: String },
    Spacer,
    Space,
    Title,
    Arrow,
}

impl From<core::callout::CalloutLinePart> for CalloutLinePart {
    fn from(part: core::callout::CalloutLinePart) -> Self {
        use core::callout::CalloutLinePart as P;
        match part {
            P::VisibleType { text } => Self::VisibleType { text },
            P::Hidden { text } => Self::Hidden { text },
            P::Spacer => Self::Spacer,
            P::Space => Self::Space,
            P::Title => Self::Title,
            P::Arrow => Self::Arrow,
        }
    }
}

/// FFI mirror of [`core::callout::CalloutWords`] (plan 47 CB-26): every word
/// a host says about one callout.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct CalloutWords {
    pub line: Vec<CalloutLinePart>,
    pub role: String,
    pub landing: String,
    pub peer_name: String,
    pub peer_type: String,
}

impl From<core::callout::CalloutWords> for CalloutWords {
    fn from(words: core::callout::CalloutWords) -> Self {
        Self {
            line: words.line.into_iter().map(Into::into).collect(),
            role: words.role,
            landing: words.landing,
            peer_name: words.peer_name,
            peer_type: words.peer_type,
        }
    }
}

/// Plan 47 CB-26 (#1775): the words for one callout, composed in core so no
/// host composes a fragment. `title_plain` is the title segment's content;
/// `level` is the block's level; `folded` is `None` for a callout that does
/// not fold, else whether it is folded now.
#[uniffi::export]
pub fn callout_words(
    type_name: String,
    title_plain: String,
    title_is_default: bool,
    level: u8,
    folded: Option<bool>,
) -> CalloutWords {
    core::callout::callout_words(&type_name, &title_plain, title_is_default, level, folded).into()
}

impl From<core::reading::ReadingBlockKind> for ReadingBlockKind {
    fn from(k: core::reading::ReadingBlockKind) -> Self {
        use core::reading::ReadingBlockKind as K;
        match k {
            K::Heading { level } => ReadingBlockKind::Heading { level },
            K::Paragraph => ReadingBlockKind::Paragraph,
            K::ListItem {
                depth,
                ordered,
                task,
            } => ReadingBlockKind::ListItem {
                depth,
                ordered,
                task: task.map(|c| c.to_string()),
            },
            K::BlockQuote { depth } => ReadingBlockKind::BlockQuote { depth },
            K::Callout {
                kind,
                type_name,
                title_is_default,
                fold,
                depth,
                level,
                end,
            } => ReadingBlockKind::Callout {
                kind: kind.into(),
                type_name,
                title_is_default,
                fold: fold.into(),
                depth,
                level,
                end,
            },
            K::CodeFence { language, interior } => {
                ReadingBlockKind::CodeFence { language, interior }
            }
            K::MathBlock => ReadingBlockKind::MathBlock,
            K::Diagram { dialect, interior } => ReadingBlockKind::Diagram { dialect, interior },
            K::Table => ReadingBlockKind::Table,
            K::ThematicBreak => ReadingBlockKind::ThematicBreak,
            K::Html => ReadingBlockKind::Html,
        }
    }
}

/// One ordered reading block. `byte_start`/`byte_end` index the **whole
/// source** (frontmatter offset included); `source` is that slice without the
/// comments in it (#2351), so show `source`, never the slice.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct ReadingBlock {
    pub kind: ReadingBlockKind,
    pub byte_start: u64,
    pub byte_end: u64,
    pub source: String,
}

impl From<core::reading::ReadingBlock> for ReadingBlock {
    fn from(b: core::reading::ReadingBlock) -> Self {
        Self {
            kind: b.kind.into(),
            byte_start: b.byte_start,
            byte_end: b.byte_end,
            source: b.source,
        }
    }
}

/// Segment `source` into ordered reading blocks — pure, no IO (U3-2
/// live-buffer entry point). Reading mode renders the editor's in-memory
/// body directly, so unsaved edits are visible without a disk round-trip.
#[uniffi::export]
pub fn reading_blocks_source(source: String) -> Vec<ReadingBlock> {
    core::reading::reading_blocks_source(&source)
        .into_iter()
        .map(Into::into)
        .collect()
}

/// The canonical code-block AT preamble (Milestone K contract, W3-4):
/// `"Code block, {language}, {N} line|lines."` — composition lives in
/// core so both hosts speak identical strings (the #967 doctrine).
/// Pass the language as authored (empty means none) and the block's
/// authoritative source.
#[uniffi::export]
pub fn code_block_preamble(language: Option<String>, source: String) -> String {
    core::code::code_block_preamble(language.as_deref(), &source)
}

/// WB-21b (decision WD13): how much of a code block its accessible name
/// speaks after the preamble — the setting's three modes.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CodePreambleVerbosity {
    PreambleOnly,
    FirstLine,
    AllTokens,
}

impl From<CodePreambleVerbosity> for core::code::CodePreambleVerbosity {
    fn from(v: CodePreambleVerbosity) -> Self {
        match v {
            CodePreambleVerbosity::PreambleOnly => core::code::CodePreambleVerbosity::PreambleOnly,
            CodePreambleVerbosity::FirstLine => core::code::CodePreambleVerbosity::FirstLine,
            CodePreambleVerbosity::AllTokens => core::code::CodePreambleVerbosity::AllTokens,
        }
    }
}

/// The code-block preamble at the reader's verbosity — a sibling of
/// [`code_block_preamble`], whose signature is unchanged so mac keeps
/// compiling and speaking what it speaks. Pass the block's authoritative
/// source and its `SyntaxToken` stream (empty when the host has none, e.g.
/// an unsaved edit inside the fence); core renders the first line or the
/// whole source over the tokens, never the semantic spans.
#[uniffi::export]
pub fn code_block_preamble_with_verbosity(
    language: Option<String>,
    source: String,
    tokens: Vec<SyntaxToken>,
    verbosity: CodePreambleVerbosity,
) -> String {
    let tokens: Vec<core::code::SyntaxToken> = tokens.into_iter().map(Into::into).collect();
    core::code::code_block_preamble_with_verbosity(
        language.as_deref(),
        &source,
        &tokens,
        verbosity.into(),
    )
}

/// The sentence a block shows when a time budget stopped its diagram's
/// render or its image's decode (#1580, #1581, #1635): `what` selects one of
/// core's forms, which `core::diagram::render_time_exceeded_message` lists,
/// and `seconds` is the budget it names. Composed in core so both hosts show
/// identical text.
#[uniffi::export]
pub fn render_time_exceeded_message(what: String, seconds: u64) -> String {
    core::diagram::render_time_exceeded_message(&what, seconds)
}

/// FFI mirror of [`core::reading::ReadingTableCells`] (#510). `rows` is a
/// list of rows, each a list of cell strings — uniffi carries `Vec<Vec<String>>`
/// directly, so no row wrapper record is needed. Every row equals `header.len()`
/// (Rust normalizes ragged rows), so the Swift grid indexes cells safely.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct ReadingTableCells {
    pub header: Vec<String>,
    pub rows: Vec<Vec<String>>,
}

impl From<core::reading::ReadingTableCells> for ReadingTableCells {
    fn from(c: core::reading::ReadingTableCells) -> Self {
        Self {
            header: c.header,
            rows: c.rows,
        }
    }
}

/// Segment a GFM table's `source` slice into header + body cells — pure, no
/// IO (#510). Input is exactly what [`ReadingBlock::source`] carries for a
/// `Table` block; `None` when the slice is not a table (the Swift side falls
/// back to the raw-source block). Cells are the flattened inline text.
#[uniffi::export]
pub fn reading_table_cells(source: String) -> Option<ReadingTableCells> {
    core::reading::reading_table_cells(&source).map(Into::into)
}

// ---------------------------------------------------------------------
// Reading inline segments (#967 · specs/w3_inline_runs_spec.md)
// ---------------------------------------------------------------------

/// One inline character style on a run. Sorted + deduped by core.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ReadingInlineStyle {
    Emphasis,
    Strong,
    Strikethrough,
    InlineCode,
}

impl From<core::reading::ReadingInlineStyle> for ReadingInlineStyle {
    fn from(s: core::reading::ReadingInlineStyle) -> Self {
        use core::reading::ReadingInlineStyle as S;
        match s {
            S::Emphasis => ReadingInlineStyle::Emphasis,
            S::Strong => ReadingInlineStyle::Strong,
            S::Strikethrough => ReadingInlineStyle::Strikethrough,
            S::InlineCode => ReadingInlineStyle::InlineCode,
        }
    }
}

/// Which authoring grammar produced a wiki-routed target — decides the
/// anchor-cut rules [`reading_match_link`] applies.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ReadingWikiGrammar {
    Wikilink,
    MarkdownDestination,
}

impl From<core::reading::ReadingWikiGrammar> for ReadingWikiGrammar {
    fn from(g: core::reading::ReadingWikiGrammar) -> Self {
        match g {
            core::reading::ReadingWikiGrammar::Wikilink => ReadingWikiGrammar::Wikilink,
            core::reading::ReadingWikiGrammar::MarkdownDestination => {
                ReadingWikiGrammar::MarkdownDestination
            }
        }
    }
}

impl From<ReadingWikiGrammar> for core::reading::ReadingWikiGrammar {
    fn from(g: ReadingWikiGrammar) -> Self {
        match g {
            ReadingWikiGrammar::Wikilink => core::reading::ReadingWikiGrammar::Wikilink,
            ReadingWikiGrammar::MarkdownDestination => {
                core::reading::ReadingWikiGrammar::MarkdownDestination
            }
        }
    }
}

/// What one run IS — the affordance the host wires to it.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum ReadingInlineRunKind {
    /// Plain prose — also the label of a never-activatable destination
    /// (`file:`/`javascript:`/unknown schemes, `//host`, `#anchor`),
    /// which must render with no affordance rather than dead-click.
    Text,
    ExternalLink {
        url: String,
    },
    Wikilink {
        target: String,
        base_target: String,
        anchor: Option<LinkAnchor>,
        grammar: ReadingWikiGrammar,
        resolved: bool,
    },
    Embed {
        key: String,
    },
    Tag {
        name: String,
    },
    Citation {
        raw: String,
        speech: String,
    },
}

impl From<core::reading::ReadingInlineRunKind> for ReadingInlineRunKind {
    fn from(k: core::reading::ReadingInlineRunKind) -> Self {
        use core::reading::ReadingInlineRunKind as K;
        match k {
            K::Text => ReadingInlineRunKind::Text,
            K::ExternalLink { url } => ReadingInlineRunKind::ExternalLink { url },
            K::Wikilink {
                target,
                base_target,
                anchor,
                grammar,
                resolved,
            } => ReadingInlineRunKind::Wikilink {
                target,
                base_target,
                anchor: anchor.map(link_anchor_ffi),
                grammar: grammar.into(),
                resolved,
            },
            K::Embed { key } => ReadingInlineRunKind::Embed { key },
            K::Tag { name } => ReadingInlineRunKind::Tag { name },
            K::Citation { raw, speech } => ReadingInlineRunKind::Citation { raw, speech },
        }
    }
}

/// The `(kind, text)` pair shape the rest of the FFI already carries for
/// anchors (`OutgoingLink::target_anchor`), so hosts read one type.
fn link_anchor_ffi(anchor: core::links::LinkAnchor) -> LinkAnchor {
    match anchor {
        core::links::LinkAnchor::Heading(text) => LinkAnchor {
            kind: "heading".to_string(),
            text,
        },
        core::links::LinkAnchor::Block(text) => LinkAnchor {
            kind: "block".to_string(),
            text,
        },
    }
}

/// One flat, non-overlapping run over a segment's `content`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct ReadingInlineRun {
    pub start: u32,
    pub end: u32,
    pub styles: Vec<ReadingInlineStyle>,
    pub kind: ReadingInlineRunKind,
    /// Per-range accessible text the host stamps with its own AX-text
    /// mechanism: citation speech, or "Unresolved link". `None` means
    /// the run's own text is its accessible text.
    pub ax_text: Option<String>,
}

impl From<core::reading::ReadingInlineRun> for ReadingInlineRun {
    fn from(r: core::reading::ReadingInlineRun) -> Self {
        Self {
            start: r.start,
            end: r.end,
            styles: r.styles.into_iter().map(Into::into).collect(),
            kind: r.kind.into(),
            ax_text: r.ax_text,
        }
    }
}

/// The rendered inline content of one block. `runs` partition `content`
/// exactly — concat(run slices) == content, no gaps, no overlaps.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct ReadingInlineSegment {
    pub content: String,
    pub runs: Vec<ReadingInlineRun>,
    pub task_completed: Option<bool>,
}

impl From<core::reading::ReadingInlineSegment> for ReadingInlineSegment {
    fn from(s: core::reading::ReadingInlineSegment) -> Self {
        Self {
            content: s.content,
            runs: s.runs.into_iter().map(Into::into).collect(),
            task_completed: s.task_completed,
        }
    }
}

/// Per-block inline result, 1:1 and same-order with `reading_blocks_source`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct ReadingBlockInlines {
    /// Empty for kinds with no inline content (code, math, diagram,
    /// table, HTML, thematic break); exactly one segment otherwise.
    pub segments: Vec<ReadingInlineSegment>,
    /// `Some(cache-key)` when the block IS one wikilink embed and
    /// therefore expands in place as a card.
    pub block_embed_key: Option<String>,
    /// The authored list marker (`-`, `3.`, `12)`) for `ListItem`
    /// blocks, verbatim — hosts render the real ordinal rather than
    /// re-deriving (and mis-renumbering) it.
    pub list_marker: Option<String>,
}

impl From<core::reading::ReadingBlockInlines> for ReadingBlockInlines {
    fn from(b: core::reading::ReadingBlockInlines) -> Self {
        Self {
            segments: b.segments.into_iter().map(Into::into).collect(),
            block_embed_key: b.block_embed_key,
            list_marker: b.list_marker,
        }
    }
}

impl From<LinkAnchor> for (String, String) {
    fn from(a: LinkAnchor) -> Self {
        (a.kind, a.text)
    }
}

impl From<OutgoingLink> for core::links_db::OutgoingLink {
    fn from(l: OutgoingLink) -> Self {
        Self {
            target_path: l.target_path,
            target_raw: l.target_raw,
            target_anchor: l.target_anchor.map(Into::into),
            kind: l.kind,
            is_embed: l.is_embed,
            is_external: l.is_external,
            is_unresolved: l.is_unresolved,
            snippet: l.snippet,
            ordinal: l.ordinal,
            span_start: l.span_start,
            span_end: l.span_end,
            display_text: l.display_text,
        }
    }
}

impl From<RenderedCitation> for core::RenderedCitation {
    fn from(c: RenderedCitation) -> Self {
        Self {
            raw: c.raw,
            visual_text: c.visual_text,
            speech_text: c.speech_text,
            bib_entry: c.bib_entry.map(Into::into),
            style_id: c.style_id,
        }
    }
}

/// Render every block's inline content canonically — pure, no IO.
///
/// 1:1 and same-order with [`reading_blocks_source`], so a host zips the
/// two. `citations` is the owning note's rendered citations (join key:
/// `RenderedCitation::raw`); `records` is its outgoing-link records, the
/// resolution input. An EMPTY `records` classifies every link run
/// unresolved — the honest value while a host's link query still belongs
/// to the previous note.
///
/// Hosts map runs to their native attributed-text primitive (mac
/// `AttributedString` runs; Windows WPF `Run`/`Hyperlink` inlines) and
/// stamp attributes. No host re-derives wikilink/embed/tag/citation
/// semantics — that is exactly the drift pocket this API retires
/// (program decisions 4/5).
#[uniffi::export]
pub fn reading_inline_segments_source(
    source: String,
    citations: Vec<RenderedCitation>,
    records: Vec<OutgoingLink>,
) -> Vec<ReadingBlockInlines> {
    let citations: Vec<core::RenderedCitation> = citations.into_iter().map(Into::into).collect();
    let records: Vec<core::links_db::OutgoingLink> = records.into_iter().map(Into::into).collect();
    core::reading::reading_inline_segments_source(&source, &citations, &records)
        .into_iter()
        .map(Into::into)
        .collect()
}

/// `Some(cache-key)` iff `slice` IS a single wikilink embed — the
/// slice-level detector for callers that already know the block is a
/// Paragraph and only need detection, without paying for a whole
/// document's inline segments. Scope pinned as shipped (#511): wikilink
/// embeds only; Markdown images never block-expand.
#[uniffi::export]
pub fn reading_block_embed_key(slice: String) -> Option<String> {
    core::reading::reading_block_embed_key(&slice)
}

/// The embed cache-key composition — `target_raw` plus the anchor marker
/// (`^` for a block ref, `#` for a heading) plus the anchor text.
///
/// One home for the key hosts' embed-resolution dictionaries are keyed
/// on, so a key composed from a link RECORD and a key composed from
/// authored source text are byte-identical for the same embed.
#[uniffi::export]
pub fn reading_embed_key(target_raw: String, anchor: Option<LinkAnchor>) -> String {
    let anchor = anchor.map(|a| match a.kind.as_str() {
        "block" => core::links::LinkAnchor::Block(a.text),
        _ => core::links::LinkAnchor::Heading(a.text),
    });
    core::reading::reading_embed_key(&target_raw, anchor.as_ref())
}

/// Index of the outgoing-link record one activation matches, or `None`.
///
/// The router's activation path and the render-time `resolved`
/// classifier share this one implementation, so a run can never style as
/// resolved and then announce "unresolved" on activation (#849).
#[uniffi::export]
pub fn reading_match_link(
    target: String,
    grammar: ReadingWikiGrammar,
    embed: bool,
    records: Vec<OutgoingLink>,
) -> Option<u32> {
    let records: Vec<core::links_db::OutgoingLink> = records.into_iter().map(Into::into).collect();
    core::reading::reading_match_link(&target, grammar.into(), embed, &records)
}

// =====================================================================
// Milestone L citations + bibliography (#278) — FFI mirror
// =====================================================================

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum BibFormat {
    BibTeX,
    BibLaTeX,
    CslJson,
}

impl From<BibFormat> for core::BibFormat {
    fn from(f: BibFormat) -> Self {
        match f {
            BibFormat::BibTeX => core::BibFormat::BibTeX,
            BibFormat::BibLaTeX => core::BibFormat::BibLaTeX,
            BibFormat::CslJson => core::BibFormat::CslJson,
        }
    }
}

impl From<core::BibFormat> for BibFormat {
    fn from(f: core::BibFormat) -> Self {
        match f {
            core::BibFormat::BibTeX => BibFormat::BibTeX,
            core::BibFormat::BibLaTeX => BibFormat::BibLaTeX,
            core::BibFormat::CslJson => BibFormat::CslJson,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BibliographySource {
    pub path: String,
    pub format: BibFormat,
    pub watch: bool,
}

impl From<BibliographySource> for core::BibliographySource {
    fn from(s: BibliographySource) -> Self {
        Self {
            path: s.path,
            format: s.format.into(),
            watch: s.watch,
        }
    }
}

impl From<core::BibliographySource> for BibliographySource {
    fn from(s: core::BibliographySource) -> Self {
        Self {
            path: s.path,
            format: s.format.into(),
            watch: s.watch,
        }
    }
}

/// Effective citation preferences for the open vault, merged across
/// both config surfaces (#411): `.slate/prefs.json` where it speaks,
/// the vault-root `slate.json` otherwise. Exposed so the app can
/// seed its bibliography state from the vault-shipped config at
/// open time without re-implementing the precedence rules.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct CitationsPrefs {
    pub sources: Vec<BibliographySource>,
    pub default_style: Option<String>,
    pub additional_styles: Vec<String>,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct Author {
    pub family: String,
    pub given: Option<String>,
}

impl From<core::Author> for Author {
    fn from(a: core::Author) -> Self {
        Self {
            family: a.family,
            given: a.given,
        }
    }
}

impl From<Author> for core::Author {
    fn from(a: Author) -> Self {
        Self {
            family: a.family,
            given: a.given,
        }
    }
}

/// A bibliography entry as the HOSTS see it.
///
/// Deliberately NOT a mirror of `core::BibEntry`: it omits
/// `raw_csl_json`, the serialised CSL-JSON blob core keeps so
/// `render_citation` can hand a complete item to the CSL engine.
/// Rendering happens entirely inside core, so no host has ever read
/// that field — verified across both apps, where the only mention was
/// one Swift test fixture and two comments saying not to parse it.
///
/// It is not free to carry. `get_bibliography_entries` returns EVERY
/// entry, the Windows leaf retains the whole set to run its host-side
/// search predicate (W4-5 D-4), and core's own guidance is "&lt;10k
/// entries typically" — so the blob was tens of MB of string decoding
/// and retention per vault open, entirely for a field nothing could
/// use. The §W-A parity artifacts already excluded it (W4-5 D-10), so
/// no golden moves.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BibEntry {
    pub key: String,
    pub item_type: String,
    pub title: String,
    pub authors: Vec<Author>,
    pub year: Option<i32>,
    pub journal: Option<String>,
    pub doi: Option<String>,
    pub url: Option<String>,
    pub publisher: Option<String>,
    pub abstract_text: Option<String>,
}

impl From<core::BibEntry> for BibEntry {
    fn from(e: core::BibEntry) -> Self {
        Self {
            key: e.key,
            item_type: e.item_type,
            title: e.title,
            authors: e.authors.into_iter().map(Into::into).collect(),
            year: e.year,
            journal: e.journal,
            doi: e.doi,
            url: e.url,
            publisher: e.publisher,
            abstract_text: e.abstract_text,
        }
    }
}

impl From<BibEntry> for core::BibEntry {
    fn from(e: BibEntry) -> Self {
        Self {
            key: e.key,
            item_type: e.item_type,
            title: e.title,
            authors: e.authors.into_iter().map(Into::into).collect(),
            year: e.year,
            journal: e.journal,
            doi: e.doi,
            url: e.url,
            publisher: e.publisher,
            abstract_text: e.abstract_text,
            // EMPTY, and that is correct rather than lossy. This
            // direction exists only for `reading_inline_segments_source`,
            // where a host hands back citations core ALREADY rendered so
            // their runs can be segmented. Nothing on that path consults
            // the CSL blob — rendering is `render.rs`, which reads it
            // from core's own BibIndex, never from a host-supplied entry
            // — and a host could not supply it in any case, because it
            // no longer crosses the boundary.
            raw_csl_json: String::new(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BibLoadWarning {
    pub source_path: String,
    pub message: String,
}

impl From<core::BibLoadWarning> for BibLoadWarning {
    fn from(w: core::BibLoadWarning) -> Self {
        Self {
            source_path: w.source_path,
            message: w.message,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CitationMode {
    Bracketed,
    InText,
    SuppressAuthor,
}

impl From<core::CitationMode> for CitationMode {
    fn from(m: core::CitationMode) -> Self {
        match m {
            core::CitationMode::Bracketed => CitationMode::Bracketed,
            core::CitationMode::InText => CitationMode::InText,
            core::CitationMode::SuppressAuthor => CitationMode::SuppressAuthor,
        }
    }
}

impl From<CitationMode> for core::CitationMode {
    fn from(m: CitationMode) -> Self {
        match m {
            CitationMode::Bracketed => core::CitationMode::Bracketed,
            CitationMode::InText => core::CitationMode::InText,
            CitationMode::SuppressAuthor => core::CitationMode::SuppressAuthor,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct Locator {
    pub label: String,
    /// The locator value (core's `locator` field). Named `value` here because
    /// generators that PascalCase record fields (C#) may not emit a member
    /// named identically to its enclosing type (`Locator.Locator`, CS0542).
    pub value: String,
}

impl From<core::Locator> for Locator {
    fn from(l: core::Locator) -> Self {
        Self {
            label: l.label,
            value: l.locator,
        }
    }
}

impl From<Locator> for core::Locator {
    fn from(l: Locator) -> Self {
        Self {
            label: l.label,
            locator: l.value,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct CitedItem {
    pub key: String,
    pub locator: Option<Locator>,
    pub prefix: Option<String>,
    pub suffix: Option<String>,
    pub mode: CitationMode,
}

impl From<core::CitedItem> for CitedItem {
    fn from(i: core::CitedItem) -> Self {
        Self {
            key: i.key,
            locator: i.locator.map(Into::into),
            prefix: i.prefix,
            suffix: i.suffix,
            mode: i.mode.into(),
        }
    }
}

impl From<CitedItem> for core::CitedItem {
    fn from(i: CitedItem) -> Self {
        Self {
            key: i.key,
            locator: i.locator.map(Into::into),
            prefix: i.prefix,
            suffix: i.suffix,
            mode: i.mode.into(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct CitationReference {
    pub raw: String,
    pub citations: Vec<CitedItem>,
    pub byte_offset: u32,
    pub line: u32,
}

impl From<core::CitationReference> for CitationReference {
    fn from(r: core::CitationReference) -> Self {
        Self {
            raw: r.raw,
            citations: r.citations.into_iter().map(Into::into).collect(),
            byte_offset: r.byte_offset,
            line: r.line,
        }
    }
}

impl From<CitationReference> for core::CitationReference {
    fn from(r: CitationReference) -> Self {
        Self {
            raw: r.raw,
            citations: r.citations.into_iter().map(Into::into).collect(),
            byte_offset: r.byte_offset,
            line: r.line,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct RenderedCitation {
    pub raw: String,
    pub visual_text: String,
    pub speech_text: String,
    pub bib_entry: Option<BibEntry>,
    pub style_id: String,
}

impl From<core::RenderedCitation> for RenderedCitation {
    fn from(r: core::RenderedCitation) -> Self {
        Self {
            raw: r.raw,
            visual_text: r.visual_text,
            speech_text: r.speech_text,
            bib_entry: r.bib_entry.map(Into::into),
            style_id: r.style_id,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct CslStyleInfo {
    pub id: String,
    pub path: String,
    pub title: String,
}

impl From<core::CslStyleInfo> for CslStyleInfo {
    fn from(s: core::CslStyleInfo) -> Self {
        Self {
            id: s.id,
            path: s.path,
            title: s.title,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct UnresolvedCitation {
    pub path: String,
    pub key: String,
}

// =====================================================================
// Command palette registry FFI surface (Milestone Q, issue #312)
// =====================================================================

/// Maximum byte length for `ActionFailed.message` returned by a
/// foreign action. Foreign callers — Swift menu items in #314, and
/// V1.x plugin commands — supply this message; without a cap a
/// hostile or buggy implementation could return megabytes that flow
/// into `os_log`, the SwiftUI `Text` views that render error
/// alerts, and VoiceOver. 1 KiB is generous for a real error
/// message and orders of magnitude smaller than any plausible abuse
/// payload. Truncation lands at a UTF-8 boundary with a "(truncated)"
/// suffix so the result is still a valid Rust `String`.
const MAX_ACTION_ERROR_MSG_LEN: usize = 1024;

/// Top-level grouping for commands shown in the palette. Mirrors
/// `slate_core::CommandSection` 1:1. The declaration order is not the
/// palette's order: `palette_sections` places the sections (the declared
/// palette order for an empty query, best match first for a typed one).
/// New section requires a deliberate edit on both sides.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CommandSection {
    File,
    Navigation,
    View,
    Vault,
    Editor,
    Tasks,
    Settings,
    Plugins,
    /// Canvas commands (Milestone T, #369).
    Canvas,
    /// Bases commands (Milestone N, #702).
    Bases,
    /// Graph commands (Milestone P, P1-3 #556).
    Graph,
    /// File-sidebar actions (Milestone FL, FL-04).
    Sidebar,
}

impl From<core::CommandSection> for CommandSection {
    fn from(s: core::CommandSection) -> Self {
        match s {
            core::CommandSection::File => Self::File,
            core::CommandSection::Navigation => Self::Navigation,
            core::CommandSection::View => Self::View,
            core::CommandSection::Vault => Self::Vault,
            core::CommandSection::Editor => Self::Editor,
            core::CommandSection::Tasks => Self::Tasks,
            core::CommandSection::Settings => Self::Settings,
            core::CommandSection::Plugins => Self::Plugins,
            core::CommandSection::Canvas => Self::Canvas,
            core::CommandSection::Bases => Self::Bases,
            core::CommandSection::Graph => Self::Graph,
            core::CommandSection::Sidebar => Self::Sidebar,
        }
    }
}

impl From<CommandSection> for core::CommandSection {
    fn from(s: CommandSection) -> Self {
        match s {
            CommandSection::File => Self::File,
            CommandSection::Navigation => Self::Navigation,
            CommandSection::View => Self::View,
            CommandSection::Vault => Self::Vault,
            CommandSection::Editor => Self::Editor,
            CommandSection::Tasks => Self::Tasks,
            CommandSection::Settings => Self::Settings,
            CommandSection::Plugins => Self::Plugins,
            CommandSection::Canvas => Self::Canvas,
            CommandSection::Bases => Self::Bases,
            CommandSection::Graph => Self::Graph,
            CommandSection::Sidebar => Self::Sidebar,
        }
    }
}

/// Metadata for a registered command. Mirrors `slate_core::Command`.
/// The action implementation lives behind a callback interface
/// ([`CommandAction`]) so the foreign side (Swift / Kotlin / etc.)
/// can supply the actual handler at register time.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct Command {
    pub id: String,
    pub label: String,
    pub accessibility_hint: Option<String>,
    pub hotkey_hint: Option<String>,
    pub section: CommandSection,
}

impl From<core::Command> for Command {
    fn from(c: core::Command) -> Self {
        Self {
            id: c.id,
            label: c.label,
            accessibility_hint: c.accessibility_hint,
            hotkey_hint: c.hotkey_hint,
            section: c.section.into(),
        }
    }
}

impl From<Command> for core::Command {
    fn from(c: Command) -> Self {
        Self {
            id: c.id,
            label: c.label,
            accessibility_hint: c.accessibility_hint,
            hotkey_hint: c.hotkey_hint,
            section: c.section.into(),
        }
    }
}

/// FFI-exposed command registry errors. Mirrors
/// `slate_core::CommandError`; struct-variant shape matches the rest
/// of this crate's error surface so generated Swift enums stay
/// readable.
#[derive(Debug, thiserror::Error, uniffi::Error, PartialEq, Eq)]
pub enum CommandError {
    #[error("unknown command id: {id}")]
    UnknownId { id: String },
    /// Action returned an error. The `message` is **foreign-
    /// controlled** — supplied by a Swift menu handler or a V1.x
    /// plugin command — and is truncated by `ForeignActionAdapter::
    /// invoke` to `MAX_ACTION_ERROR_MSG_LEN` bytes. Renderers must
    /// treat it as plain text (not Markdown / `AttributedString`)
    /// to avoid injection from a hostile plugin.
    #[error("command action failed: {message}")]
    ActionFailed { message: String },
}

impl From<core::CommandError> for CommandError {
    fn from(e: core::CommandError) -> Self {
        match e {
            core::CommandError::UnknownId(id) => Self::UnknownId { id },
            core::CommandError::ActionFailed(message) => Self::ActionFailed { message },
        }
    }
}

/// Foreign-implemented action for a registered command.
///
/// First **fallible** callback interface in `slate-uniffi` — the
/// non-fallible `ScanProgressListener` (line ~1262 above) is the
/// existing precedent; this trait adds `Result`-typed error
/// propagation through [`CommandError`].
///
/// ## Untrusted boundary
///
/// Foreign callers — Swift menu wiring in #314, Kotlin equivalent
/// later, and V1.x plugin commands — supply both the action and the
/// `CommandError::ActionFailed { message }` returned by it. The
/// message is **untrusted**: [`ForeignActionAdapter::invoke`]
/// truncates it to `MAX_ACTION_ERROR_MSG_LEN` bytes so a hostile or
/// buggy implementation can't flood logs or `Text` views. Renderers
/// must treat the message as plain text (not Markdown /
/// `AttributedString`).
///
/// ## Sendable contract
///
/// The Rust trait is `Send + Sync`. Foreign implementations MUST
/// satisfy the same contract: on Swift, mark the implementing type
/// `Sendable` (or `@unchecked Sendable` with a lock guarding any
/// mutable state — see `ScanProgressAdapter` for the project
/// precedent). The compiler-side check on the Swift side is faith-
/// based; getting it wrong shows up as data races inside the
/// callback, not as a build error.
#[uniffi::export(with_foreign)]
pub trait CommandAction: Send + Sync {
    fn invoke(&self) -> Result<(), CommandError>;
}

/// Bridges a foreign `Arc<dyn CommandAction>` (uniffi) into a
/// `slate_core::CommandAction` so the pure-Rust registry can hold
/// foreign actions uniformly with native ones.
///
/// Truncates `ActionFailed::message` at the trust boundary; see
/// [`MAX_ACTION_ERROR_MSG_LEN`] for the rationale.
struct ForeignActionAdapter {
    foreign: Arc<dyn CommandAction>,
}

impl core::CommandAction for ForeignActionAdapter {
    fn invoke(&self) -> Result<(), core::CommandError> {
        self.foreign.invoke().map_err(|e| match e {
            CommandError::UnknownId { id } => core::CommandError::UnknownId(id),
            CommandError::ActionFailed { message } => {
                core::CommandError::ActionFailed(truncate_action_message(message))
            }
        })
    }
}

/// Truncate a foreign-supplied `ActionFailed.message` at a UTF-8
/// boundary so the result is a valid Rust `String`. Appends a
/// human-readable "(truncated)" marker when truncation occurs so
/// downstream renderers / log readers can tell the difference
/// between a deliberately terse message and a clipped one.
fn truncate_action_message(mut message: String) -> String {
    if message.len() <= MAX_ACTION_ERROR_MSG_LEN {
        return message;
    }
    let mut end = MAX_ACTION_ERROR_MSG_LEN;
    while end > 0 && !message.is_char_boundary(end) {
        end -= 1;
    }
    message.truncate(end);
    message.push_str("… (truncated)");
    message
}

// =====================================================================
// Hot exit (plan 44 WB-29a, #1525)
// =====================================================================

/// A vault's hot-exit store key: opaque text core makes; the host passes
/// it back unread.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitVaultKey {
    pub text: String,
}

impl From<HotExitVaultKey> for core::hot_exit::HotExitVaultKey {
    fn from(key: HotExitVaultKey) -> Self {
        Self { text: key.text }
    }
}

/// What `VaultSession.hot_exit_key` answers.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum HotExitKeyResult {
    Key {
        key: HotExitVaultKey,
    },
    /// No hot exit for this vault; `reason` completes core's
    /// `UnsavedNotesNotKept` sentence.
    Unavailable {
        reason: String,
    },
}

/// A tab's ownership of its entry (WB-29a §2).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitClaim {
    pub entry_id: String,
    pub incarnation: String,
    pub epoch: u64,
    /// Every incarnation this claim displaced (WB-29 §7).
    pub adopted: Vec<String>,
}

impl From<HotExitClaim> for core::hot_exit::HotExitClaim {
    fn from(claim: HotExitClaim) -> Self {
        Self {
            entry_id: claim.entry_id,
            incarnation: claim.incarnation,
            epoch: claim.epoch,
            adopted: claim.adopted,
        }
    }
}

impl From<core::hot_exit::HotExitClaim> for HotExitClaim {
    fn from(claim: core::hot_exit::HotExitClaim) -> Self {
        Self {
            entry_id: claim.entry_id,
            incarnation: claim.incarnation,
            epoch: claim.epoch,
            adopted: claim.adopted,
        }
    }
}

/// Why a claim or write was not applied (WB-29a §2).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum HotExitSupersession {
    Epoch { current: u64 },
    Claim,
    Newer { stored_generation: u64 },
}

impl From<core::hot_exit::HotExitSupersession> for HotExitSupersession {
    fn from(by: core::hot_exit::HotExitSupersession) -> Self {
        use core::hot_exit::HotExitSupersession as S;
        match by {
            S::Epoch { current } => Self::Epoch { current },
            S::Claim => Self::Claim,
            S::Newer { stored_generation } => Self::Newer { stored_generation },
        }
    }
}

/// A cap the store will not exceed (WB-29a §1).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum HotExitRefusal {
    EntryTooLarge,
    VaultFull,
    TooManyVaults,
}

impl From<core::hot_exit::HotExitRefusal> for HotExitRefusal {
    fn from(refusal: core::hot_exit::HotExitRefusal) -> Self {
        use core::hot_exit::HotExitRefusal as R;
        match refusal {
            R::EntryTooLarge => Self::EntryTooLarge,
            R::VaultFull => Self::VaultFull,
            R::TooManyVaults => Self::TooManyVaults,
        }
    }
}

impl From<HotExitRefusal> for core::hot_exit::HotExitRefusal {
    fn from(refusal: HotExitRefusal) -> Self {
        match refusal {
            HotExitRefusal::EntryTooLarge => Self::EntryTooLarge,
            HotExitRefusal::VaultFull => Self::VaultFull,
            HotExitRefusal::TooManyVaults => Self::TooManyVaults,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum HotExitClaimOutcome {
    Claimed { claim: HotExitClaim },
    Superseded { by: HotExitSupersession },
    Refused { refusal: HotExitRefusal },
}

impl From<core::hot_exit::HotExitClaimOutcome> for HotExitClaimOutcome {
    fn from(outcome: core::hot_exit::HotExitClaimOutcome) -> Self {
        use core::hot_exit::HotExitClaimOutcome as O;
        match outcome {
            O::Claimed(claim) => Self::Claimed {
                claim: claim.into(),
            },
            O::Superseded(by) => Self::Superseded { by: by.into() },
            O::Refused(refusal) => Self::Refused {
                refusal: refusal.into(),
            },
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum HotExitWriteOutcome {
    Durable { generation: u64 },
    Superseded { by: HotExitSupersession },
    Refused { refusal: HotExitRefusal },
}

impl From<core::hot_exit::HotExitWriteOutcome> for HotExitWriteOutcome {
    fn from(outcome: core::hot_exit::HotExitWriteOutcome) -> Self {
        use core::hot_exit::HotExitWriteOutcome as O;
        match outcome {
            O::Durable { generation } => Self::Durable { generation },
            O::Superseded(by) => Self::Superseded { by: by.into() },
            O::Refused(refusal) => Self::Refused {
                refusal: refusal.into(),
            },
        }
    }
}

/// What a write carries besides its claim.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitEntryWrite {
    pub path: String,
    pub text: String,
    pub baseline_hash: Option<String>,
    pub baseline_file_id: Option<String>,
}

/// A kept entry, as `read_buffers` returns it.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitEntry {
    pub entry_id: String,
    pub incarnation: String,
    pub generation: u64,
    pub path: String,
    pub text: String,
    pub baseline_hash: Option<String>,
    pub baseline_file_id: Option<String>,
    pub written_at: String,
}

impl From<core::hot_exit::HotExitEntry> for HotExitEntry {
    fn from(entry: core::hot_exit::HotExitEntry) -> Self {
        Self {
            entry_id: entry.entry_id,
            incarnation: entry.incarnation,
            generation: entry.generation,
            path: entry.path,
            text: entry.text,
            baseline_hash: entry.baseline_hash,
            baseline_file_id: entry.baseline_file_id,
            written_at: entry.written_at,
        }
    }
}

impl From<HotExitEntry> for core::hot_exit::HotExitEntry {
    fn from(entry: HotExitEntry) -> Self {
        Self {
            schema: 1,
            entry_id: entry.entry_id,
            incarnation: entry.incarnation,
            generation: entry.generation,
            path: entry.path,
            text: entry.text,
            baseline_hash: entry.baseline_hash,
            baseline_file_id: entry.baseline_file_id,
            written_at: entry.written_at,
        }
    }
}

/// A claim current at a snapshot's epoch, with or without a payload
/// (WB-29 §7).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitCurrentClaim {
    pub entry_id: String,
    pub incarnation: String,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitSnapshot {
    pub epoch: u64,
    pub entries: Vec<HotExitEntry>,
    pub claims: Vec<HotExitCurrentClaim>,
}

/// How one kept entry comes back (WB-29a §3).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum HotExitRestore {
    Restore { path: String },
    RestoreStale { path: String },
    ExistsNow { path: String },
    Gone { path: String },
    Recovered { path: String },
}

impl From<core::hot_exit::HotExitRestore> for HotExitRestore {
    fn from(restore: core::hot_exit::HotExitRestore) -> Self {
        use core::hot_exit::HotExitRestore as R;
        match restore {
            R::Restore { path } => Self::Restore { path },
            R::RestoreStale { path } => Self::RestoreStale { path },
            R::ExistsNow { path } => Self::ExistsNow { path },
            R::Gone { path } => Self::Gone { path },
            R::Recovered { path } => Self::Recovered { path },
        }
    }
}

impl From<core::hot_exit::HotExitCurrentClaim> for HotExitCurrentClaim {
    fn from(claim: core::hot_exit::HotExitCurrentClaim) -> Self {
        Self {
            entry_id: claim.entry_id,
            incarnation: claim.incarnation,
        }
    }
}

impl From<HotExitSnapshot> for core::hot_exit::HotExitSnapshot {
    fn from(snapshot: HotExitSnapshot) -> Self {
        Self {
            epoch: snapshot.epoch,
            entries: snapshot.entries.into_iter().map(Into::into).collect(),
            claims: snapshot
                .claims
                .into_iter()
                .map(|claim| core::hot_exit::HotExitCurrentClaim {
                    entry_id: claim.entry_id,
                    incarnation: claim.incarnation,
                })
                .collect(),
        }
    }
}

/// Plan 43 PR 29 §7: one tab a restore installs a kept buffer into.
/// `entry_id` is the layout tab's id for `layout` and `displaced`, and
/// the entry's id for `new_tabs`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitPlannedTab {
    pub entry_id: String,
    pub entry: HotExitEntry,
    pub decision: HotExitRestore,
    pub path: String,
    pub text: String,
    /// The snapshot's current claim on `entry_id`: what the tab's first
    /// claim expects.
    pub observed_claim: Option<String>,
}

impl From<core::hot_exit::HotExitPlannedTab> for HotExitPlannedTab {
    fn from(tab: core::hot_exit::HotExitPlannedTab) -> Self {
        Self {
            entry_id: tab.entry_id,
            entry: tab.entry.into(),
            decision: tab.decision.into(),
            path: tab.path,
            text: tab.text,
            observed_claim: tab.observed_claim,
        }
    }
}

/// A peer's entry another peer's recovered note already carries: retired
/// once the workspace is built.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitRedundantEntry {
    pub entry_id: String,
    pub incarnations: Vec<String>,
}

/// Plan 43 PR 29 §7: how a snapshot's entries come back into a
/// workspace. Mirrors `slate_core::hot_exit::HotExitRestorePlan`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitRestorePlan {
    pub layout: Vec<HotExitPlannedTab>,
    /// Layout tabs a recovered peer displaced: give each a fresh id.
    pub displaced: Vec<HotExitPlannedTab>,
    /// Entries no layout tab holds, in `written_at` order.
    pub new_tabs: Vec<HotExitPlannedTab>,
    pub orphan_claims: Vec<HotExitCurrentClaim>,
    pub redundant: Vec<HotExitRedundantEntry>,
}

impl From<core::hot_exit::HotExitRestorePlan> for HotExitRestorePlan {
    fn from(plan: core::hot_exit::HotExitRestorePlan) -> Self {
        let tabs = |tabs: Vec<core::hot_exit::HotExitPlannedTab>| {
            tabs.into_iter().map(Into::into).collect()
        };
        Self {
            layout: tabs(plan.layout),
            displaced: tabs(plan.displaced),
            new_tabs: tabs(plan.new_tabs),
            orphan_claims: plan.orphan_claims.into_iter().map(Into::into).collect(),
            redundant: plan
                .redundant
                .into_iter()
                .map(|entry| HotExitRedundantEntry {
                    entry_id: entry.entry_id,
                    incarnations: entry.incarnations,
                })
                .collect(),
        }
    }
}

/// A hot-exit store failure; `reason` completes core's
/// `UnsavedNotesNotKept` sentence.
#[derive(Debug, thiserror::Error, uniffi::Error)]
pub enum HotExitError {
    #[error("hot-exit store I/O failed: {detail}")]
    Io { detail: String, reason: String },
    #[error("hot-exit entry id is not a tab id")]
    InvalidEntryId { reason: String },
    #[error("hot-exit incarnation is not 32 lower-case hex digits")]
    InvalidIncarnation { reason: String },
    #[error("hot-exit records for this vault are damaged")]
    Damaged { reason: String },
    #[error("another process holds this vault's hot-exit store")]
    HeldElsewhere { reason: String },
}

impl From<core::hot_exit::HotExitError> for HotExitError {
    fn from(error: core::hot_exit::HotExitError) -> Self {
        let reason = error.reason().to_string();
        match error {
            core::hot_exit::HotExitError::Io { detail } => Self::Io { detail, reason },
            core::hot_exit::HotExitError::InvalidEntryId => Self::InvalidEntryId { reason },
            core::hot_exit::HotExitError::InvalidIncarnation => Self::InvalidIncarnation { reason },
            core::hot_exit::HotExitError::Damaged => Self::Damaged { reason },
            core::hot_exit::HotExitError::HeldElsewhere => Self::HeldElsewhere { reason },
        }
    }
}

/// Plan 44 WB-29a: the process-lifetime hot-exit store over the host's
/// device-local root. Its calls take a vault key and a claim, never a
/// `VaultSession` (§8); the object is safe to call from any thread.
#[derive(uniffi::Object)]
pub struct HotExitStore {
    inner: core::hot_exit::HotExitStore,
    _census: census_live::Marker,
}

#[uniffi::export]
impl HotExitStore {
    /// Opens (creating) the store under `<device_root>/hot-exit/v1/`.
    #[uniffi::constructor]
    pub fn open(device_root: String) -> Result<Arc<Self>, HotExitError> {
        Ok(Arc::new(Self {
            inner: core::hot_exit::HotExitStore::open(std::path::Path::new(&device_root))?,
            _census: census_live::Marker::count(&census_live::HOT_EXIT_STORES),
        }))
    }

    pub fn current_epoch(&self, key: HotExitVaultKey) -> Result<u64, HotExitError> {
        Ok(self.inner.current_epoch(&key.into())?)
    }

    /// Claims `entry_id` as `incarnation` (from
    /// `new_hot_exit_incarnation`), replacing only the current claim
    /// `expected` names (nil: the entry has none). Retrying the same call
    /// after an error is safe (WB-29 §7).
    pub fn claim_entry(
        &self,
        key: HotExitVaultKey,
        epoch: u64,
        entry_id: String,
        expected: Option<String>,
        incarnation: String,
    ) -> Result<HotExitClaimOutcome, HotExitError> {
        Ok(self
            .inner
            .claim_entry(
                &key.into(),
                epoch,
                &entry_id,
                expected.as_deref(),
                &incarnation,
            )?
            .into())
    }

    /// Removes `entry_id`'s claim and payload where their incarnation is
    /// listed; needs no claim, checks no epoch (WB-29 §7).
    pub fn retire_entry(
        &self,
        key: HotExitVaultKey,
        entry_id: String,
        incarnations: Vec<String>,
    ) -> Result<(), HotExitError> {
        Ok(self
            .inner
            .retire_entry(&key.into(), &entry_id, &incarnations)?)
    }

    /// This host's exclusive hold on the vault's store across processes
    /// (WB-29 §7); another holder is `HeldElsewhere`.
    pub fn hold_vault(&self, key: HotExitVaultKey) -> Result<Arc<HotExitVaultHold>, HotExitError> {
        Ok(Arc::new(HotExitVaultHold {
            inner: std::sync::Mutex::new(Some(self.inner.hold_vault(&key.into())?)),
            _census: census_live::Marker::count(&census_live::HOT_EXIT_HOLDS),
        }))
    }

    pub fn write_buffer(
        &self,
        key: HotExitVaultKey,
        claim: HotExitClaim,
        generation: u64,
        entry: HotExitEntryWrite,
    ) -> Result<HotExitWriteOutcome, HotExitError> {
        let entry = core::hot_exit::HotExitEntryWrite {
            path: entry.path,
            text: entry.text,
            baseline_hash: entry.baseline_hash,
            baseline_file_id: entry.baseline_file_id,
        };
        Ok(self
            .inner
            .write_buffer(&key.into(), &claim.into(), generation, &entry)?
            .into())
    }

    pub fn release_entry(
        &self,
        key: HotExitVaultKey,
        claim: HotExitClaim,
    ) -> Result<(), HotExitError> {
        Ok(self.inner.release_entry(&key.into(), &claim.into())?)
    }

    /// Returns the vault's new epoch.
    pub fn discard_vault(&self, key: HotExitVaultKey) -> Result<u64, HotExitError> {
        Ok(self.inner.discard_vault(&key.into())?)
    }

    pub fn read_buffers(&self, key: HotExitVaultKey) -> Result<HotExitSnapshot, HotExitError> {
        let snapshot = self.inner.read_buffers(&key.into())?;
        Ok(HotExitSnapshot {
            epoch: snapshot.epoch,
            entries: snapshot.entries.into_iter().map(Into::into).collect(),
            claims: snapshot.claims.into_iter().map(Into::into).collect(),
        })
    }
}

/// A vault's store held by this process (WB-29 §7): released by
/// `release`, when the last reference goes, or by the OS at process exit.
#[derive(uniffi::Object)]
pub struct HotExitVaultHold {
    inner: std::sync::Mutex<Option<core::hot_exit::HotExitVaultHold>>,
    _census: census_live::Marker,
}

#[uniffi::export]
impl HotExitVaultHold {
    /// Releases the hold now; a second call does nothing.
    pub fn release(&self) {
        if let Some(hold) = self.inner.lock().expect("hot-exit hold mutex").take() {
            hold.release();
        }
    }
}

/// A new claim incarnation (WB-29 §7): a host makes one before each claim.
#[uniffi::export]
pub fn new_hot_exit_incarnation() -> Result<String, HotExitError> {
    Ok(core::hot_exit::new_hot_exit_incarnation()?)
}

/// The reason a refusal completes core's `UnsavedNotesNotKept` sentence.
#[uniffi::export]
pub fn hot_exit_refusal_reason(refusal: HotExitRefusal) -> String {
    core::hot_exit::HotExitRefusal::from(refusal)
        .reason()
        .to_string()
}

/// The reason a flush that ran past its 4 s budget gives.
#[uniffi::export]
pub fn hot_exit_reason_timed_out() -> String {
    core::a11y::HOT_EXIT_REASON_TIMED_OUT.to_string()
}

/// Plan 43 PR 29 §4: why a quit or switch with a draft that is not a tab
/// buffer (a property draft, a note recovered from the Trash) prompts.
#[uniffi::export]
pub fn hot_exit_reason_drafts_not_kept() -> String {
    core::a11y::HOT_EXIT_REASON_DRAFTS_NOT_KEPT.to_string()
}

/// WB-29 §7: the host's own reasons for `UnsavedNotesNotKept`.
#[uniffi::export]
pub fn hot_exit_reason_taken_over() -> String {
    core::a11y::HOT_EXIT_REASON_TAKEN_OVER.to_string()
}

#[uniffi::export]
pub fn hot_exit_reason_discard_pending() -> String {
    core::a11y::HOT_EXIT_REASON_DISCARD_PENDING.to_string()
}

#[uniffi::export]
pub fn hot_exit_reason_discarded() -> String {
    core::a11y::HOT_EXIT_REASON_DISCARDED.to_string()
}

#[uniffi::export]
pub fn hot_exit_reason_held_elsewhere() -> String {
    core::a11y::HOT_EXIT_REASON_HELD_ELSEWHERE.to_string()
}

#[uniffi::export]
pub fn hot_exit_reason_earlier_work_pending() -> String {
    core::a11y::HOT_EXIT_REASON_EARLIER_WORK_PENDING.to_string()
}

#[uniffi::export]
pub fn hot_exit_reason_store_unwritable() -> String {
    core::a11y::HOT_EXIT_REASON_STORE_UNWRITABLE.to_string()
}

/// The discard-pending prompt's choices (WB-29 §4, §7); its message is the
/// rendered `UnsavedNotesNotDiscarded` event.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct HotExitDiscardPendingChoices {
    pub try_again: String,
    pub close_keeping_copies: String,
    pub cancel: String,
    /// For a dialog that cannot relabel its buttons (Yes/No/Cancel).
    pub yes_no_cancel_instruction: String,
}

#[uniffi::export]
pub fn hot_exit_discard_pending_choices() -> HotExitDiscardPendingChoices {
    HotExitDiscardPendingChoices {
        try_again: core::a11y::HOT_EXIT_CHOICE_TRY_AGAIN.to_string(),
        close_keeping_copies: core::a11y::HOT_EXIT_CHOICE_CLOSE_KEEPING_COPIES.to_string(),
        cancel: core::a11y::HOT_EXIT_CHOICE_CANCEL.to_string(),
        yes_no_cancel_instruction: core::a11y::HOT_EXIT_CHOICES_YES_NO_CANCEL.to_string(),
    }
}

/// FFI-exposed command registry. Wraps `slate_core::CommandRegistry`.
///
/// Construct with `CommandRegistry()` on the foreign side. The
/// registry is reference-counted and `Send + Sync`; the host can
/// hold a single shared instance for the app's lifetime.
#[derive(uniffi::Object)]
pub struct CommandRegistry {
    inner: core::CommandRegistry,
    _census: census_live::Marker,
}

#[uniffi::export]
impl CommandRegistry {
    #[uniffi::constructor]
    pub fn new() -> Arc<Self> {
        Arc::new(Self {
            inner: core::CommandRegistry::new(),
            _census: census_live::Marker::count(&census_live::REGISTRIES),
        })
    }

    /// Register a command with the foreign-implemented action.
    /// Returns `true` when the call replaced an existing entry
    /// with the same id, `false` for a fresh registration.
    ///
    /// Replace-semantics are deliberate (plugin hot-reload), but
    /// silent override of a core `slate.*` id by a plugin would be
    /// a privilege-escalation footgun — the menu bridge (#314) and
    /// any future plugin loader MUST check the return value and
    /// reject conflicts at the registration site.
    #[must_use = "register replaces existing entries silently; check the return value if uniqueness matters"]
    pub fn register(&self, command: Command, action: Arc<dyn CommandAction>) -> bool {
        self.inner.register(
            command.into(),
            Arc::new(ForeignActionAdapter { foreign: action }),
        )
    }

    /// Remove a registered command. Returns `true` when an entry existed.
    pub fn unregister(&self, id: String) -> bool {
        self.inner.unregister(&id)
    }

    /// Return every registered command's metadata, sorted by
    /// `(section, id)` for deterministic palette rendering.
    pub fn list(&self) -> Vec<Command> {
        self.inner.list().into_iter().map(Into::into).collect()
    }

    /// Return the metadata for a single command, or `nil` if no
    /// command is registered under `id`.
    pub fn find_by_id(&self, id: String) -> Option<Command> {
        self.inner.find_by_id(&id).map(Into::into)
    }

    /// Invoke the action for `id`. Returns `UnknownId` if no
    /// command is registered, or `ActionFailed` if the action's
    /// `invoke` returned an error.
    pub fn invoke_by_id(&self, id: String) -> Result<(), CommandError> {
        self.inner.invoke_by_id(&id).map_err(Into::into)
    }
}

// ---------------------------------------------------------------------------
// Command-palette ranking + recents policy (W0.5-1, #717): thin mirrors of
// `slate_core::palette`. Pure functions over an explicit command snapshot —
// the palette ranks the list it OPENED with (and host tests inject synthetic
// snapshots), so these deliberately don't read the live registry.

/// One matched byte range inside a command label, for host-side bolding.
/// Half-open `[start_byte, end_byte)` over the label's UTF-8 bytes.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct MatchSpan {
    pub start_byte: u32,
    pub end_byte: u32,
}

impl From<core::palette::MatchSpan> for MatchSpan {
    fn from(s: core::palette::MatchSpan) -> Self {
        Self {
            start_byte: s.start_byte,
            end_byte: s.end_byte,
        }
    }
}

/// One ranked palette row: the command, the label ranges the query
/// matched (empty on an empty query or a hint-only match), and the
/// winning fuzzy score (0 on an empty query). The score is the fuzzy part
/// of the ranking only: `palette_sections` returns the rows in best-match
/// order, an exact name before a higher score, so the first row is the
/// strongest match and no host re-sorts by the score.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct PaletteRow {
    pub command: Command,
    pub label_match_spans: Vec<MatchSpan>,
    pub score: i32,
}

impl From<core::palette::PaletteRow> for PaletteRow {
    fn from(r: core::palette::PaletteRow) -> Self {
        Self {
            command: r.command.into(),
            label_match_spans: r.label_match_spans.into_iter().map(Into::into).collect(),
            score: r.score,
        }
    }
}

/// One renderable palette section. `kind == None` is the synthetic Recent
/// section; the `title` strings are canonical copy both hosts render
/// verbatim.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct PaletteSection {
    pub title: String,
    pub kind: Option<CommandSection>,
    pub rows: Vec<PaletteRow>,
}

impl From<core::palette::PaletteSection> for PaletteSection {
    fn from(s: core::palette::PaletteSection) -> Self {
        Self {
            title: s.title,
            kind: s.kind.map(Into::into),
            rows: s.rows.into_iter().map(Into::into).collect(),
        }
    }
}

/// Rank and group a command snapshot for palette rendering — ranking,
/// section layout, Recent blending, and within-Sidebar catalog placement
/// all live core-side (`slate_core::palette::palette_sections`).
/// `sidebar_pinned_order` is the host's sidebar-catalog id order (data,
/// not policy); pass an empty list to keep registry order.
#[uniffi::export]
pub fn palette_sections(
    commands: Vec<Command>,
    query: String,
    recent_ids: Vec<String>,
    sidebar_pinned_order: Vec<String>,
) -> Vec<PaletteSection> {
    let commands: Vec<core::Command> = commands.into_iter().map(Into::into).collect();
    core::palette::palette_sections(&commands, &query, &recent_ids, &sidebar_pinned_order)
        .into_iter()
        .map(Into::into)
        .collect()
}

/// Decode a recents file's bytes into the normalized id list (malformed,
/// oversized, or non-array input → empty; first-seen dedupe; capped).
/// Hosts own the file path + atomic I/O; core owns the format.
#[uniffi::export]
pub fn palette_recents_decode(bytes: Vec<u8>) -> Vec<String> {
    core::palette::recents_decode(&bytes)
}

/// Encode a recents id list in the on-disk format (v1: pretty JSON array,
/// byte-compatible with what the mac store has always written).
#[uniffi::export]
pub fn palette_recents_encode(ids: Vec<String>) -> Vec<u8> {
    core::palette::recents_encode(&ids)
}

/// LRU add: moves `id` to the front, dedupes, caps.
#[uniffi::export]
pub fn palette_recents_add(ids: Vec<String>, id: String) -> Vec<String> {
    core::palette::recents_add(&ids, &id)
}

/// Remove every occurrence of `id` (no-op when absent).
#[uniffi::export]
pub fn palette_recents_remove(ids: Vec<String>, id: String) -> Vec<String> {
    core::palette::recents_remove(&ids, &id)
}

// ---------------------------------------------------------------------------
// Quick-switcher ranking + recency blending (W0.5-2, #718): thin mirrors of
// `slate_core::switcher`. Same shape as the palette calls — pure functions
// over an explicit file snapshot; the shared base matcher is
// `slate_core::palette::fuzzy_score` (the one-ranking-engine decision).

/// One rankable file, as the host's file list provides it. `path` is
/// vault-relative; `name` is the display name WITH extension, as
/// `FileSummary` carries it.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SwitcherFile {
    pub path: String,
    pub name: String,
}

impl From<SwitcherFile> for core::switcher::SwitcherFile {
    fn from(f: SwitcherFile) -> Self {
        Self {
            path: f.path,
            name: f.name,
        }
    }
}

/// One ranked switcher row: the file, its canonical extension-stripped
/// display label, the winning blended score (0 on an empty query), and
/// the matched byte ranges inside `display_name` for host bolding
/// (empty when only the full name or the path matched).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SwitcherRow {
    pub path: String,
    pub name: String,
    pub display_name: String,
    pub score: i32,
    pub display_name_match_spans: Vec<MatchSpan>,
}

impl From<core::switcher::SwitcherRow> for SwitcherRow {
    fn from(r: core::switcher::SwitcherRow) -> Self {
        Self {
            path: r.path,
            name: r.name,
            display_name: r.display_name,
            score: r.score,
            display_name_match_spans: r
                .display_name_match_spans
                .into_iter()
                .map(Into::into)
                .collect(),
        }
    }
}

/// A display-bounded quick-switcher page plus the exact total match
/// count used for visible summaries and assistive announcements.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SwitcherRankPage {
    pub rows: Vec<SwitcherRow>,
    pub total: u64,
}

/// Rank a file snapshot for the quick switcher — the name-over-path
/// score bias and the recency-blended orderings all live core-side
/// (`slate_core::switcher::switcher_rank`). Empty query returns the
/// still-present recents first (pruned, recency order) then the rest in
/// incoming order; non-empty returns matches sorted by descending score
/// with recency-then-path tiebreaks. The display cap on rendered rows
/// stays a host/view concern — the full list's length is what
/// result-count announcements report.
#[uniffi::export]
pub fn switcher_rank(
    files: Vec<SwitcherFile>,
    query: String,
    recent_paths: Vec<String>,
) -> Vec<SwitcherRow> {
    let files: Vec<core::switcher::SwitcherFile> = files.into_iter().map(Into::into).collect();
    core::switcher::switcher_rank(&files, &query, &recent_paths)
        .into_iter()
        .map(Into::into)
        .collect()
}

/// Rank a file snapshot while retaining and marshalling at most
/// `limit` rows. `total` remains the exact full match count.
#[uniffi::export]
pub fn switcher_rank_top(
    files: Vec<SwitcherFile>,
    query: String,
    recent_paths: Vec<String>,
    limit: u32,
) -> SwitcherRankPage {
    let files: Vec<core::switcher::SwitcherFile> = files.into_iter().map(Into::into).collect();
    let page = core::switcher::switcher_rank_top(&files, &query, &recent_paths, limit as usize);
    SwitcherRankPage {
        rows: page.rows.into_iter().map(Into::into).collect(),
        total: page.total as u64,
    }
}

/// Canonical extension-stripped display label for a file name (the
/// switcher row label; only a trailing `.md`/`.markdown` is removed,
/// case-insensitively).
#[uniffi::export]
pub fn switcher_display_name(name: String) -> String {
    core::switcher::display_name(&name)
}

// ---------------------------------------------------------------------------
// Canonical a11y-event vocabulary (W0.5-3, #719): thin mirror of
// `slate_core::a11y`. Hosts CONSTRUCT events and call `a11y_render`; the
// text + priority come back canonical, so both hosts speak identically
// (§W-D). The mirror is intentionally one-directional — events never flow
// core → host.

/// How urgently a host should speak an announcement. `High` interrupts
/// current speech (assertive); `Medium` queues politely.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum A11yPriority {
    Medium,
    High,
}

impl From<A11yPriority> for core::a11y::A11yPriority {
    fn from(p: A11yPriority) -> Self {
        match p {
            A11yPriority::Medium => core::a11y::A11yPriority::Medium,
            A11yPriority::High => core::a11y::A11yPriority::High,
        }
    }
}

impl From<core::a11y::A11yPriority> for A11yPriority {
    fn from(p: core::a11y::A11yPriority) -> Self {
        match p {
            core::a11y::A11yPriority::Medium => A11yPriority::Medium,
            core::a11y::A11yPriority::High => A11yPriority::High,
        }
    }
}

/// 1:1 mirror of `slate_core::a11y::ShellSidebar`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ShellSidebar {
    Files,
    RightPane,
}

impl From<ShellSidebar> for core::a11y::ShellSidebar {
    fn from(s: ShellSidebar) -> Self {
        match s {
            ShellSidebar::Files => Self::Files,
            ShellSidebar::RightPane => Self::RightPane,
        }
    }
}

/// 1:1 mirror of `slate_core::a11y::SidebarWidthLimit`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum SidebarWidthLimit {
    Narrowest,
    Widest,
}

impl From<SidebarWidthLimit> for core::a11y::SidebarWidthLimit {
    fn from(l: SidebarWidthLimit) -> Self {
        match l {
            SidebarWidthLimit::Narrowest => Self::Narrowest,
            SidebarWidthLimit::Widest => Self::Widest,
        }
    }
}

/// 1:1 mirror of `slate_core::a11y::ShellRegion`.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum ShellRegion {
    MenuBar,
    EmptyEditor,
    RightPaneRail,
    StatusBar { text: String },
}

impl From<ShellRegion> for core::a11y::ShellRegion {
    fn from(r: ShellRegion) -> Self {
        match r {
            ShellRegion::MenuBar => Self::MenuBar,
            ShellRegion::EmptyEditor => Self::EmptyEditor,
            ShellRegion::RightPaneRail => Self::RightPaneRail,
            ShellRegion::StatusBar { text } => Self::StatusBar { text },
        }
    }
}

/// 1:1 mirror of `slate_core::a11y::RescanReason` (W7-7 PR 7, R-9; plan 43
/// PR 20a added `Watcher`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum RescanReason {
    Explicit,
    Foreground,
    Watcher,
}

impl From<RescanReason> for core::a11y::RescanReason {
    fn from(r: RescanReason) -> Self {
        match r {
            RescanReason::Explicit => Self::Explicit,
            RescanReason::Foreground => Self::Foreground,
            RescanReason::Watcher => Self::Watcher,
        }
    }
}

/// 1:1 mirror of `slate_core::a11y::RunningWork` (plan 47 CB-17b, #1866,
/// CD11).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum RunningWork {
    BulkRenamePreview,
    BulkRenameApply,
    ExpandLoadedFolders,
}

impl From<RunningWork> for core::a11y::RunningWork {
    fn from(w: RunningWork) -> Self {
        match w {
            RunningWork::BulkRenamePreview => Self::BulkRenamePreview,
            RunningWork::BulkRenameApply => Self::BulkRenameApply,
            RunningWork::ExpandLoadedFolders => Self::ExpandLoadedFolders,
        }
    }
}

/// 1:1 mirror of `slate_core::a11y::ImportPhase` (plan 47 CB-16, #1830,
/// CD10).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ImportPhase {
    Importing,
    Finishing,
    Moving,
    Cancelling,
}

impl From<ImportPhase> for core::a11y::ImportPhase {
    fn from(phase: ImportPhase) -> Self {
        match phase {
            ImportPhase::Importing => Self::Importing,
            ImportPhase::Finishing => Self::Finishing,
            ImportPhase::Moving => Self::Moving,
            ImportPhase::Cancelling => Self::Cancelling,
        }
    }
}

/// One announcement, as data — 1:1 mirror of `slate_core::a11y::A11yEvent`
/// (see that module for per-variant docs, the copy rules, and the
/// `HostComposed` residue contract).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum A11yEvent {
    FilesRegionFocused,
    LeafPanelShown {
        title: String,
    },
    ShellRegionFocused {
        region: ShellRegion,
    },
    EditorPaneFocused {
        ordinal: u32,
        total: u32,
        title: String,
        prefix: String,
    },
    TabFocused {
        prefix: String,
        filename: String,
        index: u32,
        count: u32,
    },
    TabClosed {
        closed_title: String,
        successor: Option<String>,
    },
    NoSplitPanesToResize,
    PaneResized {
        percent: u32,
    },
    SidebarResized {
        sidebar: ShellSidebar,
        width: u32,
        limit: Option<SidebarWidthLimit>,
    },
    GraphOpensSinglePane,
    RightPaneShown,
    RightPaneHidden,
    FilesSidebarShown,
    FilesSidebarHidden,
    HistoryPanelShown,
    ReopenTargetMissing {
        filename: String,
    },
    FileReopenFailed {
        filename: String,
        detail: String,
    },
    ReopenedFile {
        filename: String,
    },
    ReopenedNamed {
        name: String,
    },
    ReopenedGraph,
    VaultOpened {
        vault_title: String,
        sidebar_notice: String,
    },
    RemovedRecentVault {
        display_name: String,
    },
    WelcomeShown {
        recent_vault_count: u32,
    },
    CommandPaletteNeedsVault,
    SearchNeedsVault,
    VaultScanStarted {
        total_files: u64,
    },
    VaultScanProgress {
        indexed: u64,
        total: u64,
    },
    VaultScanFinished {
        files_seen: u64,
        files_changed: u64,
    },
    VaultRescanFinished {
        reason: RescanReason,
        changed: u64,
        removed: u64,
    },
    VaultRescanFinishedUncounted {
        reason: RescanReason,
        changed: u64,
        removed: u64,
    },
    VaultRescanIncomplete {
        errors: u64,
    },
    SearchResultsSummary {
        count: u32,
    },
    SearchFailed {
        message: String,
    },
    SearchResultOpened {
        filename: String,
        line: u32,
        snippet: String,
    },
    ExternalLinkUnsupported {
        target: String,
    },
    ExternalLinkOpened,
    ExternalLinkFailed {
        target: String,
    },
    LinkUnresolved {
        target: String,
    },
    HelpOpened,
    HelpFailed,
    InternalNavigated {
        kind: String,
        filename: String,
    },
    CitationNotLoaded,
    NoResolvedEmbedAtCursor,
    NoEmbedAtCursor,
    NothingToActivateAtCursor,
    HeadingNotFound,
    HeadingScrollFailed {
        heading: String,
    },
    ScrolledToHeading {
        heading: String,
    },
    ScrolledToLine {
        filename: String,
        line: u32,
    },
    OpenedAtLine {
        filename: String,
        line: u32,
    },
    OpenedFile {
        filename: String,
    },
    ShowingNote {
        display_name: String,
    },
    CitationPopoverShown {
        speech: String,
    },
    EmbedPreviewShown {
        target: String,
        resolved: ResolvedEmbed,
    },
    EmbedPreviewUnavailable {
        target: String,
        reason: EmbedUnresolvedReason,
    },
    CitationSummaryShown {
        citations: u32,
        sources: u32,
    },
    CitationDetailsShown {
        title: String,
    },
    CitationDetailsUnresolved {
        key: String,
    },
    TaskToggleUnsaved {
        filename: String,
    },
    TaskToggleConflict {
        filename: String,
    },
    TaskToggled {
        completed: bool,
    },
    TaskToggleFailed {
        detail: String,
    },
    /// Plan 47 CB-14 (#1660, CD8): a toggle whose bytes landed but whose
    /// index commit failed. `detail` is the `SavedButUnindexed` error's own
    /// `detail` field, not `vault_error_detail` of it.
    TaskToggledUnindexed {
        completed: bool,
        detail: String,
    },
    TasksReviewShown {
        filter_name: String,
    },
    TasksFilterSet {
        filter_name: String,
    },
    NoteSaved {
        filename: String,
    },
    SaveConflict {
        filename: String,
    },
    NoteSaveBlocked {
        filename: String,
        detail: String,
    },
    NoteSaveConflict {
        filename: String,
    },
    /// #1140 (D9): the landed-but-unindexed create caveat a host speaks
    /// after its created sentence when `create_exclusive_reporting`
    /// returns `PublishedUnindexed` — `name` the leaf, `reason` that
    /// arm's `error_message`.
    CreatePublishedUnindexed {
        name: String,
        reason: String,
    },
    RestoredVersionFrom {
        formatted_date: String,
    },
    RestoredFile {
        filename: String,
    },
    RestoredFileAs {
        source_name: String,
        filename: String,
    },
    PrintNeedsNote,
    PrintDialogOpened {
        name: String,
    },
    BatchCheckStarted {
        formatted_count: String,
        action_name: String,
    },
    SelectionCopied,
    SidebarSettingsStillDefaults {
        detail: String,
    },
    SidebarSettingsReloadedStaleRefs,
    SidebarSettingsReloaded,
    /// Plan 47 CB-16 (#1830, CD10): an import's outcome, for both hosts'
    /// importers (core's `ImportFinished`).
    ImportFinished {
        copied_files: u32,
        copied_folders: u32,
        moved_items: u32,
        reconciled_items: u32,
        destination: String,
        cancelled: bool,
        not_imported: u32,
        warnings: u32,
        stopped_at_entry_limit: Option<u32>,
    },
    /// Plan 47 CB-16 (#1830, CD10): a cancel, said at once on its press.
    ImportCancelling,
    VaultClosed,
    VaultClosedAllSaved,
    VaultClosedChangesDiscarded,
    PropertiesUpdated,
    PropertyChanged {
        key: String,
        deleted: bool,
    },
    PropertyEditConflict {
        filename: String,
    },
    PropertiesSourceRejected {
        reason: String,
    },
    PropertyEditFailed {
        detail: String,
    },
    PropertiesReloaded,
    PropertiesReloadedBodyChanged,
    NoteChangedAgain {
        detail: Option<String>,
    },
    PropertiesReloadFailed {
        reason: String,
    },
    PropertyRetainedCopied,
    PropertyRecoveryUnverified {
        display_name: String,
    },
    PropertyRetainedDiscarded,
    PropertyRetainedReapplyFailed {
        detail: Option<String>,
    },
    PropertyReloadStillFailed {
        reason: String,
    },
    PropertyLoadCurrentFailed {
        reason: String,
    },
    AddPropertySheetShown,
    SourceChangesDiscarded,
    BulkRenameSheetShown,
    RenameReloadFailed {
        detail: Option<String>,
    },
    RenameFailed {
        detail: String,
    },
    RenameSummary {
        applied: bool,
        renamed: u32,
        skipped: u32,
        failed: u32,
    },
    DuplicateFilesOnly,
    MathSpeechStyle {
        name: String,
    },
    MathVerbosity {
        name: String,
    },
    MathBrailleCode {
        name: String,
    },
    CodePreambleVerbosity {
        name: String,
    },
    EditorTextSize {
        percent: u32,
    },
    SpellCheckToggled {
        enabled: bool,
    },
    CitationStyleChanged {
        title: String,
    },
    CitationsCount {
        count: u32,
    },
    OutlineCount {
        count: u32,
    },
    /// W7-7 (#1250): the tag scope rides along so the count names it.
    FileListCount {
        count: u32,
        scope_tag: Option<String>,
    },
    /// W7-7 (#1250): Clear Sidebar Filter emptied the text and the scope.
    SidebarFilterCleared,
    ItemsSelected {
        count: u32,
    },
    NoItemsSelected,
    TreeFolderSelected {
        name: String,
    },
    RowSelected {
        name: String,
    },
    SwitcherRecentCount {
        count: u32,
    },
    SwitcherNoMatches {
        query: String,
    },
    SwitcherMatchCount {
        count: u32,
        query: String,
    },
    PaletteCommandSelected {
        label: String,
        disabled_reason: Option<String>,
    },
    PaletteFilterCount {
        count: u32,
        query: String,
    },
    PaletteCommandFailed {
        label: String,
        detail: Option<String>,
    },
    PaletteCommandNotFound {
        id: String,
    },
    PaletteCommandUnavailable {
        reason: String,
    },
    /// Plan 47 CB-17b (#1866, CD11): a press on a button whose work is
    /// still running. The host keeps the button available so the keys stay
    /// on it, and the press speaks this and starts nothing.
    WorkStillRunning {
        work: RunningWork,
    },
    PaletteChoicesOpened {
        prompt: String,
        current: String,
    },
    PaletteChoiceSelected {
        label: String,
        is_current: bool,
    },
    PaletteChoiceFilterCount {
        count: u32,
        query: String,
    },
    ThemeChosen {
        label: String,
    },
    AccentChosen {
        label: String,
    },
    SettingsSheetShown,
    RecentSearchFocused {
        query: String,
    },
    QuickSwitcherCount {
        count: u32,
        query: Option<String>,
    },
    BaseViewMode {
        mode: String,
    },
    BaseViewSwitcher {
        view_count: u32,
    },
    BasesNewQueryBuilder,
    BasesEditingFilters {
        view_name: String,
    },
    BasesFiltersOpenFailed {
        detail: String,
    },
    BasesPreviewFailed {
        detail: String,
    },
    BasesBuilderSaved,
    BasesViewSaveFailed {
        detail: String,
    },
    BasesSavedQueryNameNeeded,
    BasesSavedQueryCreated {
        name: String,
    },
    BasesSavedQueryCreateFailed {
        detail: String,
    },
    BasesSavedQueryUpdated {
        name: String,
    },
    BasesSavedQueryUpdateFailed {
        detail: String,
    },
    BasesViewSelected {
        name: String,
    },
    BasesSortSaveFailed {
        detail: String,
    },
    BaseRefreshed,
    BaseWhereAmI {
        base: String,
        view: Option<String>,
        quick_filter: Option<String>,
    },
    BaseResultsPopover {
        audio_summary: String,
        where_am_i: Option<String>,
    },
    BaseQuickFilterResult {
        shown: u64,
        total: u64,
    },
    BaseRowReorderRefused {
        label: String,
    },
    BaseRowReorderAtBoundary {
        label: String,
        at_first: bool,
    },
    BaseRowReorderMoved {
        label: String,
        moved_up: bool,
        position: u64,
        count: u64,
    },
    BaseQueryPreviewIdle,
    BaseQueryPreviewLoading,
    BaseQueryPreviewReady {
        audio_summary: String,
        first_result: Option<String>,
    },
    BaseQueryPreviewFailed {
        detail: String,
    },
    BaseSortedByColumn {
        column: String,
        ascending: bool,
    },
    BaseSortSavedToView {
        column: String,
        ascending: bool,
    },
    BasesSavedQueryReferenceMissing {
        reference: String,
    },
    BasesSavedQueryMissing,
    BasesQueriesRefreshFailed {
        detail: String,
    },
    BasesSavedQueryEditing {
        name: String,
    },
    BasesSavedQueryEditFailed {
        detail: String,
    },
    BasesSavedQueryRenameNameNeeded,
    BasesSavedQueryRenamed {
        name: String,
    },
    BasesSavedQueryRenameFailed {
        detail: String,
    },
    BasesSavedQueryDeleted,
    BasesSavedQueryDeleteFailed {
        detail: String,
    },
    BasesSavedQueryExportPathNeeded,
    BasesSavedQueryExported {
        name: String,
    },
    BasesSavedQueryExportFailed {
        detail: String,
    },
    BasesPathOutsideVault,
    BasesDashboardNameNeeded,
    BasesDashboardSaved {
        name: String,
    },
    BasesDashboardSaveFailed {
        detail: String,
    },
    BasesDashboardUpdated {
        name: String,
    },
    BasesDashboardUpdateFailed {
        detail: String,
    },
    BasesDashboardSectionStale,
    BasesDashboardSectionRemoveFailed {
        detail: String,
    },
    BasesDashboardSectionReplaceFailed {
        detail: String,
    },
    BasesDashboardDeleted,
    BasesDashboardDeleteFailed {
        detail: String,
    },
    BasesDashboardEditFailed {
        detail: String,
    },
    BasesDashboardMissing,
    BasesDashboardLoadFailed {
        name: String,
        detail: String,
    },
    BasesDockUpdatedForNote,
    BasesLinkCopied {
        name: String,
    },
    BasesBacklinksFor {
        name: String,
    },
    BasesViewCopyNoActiveBase,
    BasesViewCopiedAsMarkdown,
    BasesViewCopyFailed {
        detail: String,
    },
    BasesRowSelectionNeeded,
    BasesNoEditableProperty,
    BasesCellReadOnly {
        file_metadata: bool,
    },
    BasesCellSaved {
        column: String,
        value: String,
    },
    BasesCellCleared {
        column: String,
    },
    BasesCellRowNoLongerMatches,
    BasesCellEditFailed {
        detail: String,
    },
    BasesCellEditCanceled,
    BasesViewExported,
    BasesViewExportFailed {
        detail: String,
    },
    BasesDataviewConverted,
    BasesDataviewConversionSaveFailed {
        detail: String,
    },
    BasesQuickFilterChoiceCanceled {
        verb: String,
    },
    BasesCellMustBeFiniteNumber,
    BasesCellMustBeWholeNumber,
    BasesCellMustBeFiniteDecimal,
    BasesCellMustBeBoolean,
    BasesCellMustBeDate,
    BasesRefreshUpdated {
        audio_summary: String,
    },
    DataviewConversionFailed {
        detail: String,
    },
    CitationInsertUnavailable,
    CitationWalkThrough,
    CodeCopied,
    ReadingNavNoTarget {
        target: ReadingNavTarget,
        forward: bool,
    },
    ReadingNavLanded {
        target: ReadingNavTarget,
        text: String,
    },
    /// #1591 (plan 45 XB-9): a math block's source, spoken on request.
    MathSourceSpoken {
        source: Option<String>,
    },
    /// Plan 47 CB-20b (CD12(d)): a diagram's source, spoken on request.
    DiagramSourceSpoken {
        source: Option<String>,
    },
    /// Plan 47 CB-26 (#1775): a callout folded or unfolded.
    ReadingCalloutToggled {
        collapsed: bool,
    },
    GridSorted {
        column: String,
        ascending: bool,
    },
    GridRowMoved {
        description: String,
        focused_cell: String,
    },
    GridCellMoved {
        column: String,
        value: String,
    },
    GridGroup {
        label: String,
        row_count: u32,
        summary: Option<String>,
    },
    TemplatePickerOpened {
        count: u32,
    },
    TemplateNoteCreated {
        name: String,
        template: String,
    },
    Canvas {
        event: CanvasA11yEvent,
    },
    /// The graph announcer family (W6-2 0a, #746) — the second nested
    /// engine, one top-level variant.
    Graph {
        event: GraphA11yEvent,
    },
    /// Plan 44 WB-29a (#1525): the hot-exit family.
    UnsavedNotesRestored {
        count: u32,
    },
    RestoredNoteChangedOnDisk {
        name: String,
    },
    RestoredNoteMissingOnDisk {
        name: String,
    },
    RestoredNoteExistsOnDisk {
        name: String,
    },
    RestoredNoteRecovered {
        name: String,
    },
    UnsavedNotesNotKept {
        reason: String,
    },
    UnsavedNotesNotDiscarded,
    HostComposed {
        text: String,
        priority: A11yPriority,
    },
}

/// FFI mirror of [`core::a11y::ReadingNavTarget`] (W3-1, G21).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ReadingNavTarget {
    Heading,
    HeadingLevel {
        level: u8,
    },
    Link,
    List,
    Table,
    Embed,
    CodeBlock,
    Math,
    Diagram,
    /// Plan 47 CB-26 (#1775): callouts (the `O` chord).
    Callout,
}

impl From<ReadingNavTarget> for core::a11y::ReadingNavTarget {
    fn from(t: ReadingNavTarget) -> Self {
        use ReadingNavTarget as F;
        use core::a11y::ReadingNavTarget as C;
        match t {
            F::Heading => C::Heading,
            F::HeadingLevel { level } => C::HeadingLevel { level },
            F::Link => C::Link,
            F::List => C::List,
            F::Table => C::Table,
            F::Embed => C::Embed,
            F::CodeBlock => C::CodeBlock,
            F::Math => C::Math,
            F::Diagram => C::Diagram,
            F::Callout => C::Callout,
        }
    }
}

// The canvas announcement vocabulary's closed parameter sets (W6-1
// 0a, #745): 1:1 mirrors of the `slate_core::a11y` enums, no logic.
// See that module for what each one means and why it is closed.

/// FFI mirror of [`core::a11y::CanvasVerbosity`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasVerbosity {
    Terse,
    Standard,
    Verbose,
}

impl From<CanvasVerbosity> for core::a11y::CanvasVerbosity {
    fn from(v: CanvasVerbosity) -> Self {
        use core::a11y::CanvasVerbosity as C;
        match v {
            CanvasVerbosity::Terse => C::Terse,
            CanvasVerbosity::Standard => C::Standard,
            CanvasVerbosity::Verbose => C::Verbose,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasOverlapTransition`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasOverlapTransition {
    Onset,
    Cleared,
}

impl From<CanvasOverlapTransition> for core::a11y::CanvasOverlapTransition {
    fn from(t: CanvasOverlapTransition) -> Self {
        use core::a11y::CanvasOverlapTransition as C;
        match t {
            CanvasOverlapTransition::Onset => C::Onset,
            CanvasOverlapTransition::Cleared => C::Cleared,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasMode`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasMode {
    Move,
    Resize,
    Connect,
}

impl From<CanvasMode> for core::a11y::CanvasMode {
    fn from(m: CanvasMode) -> Self {
        use core::a11y::CanvasMode as C;
        match m {
            CanvasMode::Move => C::Move,
            CanvasMode::Resize => C::Resize,
            CanvasMode::Connect => C::Connect,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasModeObject`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasModeObject {
    Card { title: String },
    Cards { count: u32 },
}

impl From<CanvasModeObject> for core::a11y::CanvasModeObject {
    fn from(o: CanvasModeObject) -> Self {
        use core::a11y::CanvasModeObject as C;
        match o {
            CanvasModeObject::Card { title } => C::Card { title },
            CanvasModeObject::Cards { count } => C::Cards { count },
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasTransientVerb`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasTransientVerb {
    Move,
    Resize,
}

impl From<CanvasTransientVerb> for core::a11y::CanvasTransientVerb {
    fn from(v: CanvasTransientVerb) -> Self {
        use core::a11y::CanvasTransientVerb as C;
        match v {
            CanvasTransientVerb::Move => C::Move,
            CanvasTransientVerb::Resize => C::Resize,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasResizePreset`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasResizePreset {
    DefaultSize,
    FitToContent,
}

impl From<CanvasResizePreset> for core::a11y::CanvasResizePreset {
    fn from(p: CanvasResizePreset) -> Self {
        use core::a11y::CanvasResizePreset as C;
        match p {
            CanvasResizePreset::DefaultSize => C::DefaultSize,
            CanvasResizePreset::FitToContent => C::FitToContent,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasSurfaceKind`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasSurfaceKind {
    Outline,
    Table,
    Visual,
}

impl From<CanvasSurfaceKind> for core::a11y::CanvasSurfaceKind {
    fn from(s: CanvasSurfaceKind) -> Self {
        use core::a11y::CanvasSurfaceKind as C;
        match s {
            CanvasSurfaceKind::Outline => C::Outline,
            CanvasSurfaceKind::Table => C::Table,
            CanvasSurfaceKind::Visual => C::Visual,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasZoomContext`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasZoomContext {
    FitCanvas,
    ZoomedToSelection,
}

impl From<CanvasZoomContext> for core::a11y::CanvasZoomContext {
    fn from(z: CanvasZoomContext) -> Self {
        use core::a11y::CanvasZoomContext as C;
        match z {
            CanvasZoomContext::FitCanvas => C::FitCanvas,
            CanvasZoomContext::ZoomedToSelection => C::ZoomedToSelection,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasDeleteTarget`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasDeleteTarget {
    Card {
        kind_label: String,
        title: String,
    },
    Group {
        label: String,
    },
    Cards {
        count: u32,
    },
    Connection {
        direction: CanvasEdgeDirection,
        other_title: String,
        label: Option<String>,
    },
}

impl From<CanvasDeleteTarget> for core::a11y::CanvasDeleteTarget {
    fn from(t: CanvasDeleteTarget) -> Self {
        use core::a11y::CanvasDeleteTarget as C;
        match t {
            CanvasDeleteTarget::Card { kind_label, title } => C::Card { kind_label, title },
            CanvasDeleteTarget::Group { label } => C::Group { label },
            CanvasDeleteTarget::Cards { count } => C::Cards { count },
            CanvasDeleteTarget::Connection {
                direction,
                other_title,
                label,
            } => C::Connection {
                direction: direction.into(),
                other_title,
                label,
            },
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasFailedAction`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasFailedAction {
    NewCard,
    NewGroup,
    NewCanvas,
    MoveIntoGroup,
    Placement,
    Align,
    Create,
    RemoveFromGroup,
    Duplicate,
    CreateConnectedCard,
    CanvasAction,
    WhereAmI,
}

impl From<CanvasFailedAction> for core::a11y::CanvasFailedAction {
    fn from(a: CanvasFailedAction) -> Self {
        use core::a11y::CanvasFailedAction as C;
        match a {
            CanvasFailedAction::NewCard => C::NewCard,
            CanvasFailedAction::NewGroup => C::NewGroup,
            CanvasFailedAction::NewCanvas => C::NewCanvas,
            CanvasFailedAction::MoveIntoGroup => C::MoveIntoGroup,
            CanvasFailedAction::Placement => C::Placement,
            CanvasFailedAction::Align => C::Align,
            CanvasFailedAction::Create => C::Create,
            CanvasFailedAction::RemoveFromGroup => C::RemoveFromGroup,
            CanvasFailedAction::Duplicate => C::Duplicate,
            CanvasFailedAction::CreateConnectedCard => C::CreateConnectedCard,
            CanvasFailedAction::CanvasAction => C::CanvasAction,
            CanvasFailedAction::WhereAmI => C::WhereAmI,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasMutationRefusal`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasMutationRefusal {
    Opening,
    Reopening,
    RetargetFailed,
    Unavailable,
    ReadOnly,
    CardEditorUnavailable,
    RefreshPending,
}

impl From<CanvasMutationRefusal> for core::a11y::CanvasMutationRefusal {
    fn from(r: CanvasMutationRefusal) -> Self {
        use core::a11y::CanvasMutationRefusal as C;
        match r {
            CanvasMutationRefusal::Opening => C::Opening,
            CanvasMutationRefusal::Reopening => C::Reopening,
            CanvasMutationRefusal::RetargetFailed => C::RetargetFailed,
            CanvasMutationRefusal::Unavailable => C::Unavailable,
            CanvasMutationRefusal::ReadOnly => C::ReadOnly,
            CanvasMutationRefusal::CardEditorUnavailable => C::CardEditorUnavailable,
            CanvasMutationRefusal::RefreshPending => C::RefreshPending,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasHistoryVerb`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasHistoryVerb {
    Undo,
    Redo,
}

impl From<CanvasHistoryVerb> for core::a11y::CanvasHistoryVerb {
    fn from(v: CanvasHistoryVerb) -> Self {
        use core::a11y::CanvasHistoryVerb as C;
        match v {
            CanvasHistoryVerb::Undo => C::Undo,
            CanvasHistoryVerb::Redo => C::Redo,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasFilterState`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasFilterState {
    Inactive,
    Active { matched: u32, total: u32 },
}

impl From<CanvasFilterState> for core::a11y::CanvasFilterState {
    fn from(f: CanvasFilterState) -> Self {
        use core::a11y::CanvasFilterState as C;
        match f {
            CanvasFilterState::Inactive => C::Inactive,
            CanvasFilterState::Active { matched, total } => C::Active { matched, total },
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasModeRestoration`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasModeRestoration {
    /// Cancelled without a restoration statement — the degenerate
    /// path where the document went away before the restore could
    /// run. (Named `Unstated` rather than `None` so the Swift
    /// binding cannot collide with `Optional.none`.)
    Unstated,
    CardsReturned {
        count: u32,
    },
    SizeRestored,
    BackAt {
        title: String,
    },
}

impl From<CanvasModeRestoration> for core::a11y::CanvasModeRestoration {
    fn from(r: CanvasModeRestoration) -> Self {
        use core::a11y::CanvasModeRestoration as C;
        match r {
            CanvasModeRestoration::Unstated => C::Unstated,
            CanvasModeRestoration::CardsReturned { count } => C::CardsReturned { count },
            CanvasModeRestoration::SizeRestored => C::SizeRestored,
            CanvasModeRestoration::BackAt { title } => C::BackAt { title },
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasPlaceVerb`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasPlaceVerb {
    Moved,
    Duplicated,
}

impl From<CanvasPlaceVerb> for core::a11y::CanvasPlaceVerb {
    fn from(v: CanvasPlaceVerb) -> Self {
        use core::a11y::CanvasPlaceVerb as C;
        match v {
            CanvasPlaceVerb::Moved => C::Moved,
            CanvasPlaceVerb::Duplicated => C::Duplicated,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasOpenTarget`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasOpenTarget {
    DefaultApp,
    Browser,
}

impl From<CanvasOpenTarget> for core::a11y::CanvasOpenTarget {
    fn from(t: CanvasOpenTarget) -> Self {
        use core::a11y::CanvasOpenTarget as C;
        match t {
            CanvasOpenTarget::DefaultApp => C::DefaultApp,
            CanvasOpenTarget::Browser => C::Browser,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasStatusNote`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasStatusNote {
    NothingSelected,
    NoMarks,
    NotAGroup,
    NotATextCard,
    NotAFileCard,
    NoGroups,
    NoNotesInVault,
    NoMediaInVault,
    NoFilesToPointAt,
    OnlyTextCardsConvert,
    NoConnections,
    PickOutsideMovingSet,
    PickDifferentTarget,
    NoChanges,
    NotReadable,
    Empty,
    EndOfCanvas,
    StartOfCanvas,
    AtCanvasLevel,
    NoCardsMatchFilter,
    NothingToUndo,
    NothingToRedo,
    GroupIsEmpty { label: String },
    NoOutgoingPath { title: String },
    NotInAGroup { title: String },
    NoConnection { forward: bool, ordinal: Option<u32> },
    Reopening,
    Loading,
}

impl From<CanvasStatusNote> for core::a11y::CanvasStatusNote {
    fn from(n: CanvasStatusNote) -> Self {
        use CanvasStatusNote as F;
        use core::a11y::CanvasStatusNote as C;
        match n {
            F::NothingSelected => C::NothingSelected,
            F::NoMarks => C::NoMarks,
            F::NotAGroup => C::NotAGroup,
            F::NotATextCard => C::NotATextCard,
            F::NotAFileCard => C::NotAFileCard,
            F::NoGroups => C::NoGroups,
            F::NoNotesInVault => C::NoNotesInVault,
            F::NoMediaInVault => C::NoMediaInVault,
            F::NoFilesToPointAt => C::NoFilesToPointAt,
            F::OnlyTextCardsConvert => C::OnlyTextCardsConvert,
            F::NoConnections => C::NoConnections,
            F::PickOutsideMovingSet => C::PickOutsideMovingSet,
            F::PickDifferentTarget => C::PickDifferentTarget,
            F::NoChanges => C::NoChanges,
            F::NotReadable => C::NotReadable,
            F::Empty => C::Empty,
            F::EndOfCanvas => C::EndOfCanvas,
            F::StartOfCanvas => C::StartOfCanvas,
            F::AtCanvasLevel => C::AtCanvasLevel,
            F::NoCardsMatchFilter => C::NoCardsMatchFilter,
            F::NothingToUndo => C::NothingToUndo,
            F::NothingToRedo => C::NothingToRedo,
            F::GroupIsEmpty { label } => C::GroupIsEmpty { label },
            F::NoOutgoingPath { title } => C::NoOutgoingPath { title },
            F::NotInAGroup { title } => C::NotInAGroup { title },
            F::NoConnection { forward, ordinal } => C::NoConnection { forward, ordinal },
            F::Reopening => C::Reopening,
            F::Loading => C::Loading,
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasBlockedReason`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasBlockedReason {
    ModeBusy,
    UndoBlocked,
    RedoBlocked,
    UndoQuarantined,
    RedoQuarantined,
    LinkOpenFailed,
    AlignWouldOverlap,
    NotAUrl,
    CardTextUnreadable,
    NotePathMustEndInMd,
    NoFreeSpaceInGroup { label: String },
    NotePathExists { path: String, on_disk: bool },
    NoteReadFailed { message: String },
    NoteCreateFailed { path: String, message: String },
    NoteRetargetFailed { path: String, message: String },
    HeadingNotFound { heading: String, filename: String },
    ReopenFailed { message: String },
    FileTypeNotOpenable { target: String },
}

impl From<CanvasBlockedReason> for core::a11y::CanvasBlockedReason {
    fn from(r: CanvasBlockedReason) -> Self {
        use CanvasBlockedReason as F;
        use core::a11y::CanvasBlockedReason as C;
        match r {
            F::ModeBusy => C::ModeBusy,
            F::UndoBlocked => C::UndoBlocked,
            F::RedoBlocked => C::RedoBlocked,
            F::UndoQuarantined => C::UndoQuarantined,
            F::RedoQuarantined => C::RedoQuarantined,
            F::LinkOpenFailed => C::LinkOpenFailed,
            F::AlignWouldOverlap => C::AlignWouldOverlap,
            F::NotAUrl => C::NotAUrl,
            F::CardTextUnreadable => C::CardTextUnreadable,
            F::NotePathMustEndInMd => C::NotePathMustEndInMd,
            F::NoFreeSpaceInGroup { label } => C::NoFreeSpaceInGroup { label },
            F::NotePathExists { path, on_disk } => C::NotePathExists { path, on_disk },
            F::NoteReadFailed { message } => C::NoteReadFailed { message },
            F::NoteCreateFailed { path, message } => C::NoteCreateFailed { path, message },
            F::NoteRetargetFailed { path, message } => C::NoteRetargetFailed { path, message },
            F::HeadingNotFound { heading, filename } => C::HeadingNotFound { heading, filename },
            F::ReopenFailed { message } => C::ReopenFailed { message },
            F::FileTypeNotOpenable { target } => C::FileTypeNotOpenable { target },
        }
    }
}

/// FFI mirror of [`core::a11y::CanvasA11yEvent`] — the canvas family,
/// nested so one engine costs one top-level `A11yEvent` variant
/// (uniffi caps an enum at 256).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasA11yEvent {
    CanvasMovedTo {
        verbosity: CanvasVerbosity,
        kind_label: String,
        title: String,
        ordinal_n: u32,
        total_m: u32,
        container: Option<String>,
        connection_count: u32,
        color_name: Option<String>,
        marked: bool,
    },
    CanvasGroupEntered {
        label: String,
        count: u32,
    },
    CanvasGroupLeft {
        label: String,
    },
    CanvasConnectionTraversed {
        direction: CanvasEdgeDirection,
        kind_label: String,
        title: String,
        label: Option<String>,
    },
    CanvasTracePathEnd {
        titles: Vec<String>,
    },
    CanvasMoveRelative {
        descs: Vec<CanvasRelativeDesc>,
        overlap: Option<CanvasOverlapTransition>,
    },
    CanvasResizeGeometry {
        preset: Option<CanvasResizePreset>,
        width: u32,
        height: u32,
        overlap: Option<CanvasOverlapTransition>,
    },
    CanvasResizeClamped,
    CanvasModeEntered {
        mode: CanvasMode,
        object: CanvasModeObject,
    },
    CanvasModeRejected {
        active_mode: CanvasMode,
    },
    CanvasModeCommitted {
        verb: CanvasTransientVerb,
        object: CanvasModeObject,
    },
    CanvasModeEndedWithoutEffect {
        mode: CanvasMode,
    },
    CanvasModeCancelled {
        mode: CanvasMode,
        restoration: CanvasModeRestoration,
    },
    CanvasCreated {
        kind_label: String,
        title: String,
        relative: CanvasRelativeDesc,
    },
    CanvasFileCreated {
        name: String,
    },
    CanvasConnectedCardCreated {
        relative: CanvasRelativeDesc,
        origin_title: String,
    },
    CanvasConnected {
        from_title: String,
        to_title: String,
        label: Option<String>,
    },
    CanvasConnectionUpdated {
        label: Option<String>,
    },
    CanvasMovedIntoGroup {
        label: String,
    },
    CanvasRemovedFromGroup {
        label: String,
    },
    CanvasColorSet {
        title: String,
        color: Option<CanvasColor>,
    },
    CanvasRenamedGroup {
        label: String,
    },
    CanvasCardUpdated {
        title: String,
    },
    CanvasCardRetargeted {
        title: String,
        path: String,
    },
    CanvasCardPlaced {
        verb: CanvasPlaceVerb,
        title: String,
        relative: CanvasRelativeDesc,
    },
    CanvasCardAligned {
        title: String,
        target_title: String,
    },
    CanvasConvertedToNote {
        path: String,
    },
    CanvasDeleted {
        target: CanvasDeleteTarget,
        verbosity: CanvasVerbosity,
        undo_chord: String,
    },
    CanvasBulkMoved {
        count: u32,
        relative: CanvasRelativeDesc,
    },
    CanvasBulkColorSet {
        count: u32,
        color: Option<CanvasColor>,
    },
    CanvasGrouped {
        count: u32,
        label: String,
    },
    CanvasBulkDuplicated {
        count: u32,
    },
    CanvasMarkToggled {
        marked: bool,
        title: String,
        count: u32,
    },
    CanvasMarksCleared {
        count: u32,
    },
    CanvasFilterCount {
        matched: u32,
    },
    CanvasFilterCleared {
        total: u32,
    },
    CanvasZoom {
        context: Option<CanvasZoomContext>,
        percent: u32,
    },
    CanvasFollowSelectionToggled {
        following: bool,
    },
    CanvasViewportNoPane,
    CanvasSurfaceShown {
        surface: CanvasSurfaceKind,
    },
    CanvasHistoryApplied {
        verb: CanvasHistoryVerb,
        name: String,
    },
    CanvasUndoMenuTitle {
        verb: CanvasHistoryVerb,
        name: String,
    },
    CanvasHistoryQuarantinedTitle {
        verb: CanvasHistoryVerb,
    },
    CanvasStatus {
        note: CanvasStatusNote,
    },
    CanvasBlocked {
        reason: CanvasBlockedReason,
    },
    CanvasActionFailed {
        action: CanvasFailedAction,
        detail: String,
    },
    CanvasSaveConflict,
    CanvasFileNotFound {
        target: String,
    },
    CanvasOpened {
        title: String,
        target: CanvasOpenTarget,
    },
    CanvasMutationRefused {
        reason: CanvasMutationRefusal,
    },
    CanvasLoadedDegraded {
        skipped: u32,
    },
    CanvasLoadedReadOnly {
        available: u32,
    },
    CanvasEmptyOnboarding {
        new_card_chord: String,
        palette_chord: String,
    },
    CanvasWhereAmI {
        kind_label: String,
        title: String,
        group_path: Vec<String>,
        ordinal_n: u32,
        total_m: u32,
        connection_count: u32,
        in_count: u32,
        out_count: u32,
        color_name: Option<String>,
        marked: bool,
        mode: Option<CanvasMode>,
        filter: CanvasFilterState,
    },
}

impl From<CanvasA11yEvent> for core::a11y::CanvasA11yEvent {
    fn from(e: CanvasA11yEvent) -> Self {
        use CanvasA11yEvent as F;
        use core::a11y::CanvasA11yEvent as C;
        match e {
            F::CanvasMovedTo {
                verbosity,
                kind_label,
                title,
                ordinal_n,
                total_m,
                container,
                connection_count,
                color_name,
                marked,
            } => C::CanvasMovedTo {
                verbosity: verbosity.into(),
                kind_label,
                title,
                ordinal_n,
                total_m,
                container,
                connection_count,
                color_name,
                marked,
            },
            F::CanvasGroupEntered { label, count } => C::CanvasGroupEntered { label, count },
            F::CanvasGroupLeft { label } => C::CanvasGroupLeft { label },
            F::CanvasConnectionTraversed {
                direction,
                kind_label,
                title,
                label,
            } => C::CanvasConnectionTraversed {
                direction: direction.into(),
                kind_label,
                title,
                label,
            },
            F::CanvasTracePathEnd { titles } => C::CanvasTracePathEnd { titles },
            F::CanvasMoveRelative { descs, overlap } => C::CanvasMoveRelative {
                descs: descs.into_iter().map(Into::into).collect(),
                overlap: overlap.map(Into::into),
            },
            F::CanvasResizeGeometry {
                preset,
                width,
                height,
                overlap,
            } => C::CanvasResizeGeometry {
                preset: preset.map(Into::into),
                width,
                height,
                overlap: overlap.map(Into::into),
            },
            F::CanvasResizeClamped => C::CanvasResizeClamped,
            F::CanvasModeEntered { mode, object } => C::CanvasModeEntered {
                mode: mode.into(),
                object: object.into(),
            },
            F::CanvasModeRejected { active_mode } => C::CanvasModeRejected {
                active_mode: active_mode.into(),
            },
            F::CanvasModeCommitted { verb, object } => C::CanvasModeCommitted {
                verb: verb.into(),
                object: object.into(),
            },
            F::CanvasModeEndedWithoutEffect { mode } => {
                C::CanvasModeEndedWithoutEffect { mode: mode.into() }
            }
            F::CanvasModeCancelled { mode, restoration } => C::CanvasModeCancelled {
                mode: mode.into(),
                restoration: restoration.into(),
            },
            F::CanvasCreated {
                kind_label,
                title,
                relative,
            } => C::CanvasCreated {
                kind_label,
                title,
                relative: relative.into(),
            },
            F::CanvasFileCreated { name } => C::CanvasFileCreated { name },
            F::CanvasConnectedCardCreated {
                relative,
                origin_title,
            } => C::CanvasConnectedCardCreated {
                relative: relative.into(),
                origin_title,
            },
            F::CanvasConnected {
                from_title,
                to_title,
                label,
            } => C::CanvasConnected {
                from_title,
                to_title,
                label,
            },
            F::CanvasConnectionUpdated { label } => C::CanvasConnectionUpdated { label },
            F::CanvasMovedIntoGroup { label } => C::CanvasMovedIntoGroup { label },
            F::CanvasRemovedFromGroup { label } => C::CanvasRemovedFromGroup { label },
            F::CanvasColorSet { title, color } => C::CanvasColorSet {
                title,
                color: color.map(Into::into),
            },
            F::CanvasRenamedGroup { label } => C::CanvasRenamedGroup { label },
            F::CanvasCardUpdated { title } => C::CanvasCardUpdated { title },
            F::CanvasCardRetargeted { title, path } => C::CanvasCardRetargeted { title, path },
            F::CanvasCardPlaced {
                verb,
                title,
                relative,
            } => C::CanvasCardPlaced {
                verb: verb.into(),
                title,
                relative: relative.into(),
            },
            F::CanvasCardAligned {
                title,
                target_title,
            } => C::CanvasCardAligned {
                title,
                target_title,
            },
            F::CanvasConvertedToNote { path } => C::CanvasConvertedToNote { path },
            F::CanvasDeleted {
                target,
                verbosity,
                undo_chord,
            } => C::CanvasDeleted {
                target: target.into(),
                verbosity: verbosity.into(),
                undo_chord,
            },
            F::CanvasBulkMoved { count, relative } => C::CanvasBulkMoved {
                count,
                relative: relative.into(),
            },
            F::CanvasBulkColorSet { count, color } => C::CanvasBulkColorSet {
                count,
                color: color.map(Into::into),
            },
            F::CanvasGrouped { count, label } => C::CanvasGrouped { count, label },
            F::CanvasBulkDuplicated { count } => C::CanvasBulkDuplicated { count },
            F::CanvasMarkToggled {
                marked,
                title,
                count,
            } => C::CanvasMarkToggled {
                marked,
                title,
                count,
            },
            F::CanvasMarksCleared { count } => C::CanvasMarksCleared { count },
            F::CanvasFilterCount { matched } => C::CanvasFilterCount { matched },
            F::CanvasFilterCleared { total } => C::CanvasFilterCleared { total },
            F::CanvasZoom { context, percent } => C::CanvasZoom {
                context: context.map(Into::into),
                percent,
            },
            F::CanvasFollowSelectionToggled { following } => {
                C::CanvasFollowSelectionToggled { following }
            }
            F::CanvasViewportNoPane => C::CanvasViewportNoPane,
            F::CanvasSurfaceShown { surface } => C::CanvasSurfaceShown {
                surface: surface.into(),
            },
            F::CanvasHistoryApplied { verb, name } => C::CanvasHistoryApplied {
                verb: verb.into(),
                name,
            },
            F::CanvasUndoMenuTitle { verb, name } => C::CanvasUndoMenuTitle {
                verb: verb.into(),
                name,
            },
            F::CanvasHistoryQuarantinedTitle { verb } => {
                C::CanvasHistoryQuarantinedTitle { verb: verb.into() }
            }
            F::CanvasStatus { note } => C::CanvasStatus { note: note.into() },
            F::CanvasBlocked { reason } => C::CanvasBlocked {
                reason: reason.into(),
            },
            F::CanvasActionFailed { action, detail } => C::CanvasActionFailed {
                action: action.into(),
                detail,
            },
            F::CanvasSaveConflict => C::CanvasSaveConflict,
            F::CanvasFileNotFound { target } => C::CanvasFileNotFound { target },
            F::CanvasOpened { title, target } => C::CanvasOpened {
                title,
                target: target.into(),
            },
            F::CanvasMutationRefused { reason } => C::CanvasMutationRefused {
                reason: reason.into(),
            },
            F::CanvasLoadedDegraded { skipped } => C::CanvasLoadedDegraded { skipped },
            F::CanvasLoadedReadOnly { available } => C::CanvasLoadedReadOnly { available },
            F::CanvasEmptyOnboarding {
                new_card_chord,
                palette_chord,
            } => C::CanvasEmptyOnboarding {
                new_card_chord,
                palette_chord,
            },
            F::CanvasWhereAmI {
                kind_label,
                title,
                group_path,
                ordinal_n,
                total_m,
                connection_count,
                in_count,
                out_count,
                color_name,
                marked,
                mode,
                filter,
            } => C::CanvasWhereAmI {
                kind_label,
                title,
                group_path,
                ordinal_n,
                total_m,
                connection_count,
                in_count,
                out_count,
                color_name,
                marked,
                mode: mode.map(Into::into),
                filter: filter.into(),
            },
        }
    }
}

// --- Graph announcement vocabulary mirrors (W6-2 PR 0a, #746) --------------
// 1:1 with `core::a11y`'s graph family (contracts doc 35_graph_contracts.md
// 0a-2b). No logic here — every conversion is a field-for-field move.

/// FFI mirror of [`core::a11y::GraphVerbosity`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphVerbosity {
    Terse,
    Standard,
    Verbose,
}

impl From<core::a11y::GraphVerbosity> for GraphVerbosity {
    fn from(v: core::a11y::GraphVerbosity) -> Self {
        use core::a11y::GraphVerbosity as C;
        match v {
            C::Terse => GraphVerbosity::Terse,
            C::Standard => GraphVerbosity::Standard,
            C::Verbose => GraphVerbosity::Verbose,
        }
    }
}

impl From<GraphVerbosity> for core::a11y::GraphVerbosity {
    fn from(v: GraphVerbosity) -> Self {
        use core::a11y::GraphVerbosity as C;
        match v {
            GraphVerbosity::Terse => C::Terse,
            GraphVerbosity::Standard => C::Standard,
            GraphVerbosity::Verbose => C::Verbose,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphRowCopy`]; `kind` is the graph
/// surface's own [`GraphNodeKind`], travelling back through the reverse
/// mapping (0aD-4).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct GraphRowCopy {
    pub label: String,
    pub kind: GraphNodeKind,
    pub in_links: u32,
    pub out_links: u32,
    pub references: u32,
    pub embed: bool,
}

impl From<GraphRowCopy> for core::a11y::GraphRowCopy {
    fn from(r: GraphRowCopy) -> Self {
        core::a11y::GraphRowCopy {
            label: r.label,
            kind: r.kind.into(),
            in_links: r.in_links,
            out_links: r.out_links,
            references: r.references,
            embed: r.embed,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphPresetOutcome`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum GraphPresetOutcome {
    Orphans { count: u64 },
    Unresolved { count: u64 },
    MostLinked { label: String, in_links: u32 },
    NoNotesToRank,
}

impl From<GraphPresetOutcome> for core::a11y::GraphPresetOutcome {
    fn from(o: GraphPresetOutcome) -> Self {
        use GraphPresetOutcome as F;
        use core::a11y::GraphPresetOutcome as C;
        match o {
            F::Orphans { count } => C::Orphans { count },
            F::Unresolved { count } => C::Unresolved { count },
            F::MostLinked { label, in_links } => C::MostLinked { label, in_links },
            F::NoNotesToRank => C::NoNotesToRank,
        }
    }
}

/// Core → FFI for the outcome `graph_preset_outcome` answers (W6-2 PR C).
impl From<core::a11y::GraphPresetOutcome> for GraphPresetOutcome {
    fn from(o: core::a11y::GraphPresetOutcome) -> Self {
        use GraphPresetOutcome as F;
        use core::a11y::GraphPresetOutcome as C;
        match o {
            C::Orphans { count } => F::Orphans { count },
            C::Unresolved { count } => F::Unresolved { count },
            C::MostLinked { label, in_links } => F::MostLinked { label, in_links },
            C::NoNotesToRank => F::NoNotesToRank,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphForceControl`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphForceControl {
    Center,
    Repel,
    Link,
    LinkDistance,
}

impl From<GraphForceControl> for core::a11y::GraphForceControl {
    fn from(c: GraphForceControl) -> Self {
        use core::a11y::GraphForceControl as C;
        match c {
            GraphForceControl::Center => C::Center,
            GraphForceControl::Repel => C::Repel,
            GraphForceControl::Link => C::Link,
            GraphForceControl::LinkDistance => C::LinkDistance,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphSurfaceMode`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum GraphSurfaceMode {
    Table,
    Diagram,
}

impl From<core::a11y::GraphSurfaceMode> for GraphSurfaceMode {
    fn from(m: core::a11y::GraphSurfaceMode) -> Self {
        use core::a11y::GraphSurfaceMode as C;
        match m {
            C::Table => GraphSurfaceMode::Table,
            C::Diagram => GraphSurfaceMode::Diagram,
        }
    }
}

impl From<GraphSurfaceMode> for core::a11y::GraphSurfaceMode {
    fn from(m: GraphSurfaceMode) -> Self {
        use core::a11y::GraphSurfaceMode as C;
        match m {
            GraphSurfaceMode::Table => C::Table,
            GraphSurfaceMode::Diagram => C::Diagram,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphWhereAmISelection`]. `NoSelection`
/// rather than `None`: the generated Swift `.none` would collide with
/// `Optional.none` (the canvas's `Unstated` precedent).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum GraphWhereAmISelection {
    Node { row: GraphRowCopy, component: u32 },
    NoSelection,
}

impl From<GraphWhereAmISelection> for core::a11y::GraphWhereAmISelection {
    fn from(s: GraphWhereAmISelection) -> Self {
        use GraphWhereAmISelection as F;
        use core::a11y::GraphWhereAmISelection as C;
        match s {
            F::Node { row, component } => C::Node {
                row: row.into(),
                component,
            },
            F::NoSelection => C::NoSelection,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphWhereAmIFilter`] — the closed set of
/// host-reachable filter states (contracts doc design B(i)).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum GraphWhereAmIFilter {
    Normal {
        orphans_only: bool,
        attachments_shown: bool,
        ghosts_shown: bool,
    },
    UnresolvedOnly,
}

impl From<GraphWhereAmIFilter> for core::a11y::GraphWhereAmIFilter {
    fn from(f: GraphWhereAmIFilter) -> Self {
        use GraphWhereAmIFilter as F;
        use core::a11y::GraphWhereAmIFilter as C;
        match f {
            F::Normal {
                orphans_only,
                attachments_shown,
                ghosts_shown,
            } => C::Normal {
                orphans_only,
                attachments_shown,
                ghosts_shown,
            },
            F::UnresolvedOnly => C::UnresolvedOnly,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphStatusNote`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum GraphStatusNote {
    Opened,
    AlreadyOpen,
    ConnectionsPanel,
    NoteCreated { name: String },
    NoConnections,
    LoadingConnections,
}

impl From<GraphStatusNote> for core::a11y::GraphStatusNote {
    fn from(n: GraphStatusNote) -> Self {
        use GraphStatusNote as F;
        use core::a11y::GraphStatusNote as C;
        match n {
            F::Opened => C::Opened,
            F::AlreadyOpen => C::AlreadyOpen,
            F::ConnectionsPanel => C::ConnectionsPanel,
            F::NoteCreated { name } => C::NoteCreated { name },
            F::NoConnections => C::NoConnections,
            F::LoadingConnections => C::LoadingConnections,
        }
    }
}

/// FFI mirror of [`core::a11y::GraphBlockedReason`].
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum GraphBlockedReason {
    LoadFailed { message: String },
    ConnectionsLoadFailed { message: String },
    NoteCreateFailed { message: String },
}

impl From<GraphBlockedReason> for core::a11y::GraphBlockedReason {
    fn from(r: GraphBlockedReason) -> Self {
        use GraphBlockedReason as F;
        use core::a11y::GraphBlockedReason as C;
        match r {
            F::LoadFailed { message } => C::LoadFailed { message },
            F::ConnectionsLoadFailed { message } => C::ConnectionsLoadFailed { message },
            F::NoteCreateFailed { message } => C::NoteCreateFailed { message },
        }
    }
}

/// FFI mirror of [`core::a11y::GraphA11yEvent`] — the graph family,
/// nested so one engine costs one top-level `A11yEvent` variant.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum GraphA11yEvent {
    GraphRow {
        verbosity: GraphVerbosity,
        row: GraphRowCopy,
    },
    GraphReRooted {
        label: String,
    },
    GraphSnapshotSummary {
        counts: GraphSnapshotCounts,
    },
    GraphNeighborhoodSummary {
        counts: GraphNeighborhoodCounts,
    },
    GraphPreset {
        outcome: GraphPresetOutcome,
    },
    GraphFilterCount {
        shown: u32,
        total: u32,
    },
    GraphForceValue {
        control: GraphForceControl,
        percent: u32,
    },
    GraphLayoutSettled,
    GraphPinned {
        pinned: bool,
    },
    GraphZoom {
        fit: bool,
        percent: u32,
    },
    GraphMode {
        mode: GraphSurfaceMode,
    },
    GraphWhereAmI {
        selection: GraphWhereAmISelection,
        /// The diagram's clause; `None` is the table's readback (W6-2
        /// PR C, 0a-2b as amended — CD-24).
        zoom_percent: Option<u32>,
        filter: GraphWhereAmIFilter,
        name_filter: Option<String>,
    },
    GraphTierEntered,
    GraphTierSummary {
        count: u32,
    },
    GraphNeighborsContent {
        labels: Vec<String>,
    },
    GraphStatus {
        note: GraphStatusNote,
    },
    GraphBlocked {
        reason: GraphBlockedReason,
    },
}

impl From<GraphA11yEvent> for core::a11y::GraphA11yEvent {
    fn from(e: GraphA11yEvent) -> Self {
        use GraphA11yEvent as F;
        use core::a11y::GraphA11yEvent as C;
        match e {
            F::GraphRow { verbosity, row } => C::GraphRow {
                verbosity: verbosity.into(),
                row: row.into(),
            },
            F::GraphReRooted { label } => C::GraphReRooted { label },
            F::GraphSnapshotSummary { counts } => C::GraphSnapshotSummary {
                counts: counts.into(),
            },
            F::GraphNeighborhoodSummary { counts } => C::GraphNeighborhoodSummary {
                counts: counts.into(),
            },
            F::GraphPreset { outcome } => C::GraphPreset {
                outcome: outcome.into(),
            },
            F::GraphFilterCount { shown, total } => C::GraphFilterCount { shown, total },
            F::GraphForceValue { control, percent } => C::GraphForceValue {
                control: control.into(),
                percent,
            },
            F::GraphLayoutSettled => C::GraphLayoutSettled,
            F::GraphPinned { pinned } => C::GraphPinned { pinned },
            F::GraphZoom { fit, percent } => C::GraphZoom { fit, percent },
            F::GraphMode { mode } => C::GraphMode { mode: mode.into() },
            F::GraphWhereAmI {
                selection,
                zoom_percent,
                filter,
                name_filter,
            } => C::GraphWhereAmI {
                selection: selection.into(),
                zoom_percent,
                filter: filter.into(),
                name_filter,
            },
            F::GraphTierEntered => C::GraphTierEntered,
            F::GraphTierSummary { count } => C::GraphTierSummary { count },
            F::GraphNeighborsContent { labels } => C::GraphNeighborsContent { labels },
            F::GraphStatus { note } => C::GraphStatus { note: note.into() },
            F::GraphBlocked { reason } => C::GraphBlocked {
                reason: reason.into(),
            },
        }
    }
}

impl From<A11yEvent> for core::a11y::A11yEvent {
    fn from(e: A11yEvent) -> Self {
        use A11yEvent as F;
        use core::a11y::A11yEvent as C;
        match e {
            F::FilesRegionFocused => C::FilesRegionFocused,
            F::LeafPanelShown { title } => C::LeafPanelShown { title },
            F::ShellRegionFocused { region } => C::ShellRegionFocused {
                region: region.into(),
            },
            F::EditorPaneFocused {
                ordinal,
                total,
                title,
                prefix,
            } => C::EditorPaneFocused {
                ordinal,
                total,
                title,
                prefix,
            },
            F::TabFocused {
                prefix,
                filename,
                index,
                count,
            } => C::TabFocused {
                prefix,
                filename,
                index,
                count,
            },
            F::TabClosed {
                closed_title,
                successor,
            } => C::TabClosed {
                closed_title,
                successor,
            },
            F::NoSplitPanesToResize => C::NoSplitPanesToResize,
            F::PaneResized { percent } => C::PaneResized { percent },
            F::SidebarResized {
                sidebar,
                width,
                limit,
            } => C::SidebarResized {
                sidebar: sidebar.into(),
                width,
                limit: limit.map(Into::into),
            },
            F::GraphOpensSinglePane => C::GraphOpensSinglePane,
            F::RightPaneShown => C::RightPaneShown,
            F::RightPaneHidden => C::RightPaneHidden,
            F::FilesSidebarShown => C::FilesSidebarShown,
            F::FilesSidebarHidden => C::FilesSidebarHidden,
            F::HistoryPanelShown => C::HistoryPanelShown,
            F::ReopenTargetMissing { filename } => C::ReopenTargetMissing { filename },
            F::FileReopenFailed { filename, detail } => C::FileReopenFailed { filename, detail },
            F::ReopenedFile { filename } => C::ReopenedFile { filename },
            F::ReopenedNamed { name } => C::ReopenedNamed { name },
            F::ReopenedGraph => C::ReopenedGraph,
            F::VaultOpened {
                vault_title,
                sidebar_notice,
            } => C::VaultOpened {
                vault_title,
                sidebar_notice,
            },
            F::RemovedRecentVault { display_name } => C::RemovedRecentVault { display_name },
            F::WelcomeShown { recent_vault_count } => C::WelcomeShown { recent_vault_count },
            F::CommandPaletteNeedsVault => C::CommandPaletteNeedsVault,
            F::SearchNeedsVault => C::SearchNeedsVault,
            F::VaultScanStarted { total_files } => C::VaultScanStarted { total_files },
            F::VaultScanProgress { indexed, total } => C::VaultScanProgress { indexed, total },
            F::VaultScanFinished {
                files_seen,
                files_changed,
            } => C::VaultScanFinished {
                files_seen,
                files_changed,
            },
            F::VaultRescanFinished {
                reason,
                changed,
                removed,
            } => C::VaultRescanFinished {
                reason: reason.into(),
                changed,
                removed,
            },
            F::VaultRescanFinishedUncounted {
                reason,
                changed,
                removed,
            } => C::VaultRescanFinishedUncounted {
                reason: reason.into(),
                changed,
                removed,
            },
            F::VaultRescanIncomplete { errors } => C::VaultRescanIncomplete { errors },
            F::SearchResultsSummary { count } => C::SearchResultsSummary { count },
            F::SearchFailed { message } => C::SearchFailed { message },
            F::SearchResultOpened {
                filename,
                line,
                snippet,
            } => C::SearchResultOpened {
                filename,
                line,
                snippet,
            },
            F::ExternalLinkUnsupported { target } => C::ExternalLinkUnsupported { target },
            F::ExternalLinkOpened => C::ExternalLinkOpened,
            F::ExternalLinkFailed { target } => C::ExternalLinkFailed { target },
            F::LinkUnresolved { target } => C::LinkUnresolved { target },
            F::HelpOpened => C::HelpOpened,
            F::HelpFailed => C::HelpFailed,
            F::InternalNavigated { kind, filename } => C::InternalNavigated { kind, filename },
            F::CitationNotLoaded => C::CitationNotLoaded,
            F::NoResolvedEmbedAtCursor => C::NoResolvedEmbedAtCursor,
            F::NoEmbedAtCursor => C::NoEmbedAtCursor,
            F::NothingToActivateAtCursor => C::NothingToActivateAtCursor,
            F::HeadingNotFound => C::HeadingNotFound,
            F::HeadingScrollFailed { heading } => C::HeadingScrollFailed { heading },
            F::ScrolledToHeading { heading } => C::ScrolledToHeading { heading },
            F::ScrolledToLine { filename, line } => C::ScrolledToLine { filename, line },
            F::OpenedAtLine { filename, line } => C::OpenedAtLine { filename, line },
            F::OpenedFile { filename } => C::OpenedFile { filename },
            F::ShowingNote { display_name } => C::ShowingNote { display_name },
            F::CitationPopoverShown { speech } => C::CitationPopoverShown { speech },
            F::EmbedPreviewShown { target, resolved } => C::EmbedPreviewShown {
                target,
                resolved: resolved.into(),
            },
            F::EmbedPreviewUnavailable { target, reason } => C::EmbedPreviewUnavailable {
                target,
                reason: reason.into(),
            },
            F::CitationSummaryShown { citations, sources } => {
                C::CitationSummaryShown { citations, sources }
            }
            F::CitationDetailsShown { title } => C::CitationDetailsShown { title },
            F::CitationDetailsUnresolved { key } => C::CitationDetailsUnresolved { key },
            F::TaskToggleUnsaved { filename } => C::TaskToggleUnsaved { filename },
            F::TaskToggleConflict { filename } => C::TaskToggleConflict { filename },
            F::TaskToggled { completed } => C::TaskToggled { completed },
            F::TaskToggleFailed { detail } => C::TaskToggleFailed { detail },
            F::TaskToggledUnindexed { completed, detail } => {
                C::TaskToggledUnindexed { completed, detail }
            }
            F::TasksReviewShown { filter_name } => C::TasksReviewShown { filter_name },
            F::TasksFilterSet { filter_name } => C::TasksFilterSet { filter_name },
            F::NoteSaved { filename } => C::NoteSaved { filename },
            F::SaveConflict { filename } => C::SaveConflict { filename },
            F::NoteSaveBlocked { filename, detail } => C::NoteSaveBlocked { filename, detail },
            F::NoteSaveConflict { filename } => C::NoteSaveConflict { filename },
            F::CreatePublishedUnindexed { name, reason } => {
                C::CreatePublishedUnindexed { name, reason }
            }
            F::RestoredVersionFrom { formatted_date } => C::RestoredVersionFrom { formatted_date },
            F::RestoredFile { filename } => C::RestoredFile { filename },
            F::RestoredFileAs {
                source_name,
                filename,
            } => C::RestoredFileAs {
                source_name,
                filename,
            },
            F::PrintNeedsNote => C::PrintNeedsNote,
            F::PrintDialogOpened { name } => C::PrintDialogOpened { name },
            F::BatchCheckStarted {
                formatted_count,
                action_name,
            } => C::BatchCheckStarted {
                formatted_count,
                action_name,
            },
            F::SelectionCopied => C::SelectionCopied,
            F::SidebarSettingsStillDefaults { detail } => {
                C::SidebarSettingsStillDefaults { detail }
            }
            F::SidebarSettingsReloadedStaleRefs => C::SidebarSettingsReloadedStaleRefs,
            F::SidebarSettingsReloaded => C::SidebarSettingsReloaded,
            F::ImportFinished {
                copied_files,
                copied_folders,
                moved_items,
                reconciled_items,
                destination,
                cancelled,
                not_imported,
                warnings,
                stopped_at_entry_limit,
            } => C::ImportFinished {
                copied_files,
                copied_folders,
                moved_items,
                reconciled_items,
                destination,
                cancelled,
                not_imported,
                warnings,
                stopped_at_entry_limit,
            },
            F::ImportCancelling => C::ImportCancelling,
            F::VaultClosed => C::VaultClosed,
            F::VaultClosedAllSaved => C::VaultClosedAllSaved,
            F::VaultClosedChangesDiscarded => C::VaultClosedChangesDiscarded,
            F::PropertiesUpdated => C::PropertiesUpdated,
            F::PropertyChanged { key, deleted } => C::PropertyChanged { key, deleted },
            F::PropertyEditConflict { filename } => C::PropertyEditConflict { filename },
            F::PropertiesSourceRejected { reason } => C::PropertiesSourceRejected { reason },
            F::PropertyEditFailed { detail } => C::PropertyEditFailed { detail },
            F::PropertiesReloaded => C::PropertiesReloaded,
            F::PropertiesReloadedBodyChanged => C::PropertiesReloadedBodyChanged,
            F::NoteChangedAgain { detail } => C::NoteChangedAgain { detail },
            F::PropertiesReloadFailed { reason } => C::PropertiesReloadFailed { reason },
            F::PropertyRetainedCopied => C::PropertyRetainedCopied,
            F::PropertyRecoveryUnverified { display_name } => {
                C::PropertyRecoveryUnverified { display_name }
            }
            F::PropertyRetainedDiscarded => C::PropertyRetainedDiscarded,
            F::PropertyRetainedReapplyFailed { detail } => {
                C::PropertyRetainedReapplyFailed { detail }
            }
            F::PropertyReloadStillFailed { reason } => C::PropertyReloadStillFailed { reason },
            F::PropertyLoadCurrentFailed { reason } => C::PropertyLoadCurrentFailed { reason },
            F::AddPropertySheetShown => C::AddPropertySheetShown,
            F::SourceChangesDiscarded => C::SourceChangesDiscarded,
            F::BulkRenameSheetShown => C::BulkRenameSheetShown,
            F::RenameReloadFailed { detail } => C::RenameReloadFailed { detail },
            F::RenameFailed { detail } => C::RenameFailed { detail },
            F::RenameSummary {
                applied,
                renamed,
                skipped,
                failed,
            } => C::RenameSummary {
                applied,
                renamed,
                skipped,
                failed,
            },
            F::DuplicateFilesOnly => C::DuplicateFilesOnly,
            F::MathSpeechStyle { name } => C::MathSpeechStyle { name },
            F::MathVerbosity { name } => C::MathVerbosity { name },
            F::MathBrailleCode { name } => C::MathBrailleCode { name },
            F::CodePreambleVerbosity { name } => C::CodePreambleVerbosity { name },
            F::EditorTextSize { percent } => C::EditorTextSize { percent },
            F::SpellCheckToggled { enabled } => C::SpellCheckToggled { enabled },
            F::CitationStyleChanged { title } => C::CitationStyleChanged { title },
            F::CitationsCount { count } => C::CitationsCount { count },
            F::OutlineCount { count } => C::OutlineCount { count },
            F::FileListCount { count, scope_tag } => C::FileListCount { count, scope_tag },
            F::SidebarFilterCleared => C::SidebarFilterCleared,
            F::ItemsSelected { count } => C::ItemsSelected { count },
            F::NoItemsSelected => C::NoItemsSelected,
            F::TreeFolderSelected { name } => C::TreeFolderSelected { name },
            F::RowSelected { name } => C::RowSelected { name },
            F::SwitcherRecentCount { count } => C::SwitcherRecentCount { count },
            F::SwitcherNoMatches { query } => C::SwitcherNoMatches { query },
            F::SwitcherMatchCount { count, query } => C::SwitcherMatchCount { count, query },
            F::PaletteCommandSelected {
                label,
                disabled_reason,
            } => C::PaletteCommandSelected {
                label,
                disabled_reason,
            },
            F::PaletteFilterCount { count, query } => C::PaletteFilterCount { count, query },
            F::PaletteCommandFailed { label, detail } => C::PaletteCommandFailed { label, detail },
            F::PaletteCommandNotFound { id } => C::PaletteCommandNotFound { id },
            F::PaletteCommandUnavailable { reason } => C::PaletteCommandUnavailable { reason },
            F::WorkStillRunning { work } => C::WorkStillRunning { work: work.into() },
            F::PaletteChoicesOpened { prompt, current } => {
                C::PaletteChoicesOpened { prompt, current }
            }
            F::PaletteChoiceSelected { label, is_current } => {
                C::PaletteChoiceSelected { label, is_current }
            }
            F::PaletteChoiceFilterCount { count, query } => {
                C::PaletteChoiceFilterCount { count, query }
            }
            F::ThemeChosen { label } => C::ThemeChosen { label },
            F::AccentChosen { label } => C::AccentChosen { label },
            F::SettingsSheetShown => C::SettingsSheetShown,
            F::RecentSearchFocused { query } => C::RecentSearchFocused { query },
            F::QuickSwitcherCount { count, query } => C::QuickSwitcherCount { count, query },
            F::BaseViewMode { mode } => C::BaseViewMode { mode },
            F::BaseViewSwitcher { view_count } => C::BaseViewSwitcher { view_count },
            F::BasesNewQueryBuilder => C::BasesNewQueryBuilder,
            F::BasesEditingFilters { view_name } => C::BasesEditingFilters { view_name },
            F::BasesFiltersOpenFailed { detail } => C::BasesFiltersOpenFailed { detail },
            F::BasesPreviewFailed { detail } => C::BasesPreviewFailed { detail },
            F::BasesBuilderSaved => C::BasesBuilderSaved,
            F::BasesViewSaveFailed { detail } => C::BasesViewSaveFailed { detail },
            F::BasesSavedQueryNameNeeded => C::BasesSavedQueryNameNeeded,
            F::BasesSavedQueryCreated { name } => C::BasesSavedQueryCreated { name },
            F::BasesSavedQueryCreateFailed { detail } => C::BasesSavedQueryCreateFailed { detail },
            F::BasesSavedQueryUpdated { name } => C::BasesSavedQueryUpdated { name },
            F::BasesSavedQueryUpdateFailed { detail } => C::BasesSavedQueryUpdateFailed { detail },
            F::BasesViewSelected { name } => C::BasesViewSelected { name },
            F::BasesSortSaveFailed { detail } => C::BasesSortSaveFailed { detail },
            F::BaseRefreshed => C::BaseRefreshed,
            F::BaseWhereAmI {
                base,
                view,
                quick_filter,
            } => C::BaseWhereAmI {
                base,
                view,
                quick_filter,
            },
            F::BaseResultsPopover {
                audio_summary,
                where_am_i,
            } => C::BaseResultsPopover {
                audio_summary,
                where_am_i,
            },
            F::BaseQuickFilterResult { shown, total } => C::BaseQuickFilterResult { shown, total },
            F::BaseRowReorderRefused { label } => C::BaseRowReorderRefused { label },
            F::BaseRowReorderAtBoundary { label, at_first } => {
                C::BaseRowReorderAtBoundary { label, at_first }
            }
            F::BaseRowReorderMoved {
                label,
                moved_up,
                position,
                count,
            } => C::BaseRowReorderMoved {
                label,
                moved_up,
                position,
                count,
            },
            F::BaseQueryPreviewIdle => C::BaseQueryPreviewIdle,
            F::BaseQueryPreviewLoading => C::BaseQueryPreviewLoading,
            F::BaseQueryPreviewReady {
                audio_summary,
                first_result,
            } => C::BaseQueryPreviewReady {
                audio_summary,
                first_result,
            },
            F::BaseQueryPreviewFailed { detail } => C::BaseQueryPreviewFailed { detail },
            F::BaseSortedByColumn { column, ascending } => {
                C::BaseSortedByColumn { column, ascending }
            }
            F::BaseSortSavedToView { column, ascending } => {
                C::BaseSortSavedToView { column, ascending }
            }
            F::BasesSavedQueryReferenceMissing { reference } => {
                C::BasesSavedQueryReferenceMissing { reference }
            }
            F::BasesSavedQueryMissing => C::BasesSavedQueryMissing,
            F::BasesQueriesRefreshFailed { detail } => C::BasesQueriesRefreshFailed { detail },
            F::BasesSavedQueryEditing { name } => C::BasesSavedQueryEditing { name },
            F::BasesSavedQueryEditFailed { detail } => C::BasesSavedQueryEditFailed { detail },
            F::BasesSavedQueryRenameNameNeeded => C::BasesSavedQueryRenameNameNeeded,
            F::BasesSavedQueryRenamed { name } => C::BasesSavedQueryRenamed { name },
            F::BasesSavedQueryRenameFailed { detail } => C::BasesSavedQueryRenameFailed { detail },
            F::BasesSavedQueryDeleted => C::BasesSavedQueryDeleted,
            F::BasesSavedQueryDeleteFailed { detail } => C::BasesSavedQueryDeleteFailed { detail },
            F::BasesSavedQueryExportPathNeeded => C::BasesSavedQueryExportPathNeeded,
            F::BasesSavedQueryExported { name } => C::BasesSavedQueryExported { name },
            F::BasesSavedQueryExportFailed { detail } => C::BasesSavedQueryExportFailed { detail },
            F::BasesPathOutsideVault => C::BasesPathOutsideVault,
            F::BasesDashboardNameNeeded => C::BasesDashboardNameNeeded,
            F::BasesDashboardSaved { name } => C::BasesDashboardSaved { name },
            F::BasesDashboardSaveFailed { detail } => C::BasesDashboardSaveFailed { detail },
            F::BasesDashboardUpdated { name } => C::BasesDashboardUpdated { name },
            F::BasesDashboardUpdateFailed { detail } => C::BasesDashboardUpdateFailed { detail },
            F::BasesDashboardSectionStale => C::BasesDashboardSectionStale,
            F::BasesDashboardSectionRemoveFailed { detail } => {
                C::BasesDashboardSectionRemoveFailed { detail }
            }
            F::BasesDashboardSectionReplaceFailed { detail } => {
                C::BasesDashboardSectionReplaceFailed { detail }
            }
            F::BasesDashboardDeleted => C::BasesDashboardDeleted,
            F::BasesDashboardDeleteFailed { detail } => C::BasesDashboardDeleteFailed { detail },
            F::BasesDashboardEditFailed { detail } => C::BasesDashboardEditFailed { detail },
            F::BasesDashboardMissing => C::BasesDashboardMissing,
            F::BasesDashboardLoadFailed { name, detail } => {
                C::BasesDashboardLoadFailed { name, detail }
            }
            F::BasesDockUpdatedForNote => C::BasesDockUpdatedForNote,
            F::BasesLinkCopied { name } => C::BasesLinkCopied { name },
            F::BasesBacklinksFor { name } => C::BasesBacklinksFor { name },
            F::BasesViewCopyNoActiveBase => C::BasesViewCopyNoActiveBase,
            F::BasesViewCopiedAsMarkdown => C::BasesViewCopiedAsMarkdown,
            F::BasesViewCopyFailed { detail } => C::BasesViewCopyFailed { detail },
            F::BasesRowSelectionNeeded => C::BasesRowSelectionNeeded,
            F::BasesNoEditableProperty => C::BasesNoEditableProperty,
            F::BasesCellReadOnly { file_metadata } => C::BasesCellReadOnly { file_metadata },
            F::BasesCellSaved { column, value } => C::BasesCellSaved { column, value },
            F::BasesCellCleared { column } => C::BasesCellCleared { column },
            F::BasesCellRowNoLongerMatches => C::BasesCellRowNoLongerMatches,
            F::BasesCellEditFailed { detail } => C::BasesCellEditFailed { detail },
            F::BasesCellEditCanceled => C::BasesCellEditCanceled,
            F::BasesViewExported => C::BasesViewExported,
            F::BasesViewExportFailed { detail } => C::BasesViewExportFailed { detail },
            F::BasesDataviewConverted => C::BasesDataviewConverted,
            F::BasesDataviewConversionSaveFailed { detail } => {
                C::BasesDataviewConversionSaveFailed { detail }
            }
            F::BasesQuickFilterChoiceCanceled { verb } => {
                C::BasesQuickFilterChoiceCanceled { verb }
            }
            F::BasesCellMustBeFiniteNumber => C::BasesCellMustBeFiniteNumber,
            F::BasesCellMustBeWholeNumber => C::BasesCellMustBeWholeNumber,
            F::BasesCellMustBeFiniteDecimal => C::BasesCellMustBeFiniteDecimal,
            F::BasesCellMustBeBoolean => C::BasesCellMustBeBoolean,
            F::BasesCellMustBeDate => C::BasesCellMustBeDate,
            F::BasesRefreshUpdated { audio_summary } => C::BasesRefreshUpdated { audio_summary },
            F::DataviewConversionFailed { detail } => C::DataviewConversionFailed { detail },
            F::CitationInsertUnavailable => C::CitationInsertUnavailable,
            F::CitationWalkThrough => C::CitationWalkThrough,
            F::CodeCopied => C::CodeCopied,
            F::ReadingNavNoTarget { target, forward } => C::ReadingNavNoTarget {
                target: target.into(),
                forward,
            },
            F::ReadingNavLanded { target, text } => C::ReadingNavLanded {
                target: target.into(),
                text,
            },
            F::MathSourceSpoken { source } => C::MathSourceSpoken { source },
            F::DiagramSourceSpoken { source } => C::DiagramSourceSpoken { source },
            F::ReadingCalloutToggled { collapsed } => C::ReadingCalloutToggled { collapsed },
            F::GridSorted { column, ascending } => C::GridSorted { column, ascending },
            F::GridRowMoved {
                description,
                focused_cell,
            } => C::GridRowMoved {
                description,
                focused_cell,
            },
            F::GridCellMoved { column, value } => C::GridCellMoved { column, value },
            F::GridGroup {
                label,
                row_count,
                summary,
            } => C::GridGroup {
                label,
                row_count,
                summary,
            },
            F::TemplatePickerOpened { count } => C::TemplatePickerOpened { count },
            F::TemplateNoteCreated { name, template } => C::TemplateNoteCreated { name, template },
            F::Canvas { event } => C::Canvas {
                event: event.into(),
            },
            F::Graph { event } => C::Graph {
                event: event.into(),
            },
            F::UnsavedNotesRestored { count } => C::UnsavedNotesRestored { count },
            F::RestoredNoteChangedOnDisk { name } => C::RestoredNoteChangedOnDisk { name },
            F::RestoredNoteMissingOnDisk { name } => C::RestoredNoteMissingOnDisk { name },
            F::RestoredNoteExistsOnDisk { name } => C::RestoredNoteExistsOnDisk { name },
            F::RestoredNoteRecovered { name } => C::RestoredNoteRecovered { name },
            F::UnsavedNotesNotKept { reason } => C::UnsavedNotesNotKept { reason },
            F::UnsavedNotesNotDiscarded => C::UnsavedNotesNotDiscarded,
            F::HostComposed { text, priority } => C::HostComposed {
                text,
                priority: priority.into(),
            },
        }
    }
}

/// A rendered announcement: canonical spoken text + urgency, ready for
/// the platform notifier verbatim.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct RenderedAnnouncement {
    pub text: String,
    pub priority: A11yPriority,
}

/// Plan 44 WB-28 (WD24): core's sentence for a Windows vault whose folder's
/// volume gives no file identity, so the host speaks core's words when it
/// refuses a null identity itself.
#[uniffi::export]
pub fn vault_root_identity_unavailable_detail() -> String {
    core::a11y::VAULT_ROOT_IDENTITY_UNAVAILABLE.to_string()
}

/// Core's detail for an error a host caught (W7-7, #1249): the text a
/// host speaks or shows for it, rendered by `slate_core::a11y::
/// vault_error_detail` — never the binding's own message, which is a
/// field dump ("@message=…"; a write conflict's is two content hashes and
/// a modification time). `Io` and `Db` were flattened at the boundary to
/// the inner error's text, which is that detail verbatim.
#[uniffi::export]
pub fn vault_error_detail(error: VaultError) -> String {
    use core::VaultError as C;
    let error = match error {
        VaultError::Io { message } | VaultError::Db { message } => return message,
        VaultError::InvalidPath { path, reason } => C::InvalidPath { path, reason },
        VaultError::Trash { message } => C::Trash { message },
        VaultError::Cancelled => C::Cancelled,
        VaultError::InvalidUtf8 { path } => C::InvalidUtf8 { path },
        VaultError::FileTooLarge { path, size } => C::FileTooLarge { path, size },
        VaultError::InvalidQuery { message } => C::InvalidQuery { message },
        VaultError::Unsupported { feature } => C::Unsupported { feature },
        VaultError::InvalidArgument { message } => C::InvalidArgument { message },
        VaultError::TrashConfirmationChanged { message } => C::TrashConfirmationChanged { message },
        VaultError::StructuralMutationIncomplete { path, message } => {
            C::StructuralMutationIncomplete { path, message }
        }
        VaultError::DestinationExists { path } => C::DestinationExists { path },
        VaultError::WriteConflict {
            current_content_hash,
            expected_content_hash,
            current_mtime_ms,
        } => C::WriteConflict {
            current_content_hash,
            expected_content_hash,
            current_mtime_ms,
        },
        VaultError::SavedButUnindexed {
            new_content_hash,
            detail,
        } => C::SavedButUnindexed {
            new_content_hash,
            detail,
        },
        VaultError::HistoryUnavailable { path, reason } => C::HistoryUnavailable { path, reason },
        VaultError::MalformedFrontmatter { path, reason } => {
            C::MalformedFrontmatter { path, reason }
        }
        VaultError::BibSourceUnreadable { path, reason } => C::BibSourceUnreadable { path, reason },
        VaultError::CslStyleUnreadable { path, reason } => C::CslStyleUnreadable { path, reason },
        VaultError::PrefsUnreadable { path, reason } => C::PrefsUnreadable { path, reason },
    };
    core::a11y::vault_error_detail(&error)
}

/// Core's detail for a save the host refused because its editor produced
/// no verified snapshot of the text (W7-7, #1249), rendered by
/// `slate_core::a11y::editor_integrity_detail` so the host words none of
/// it: it passes this to `NoteSaveBlocked` instead of an exception's text.
#[uniffi::export]
pub fn editor_integrity_detail() -> String {
    core::a11y::editor_integrity_detail()
}

/// Core's title for a resolved embed card (#1278), rendered by
/// `slate_core::a11y::resolved_embed_title`: the same words
/// `EmbedPreviewShown` speaks, for the card's visible header and name, so
/// the host spells none of the "Embedded note/section/block/image" shapes.
#[uniffi::export]
pub fn resolved_embed_title(resolved: ResolvedEmbed) -> String {
    core::a11y::resolved_embed_title(&resolved.into())
}

/// What an embed's resolved target is (#1288): a `.base` file is a base,
/// so a host titles its card as one; every other target is a note. Core's
/// extension rule, so no host sniffs a suffix.
#[uniffi::export]
pub fn embed_target_kind(target_path: String) -> EmbedTargetKind {
    core::a11y::embed_target_kind(&target_path).into()
}

/// Render an accessibility event to its canonical spoken form
/// (`slate_core::a11y` owns every template and priority — hosts post
/// the result verbatim and never compose announcement copy).
#[uniffi::export]
pub fn a11y_render(event: A11yEvent) -> RenderedAnnouncement {
    let event: core::a11y::A11yEvent = event.into();
    RenderedAnnouncement {
        text: event.render(),
        priority: event.priority().into(),
    }
}

/// The pinned spoken/display NAME of a canvas colour
/// (`slate_core::canvas::color_name` — presets in JSON Canvas order,
/// hex as the nearest preset plus "custom"). Exported so no host
/// spells the preset table: the a11y templates phrase it for speech,
/// and this is the same answer for the colour PICKER's button labels
/// and any other label-class surface (contracts doc 0a-11).
#[uniffi::export]
pub fn canvas_color_name(color: CanvasColor) -> String {
    core::canvas::color_name(&color.into())
}

/// A grouped count plus its English noun — core's `count_noun`
/// (`sidebar_filter.rs`), the single definition of both the thousands
/// grouping (`1,000`, ASCII comma, locale-independent) and the
/// singular-only-at-exactly-one agreement rule (zero stays plural).
///
/// Exported because a host sometimes composes a string that is read
/// back BESIDE a core sentence counting the same number, and the two
/// must agree. The shipped case is the canvas undo-stack action name:
/// it rides into `CanvasHistoryApplied.name` as a payload and is spoken
/// verbatim, so `Undid delete 1,000 cards.` has to follow
/// `Deleted 1,000 cards.` (W6-1 CD-6). Before this export the mac host
/// mirrored `group_thousands` in Swift; that mirror is deleted, which
/// is the whole point — never a host re-implementation where a pure
/// core function can be called (§W-G).
///
/// A caller that formats the number itself (locale decimals, ungrouped
/// byte counts) wants the bare noun instead, which stays host-side
/// because it is a two-branch ternary with no formatting to disagree
/// about.
#[uniffi::export]
pub fn count_noun(count: u64, singular: String, plural: String) -> String {
    core::sidebar_filter::count_noun(count, &singular, &plural)
}

/// W7-7 (#1250, contract R-3): what a tag activation writes into the
/// sidebar filter — the query `#tag`, or an empty field and the
/// out-of-band `scope_tag` for a tag containing whitespace.
#[derive(uniffi::Record)]
pub struct SidebarTagFilterActivation {
    pub filter_text: String,
    pub scope_tag: Option<String>,
}

/// Core's `sidebar_tag_filter_activation` (`sidebar_filter.rs`): the
/// split between the typed grammar and the out-of-band scope is core's
/// tokenizer rule, so a host applies this answer and never decides the
/// split itself (§W-G).
#[uniffi::export]
pub fn sidebar_tag_filter_activation(tag: String) -> SidebarTagFilterActivation {
    let written = core::sidebar_tag_filter_activation(&tag);
    SidebarTagFilterActivation {
        filter_text: written.filter_text,
        scope_tag: written.scope_tag,
    }
}

/// Core Debug identity of the event — the exact string the corpus artifact
/// pins in its `event` field. Host censuses assert this to prove they
/// constructed the SAME semantic event (variant + parameters), not merely
/// one that happens to render identical text (e.g. `OpenedFile` vs an
/// `InternalNavigated { kind: "Opened", .. }` both say "Opened notes.md.").
#[uniffi::export]
pub fn a11y_event_identity(event: A11yEvent) -> String {
    let event: core::a11y::A11yEvent = event.into();
    format!("{event:?}")
}

// ---------------------------------------------------------------------------
// Bases (Milestone N, #699): 1:1 mirrors of the handle-based session API.
// No logic here -- every method delegates to core and converts shapes.

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BaseFileSummary {
    pub path: String,
    pub name: String,
    pub view_count: u32,
    pub warning_count: u32,
    pub degraded: bool,
    pub indexed_at_ms: i64,
}

impl From<core::BaseFileSummary> for BaseFileSummary {
    fn from(s: core::BaseFileSummary) -> Self {
        BaseFileSummary {
            path: s.path,
            name: s.name,
            view_count: s.view_count,
            warning_count: s.warning_count,
            degraded: s.degraded,
            indexed_at_ms: s.indexed_at_ms,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum BaseViewStatus {
    Executable,
    Fallback,
    Error,
}

impl From<core::BaseViewStatus> for BaseViewStatus {
    fn from(s: core::BaseViewStatus) -> Self {
        match s {
            core::BaseViewStatus::Executable => BaseViewStatus::Executable,
            core::BaseViewStatus::Fallback => BaseViewStatus::Fallback,
            core::BaseViewStatus::Error => BaseViewStatus::Error,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BaseViewSummary {
    pub name: String,
    pub view_type: String,
    pub source: String,
    pub status: BaseViewStatus,
    /// JSON-encoded `slate.*` view state from the `.base` file. `None` means
    /// the view has no Slate state; callers should not treat an empty string as
    /// an equivalent sentinel.
    pub slate_state_json: Option<String>,
}

impl From<core::BaseViewSummary> for BaseViewSummary {
    fn from(v: core::BaseViewSummary) -> Self {
        BaseViewSummary {
            name: v.name,
            view_type: v.view_type,
            source: v.source,
            status: v.status.into(),
            slate_state_json: v.slate_state_json,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ColumnRole {
    Primary,
    Identifier,
    Metadata,
    Metric,
    Action,
}

impl From<core::ColumnRole> for ColumnRole {
    fn from(r: core::ColumnRole) -> Self {
        match r {
            core::ColumnRole::Primary => ColumnRole::Primary,
            core::ColumnRole::Identifier => ColumnRole::Identifier,
            core::ColumnRole::Metadata => ColumnRole::Metadata,
            core::ColumnRole::Metric => ColumnRole::Metric,
            core::ColumnRole::Action => ColumnRole::Action,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum ExportFormat {
    Csv,
    Markdown,
}

impl From<ExportFormat> for core::ExportFormat {
    fn from(f: ExportFormat) -> Self {
        match f {
            ExportFormat::Csv => core::ExportFormat::Csv,
            ExportFormat::Markdown => core::ExportFormat::Markdown,
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct BasesColumn {
    pub id: String,
    pub label: String,
    pub value_kind: String,
    pub role: ColumnRole,
}

impl From<core::BasesColumn> for BasesColumn {
    fn from(c: core::BasesColumn) -> Self {
        BasesColumn {
            id: c.id,
            label: c.label,
            value_kind: c.value_kind,
            role: c.role.into(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct BasesValue {
    pub raw_kind: String,
    pub sort_key: String,
    pub display: String,
    pub text: Option<String>,
    pub number: Option<f64>,
    pub bool_value: Option<bool>,
    pub date_epoch_ms: Option<i64>,
    pub date_has_time: bool,
    pub link_target: Option<String>,
    pub link_display: Option<String>,
    pub list: Vec<String>,
    pub error: Option<String>,
}

impl From<core::BasesValue> for BasesValue {
    fn from(v: core::BasesValue) -> Self {
        BasesValue {
            raw_kind: v.raw_kind,
            sort_key: v.sort_key,
            display: v.display,
            text: v.text,
            number: v.number,
            bool_value: v.bool_value,
            date_epoch_ms: v.date_epoch_ms,
            date_has_time: v.date_has_time,
            link_target: v.link_target,
            link_display: v.link_display,
            list: v.list,
            error: v.error,
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct BasesRow {
    pub file_path: String,
    pub task_ordinal: Option<u64>,
    pub values: Vec<BasesValue>,
    pub audio_description: String,
}

impl From<core::BasesRow> for BasesRow {
    fn from(r: core::BasesRow) -> Self {
        BasesRow {
            file_path: r.file_path,
            task_ordinal: r.task_ordinal,
            values: r.values.into_iter().map(Into::into).collect(),
            audio_description: r.audio_description,
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct BasesSummaryCell {
    pub column_id: String,
    pub summary: String,
    pub value: BasesValue,
}

impl From<core::BasesSummaryCell> for BasesSummaryCell {
    fn from(s: core::BasesSummaryCell) -> Self {
        BasesSummaryCell {
            column_id: s.column_id,
            summary: s.summary,
            value: s.value.into(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct BasesGroup {
    pub label: String,
    pub row_start: u64,
    pub row_count: u64,
    pub summaries: Vec<BasesSummaryCell>,
}

impl From<core::BasesGroup> for BasesGroup {
    fn from(g: core::BasesGroup) -> Self {
        BasesGroup {
            label: g.label,
            row_start: g.row_start,
            row_count: g.row_count,
            summaries: g.summaries.into_iter().map(Into::into).collect(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct BasesResultSet {
    pub columns: Vec<BasesColumn>,
    pub rows: Vec<BasesRow>,
    pub groups: Vec<BasesGroup>,
    pub summaries: Vec<BasesSummaryCell>,
    pub total_count: u64,
    pub shown_count: u64,
    pub unfiltered_shown_count: u64,
    pub executed_at_ms: i64,
    pub warnings: Vec<String>,
    pub view_error: Option<String>,
    pub audio_summary: String,
}

impl From<core::BasesResultSet> for BasesResultSet {
    fn from(r: core::BasesResultSet) -> Self {
        BasesResultSet {
            columns: r.columns.into_iter().map(Into::into).collect(),
            rows: r.rows.into_iter().map(Into::into).collect(),
            groups: r.groups.into_iter().map(Into::into).collect(),
            summaries: r.summaries.into_iter().map(Into::into).collect(),
            total_count: r.total_count,
            shown_count: r.shown_count,
            unfiltered_shown_count: r.unfiltered_shown_count,
            executed_at_ms: r.executed_at_ms,
            warnings: r.warnings,
            view_error: r.view_error,
            audio_summary: r.audio_summary,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum SavedQuerySourceSyntax {
    Builder,
    Base,
    Dql,
}

impl From<core::SavedQuerySourceSyntax> for SavedQuerySourceSyntax {
    fn from(s: core::SavedQuerySourceSyntax) -> Self {
        match s {
            core::SavedQuerySourceSyntax::Builder => SavedQuerySourceSyntax::Builder,
            core::SavedQuerySourceSyntax::Base => SavedQuerySourceSyntax::Base,
            core::SavedQuerySourceSyntax::Dql => SavedQuerySourceSyntax::Dql,
        }
    }
}

impl From<SavedQuerySourceSyntax> for core::SavedQuerySourceSyntax {
    fn from(s: SavedQuerySourceSyntax) -> Self {
        match s {
            SavedQuerySourceSyntax::Builder => core::SavedQuerySourceSyntax::Builder,
            SavedQuerySourceSyntax::Base => core::SavedQuerySourceSyntax::Base,
            SavedQuerySourceSyntax::Dql => core::SavedQuerySourceSyntax::Dql,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SavedQuerySummary {
    pub id: String,
    pub name: String,
    pub description: Option<String>,
    pub source_syntax: SavedQuerySourceSyntax,
    pub created_at_ms: i64,
    pub modified_at_ms: i64,
    pub warning: Option<String>,
}

impl From<core::SavedQuerySummary> for SavedQuerySummary {
    fn from(s: core::SavedQuerySummary) -> Self {
        SavedQuerySummary {
            id: s.id,
            name: s.name,
            description: s.description,
            source_syntax: s.source_syntax.into(),
            created_at_ms: s.created_at_ms,
            modified_at_ms: s.modified_at_ms,
            warning: s.warning,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SavedQuery {
    pub id: String,
    pub name: String,
    pub description: Option<String>,
    pub query_json: String,
    pub source_syntax: SavedQuerySourceSyntax,
    pub created_at_ms: i64,
    pub modified_at_ms: i64,
    pub warning: Option<String>,
}

impl From<core::SavedQuery> for SavedQuery {
    fn from(s: core::SavedQuery) -> Self {
        SavedQuery {
            id: s.id,
            name: s.name,
            description: s.description,
            query_json: s.query_json,
            source_syntax: s.source_syntax.into(),
            created_at_ms: s.created_at_ms,
            modified_at_ms: s.modified_at_ms,
            warning: s.warning,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct DashboardSection {
    pub saved_query_id: String,
    pub heading_override: Option<String>,
    pub view_override: Option<String>,
}

impl From<DashboardSection> for core::DashboardSection {
    fn from(s: DashboardSection) -> Self {
        core::DashboardSection {
            saved_query_id: s.saved_query_id,
            heading_override: s.heading_override,
            view_override: s.view_override,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct DashboardSectionStatus {
    pub saved_query_id: String,
    pub saved_query_name: Option<String>,
    pub heading_override: Option<String>,
    pub view_override: Option<String>,
    pub missing: bool,
}

impl From<core::DashboardSectionStatus> for DashboardSectionStatus {
    fn from(s: core::DashboardSectionStatus) -> Self {
        DashboardSectionStatus {
            saved_query_id: s.saved_query_id,
            saved_query_name: s.saved_query_name,
            heading_override: s.heading_override,
            view_override: s.view_override,
            missing: s.missing,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct DashboardSummary {
    pub id: String,
    pub name: String,
    pub section_count: u32,
    pub created_at_ms: i64,
    pub modified_at_ms: i64,
}

impl From<core::DashboardSummary> for DashboardSummary {
    fn from(s: core::DashboardSummary) -> Self {
        DashboardSummary {
            id: s.id,
            name: s.name,
            section_count: s.section_count,
            created_at_ms: s.created_at_ms,
            modified_at_ms: s.modified_at_ms,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct Dashboard {
    pub id: String,
    pub name: String,
    pub sections: Vec<DashboardSectionStatus>,
    pub created_at_ms: i64,
    pub modified_at_ms: i64,
}

impl From<core::Dashboard> for Dashboard {
    fn from(d: core::Dashboard) -> Self {
        Dashboard {
            id: d.id,
            name: d.name,
            sections: d.sections.into_iter().map(Into::into).collect(),
            created_at_ms: d.created_at_ms,
            modified_at_ms: d.modified_at_ms,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct BaseExpressionValidation {
    pub valid: bool,
    pub expr_json: Option<String>,
    pub message: Option<String>,
    pub span_start: u32,
    pub span_end: u32,
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct SlateQueryFenceClassification {
    pub query: Option<String>,
    pub view: Option<String>,
}

impl From<core::bases::SlateQueryFenceClassification> for SlateQueryFenceClassification {
    fn from(value: core::bases::SlateQueryFenceClassification) -> Self {
        Self {
            query: value.query,
            view: value.view,
        }
    }
}

/// Decode the routing fields of a dual-mode `slate-query` fence with the
/// same full YAML parser used by Core's Bases implementation.
#[uniffi::export]
pub fn classify_slate_query_fence(
    source: String,
) -> Result<SlateQueryFenceClassification, VaultError> {
    core::bases::classify_slate_query_fence(&source)
        .map(Into::into)
        .map_err(|error| VaultError::InvalidQuery {
            message: error.to_string(),
        })
}

#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum BaseEdit {
    SetViewKey {
        view: u32,
        key: String,
        value: String,
    },
    AddView {
        yaml: String,
    },
    RemoveView {
        view: u32,
    },
    RenameView {
        view: u32,
        name: String,
    },
    RemoveViewKey {
        view: u32,
        key: String,
    },
    SetViewFilters {
        view: u32,
        yaml: String,
    },
    SetTopLevelFilters {
        yaml: String,
    },
    SetFormula {
        name: String,
        expression: String,
    },
    RemoveFormula {
        name: String,
    },
    SetDisplayName {
        property: String,
        display_name: Option<String>,
    },
    SetSummaryAssignment {
        view: u32,
        property: String,
        summary: Option<String>,
    },
    SetSlateState {
        view: u32,
        yaml: Option<String>,
    },
    SetSlateSort {
        view: u32,
        yaml: Option<String>,
    },
}

impl From<BaseEdit> for core::bases::BaseEdit {
    fn from(e: BaseEdit) -> Self {
        match e {
            BaseEdit::SetViewKey { view, key, value } => core::bases::BaseEdit::SetViewKey {
                view: view as usize,
                key,
                value,
            },
            BaseEdit::AddView { yaml } => core::bases::BaseEdit::AddView { yaml },
            BaseEdit::RemoveView { view } => core::bases::BaseEdit::RemoveView {
                view: view as usize,
            },
            BaseEdit::RenameView { view, name } => core::bases::BaseEdit::RenameView {
                view: view as usize,
                name,
            },
            BaseEdit::RemoveViewKey { view, key } => core::bases::BaseEdit::RemoveViewKey {
                view: view as usize,
                key,
            },
            BaseEdit::SetViewFilters { view, yaml } => core::bases::BaseEdit::SetViewFilters {
                view: view as usize,
                yaml,
            },
            BaseEdit::SetTopLevelFilters { yaml } => {
                core::bases::BaseEdit::SetTopLevelFilters { yaml }
            }
            BaseEdit::SetFormula { name, expression } => {
                core::bases::BaseEdit::SetFormula { name, expression }
            }
            BaseEdit::RemoveFormula { name } => core::bases::BaseEdit::RemoveFormula { name },
            BaseEdit::SetDisplayName {
                property,
                display_name,
            } => core::bases::BaseEdit::SetDisplayName {
                property,
                display_name,
            },
            BaseEdit::SetSummaryAssignment {
                view,
                property,
                summary,
            } => core::bases::BaseEdit::SetSummaryAssignment {
                view: view as usize,
                property,
                summary,
            },
            BaseEdit::SetSlateState { view, yaml } => core::bases::BaseEdit::SetSlateState {
                view: view as usize,
                yaml,
            },
            BaseEdit::SetSlateSort { view, yaml } => core::bases::BaseEdit::SetSlateSort {
                view: view as usize,
                yaml,
            },
        }
    }
}

#[uniffi::export]
impl VaultSession {
    pub fn bases_list(&self) -> Result<Vec<BaseFileSummary>, VaultError> {
        Ok(self
            .inner
            .bases_list()?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    pub fn open_base(&self, path: String) -> Result<u64, VaultError> {
        Ok(self.inner.open_base(&path)?)
    }

    /// W7-7 PR 7 (codex AR-18 review round 2, findings 2 and 4): open a
    /// `.base` under a cancel token — a caller cancelled before the handle
    /// registers gets `Cancelled` and no handle — returning the handle with
    /// the content hash of the exact definition it opened.
    pub fn open_base_cancellable(
        &self,
        path: String,
        cancel: Arc<CancelToken>,
    ) -> Result<OpenedBase, VaultError> {
        Ok(self
            .inner
            .open_base_cancellable(&path, &cancel.inner)?
            .into())
    }

    /// The content hash of the definition a base handle shows now (its
    /// open's bytes, or its last successful edit's); `None` for an inline
    /// or query handle.
    pub fn base_definition_hash(&self, handle: u64) -> Result<Option<String>, VaultError> {
        Ok(self.inner.base_definition_hash(handle)?)
    }

    pub fn open_base_inline(
        &self,
        source: String,
        this_path: Option<String>,
    ) -> Result<u64, VaultError> {
        Ok(self.inner.open_base_inline(&source, this_path)?)
    }

    pub fn close_base(&self, handle: u64) {
        self.inner.close_base(handle);
    }

    pub fn base_views(&self, handle: u64) -> Result<Vec<BaseViewSummary>, VaultError> {
        Ok(self
            .inner
            .base_views(handle)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    pub fn base_view_query_json(&self, handle: u64, view: u32) -> Result<String, VaultError> {
        Ok(self.inner.base_view_query_json(handle, view)?)
    }

    pub fn base_view_edit_query_json(&self, handle: u64, view: u32) -> Result<String, VaultError> {
        Ok(self.inner.base_view_edit_query_json(handle, view)?)
    }

    pub fn validate_base_expression(&self, source: String) -> BaseExpressionValidation {
        match core::bases::expr::parse_expr(&source) {
            Ok(expr) => match serde_json::to_string(&expr) {
                Ok(expr_json) => BaseExpressionValidation {
                    valid: true,
                    expr_json: Some(expr_json),
                    message: None,
                    span_start: expr.span.start,
                    span_end: expr.span.end,
                },
                Err(err) => BaseExpressionValidation {
                    valid: false,
                    expr_json: None,
                    message: Some(format!("could not encode expression: {err}")),
                    span_start: 0,
                    span_end: source.len() as u32,
                },
            },
            Err(err) => BaseExpressionValidation {
                valid: false,
                expr_json: None,
                message: Some(err.message),
                span_start: err.span.start,
                span_end: err.span.end,
            },
        }
    }

    pub fn base_execute(
        &self,
        handle: u64,
        view: u32,
        this_path: Option<String>,
        quick_filter: Option<String>,
        cancel: Arc<CancelToken>,
    ) -> Result<BasesResultSet, VaultError> {
        Ok(self
            .inner
            .base_execute(handle, view, this_path, quick_filter, &cancel.inner)?
            .into())
    }

    pub fn base_set_transient_sort(
        &self,
        handle: u64,
        view: u32,
        column_id: Option<String>,
        ascending: bool,
    ) -> Result<(), VaultError> {
        Ok(self
            .inner
            .base_set_transient_sort(handle, view, column_id, ascending)?)
    }

    pub fn open_query(
        &self,
        query_json: String,
        this_path: Option<String>,
    ) -> Result<u64, VaultError> {
        Ok(self.inner.open_query(&query_json, this_path)?)
    }

    pub fn open_saved_query(&self, id: String) -> Result<u64, VaultError> {
        Ok(self.inner.open_saved_query(&id)?)
    }

    pub fn save_query(
        &self,
        name: String,
        description: Option<String>,
        query_json: String,
        source_syntax: SavedQuerySourceSyntax,
    ) -> Result<String, VaultError> {
        Ok(self.inner.save_query(
            &name,
            description.as_deref(),
            &query_json,
            source_syntax.into(),
        )?)
    }

    pub fn list_saved_queries(&self) -> Result<Vec<SavedQuerySummary>, VaultError> {
        Ok(self
            .inner
            .list_saved_queries()?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    pub fn get_saved_query(&self, id: String) -> Result<SavedQuery, VaultError> {
        Ok(self.inner.get_saved_query(&id)?.into())
    }

    pub fn rename_saved_query(&self, id: String, name: String) -> Result<(), VaultError> {
        Ok(self.inner.rename_saved_query(&id, &name)?)
    }

    pub fn update_saved_query(
        &self,
        id: String,
        description: Option<String>,
        query_json: String,
        source_syntax: SavedQuerySourceSyntax,
    ) -> Result<(), VaultError> {
        Ok(self.inner.update_saved_query(
            &id,
            description.as_deref(),
            &query_json,
            source_syntax.into(),
        )?)
    }

    pub fn delete_saved_query(&self, id: String) -> Result<(), VaultError> {
        Ok(self.inner.delete_saved_query(&id)?)
    }

    pub fn export_saved_query_as_base(&self, id: String, path: String) -> Result<(), VaultError> {
        Ok(self.inner.export_saved_query_as_base(&id, &path)?)
    }

    pub fn save_dashboard(
        &self,
        name: String,
        sections: Vec<DashboardSection>,
    ) -> Result<String, VaultError> {
        Ok(self
            .inner
            .save_dashboard(&name, sections.into_iter().map(Into::into).collect())?)
    }

    pub fn list_dashboards(&self) -> Result<Vec<DashboardSummary>, VaultError> {
        Ok(self
            .inner
            .list_dashboards()?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    pub fn get_dashboard(&self, id: String) -> Result<Dashboard, VaultError> {
        Ok(self.inner.get_dashboard(&id)?.into())
    }

    pub fn update_dashboard(
        &self,
        id: String,
        name: String,
        sections: Vec<DashboardSection>,
    ) -> Result<(), VaultError> {
        Ok(self.inner.update_dashboard(
            &id,
            &name,
            sections.into_iter().map(Into::into).collect(),
        )?)
    }

    pub fn rename_dashboard(&self, id: String, name: String) -> Result<(), VaultError> {
        Ok(self.inner.rename_dashboard(&id, &name)?)
    }

    pub fn update_dashboard_sections(
        &self,
        id: String,
        sections: Vec<DashboardSection>,
    ) -> Result<(), VaultError> {
        Ok(self
            .inner
            .update_dashboard_sections(&id, sections.into_iter().map(Into::into).collect())?)
    }

    pub fn delete_dashboard(&self, id: String) -> Result<(), VaultError> {
        Ok(self.inner.delete_dashboard(&id)?)
    }

    pub fn open_dql(&self, source: String, this_path: Option<String>) -> Result<u64, VaultError> {
        Ok(self.inner.open_dql(&source, this_path)?)
    }

    pub fn base_apply_edit(&self, handle: u64, edit: BaseEdit) -> Result<(), VaultError> {
        Ok(self.inner.base_apply_edit(handle, edit.into())?)
    }

    pub fn base_apply_edits(&self, handle: u64, edits: Vec<BaseEdit>) -> Result<(), VaultError> {
        Ok(self
            .inner
            .base_apply_edits(handle, edits.into_iter().map(Into::into).collect())?)
    }

    pub fn save_query_as_base(&self, query_json: String, path: String) -> Result<(), VaultError> {
        Ok(self.inner.save_query_as_base(&query_json, &path)?)
    }

    pub fn dql_as_base(&self, source: String) -> Result<String, VaultError> {
        Ok(self.inner.dql_as_base(&source)?)
    }

    pub fn base_export(
        &self,
        handle: u64,
        view: u32,
        format: ExportFormat,
        quick_filter: Option<String>,
    ) -> Result<String, VaultError> {
        Ok(self
            .inner
            .base_export(handle, view, format.into(), quick_filter)?)
    }
}

// ---------------------------------------------------------------------------
// Canvas (Milestone T, #361): 1:1 mirrors of the handle-based read API.
// No logic here — every method delegates to core and converts shapes.

/// One outline row (depth-first flattening of the canvas model).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasOutlineRow {
    pub node_id: String,
    pub depth: u32,
    /// "text" | "file" | "image" | "link" | "group" (t0 §1.1 type word).
    pub kind: String,
    pub title: String,
    /// The title made unique across the canvas (W6-1 0b-5).
    pub speakable_name: String,
    pub group_path: Vec<String>,
    pub ordinal_n: u32,
    pub total_m: u32,
    pub connection_count: u32,
    pub color_name: Option<String>,
}

impl From<core::CanvasOutlineRow> for CanvasOutlineRow {
    fn from(r: core::CanvasOutlineRow) -> Self {
        CanvasOutlineRow {
            node_id: r.node_id,
            depth: r.depth,
            kind: r.kind,
            title: r.title,
            speakable_name: r.speakable_name,
            group_path: r.group_path,
            ordinal_n: r.ordinal_n,
            total_m: r.total_m,
            connection_count: r.connection_count,
            color_name: r.color_name,
        }
    }
}

/// One table row (flat, sortable view — #363).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasTableRow {
    pub node_id: String,
    pub kind: String,
    pub title: String,
    /// The title made unique across the canvas (W6-1 0b-5).
    pub speakable_name: String,
    pub group_path: Vec<String>,
    pub target: String,
    pub connection_count: u32,
    pub color_name: Option<String>,
}

impl From<core::CanvasTableRow> for CanvasTableRow {
    fn from(r: core::CanvasTableRow) -> Self {
        CanvasTableRow {
            node_id: r.node_id,
            kind: r.kind,
            title: r.title,
            speakable_name: r.speakable_name,
            group_path: r.group_path,
            target: r.target,
            connection_count: r.connection_count,
            color_name: r.color_name,
        }
    }
}

/// A canvas colour: one of the six JSON Canvas presets, or a verbatim
/// colour string. Mirrors `core::canvas::CanvasColor` so a host can
/// hand the colour it just wrote to the a11y vocabulary
/// (`CanvasColorSet` / `CanvasBulkColorSet`) instead of naming it —
/// the preset table lives in `canvas::color_name` and nowhere else
/// (contracts doc 0a-11).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasColor {
    Preset { preset: u8 },
    Hex { hex: String },
}

impl From<core::canvas::CanvasColor> for CanvasColor {
    fn from(color: core::canvas::CanvasColor) -> Self {
        use core::canvas::CanvasColor as C;
        match color {
            C::Preset(preset) => CanvasColor::Preset { preset },
            C::Hex(hex) => CanvasColor::Hex { hex },
        }
    }
}

/// The reverse direction, for the a11y vocabulary: the colour crosses
/// the boundary INTO core so `color_name` phrases it there.
impl From<CanvasColor> for core::canvas::CanvasColor {
    fn from(color: CanvasColor) -> Self {
        use core::canvas::CanvasColor as C;
        match color {
            CanvasColor::Preset { preset } => C::Preset(preset),
            CanvasColor::Hex { hex } => C::Hex(hex),
        }
    }
}

/// Direction of a connection from the queried node's perspective
/// (t0 §1.2: "connects to" / "connected from" / "linked with").
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasEdgeDirection {
    Outgoing,
    Incoming,
    Bidirectional,
    Undirected,
}

impl From<core::canvas::model::EdgeDirection> for CanvasEdgeDirection {
    fn from(d: core::canvas::model::EdgeDirection) -> Self {
        use core::canvas::model::EdgeDirection as D;
        match d {
            D::Outgoing => CanvasEdgeDirection::Outgoing,
            D::Incoming => CanvasEdgeDirection::Incoming,
            D::Bidirectional => CanvasEdgeDirection::Bidirectional,
            D::Undirected => CanvasEdgeDirection::Undirected,
        }
    }
}

/// The reverse direction, for the a11y vocabulary: the canvas
/// announcement events (W6-1 0a) take a direction FROM the host and
/// core phrases it, so this type crosses the boundary both ways.
impl From<CanvasEdgeDirection> for core::canvas::model::EdgeDirection {
    fn from(d: CanvasEdgeDirection) -> Self {
        use core::canvas::model::EdgeDirection as D;
        match d {
            CanvasEdgeDirection::Outgoing => D::Outgoing,
            CanvasEdgeDirection::Incoming => D::Incoming,
            CanvasEdgeDirection::Bidirectional => D::Bidirectional,
            CanvasEdgeDirection::Undirected => D::Undirected,
        }
    }
}

/// Which side of a node a connection attaches to.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasSide {
    Top,
    Right,
    Bottom,
    Left,
}

impl From<core::canvas::Side> for CanvasSide {
    fn from(s: core::canvas::Side) -> Self {
        use core::canvas::Side as S;
        match s {
            S::Top => CanvasSide::Top,
            S::Right => CanvasSide::Right,
            S::Bottom => CanvasSide::Bottom,
            S::Left => CanvasSide::Left,
        }
    }
}

/// One adjacency entry with the raw phrasing data (#518 consumes).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasNeighbor {
    pub edge_id: String,
    pub other_node: String,
    pub other_title: String,
    pub direction: CanvasEdgeDirection,
    pub self_side: Option<CanvasSide>,
    pub label: Option<String>,
    pub self_is_from: bool,
}

impl From<core::CanvasNeighbor> for CanvasNeighbor {
    fn from(n: core::CanvasNeighbor) -> Self {
        CanvasNeighbor {
            edge_id: n.edge_id,
            other_node: n.other_node,
            other_title: n.other_title,
            direction: n.direction.into(),
            self_side: n.self_side.map(Into::into),
            label: n.label,
            self_is_from: n.self_is_from,
        }
    }
}

/// The ⌃⌘I "Where am I?" readback context (t0 §1.4).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasWhereAmI {
    pub node_id: String,
    pub title: String,
    /// The title made unique across the canvas (W6-1 0b-5).
    pub speakable_name: String,
    pub kind: String,
    pub group_path: Vec<String>,
    pub ordinal_n: u32,
    pub total_m: u32,
    pub connection_count: u32,
    pub in_count: u32,
    pub out_count: u32,
    pub color_name: Option<String>,
}

impl From<core::CanvasWhereAmI> for CanvasWhereAmI {
    fn from(w: core::CanvasWhereAmI) -> Self {
        CanvasWhereAmI {
            node_id: w.node_id,
            title: w.title,
            speakable_name: w.speakable_name,
            kind: w.kind,
            group_path: w.group_path,
            ordinal_n: w.ordinal_n,
            total_m: w.total_m,
            connection_count: w.connection_count,
            in_count: w.in_count,
            out_count: w.out_count,
            color_name: w.color_name,
        }
    }
}

/// Load-warning classification for t0 §5 phrasing.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasLoadWarningKind {
    ParseFailed,
    SkippedEntry,
    DanglingEdge,
    IgnoredValue,
}

impl From<core::CanvasLoadWarningKind> for CanvasLoadWarningKind {
    fn from(k: core::CanvasLoadWarningKind) -> Self {
        use core::CanvasLoadWarningKind as K;
        match k {
            K::ParseFailed => CanvasLoadWarningKind::ParseFailed,
            K::SkippedEntry => CanvasLoadWarningKind::SkippedEntry,
            K::DanglingEdge => CanvasLoadWarningKind::DanglingEdge,
            K::IgnoredValue => CanvasLoadWarningKind::IgnoredValue,
        }
    }
}

#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasLoadWarning {
    pub kind: CanvasLoadWarningKind,
    pub detail: String,
}

impl From<core::CanvasLoadWarning> for CanvasLoadWarning {
    fn from(w: core::CanvasLoadWarning) -> Self {
        CanvasLoadWarning {
            kind: w.kind.into(),
            detail: w.detail,
        }
    }
}

/// Capability of the opened canvas snapshot (t0 §5).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasLoadDisposition {
    Editable,
    RecoveredReadOnly,
    Unavailable,
}

impl From<core::CanvasLoadDisposition> for CanvasLoadDisposition {
    fn from(disposition: core::CanvasLoadDisposition) -> Self {
        match disposition {
            core::CanvasLoadDisposition::Editable => Self::Editable,
            core::CanvasLoadDisposition::RecoveredReadOnly => Self::RecoveredReadOnly,
            core::CanvasLoadDisposition::Unavailable => Self::Unavailable,
        }
    }
}

/// Result of `open_base_cancellable`: the handle and the content hash of
/// the exact definition it opened (W7-7 PR 7).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct OpenedBase {
    pub handle: u64,
    pub content_hash: String,
}

impl From<core::OpenedBase> for OpenedBase {
    fn from(opened: core::OpenedBase) -> Self {
        OpenedBase {
            handle: opened.handle,
            content_hash: opened.content_hash,
        }
    }
}

/// Result of `open_canvas`. Only an Editable disposition permits writes.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasOpenInfo {
    pub handle: u64,
    pub node_count: u32,
    pub edge_count: u32,
    pub disposition: CanvasLoadDisposition,
    pub warnings: Vec<CanvasLoadWarning>,
    /// The opened bytes' hash — the handle's CAS basis (W6-1 §E TE-0).
    pub content_hash: String,
}

impl From<core::CanvasOpenInfo> for CanvasOpenInfo {
    fn from(i: core::CanvasOpenInfo) -> Self {
        CanvasOpenInfo {
            handle: i.handle,
            node_count: i.node_count,
            edge_count: i.edge_count,
            disposition: i.disposition.into(),
            warnings: i.warnings.into_iter().map(Into::into).collect(),
            content_hash: i.content_hash,
        }
    }
}

/// Placement direction preference / hint (#517).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasPlaceDirection {
    Below,
    RightOf,
    Above,
    LeftOf,
}

impl From<CanvasPlaceDirection> for core::canvas::placement::PlaceDirection {
    fn from(d: CanvasPlaceDirection) -> Self {
        use core::canvas::placement::PlaceDirection as P;
        match d {
            CanvasPlaceDirection::Below => P::Below,
            CanvasPlaceDirection::RightOf => P::RightOf,
            CanvasPlaceDirection::Above => P::Above,
            CanvasPlaceDirection::LeftOf => P::LeftOf,
        }
    }
}

/// Typed relative-position description; `anchor_title` is empty for
/// `AtOrigin`. Phrasing stays UI-side (#518 grammar tables).
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasRelativeDesc {
    Below { anchor_title: String },
    RightOf { anchor_title: String },
    Above { anchor_title: String },
    LeftOf { anchor_title: String },
    AtOrigin,
}

impl From<core::canvas::placement::RelativeDesc> for CanvasRelativeDesc {
    fn from(r: core::canvas::placement::RelativeDesc) -> Self {
        use core::canvas::placement::RelativeDesc as R;
        match r {
            R::Below(t) => CanvasRelativeDesc::Below { anchor_title: t },
            R::RightOf(t) => CanvasRelativeDesc::RightOf { anchor_title: t },
            R::Above(t) => CanvasRelativeDesc::Above { anchor_title: t },
            R::LeftOf(t) => CanvasRelativeDesc::LeftOf { anchor_title: t },
            R::AtOrigin => CanvasRelativeDesc::AtOrigin,
        }
    }
}

/// The reverse direction, for the a11y vocabulary: a host hands core's
/// own placement description straight back to the canvas announcement
/// events (W6-1 0a) rather than phrasing it itself (R-D).
impl From<CanvasRelativeDesc> for core::canvas::placement::RelativeDesc {
    fn from(r: CanvasRelativeDesc) -> Self {
        use core::canvas::placement::RelativeDesc as R;
        match r {
            CanvasRelativeDesc::Below { anchor_title } => R::Below(anchor_title),
            CanvasRelativeDesc::RightOf { anchor_title } => R::RightOf(anchor_title),
            CanvasRelativeDesc::Above { anchor_title } => R::Above(anchor_title),
            CanvasRelativeDesc::LeftOf { anchor_title } => R::LeftOf(anchor_title),
            CanvasRelativeDesc::AtOrigin => R::AtOrigin,
        }
    }
}

/// Geometry argument for placement / overlap queries.
#[derive(Debug, Clone, Copy, PartialEq, uniffi::Record)]
pub struct CanvasRect {
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
}

impl From<CanvasRect> for core::CanvasRectArg {
    fn from(r: CanvasRect) -> Self {
        core::CanvasRectArg {
            x: r.x,
            y: r.y,
            width: r.width,
            height: r.height,
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, uniffi::Record)]
pub struct CanvasPoint {
    pub x: f64,
    pub y: f64,
}

/// A computed placement for one new card (#517).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasPlacement {
    pub x: f64,
    pub y: f64,
    pub relative: CanvasRelativeDesc,
}

impl From<core::CanvasPlacement> for CanvasPlacement {
    fn from(p: core::CanvasPlacement) -> Self {
        CanvasPlacement {
            x: p.x,
            y: p.y,
            relative: p.relative.into(),
        }
    }
}

/// A computed rigid-set placement (pairwise offsets preserved).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasSetPlacement {
    pub origins: Vec<CanvasPoint>,
    pub relative: CanvasRelativeDesc,
}

impl From<core::CanvasSetPlacement> for CanvasSetPlacement {
    fn from(p: core::CanvasSetPlacement) -> Self {
        CanvasSetPlacement {
            origins: p
                .origins
                .into_iter()
                .map(|(x, y)| CanvasPoint { x, y })
                .collect(),
            relative: p.relative.into(),
        }
    }
}

/// Connection end decoration (spec defaults: from = none, to = arrow).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasEndStyle {
    None,
    Arrow,
}

impl From<CanvasEndStyle> for core::canvas::EndStyle {
    fn from(e: CanvasEndStyle) -> Self {
        match e {
            CanvasEndStyle::None => core::canvas::EndStyle::None,
            CanvasEndStyle::Arrow => core::canvas::EndStyle::Arrow,
        }
    }
}

impl From<core::canvas::EndStyle> for CanvasEndStyle {
    fn from(e: core::canvas::EndStyle) -> Self {
        match e {
            core::canvas::EndStyle::None => CanvasEndStyle::None,
            core::canvas::EndStyle::Arrow => CanvasEndStyle::Arrow,
        }
    }
}

impl From<CanvasSide> for core::canvas::Side {
    fn from(s: CanvasSide) -> Self {
        match s {
            CanvasSide::Top => core::canvas::Side::Top,
            CanvasSide::Right => core::canvas::Side::Right,
            CanvasSide::Bottom => core::canvas::Side::Bottom,
            CanvasSide::Left => core::canvas::Side::Left,
        }
    }
}

/// New-card payload for create/set-content ops.
#[derive(Debug, Clone, PartialEq, uniffi::Enum)]
pub enum CanvasNodeContent {
    Text {
        text: String,
    },
    File {
        file: String,
        subpath: Option<String>,
    },
    Link {
        url: String,
    },
}

impl From<CanvasNodeContent> for core::canvas::apply::CanvasNodeContent {
    fn from(c: CanvasNodeContent) -> Self {
        use core::canvas::apply::CanvasNodeContent as C;
        match c {
            CanvasNodeContent::Text { text } => C::Text { text },
            CanvasNodeContent::File { file, subpath } => C::File { file, subpath },
            CanvasNodeContent::Link { url } => C::Link { url },
        }
    }
}

impl From<core::canvas::apply::CanvasNodeContent> for CanvasNodeContent {
    fn from(c: core::canvas::apply::CanvasNodeContent) -> Self {
        use core::canvas::apply::CanvasNodeContent as C;
        match c {
            C::Text { text } => CanvasNodeContent::Text { text },
            C::File { file, subpath } => CanvasNodeContent::File { file, subpath },
            C::Link { url } => CanvasNodeContent::Link { url },
        }
    }
}

/// One primitive canvas mutation (t1 op set). The `Restore*` variants
/// are undo-only payloads produced by the engine — the UI passes them
/// back verbatim inside an inverse action, never constructs them.
#[derive(Debug, Clone, PartialEq, uniffi::Enum)]
pub enum CanvasOp {
    /// Clone the complete source node at a new origin, preserving its
    /// payload. Children and connections are not copied implicitly.
    CloneNode {
        source_id: String,
        id: String,
        x: f64,
        y: f64,
    },
    CreateNode {
        id: String,
        content: CanvasNodeContent,
        x: f64,
        y: f64,
        width: f64,
        height: f64,
        color: Option<String>,
    },
    CreateGroup {
        id: String,
        label: Option<String>,
        x: f64,
        y: f64,
        width: f64,
        height: f64,
        color: Option<String>,
    },
    UpdateNodeGeometry {
        id: String,
        x: f64,
        y: f64,
        width: f64,
        height: f64,
    },
    SetNodeColor {
        id: String,
        color: Option<String>,
    },
    SetNodeContent {
        id: String,
        content: CanvasNodeContent,
    },
    DeleteNode {
        id: String,
    },
    AddEdge {
        id: String,
        from_node: String,
        from_side: Option<CanvasSide>,
        to_node: String,
        to_side: Option<CanvasSide>,
        from_end: CanvasEndStyle,
        to_end: CanvasEndStyle,
        label: Option<String>,
        color: Option<String>,
    },
    UpdateEdge {
        id: String,
        from_side: Option<CanvasSide>,
        to_side: Option<CanvasSide>,
        from_end: CanvasEndStyle,
        to_end: CanvasEndStyle,
        label: Option<String>,
        color: Option<String>,
    },
    DeleteEdge {
        id: String,
    },
    RenameGroup {
        id: String,
        label: Option<String>,
    },
    Ungroup {
        id: String,
    },
    RestoreNode {
        node_json: String,
        position: u32,
    },
    RestoreEdge {
        edge_json: String,
        position: u32,
    },
    RestoreNodeInPlace {
        node_json: String,
    },
    RestoreEdgeInPlace {
        edge_json: String,
    },
}

impl From<CanvasOp> for core::canvas::apply::CanvasOp {
    fn from(op: CanvasOp) -> Self {
        use core::canvas::apply::CanvasOp as O;
        match op {
            CanvasOp::CloneNode {
                source_id,
                id,
                x,
                y,
            } => O::CloneNode {
                source_id,
                id,
                x,
                y,
            },
            CanvasOp::CreateNode {
                id,
                content,
                x,
                y,
                width,
                height,
                color,
            } => O::CreateNode {
                id,
                content: content.into(),
                x,
                y,
                width,
                height,
                color,
            },
            CanvasOp::CreateGroup {
                id,
                label,
                x,
                y,
                width,
                height,
                color,
            } => O::CreateGroup {
                id,
                label,
                x,
                y,
                width,
                height,
                color,
            },
            CanvasOp::UpdateNodeGeometry {
                id,
                x,
                y,
                width,
                height,
            } => O::UpdateNodeGeometry {
                id,
                x,
                y,
                width,
                height,
            },
            CanvasOp::SetNodeColor { id, color } => O::SetNodeColor { id, color },
            CanvasOp::SetNodeContent { id, content } => O::SetNodeContent {
                id,
                content: content.into(),
            },
            CanvasOp::DeleteNode { id } => O::DeleteNode { id },
            CanvasOp::AddEdge {
                id,
                from_node,
                from_side,
                to_node,
                to_side,
                from_end,
                to_end,
                label,
                color,
            } => O::AddEdge {
                id,
                from_node,
                from_side: from_side.map(Into::into),
                to_node,
                to_side: to_side.map(Into::into),
                from_end: from_end.into(),
                to_end: to_end.into(),
                label,
                color,
            },
            CanvasOp::UpdateEdge {
                id,
                from_side,
                to_side,
                from_end,
                to_end,
                label,
                color,
            } => O::UpdateEdge {
                id,
                from_side: from_side.map(Into::into),
                to_side: to_side.map(Into::into),
                from_end: from_end.into(),
                to_end: to_end.into(),
                label,
                color,
            },
            CanvasOp::DeleteEdge { id } => O::DeleteEdge { id },
            CanvasOp::RenameGroup { id, label } => O::RenameGroup { id, label },
            CanvasOp::Ungroup { id } => O::Ungroup { id },
            CanvasOp::RestoreNode {
                node_json,
                position,
            } => O::RestoreNode {
                node_json,
                position,
            },
            CanvasOp::RestoreEdge {
                edge_json,
                position,
            } => O::RestoreEdge {
                edge_json,
                position,
            },
            CanvasOp::RestoreNodeInPlace { node_json } => O::RestoreNodeInPlace { node_json },
            CanvasOp::RestoreEdgeInPlace { edge_json } => O::RestoreEdgeInPlace { edge_json },
        }
    }
}

impl From<core::canvas::apply::CanvasOp> for CanvasOp {
    fn from(op: core::canvas::apply::CanvasOp) -> Self {
        use core::canvas::apply::CanvasOp as O;
        match op {
            O::CloneNode {
                source_id,
                id,
                x,
                y,
            } => CanvasOp::CloneNode {
                source_id,
                id,
                x,
                y,
            },
            O::CreateNode {
                id,
                content,
                x,
                y,
                width,
                height,
                color,
            } => CanvasOp::CreateNode {
                id,
                content: content.into(),
                x,
                y,
                width,
                height,
                color,
            },
            O::CreateGroup {
                id,
                label,
                x,
                y,
                width,
                height,
                color,
            } => CanvasOp::CreateGroup {
                id,
                label,
                x,
                y,
                width,
                height,
                color,
            },
            O::UpdateNodeGeometry {
                id,
                x,
                y,
                width,
                height,
            } => CanvasOp::UpdateNodeGeometry {
                id,
                x,
                y,
                width,
                height,
            },
            O::SetNodeColor { id, color } => CanvasOp::SetNodeColor { id, color },
            O::SetNodeContent { id, content } => CanvasOp::SetNodeContent {
                id,
                content: content.into(),
            },
            O::DeleteNode { id } => CanvasOp::DeleteNode { id },
            O::AddEdge {
                id,
                from_node,
                from_side,
                to_node,
                to_side,
                from_end,
                to_end,
                label,
                color,
            } => CanvasOp::AddEdge {
                id,
                from_node,
                from_side: from_side.map(Into::into),
                to_node,
                to_side: to_side.map(Into::into),
                from_end: from_end.into(),
                to_end: to_end.into(),
                label,
                color,
            },
            O::UpdateEdge {
                id,
                from_side,
                to_side,
                from_end,
                to_end,
                label,
                color,
            } => CanvasOp::UpdateEdge {
                id,
                from_side: from_side.map(Into::into),
                to_side: to_side.map(Into::into),
                from_end: from_end.into(),
                to_end: to_end.into(),
                label,
                color,
            },
            O::DeleteEdge { id } => CanvasOp::DeleteEdge { id },
            O::RenameGroup { id, label } => CanvasOp::RenameGroup { id, label },
            O::Ungroup { id } => CanvasOp::Ungroup { id },
            O::RestoreNode {
                node_json,
                position,
            } => CanvasOp::RestoreNode {
                node_json,
                position,
            },
            O::RestoreEdge {
                edge_json,
                position,
            } => CanvasOp::RestoreEdge {
                edge_json,
                position,
            },
            O::RestoreNodeInPlace { node_json } => CanvasOp::RestoreNodeInPlace { node_json },
            O::RestoreEdgeInPlace { edge_json } => CanvasOp::RestoreEdgeInPlace { edge_json },
        }
    }
}

/// A named, undoable batch of ops — one committed user action.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasAction {
    pub name: String,
    pub ops: Vec<CanvasOp>,
}

impl From<CanvasAction> for core::canvas::apply::CanvasAction {
    fn from(a: CanvasAction) -> Self {
        core::canvas::apply::CanvasAction {
            name: a.name,
            ops: a.ops.into_iter().map(Into::into).collect(),
        }
    }
}

impl From<core::canvas::apply::CanvasAction> for CanvasAction {
    fn from(a: core::canvas::apply::CanvasAction) -> Self {
        CanvasAction {
            name: a.name,
            ops: a.ops.into_iter().map(Into::into).collect(),
        }
    }
}

/// A text card's content paired with the basis it was read at, taken
/// under one core lock (W6-1 §E TE-0) — the editor's seed token: two
/// separate reads could pair old text with a new hash.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasEditorSeed {
    pub text: String,
    pub content_hash: String,
}

impl From<core::CanvasEditorSeed> for CanvasEditorSeed {
    fn from(s: core::CanvasEditorSeed) -> Self {
        CanvasEditorSeed {
            text: s.text,
            content_hash: s.content_hash,
        }
    }
}

/// Result of `canvas_apply`: post-write hash + the inverse action for
/// the session-scoped undo stack (#372).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasApplyResult {
    pub new_content_hash: String,
    pub inverse: CanvasAction,
    /// False when the bytes landed but the index commit failed (W6-1
    /// §E TE-0): the write IS committed and the inverse valid; derived
    /// reads may lag until the intent-marker repair runs.
    pub indexed: bool,
}

impl From<core::CanvasApplyResult> for CanvasApplyResult {
    fn from(r: core::CanvasApplyResult) -> Self {
        CanvasApplyResult {
            new_content_hash: r.new_content_hash,
            inverse: r.inverse.into(),
            indexed: r.indexed,
        }
    }
}

/// One node's render geometry (visual renderer, #367).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasSceneNode {
    pub node_id: String,
    pub kind: String,
    pub title: String,
    /// The title made unique across the canvas (W6-1 0b-5) — the
    /// renderer's AX peer name (CD-23).
    pub speakable_name: String,
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
    pub color: Option<String>,
    pub color_name: Option<String>,
    pub subpath: Option<String>,
}

impl From<core::CanvasSceneNode> for CanvasSceneNode {
    fn from(n: core::CanvasSceneNode) -> Self {
        CanvasSceneNode {
            node_id: n.node_id,
            kind: n.kind,
            title: n.title,
            speakable_name: n.speakable_name,
            x: n.x,
            y: n.y,
            width: n.width,
            height: n.height,
            color: n.color,
            color_name: n.color_name,
            subpath: n.subpath,
        }
    }
}

/// One connection's render data (visual renderer, #367).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasSceneEdge {
    pub edge_id: String,
    pub from_node: String,
    pub from_side: Option<CanvasSide>,
    pub to_node: String,
    pub to_side: Option<CanvasSide>,
    pub from_arrow: bool,
    pub to_arrow: bool,
    pub label: Option<String>,
    pub color: Option<String>,
    /// The edge's board name (contract 34 D5, #1277): core's traversal
    /// phrase with both endpoints, unique in the board's one namespace;
    /// `None` exactly when the edge is not a peer (unlabelled or dangling,
    /// DD-2).
    #[uniffi(default = None)]
    pub speakable_name: Option<String>,
}

impl From<core::CanvasSceneEdge> for CanvasSceneEdge {
    fn from(e: core::CanvasSceneEdge) -> Self {
        CanvasSceneEdge {
            edge_id: e.edge_id,
            from_node: e.from_node,
            from_side: e.from_side.map(Into::into),
            to_node: e.to_node,
            to_side: e.to_side.map(Into::into),
            from_arrow: e.from_arrow,
            to_arrow: e.to_arrow,
            label: e.label,
            color: e.color,
            speakable_name: e.speakable_name,
        }
    }
}

/// The full render scene for one canvas.
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasScene {
    pub nodes: Vec<CanvasSceneNode>,
    pub edges: Vec<CanvasSceneEdge>,
}

// ---------------------------------------------------------------------------
// Canvas structural queries (W6-1 PR 0b, #745): the §W-G row B–M rules,
// mirrored 1:1. Same rule as above — no logic here.

/// One hop of a traced connection path (0b-9). The start node is not a
/// hop, so `hops.len() + 1` is mac's "cards visited".
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct CanvasTraceHop {
    pub edge_id: String,
    pub node_id: String,
    pub title: String,
    pub label: Option<String>,
}

impl From<core::CanvasTraceHop> for CanvasTraceHop {
    fn from(h: core::CanvasTraceHop) -> Self {
        CanvasTraceHop {
            edge_id: h.edge_id,
            node_id: h.node_id,
            title: h.title,
            label: h.label,
        }
    }
}

/// The attachment sides an auto-routed connection uses (0b-3).
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Record)]
pub struct CanvasSidePair {
    pub from: CanvasSide,
    pub to: CanvasSide,
}

/// Where a card lands inside a group, or why it cannot (0b-12).
#[derive(Debug, Clone, Copy, PartialEq, uniffi::Enum)]
pub enum CanvasInsideGroupPlacement {
    /// A free slot fully inside the group frame.
    Placed { x: f64, y: f64 },
    /// No candidate slot fits inside the group; the point is mac's
    /// `(x + 20, y + 40)` inset, NOT checked for overlap.
    TooSmall { x: f64, y: f64 },
    /// Slots fit, but every one examined is occupied.
    Full,
}

impl From<core::canvas::placement::InsideGroupPlacement> for CanvasInsideGroupPlacement {
    fn from(p: core::canvas::placement::InsideGroupPlacement) -> Self {
        use core::canvas::placement::InsideGroupPlacement as P;
        match p {
            P::Placed { x, y } => CanvasInsideGroupPlacement::Placed { x, y },
            P::TooSmall { x, y } => CanvasInsideGroupPlacement::TooSmall { x, y },
            P::Full => CanvasInsideGroupPlacement::Full,
        }
    }
}

/// The canvas grid/sizing constants (0b-4). Every numeric field is the
/// `slate_core::canvas::placement` constant of that name — a host that
/// re-types one of these numbers has re-derived it (R-D). The one string,
/// `visual_board_name`, is `slate_core::canvas::model::VISUAL_BOARD_NAME`:
/// the visual board's container name, which contract 34 D5 reserves in the
/// board's one name namespace and core's speakable-name allocator holds
/// occupied, so a host names its container with core's spelling rather than
/// a literal of its own (W7-7 #1276).
#[derive(Debug, Clone, PartialEq, uniffi::Record)]
pub struct CanvasConstants {
    pub grid_step: f64,
    pub grid_step_large: f64,
    pub default_card_w: f64,
    pub default_card_h: f64,
    pub default_group_w: f64,
    pub default_group_h: f64,
    pub default_gap: f64,
    pub min_card_size: f64,
    pub visual_board_name: String,
}

impl From<core::canvas::placement::Constants> for CanvasConstants {
    fn from(c: core::canvas::placement::Constants) -> Self {
        CanvasConstants {
            grid_step: c.grid_step,
            grid_step_large: c.grid_step_large,
            default_card_w: c.default_card_w,
            default_card_h: c.default_card_h,
            default_group_w: c.default_group_w,
            default_group_h: c.default_group_h,
            default_gap: c.default_gap,
            min_card_size: c.min_card_size,
            visual_board_name: core::canvas::model::VISUAL_BOARD_NAME.to_owned(),
        }
    }
}

/// Core's media classification (W6-1 §E TE-0 — the CD-38 staged
/// export): the class whose answer becomes kind labels and title
/// prefixes, now crossing the FFI so no host transliterates the set.
#[derive(Debug, Clone, Copy, PartialEq, Eq, uniffi::Enum)]
pub enum CanvasMediaClass {
    Image,
    Audio,
    Video,
}

impl From<core::canvas::model::MediaClass> for CanvasMediaClass {
    fn from(m: core::canvas::model::MediaClass) -> Self {
        use core::canvas::model::MediaClass as M;
        match m {
            M::Image => CanvasMediaClass::Image,
            M::Audio => CanvasMediaClass::Audio,
            M::Video => CanvasMediaClass::Video,
        }
    }
}

/// Media class from the basename's REAL extension — `None` for
/// non-media, a file with no dot in its basename, and a dotfile like
/// `.mov` (hidden, not a video). Handle-free: the gate asks about
/// paths, not open canvases.
#[uniffi::export]
pub fn canvas_media_class(path: String) -> Option<CanvasMediaClass> {
    core::canvas::model::media_class(&path).map(Into::into)
}

/// Apply an action to canvas TEXT with no session, handle or write —
/// the detached algebra behind Save a Copy (W6-1 §E TE-0): parse
/// (refusing an unusable canvas), apply, serialize. Handle-free.
#[uniffi::export]
pub fn canvas_apply_detached(text: String, action: CanvasAction) -> Result<String, VaultError> {
    core::canvas::apply::apply_detached(&text, &action.into()).map_err(|e| {
        VaultError::InvalidArgument {
            message: format!("detached canvas apply rejected: {e}"),
        }
    })
}

/// The canonical empty `.canvas` document — what New Canvas writes on
/// every host (W6-1 §E TE-0): core's serialization of the default
/// canvas, exported so no host owns a serialization literal.
#[uniffi::export]
pub fn canvas_canonical_empty_text() -> String {
    core::canvas::serialize::canonical_empty_canvas_text()
}

/// The canvas grid/sizing constants. Handle-free by ruling R-0b-2
/// (CD-17): a host needs `min_card_size` to construct its mode
/// controller, before any canvas is open.
#[uniffi::export]
pub fn canvas_constants() -> CanvasConstants {
    core::canvas::placement::constants().into()
}

/// A fresh JSON-Canvas node/edge id: 16 lowercase hex from a v4 UUID,
/// so index 12 is always `'4'` and the id carries 60 bits (0b-4).
/// Handle-free, and deliberately unchecked against any canvas — mac
/// mints the same way.
#[uniffi::export]
pub fn canvas_new_id() -> String {
    core::canvas::queries::new_id()
}

/// The attachment sides for a connection between two RECTS (0b-3).
/// Rects, not node ids: create-connected-card asks about a card that
/// does not exist yet (CD-16). Horizontal wins only on a strict
/// `|dx| > |dy|`, so a diagonal tie — and a self-loop — answers
/// `(Top, Bottom)`.
#[uniffi::export]
pub fn canvas_auto_sides(from: CanvasRect, to: CanvasRect) -> CanvasSidePair {
    let rect = |r: CanvasRect| core::canvas::model::Rect::new(r.x, r.y, r.width, r.height);
    let (from, to) = core::canvas::queries::auto_sides(rect(from), rect(to));
    CanvasSidePair {
        from: from.into(),
        to: to.into(),
    }
}

#[uniffi::export]
impl VaultSession {
    /// The render scene (geometry in document order + edges) for the
    /// visual surface (#367).
    pub fn canvas_scene(&self, handle: u64) -> Result<CanvasScene, VaultError> {
        let (nodes, edges) = self.inner.canvas_scene(handle)?;
        Ok(CanvasScene {
            nodes: nodes.into_iter().map(Into::into).collect(),
            edges: edges.into_iter().map(Into::into).collect(),
        })
    }
}

#[uniffi::export]
impl VaultSession {
    /// Apply one committed user action (one write, one undo step);
    /// returns the inverse action for the undo stack.
    pub fn canvas_apply(
        &self,
        handle: u64,
        action: CanvasAction,
    ) -> Result<CanvasApplyResult, VaultError> {
        Ok(self.inner.canvas_apply(handle, action.into())?.into())
    }
}

#[uniffi::export]
impl VaultSession {
    /// Open a `.canvas` file: tolerant parse + model derivation +
    /// index refresh; returns the handle every other canvas call takes.
    pub fn open_canvas(&self, path: String) -> Result<CanvasOpenInfo, VaultError> {
        Ok(self.inner.open_canvas(&path)?.into())
    }

    /// Release a canvas handle (idempotent).
    pub fn close_canvas(&self, handle: u64) {
        self.inner.close_canvas(handle);
    }

    /// Depth-first outline rows in reading order (#362).
    pub fn canvas_outline(&self, handle: u64) -> Result<Vec<CanvasOutlineRow>, VaultError> {
        Ok(self
            .inner
            .canvas_outline(handle)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Flat table rows in reading order (#363).
    pub fn canvas_table_rows(&self, handle: u64) -> Result<Vec<CanvasTableRow>, VaultError> {
        Ok(self
            .inner
            .canvas_table_rows(handle)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// A node's connections with directional phrase data (#364/#518).
    pub fn canvas_neighbors(
        &self,
        handle: u64,
        node_id: String,
    ) -> Result<Vec<CanvasNeighbor>, VaultError> {
        Ok(self
            .inner
            .canvas_neighbors(handle, &node_id)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// The ⌃⌘I readback context for one node (#518).
    pub fn canvas_where_am_i(
        &self,
        handle: u64,
        node_id: String,
    ) -> Result<CanvasWhereAmI, VaultError> {
        Ok(self.inner.canvas_where_am_i(handle, &node_id)?.into())
    }

    /// Non-overlapping grid-aligned position for a new card (#517).
    pub fn canvas_place_new(
        &self,
        handle: u64,
        anchor: Option<String>,
        width: f64,
        height: f64,
        direction_hint: Option<CanvasPlaceDirection>,
        exclude: Vec<String>,
    ) -> Result<CanvasPlacement, VaultError> {
        Ok(self
            .inner
            .canvas_place_new(
                handle,
                anchor,
                width,
                height,
                direction_hint.map(Into::into),
                exclude,
            )?
            .into())
    }

    /// Rigid-set placement: one origin per box, offsets preserved.
    pub fn canvas_place_set(
        &self,
        handle: u64,
        anchor: Option<String>,
        boxes: Vec<CanvasRect>,
        direction_hint: Option<CanvasPlaceDirection>,
        exclude: Vec<String>,
    ) -> Result<CanvasSetPlacement, VaultError> {
        Ok(self
            .inner
            .canvas_place_set(
                handle,
                anchor,
                boxes.into_iter().map(Into::into).collect(),
                direction_hint.map(Into::into),
                exclude,
            )?
            .into())
    }

    /// A text card's markdown content (t2 §#362 interim detail panel);
    /// `None` for non-text cards.
    pub fn canvas_node_text(
        &self,
        handle: u64,
        node_id: String,
    ) -> Result<Option<String>, VaultError> {
        Ok(self.inner.canvas_node_text(handle, &node_id)?)
    }

    /// Proximity order for the card picker (§E TE-0): nodes by
    /// distance from the anchor's centre, reading-order ties, groups
    /// included; no anchor answers reading order.
    pub fn canvas_proximity_order(
        &self,
        handle: u64,
        anchor: Option<String>,
        exclude: Vec<String>,
    ) -> Result<Vec<String>, VaultError> {
        Ok(self.inner.canvas_proximity_order(handle, anchor, exclude)?)
    }

    /// The handle's current document text + basis (§E TE-3): the
    /// pre-conflict snapshot Save a Copy closes over.
    pub fn canvas_current_text(&self, handle: u64) -> Result<CanvasEditorSeed, VaultError> {
        Ok(self.inner.canvas_current_text(handle)?.into())
    }

    /// One locked read of text + basis — the editor's seed (§E TE-0).
    pub fn canvas_editor_seed(
        &self,
        handle: u64,
        node_id: String,
    ) -> Result<Option<CanvasEditorSeed>, VaultError> {
        Ok(self
            .inner
            .canvas_editor_seed(handle, &node_id)?
            .map(Into::into))
    }

    /// Node ids overlapping `rect` (cards only) — #521 overlap warnings.
    pub fn canvas_check_overlap(
        &self,
        handle: u64,
        rect: CanvasRect,
        exclude: Vec<String>,
    ) -> Result<Vec<String>, VaultError> {
        Ok(self
            .inner
            .canvas_check_overlap(handle, rect.into(), exclude)?)
    }
}

/// The W6-1 PR 0b structural queries (§W-G rows B–M).
#[uniffi::export]
impl VaultSession {
    /// The node's containing group, `None` at canvas level (0b-8).
    pub fn canvas_parent_of(
        &self,
        handle: u64,
        node_id: String,
    ) -> Result<Option<String>, VaultError> {
        Ok(self.inner.canvas_parent_of(handle, &node_id)?)
    }

    /// The group's direct children in reading order (0b-8).
    pub fn canvas_children_of(
        &self,
        handle: u64,
        group_id: String,
    ) -> Result<Vec<String>, VaultError> {
        Ok(self.inner.canvas_children_of(handle, &group_id)?)
    }

    /// Project a set of node ids onto reading order (0b-10).
    pub fn canvas_order_nodes(
        &self,
        handle: u64,
        ids: Vec<String>,
    ) -> Result<Vec<String>, VaultError> {
        Ok(self.inner.canvas_order_nodes(handle, ids)?)
    }

    /// The cycle-safe outgoing walk from `node_id` (0b-9).
    pub fn canvas_trace_path(
        &self,
        handle: u64,
        node_id: String,
    ) -> Result<Vec<CanvasTraceHop>, VaultError> {
        Ok(self
            .inner
            .canvas_trace_path(handle, &node_id)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Where `rect` sits relative to its nearest neighbours (0b-7).
    pub fn canvas_describe_relative(
        &self,
        handle: u64,
        rect: CanvasRect,
        exclude: Vec<String>,
    ) -> Result<Vec<CanvasRelativeDesc>, VaultError> {
        Ok(self
            .inner
            .canvas_describe_relative(handle, rect.into(), exclude)?
            .into_iter()
            .map(Into::into)
            .collect())
    }

    /// Bounding box of every node, group frames included (0b-11).
    pub fn canvas_bounds(&self, handle: u64) -> Result<Option<CanvasRect>, VaultError> {
        Ok(self.inner.canvas_bounds(handle)?.map(|r| CanvasRect {
            x: r.x,
            y: r.y,
            width: r.width,
            height: r.height,
        }))
    }

    /// The group frame enclosing `members` — union plus `default_gap`
    /// on all four sides (0b-11).
    pub fn canvas_group_rect_around(
        &self,
        handle: u64,
        members: Vec<String>,
    ) -> Result<Option<CanvasRect>, VaultError> {
        Ok(self
            .inner
            .canvas_group_rect_around(handle, members)?
            .map(|r| CanvasRect {
                x: r.x,
                y: r.y,
                width: r.width,
                height: r.height,
            }))
    }

    /// A free slot INSIDE the group, or a typed refusal (0b-12).
    pub fn canvas_place_inside_group(
        &self,
        handle: u64,
        group_id: String,
        width: f64,
        height: f64,
        exclude: Vec<String>,
    ) -> Result<CanvasInsideGroupPlacement, VaultError> {
        Ok(self
            .inner
            .canvas_place_inside_group(handle, &group_id, width, height, exclude)?
            .into())
    }

    /// Node ids matching `query`, in reading order; an empty query
    /// matches everything (0b-13).
    pub fn canvas_filter(&self, handle: u64, query: String) -> Result<Vec<String>, VaultError> {
        Ok(self.inner.canvas_filter(handle, &query)?)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Plan 44 WB-29a and WB-29 §7: the hot-exit store through the exported
    /// object — hold, claim (compare-and-swap, idempotent), write, read
    /// (with its current claims), retire, release, discard — and its
    /// refusal and error reasons in core's words.
    #[test]
    fn hot_exit_store_round_trips_through_the_binding() {
        let root = tempfile::tempdir().unwrap();
        let root_text = root.path().to_string_lossy().into_owned();
        let store = HotExitStore::open(root_text.clone()).unwrap();
        let key = HotExitVaultKey {
            text: "win:test-vault".into(),
        };
        let hold = store.hold_vault(key.clone()).unwrap();
        assert!(census_live_object_counts().hot_exit_holds >= 1);
        let other = HotExitStore::open(root_text).unwrap();
        match other.hold_vault(key.clone()) {
            Err(HotExitError::HeldElsewhere { reason }) => {
                assert_eq!(reason, core::a11y::HOT_EXIT_REASON_HELD_ELSEWHERE)
            }
            other => panic!("a second hold was granted: {:?}", other.map(|_| ())),
        }
        hold.release();
        hold.release();
        let _held_again = other.hold_vault(key.clone()).unwrap();
        let epoch = store.current_epoch(key.clone()).unwrap();
        let incarnation = new_hot_exit_incarnation().unwrap();
        let HotExitClaimOutcome::Claimed { claim } = store
            .claim_entry(key.clone(), epoch, "tab1".into(), None, incarnation.clone())
            .unwrap()
        else {
            panic!("claim refused");
        };
        // The same call again is idempotent; a stale one is refused.
        assert_eq!(
            store
                .claim_entry(key.clone(), epoch, "tab1".into(), None, incarnation)
                .unwrap(),
            HotExitClaimOutcome::Claimed {
                claim: claim.clone()
            }
        );
        assert_eq!(
            store
                .claim_entry(
                    key.clone(),
                    epoch,
                    "tab1".into(),
                    None,
                    new_hot_exit_incarnation().unwrap()
                )
                .unwrap(),
            HotExitClaimOutcome::Superseded {
                by: HotExitSupersession::Claim
            }
        );
        let entry = HotExitEntryWrite {
            path: "a.md".into(),
            text: "unsaved".into(),
            baseline_hash: Some("h".into()),
            baseline_file_id: None,
        };
        assert_eq!(
            store
                .write_buffer(key.clone(), claim.clone(), 1, entry)
                .unwrap(),
            HotExitWriteOutcome::Durable { generation: 1 }
        );
        let snapshot = store.read_buffers(key.clone()).unwrap();
        assert_eq!(snapshot.entries.len(), 1);
        assert_eq!(snapshot.entries[0].text, "unsaved");
        assert_eq!(
            snapshot.claims,
            [HotExitCurrentClaim {
                entry_id: "tab1".into(),
                incarnation: claim.incarnation.clone()
            }]
        );
        // An adopter displaces the claim it names; retiring both clears it.
        let HotExitClaimOutcome::Claimed { claim: adopter } = store
            .claim_entry(
                key.clone(),
                epoch,
                "tab1".into(),
                Some(claim.incarnation.clone()),
                new_hot_exit_incarnation().unwrap(),
            )
            .unwrap()
        else {
            panic!("adoption refused");
        };
        assert_eq!(adopter.adopted, std::slice::from_ref(&claim.incarnation));
        store
            .retire_entry(
                key.clone(),
                "tab1".into(),
                vec![adopter.incarnation.clone(), claim.incarnation.clone()],
            )
            .unwrap();
        let after = store.read_buffers(key.clone()).unwrap();
        assert!(after.entries.is_empty() && after.claims.is_empty());
        store.release_entry(key.clone(), claim).unwrap();
        assert!(store.discard_vault(key.clone()).unwrap() > epoch);
        assert!(census_live_object_counts().hot_exit_stores >= 1);
        assert_eq!(
            hot_exit_refusal_reason(HotExitRefusal::VaultFull),
            core::a11y::HOT_EXIT_REASON_VAULT_FULL
        );
        assert_eq!(
            hot_exit_reason_timed_out(),
            core::a11y::HOT_EXIT_REASON_TIMED_OUT
        );
        for (accessor, fragment) in [
            (
                hot_exit_reason_taken_over(),
                core::a11y::HOT_EXIT_REASON_TAKEN_OVER,
            ),
            (
                hot_exit_reason_discard_pending(),
                core::a11y::HOT_EXIT_REASON_DISCARD_PENDING,
            ),
            (
                hot_exit_reason_discarded(),
                core::a11y::HOT_EXIT_REASON_DISCARDED,
            ),
            (
                hot_exit_reason_held_elsewhere(),
                core::a11y::HOT_EXIT_REASON_HELD_ELSEWHERE,
            ),
            (
                hot_exit_reason_earlier_work_pending(),
                core::a11y::HOT_EXIT_REASON_EARLIER_WORK_PENDING,
            ),
            (
                hot_exit_reason_store_unwritable(),
                core::a11y::HOT_EXIT_REASON_STORE_UNWRITABLE,
            ),
            (
                hot_exit_reason_drafts_not_kept(),
                core::a11y::HOT_EXIT_REASON_DRAFTS_NOT_KEPT,
            ),
        ] {
            assert_eq!(accessor, fragment);
        }
        let choices = hot_exit_discard_pending_choices();
        assert_eq!(choices.try_again, core::a11y::HOT_EXIT_CHOICE_TRY_AGAIN);
        assert_eq!(
            choices.close_keeping_copies,
            core::a11y::HOT_EXIT_CHOICE_CLOSE_KEEPING_COPIES
        );
        assert_eq!(choices.cancel, core::a11y::HOT_EXIT_CHOICE_CANCEL);
        assert_eq!(
            choices.yes_no_cancel_instruction,
            core::a11y::HOT_EXIT_CHOICES_YES_NO_CANCEL
        );
        match store.claim_entry(
            key.clone(),
            0,
            "tab2".into(),
            None,
            "NOT-AN-INCARNATION".into(),
        ) {
            Err(HotExitError::InvalidIncarnation { reason }) => {
                assert_eq!(reason, core::a11y::HOT_EXIT_REASON_STORE_UNWRITABLE)
            }
            other => panic!("an invalid incarnation was accepted: {other:?}"),
        }
        match store.claim_entry(
            key,
            0,
            "bad id".into(),
            None,
            new_hot_exit_incarnation().unwrap(),
        ) {
            Err(HotExitError::InvalidEntryId { reason }) => {
                assert_eq!(reason, core::a11y::HOT_EXIT_REASON_STORE_UNWRITABLE)
            }
            other => panic!("an invalid id was accepted: {other:?}"),
        }
    }

    /// W7-7 PR 7 (rounds 25-26; locked decision 05's memory-bounded rule):
    /// thousands of failing files cross the FFI as the EXACT error count
    /// and at most five sample messages — at the initial open scan and at a
    /// rescan, on both paths out of each (the returned report and the
    /// progress stream's Finished report).
    #[test]
    fn every_scan_carries_an_exact_error_count_and_at_most_five_samples_across_the_ffi() {
        struct Recorder(std::sync::Mutex<Vec<ScanProgress>>);
        impl ScanProgressListener for Recorder {
            fn on_progress(&self, event: ScanProgress) {
                self.0.lock().unwrap().push(event);
            }
        }
        fn finished_samples(recorder: &Recorder) -> (u64, usize) {
            recorder
                .0
                .lock()
                .unwrap()
                .iter()
                .find_map(|event| match event {
                    ScanProgress::Finished { report } => {
                        Some((report.error_count, report.error_samples.len()))
                    }
                    _ => None,
                })
                .expect("a Finished event")
        }
        fn write_failing(root: &std::path::Path, fill: u8, len: usize) {
            for n in 0..FAILING {
                std::fs::write(root.join(format!("big-{n:04}.md")), vec![fill; len]).unwrap();
            }
        }

        const FAILING: usize = 3000;
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("ok.md"), "ok\n").unwrap();
        // Every file past the refuse threshold is recorded as an error; a
        // refused file keeps its (mtime, size) row, so a later scan re-reads
        // (and refuses) it only once it changes.
        write_failing(tmp.path(), b'x', 64);
        let mut config = core::SessionConfig::new(tmp.path().join(".slate"));
        config.large_file_refuse_bytes = 32;
        let session = VaultSession {
            inner: core::VaultSession::open(
                Arc::new(core::FsVaultProvider::new(tmp.path().to_path_buf())),
                config,
            )
            .expect("open vault"),
            _census: census_live::Marker::count(&census_live::SESSIONS),
        };

        // The initial open scan.
        let opened = Arc::new(Recorder(std::sync::Mutex::new(Vec::new())));
        let report = session
            .scan_initial_with_progress(CancelToken::new(), opened.clone())
            .unwrap();
        assert_eq!(report.error_count, FAILING as u64);
        assert!(!report.complete);
        assert_eq!(report.error_samples.len(), SCAN_ERROR_SAMPLES);
        assert_eq!(
            finished_samples(&opened),
            (FAILING as u64, SCAN_ERROR_SAMPLES)
        );

        // A rescan, listener-less.
        write_failing(tmp.path(), b'y', 65);
        let report = session.rescan(CancelToken::new()).unwrap();
        assert_eq!(report.error_count, FAILING as u64);
        assert!(!report.complete);
        assert_eq!(report.error_samples.len(), SCAN_ERROR_SAMPLES);

        // A rescan with progress.
        write_failing(tmp.path(), b'z', 66);
        let rescanned = Arc::new(Recorder(std::sync::Mutex::new(Vec::new())));
        let report = session
            .rescan_with_progress(CancelToken::new(), rescanned.clone())
            .unwrap();
        assert_eq!(report.error_count, FAILING as u64);
        assert_eq!(report.error_samples.len(), SCAN_ERROR_SAMPLES);
        assert_eq!(
            finished_samples(&rescanned),
            (FAILING as u64, SCAN_ERROR_SAMPLES)
        );
    }

    /// Round 26: core exports its openable and Markdown sets — the host's
    /// classification is pinned to them.
    #[test]
    fn core_exports_its_openable_and_markdown_sets() {
        assert_eq!(
            openable_document_extensions(),
            ["md", "markdown", "mdown", "mkd", "canvas", "base"]
        );
        assert_eq!(
            markdown_document_extensions(),
            ["md", "markdown", "mdown", "mkd"]
        );
    }

    /// W7-7 PR 7 (AR-18's fallback): the indexed hashes cross the FFI in
    /// the caller's order, `None` for a path the index lacks; the call is
    /// bounded and honours a cancelled token.
    #[test]
    fn indexed_content_hashes_cross_the_ffi_bounded_and_cancellable() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("a.md"), "alpha\n").unwrap();
        std::fs::write(tmp.path().join("b.canvas"), "{}").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        let hashes = session
            .indexed_content_hashes(
                vec!["b.canvas".into(), "missing.md".into(), "a.md".into()],
                CancelToken::new(),
            )
            .unwrap();
        assert_eq!(hashes.len(), 3);
        assert_eq!(
            hashes[0].as_deref(),
            Some(core::content_hash(b"{}").as_str())
        );
        assert_eq!(hashes[1], None);
        assert_eq!(
            hashes[2].as_deref(),
            Some(core::content_hash(b"alpha\n").as_str())
        );

        let limit = max_indexed_hash_paths() as usize;
        assert_eq!(limit, 1024);
        let too_many: Vec<String> = (0..=limit).map(|n| format!("n{n}.md")).collect();
        assert!(matches!(
            session.indexed_content_hashes(too_many, CancelToken::new()),
            Err(VaultError::InvalidArgument { .. })
        ));

        let cancelled = CancelToken::new();
        cancelled.cancel();
        assert!(matches!(
            session.indexed_content_hashes(vec!["a.md".into()], cancelled),
            Err(VaultError::Cancelled)
        ));
    }

    /// Plan 43 PR 20a (#1267): the watcher crosses the FFI — a foreign
    /// listener's `on_external_change` is called once for an external
    /// write, on the watcher's thread, and never after `stop_watching`;
    /// the Watcher reason renders the shared sentence; the sentence window
    /// is core's one number.
    #[test]
    fn the_vault_watcher_reaches_a_foreign_listener_across_the_ffi() {
        use std::sync::atomic::{AtomicUsize, Ordering};

        #[derive(Default)]
        struct Foreign {
            external: AtomicUsize,
            threads: std::sync::Mutex<Vec<String>>,
        }
        impl VaultEventListener for Foreign {
            fn on_error(&self, _code: EventErrorCode, _path: String, _message: String) {}
            fn on_file_change(&self, _event: FileChangeEvent) {}
            fn on_index_phase(&self, _phase: IndexPhase, _files_seen: u64) {}
            fn on_external_change(&self) {
                let name = std::thread::current().name().unwrap_or_default().to_owned();
                self.threads.lock().unwrap().push(name);
                self.external.fetch_add(1, Ordering::SeqCst);
            }
        }

        let tmp = tempfile::tempdir().expect("tempdir");
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        let foreign = Arc::new(Foreign::default());
        session.register_event_listener(foreign.clone());
        // Scanned before arming, so the burst below waits for no spacing.
        session.scan_initial(CancelToken::new()).unwrap();
        assert!(session.start_watching(), "a local vault arms its watch");
        assert!(session.start_watching(), "idempotent");

        std::fs::write(tmp.path().join("outside.md"), "# Made outside Slate\n").unwrap();
        let deadline = std::time::Instant::now() + std::time::Duration::from_secs(15);
        while foreign.external.load(Ordering::SeqCst) == 0 {
            assert!(
                std::time::Instant::now() < deadline,
                "no on_external_change"
            );
            std::thread::sleep(std::time::Duration::from_millis(20));
        }
        assert_eq!(
            foreign.threads.lock().unwrap().first().map(String::as_str),
            Some("slate-watch")
        );

        session.stop_watching();
        let after_stop = foreign.external.load(Ordering::SeqCst);
        std::fs::write(tmp.path().join("after.md"), "# After the stop\n").unwrap();
        std::thread::sleep(std::time::Duration::from_millis(1500));
        assert_eq!(foreign.external.load(Ordering::SeqCst), after_stop);

        assert_eq!(watcher_sentence_spacing_ms(), 60_000);
        let watcher = a11y_render(A11yEvent::VaultRescanFinished {
            reason: RescanReason::Watcher,
            changed: 1,
            removed: 0,
        });
        assert_eq!(
            watcher.text,
            "Files refreshed. 1 new or changed, 0 removed."
        );
    }

    /// Plan 43 PR 21a (#1293): the change feed across the FFI. Two sessions
    /// on one vault stand for two windows: B's create, edit and rename reach
    /// A's window counted, with a summary and the renamed record's hash; the
    /// pages are bounded and resume by keyset; the head and the
    /// acknowledgment work; a gap is a gap; the constants are core's; and the
    /// uncounted sentence renders the approved copy.
    #[test]
    fn the_change_feed_crosses_the_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("edit.md"), "# Edit me\n").unwrap();
        std::fs::write(tmp.path().join("move.md"), "# Move me\n").unwrap();
        let root = tmp.path().to_string_lossy().into_owned();
        let a = VaultSession::open_filesystem(root.clone()).expect("open A");
        a.scan_initial(CancelToken::new()).unwrap();
        assert_eq!(a.register_change_feed().unwrap(), 0);
        let b = VaultSession::open_filesystem(root).expect("open B");
        b.scan_initial(CancelToken::new()).unwrap();
        b.register_change_feed().unwrap();

        b.create_exclusive("new.md".into(), "# New\n".into())
            .unwrap();
        let before = b.get_file_metadata("edit.md".into()).unwrap().unwrap();
        b.save_text(
            "edit.md".into(),
            "# Edited by B\n".into(),
            Some(before.content_hash),
        )
        .unwrap();
        let moved_hash = b
            .get_file_metadata("move.md".into())
            .unwrap()
            .unwrap()
            .content_hash;
        b.rename_file("move.md".into(), "moved.md".into()).unwrap();

        let window = a.change_feed_window(None, CancelToken::new()).unwrap();
        assert_eq!(window.status, ChangeFeedStatus::Exact);
        assert!(window.counted);
        assert_eq!((window.changed, window.removed), (3, 1));
        assert_eq!(window.record_count, 5);
        assert_eq!(
            a.change_feed_head(CancelToken::new()).unwrap(),
            window.to_seq
        );

        for limit in [0, max_change_feed_page_limit() + 1] {
            assert!(matches!(
                a.change_feed_page(window.token.clone(), None, limit, CancelToken::new()),
                Err(VaultError::InvalidArgument { .. })
            ));
        }
        let mut records = Vec::new();
        let mut cursor = None;
        loop {
            let page = a
                .change_feed_page(window.token.clone(), cursor.take(), 2, CancelToken::new())
                .unwrap();
            assert!(page.records.len() <= 2);
            records.extend(page.records);
            match page.next_cursor {
                Some(next) => cursor = Some(next),
                None => break,
            }
        }
        let shape: Vec<(ChangeEffect, &str, ChangeCount)> = records
            .iter()
            .map(|record| (record.effect, record.path.as_str(), record.counted))
            .collect();
        assert_eq!(
            shape,
            [
                (ChangeEffect::Renamed, "moved.md", ChangeCount::Uncounted),
                (ChangeEffect::Removed, "move.md", ChangeCount::Removed),
                (ChangeEffect::Present, "edit.md", ChangeCount::Modified),
                (ChangeEffect::Present, "moved.md", ChangeCount::Created),
                (ChangeEffect::Present, "new.md", ChangeCount::Created),
            ]
        );
        assert_eq!(records[0].renamed_from.as_deref(), Some("move.md"));
        assert_eq!(records[0].from_hash.as_deref(), Some(moved_hash.as_str()));
        let new = records
            .iter()
            .find(|record| record.path == "new.md")
            .unwrap();
        assert_eq!(new.entry, ChangeEntry::File);
        assert!(new.openable);
        assert_eq!(
            new.summary.as_ref().map(|s| s.name.as_str()),
            Some("new.md")
        );
        assert!(new.content_hash.is_some());

        a.acknowledge_change_feed(window.token.clone(), CancelToken::new())
            .unwrap();
        let next = a.change_feed_window(None, CancelToken::new()).unwrap();
        assert_eq!(next.from_seq, window.to_seq);
        assert_eq!((next.record_count, next.changed, next.removed), (0, 0, 0));
        assert!(matches!(
            a.acknowledge_change_feed(window.token, CancelToken::new()),
            Err(VaultError::InvalidArgument { .. })
        ));

        // A third session that never registered has no cursor: a gap.
        let unregistered =
            VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned()).unwrap();
        let gap = unregistered
            .change_feed_window(None, CancelToken::new())
            .unwrap();
        assert_eq!(
            gap.status,
            ChangeFeedStatus::Gap {
                reason: ChangeFeedGap::NoCursor
            }
        );
        assert!(!gap.counted);

        assert_eq!(max_change_feed_page_limit(), 10_000);
        assert_eq!(change_feed_max_passes(), 3);
        let uncounted = a11y_render(A11yEvent::VaultRescanFinishedUncounted {
            reason: RescanReason::Explicit,
            changed: 1,
            removed: 0,
        });
        assert_eq!(
            uncounted.text,
            "Files refreshed. 1 new or changed, 0 removed; changes from other Slate sessions were not counted."
        );
        let none = a11y_render(A11yEvent::VaultRescanFinishedUncounted {
            reason: RescanReason::Foreground,
            changed: 0,
            removed: 0,
        });
        assert_eq!(
            none.text,
            "Files refreshed. No changes found; changes from other Slate sessions were not counted."
        );
    }

    /// W7-7 PR 7 (codex PR 7 round 3, finding 7): the files page's bound
    /// holds across the FFI — 0 and over the maximum are refused, the
    /// maximum is accepted.
    #[test]
    fn files_page_limit_is_bounded_across_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("a.md"), "# A\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();
        let max = core::session::MAX_LIST_FILES_PAGE_LIMIT;

        for limit in [0, max + 1, u32::MAX] {
            let result = session.list_files(
                FileFilter::All,
                Paging {
                    cursor: None,
                    limit,
                },
                CancelToken::new(),
            );
            assert!(
                matches!(result, Err(VaultError::InvalidArgument { .. })),
                "limit {limit}: {:?}",
                result.as_ref().err()
            );
        }
        let page = session
            .list_files(
                FileFilter::All,
                Paging {
                    cursor: None,
                    limit: max,
                },
                CancelToken::new(),
            )
            .unwrap();
        assert_eq!(page.items.len(), 1);
    }

    #[test]
    fn bounded_directory_page_crosses_ffi_with_cursor_and_cancellation() {
        let tmp = tempfile::tempdir().expect("tempdir");
        for directory in ["Zulu", "alpha", "beta"] {
            std::fs::create_dir_all(tmp.path().join(directory)).unwrap();
        }
        std::fs::write(tmp.path().join("note.md"), "# note\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        let first = session
            .list_dir_children_page(
                String::new(),
                Paging {
                    cursor: None,
                    limit: 2,
                },
                CancelToken::new(),
            )
            .unwrap();
        assert_eq!(
            first
                .dirs
                .iter()
                .map(|directory| directory.name.as_str())
                .collect::<Vec<_>>(),
            ["alpha", "beta"]
        );
        assert!(first.files.is_empty());
        assert!(first.truncated);
        assert!(first.next_cursor.is_some());
        assert!(first.snapshot_id.starts_with("v2:"));

        let second = session
            .list_dir_children_page(
                String::new(),
                Paging {
                    cursor: first.next_cursor.clone(),
                    limit: 2,
                },
                CancelToken::new(),
            )
            .unwrap();
        assert_eq!(
            second
                .dirs
                .iter()
                .map(|directory| directory.name.as_str())
                .collect::<Vec<_>>(),
            ["Zulu"]
        );
        assert_eq!(
            second
                .files
                .iter()
                .map(|file| file.name.as_str())
                .collect::<Vec<_>>(),
            ["note.md"]
        );
        assert!(!second.truncated);

        let files_only = session
            .list_dir_files_page(
                String::new(),
                Paging {
                    cursor: None,
                    limit: 1,
                },
                CancelToken::new(),
            )
            .unwrap();
        assert!(files_only.dirs.is_empty());
        assert_eq!(files_only.files[0].name, "note.md");

        let cancelled = CancelToken::new();
        cancelled.cancel();
        assert!(matches!(
            session.list_dir_children_page(
                String::new(),
                Paging {
                    cursor: None,
                    limit: 2,
                },
                cancelled,
            ),
            Err(VaultError::Cancelled)
        ));
    }

    #[test]
    fn create_folder_exclusive_ffi_wrapper_creates_the_directory() {
        let tmp = tempfile::tempdir().expect("tempdir");
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");

        session
            .create_folder_exclusive("imported".into())
            .expect("exclusive folder create");

        assert!(tmp.path().join("imported").is_dir());
    }

    #[test]
    fn frontmatter_top_level_keys_sees_containers_properties_flatten_away() {
        // The flattened property view reports person.name/person.role and
        // never the container, which is exactly what made a flat `person`
        // add look safe (W4-4 round 6).
        let source = "person:\n  name: Alice\n  role: author\ntitle: Hi\n".to_string();
        assert_eq!(
            frontmatter_top_level_keys(source.clone()),
            vec!["person".to_string(), "title".to_string()]
        );
        let flattened: Vec<String> = parse_frontmatter_properties(source)
            .into_iter()
            .map(|property| property.key)
            .collect();
        assert!(!flattened.contains(&"person".to_string()));
    }

    #[test]
    fn round_trip_property_kind_answers_with_the_real_write_read_path() {
        // The host asks this instead of mirroring the classifier
        // (W4-4 adversarial round 5). Key-sensitive:
        let tags_case = round_trip_property_kind(
            "Tags".to_string(),
            PropertyValue::List {
                items: vec![PropertyValue::Text {
                    value: "x".to_string(),
                }],
            },
        );
        assert_eq!(tags_case.as_deref(), Some("tag_list"));
        // Shape-sensitive, including STRUCTURALLY date-shaped but
        // calendar-invalid text:
        assert_eq!(
            round_trip_property_kind(
                "fresh".to_string(),
                PropertyValue::Text {
                    value: "2026-99-99".to_string()
                }
            )
            .as_deref(),
            Some("date")
        );
        assert_eq!(
            round_trip_property_kind(
                "fresh".to_string(),
                PropertyValue::Text {
                    value: "plain".to_string()
                }
            )
            .as_deref(),
            Some("text")
        );
        // Integral floats keep their kind (the round-4 emitter fix):
        assert_eq!(
            round_trip_property_kind("fresh".to_string(), PropertyValue::Float { value: 1.0 })
                .as_deref(),
            Some("number")
        );
        // Unstorable values answer None rather than lying:
        assert_eq!(
            round_trip_property_kind(
                "fresh".to_string(),
                PropertyValue::Wikilink {
                    target: String::new()
                }
            ),
            None
        );
    }

    #[test]
    fn parse_frontmatter_properties_uses_authoritative_source_bytes() {
        let properties = parse_frontmatter_properties(
            "title: External\ncount: 2\ntags: [one, two]\n".to_string(),
        );
        assert_eq!(properties.len(), 3);
        assert_eq!(properties[0].key, "title");
        assert_eq!(properties[0].kind, "text");
        assert_eq!(properties[0].value_json, "\"External\"");
        assert_eq!(properties[1].key, "count");
        assert_eq!(properties[1].kind, "number");
        assert_eq!(properties[1].value_json, "2");
        assert_eq!(properties[2].key, "tags");
        assert_eq!(properties[2].kind, "tag_list");
        assert_eq!(properties[2].value_json, "[\"one\",\"two\"]");
    }

    /// #1147 (contract 32 I8): the composer a host reaches is the one the
    /// composed save writes with, so a note created from its split buffer
    /// holds the same bytes a `save_composed` of it would.
    #[test]
    fn compose_note_is_the_composed_saves_own_bytes() {
        for (fm, body) in [
            ("", "Body only\n"),
            ("title: Ghost\n", "Body\n"),
            ("title: Ghost\n\n\n", "Body\n"),
            ("a: 1\r\n", "line one\r\nline two"),
        ] {
            assert_eq!(
                compose_note(fm.to_string(), body.to_string()),
                core::compose_note(fm, body)
            );
        }
        assert_eq!(compose_note(String::new(), "x".to_string()), "x");
        assert_eq!(
            compose_note("title: Ghost\n".to_string(), "Body\n".to_string()),
            "---\ntitle: Ghost\n---\nBody\n"
        );
    }

    /// Plan 43 PR 29 §7: `split_note` is `compose_note`'s inverse for the
    /// bytes a composed save writes — the note, not its parts, round
    /// trips, since `compose_note` canonicalises some frontmatter shapes
    /// — and its offsets are `read_note_parts`' for those bytes.
    #[test]
    fn split_note_inverts_compose_note() {
        let tmp = tempfile::tempdir().unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into()).unwrap();
        for (index, (fm, body)) in [
            ("", "Body only\n"),
            ("title: Ghost\n", "Body\n"),
            ("title: Ghost\n\n\n", "Body\n"),
            ("a: 1\r\n", "line one\r\nline two"),
            ("", "---\nnot: frontmatter\n"),
            ("", ""),
        ]
        .into_iter()
        .enumerate()
        {
            let composed = compose_note(fm.to_string(), body.to_string());
            let split = split_note(composed.clone());
            assert_eq!(
                compose_note(split.fm_source.clone(), split.body.clone()),
                composed,
                "{fm:?} + {body:?}"
            );
            let path = format!("n{index}.md");
            std::fs::write(tmp.path().join(&path), &composed).unwrap();
            let read = session.read_note_parts(path).unwrap();
            assert_eq!(
                (
                    split.fm_source,
                    split.body,
                    split.body_byte_offset,
                    split.body_line_offset
                ),
                (
                    read.fm_source,
                    read.body,
                    read.body_byte_offset,
                    read.body_line_offset
                )
            );
        }
    }

    /// Plan 43 PR 29 §7: the plan crosses the FFI field for field — a
    /// divergent peer pair restores as the latest text in its tab, a
    /// recovered note keeping the older entry's id, and the displaced tab.
    #[test]
    fn the_restore_plan_crosses_the_ffi() {
        let tmp = tempfile::tempdir().unwrap();
        std::fs::write(tmp.path().join("a.md"), "# A\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into()).unwrap();
        let baseline = Some(core::vault::content_hash(b"# A\n"));
        let entry = |id: &str, text: &str, minute: u32| HotExitEntry {
            entry_id: id.into(),
            incarnation: format!("inc-{id}"),
            generation: 1,
            path: "a.md".into(),
            text: text.into(),
            baseline_hash: baseline.clone(),
            baseline_file_id: None,
            written_at: format!("2026-11-01T00:{minute:02}:00.000Z"),
        };
        let plan = session.plan_hot_exit_restore(
            HotExitSnapshot {
                epoch: 1,
                entries: vec![entry("p1", "older", 1), entry("p2", "newer", 2)],
                claims: vec![
                    HotExitCurrentClaim {
                        entry_id: "p1".into(),
                        incarnation: "claim-p1".into(),
                    },
                    HotExitCurrentClaim {
                        entry_id: "orphan".into(),
                        incarnation: "claim-orphan".into(),
                    },
                ],
            },
            vec!["p1".into(), "p2".into()],
        );
        assert_eq!(plan.layout.len(), 1);
        assert_eq!(plan.layout[0].entry_id, "p2");
        assert_eq!(plan.layout[0].text, "newer");
        assert_eq!(
            plan.layout[0].decision,
            HotExitRestore::Restore {
                path: "a.md".into()
            }
        );
        assert_eq!(plan.new_tabs.len(), 1);
        let recovered = &plan.new_tabs[0];
        assert_eq!(recovered.entry_id, "p1");
        assert_eq!(recovered.path, "a (recovered).md");
        assert_eq!(recovered.text, "older");
        assert_eq!(recovered.observed_claim.as_deref(), Some("claim-p1"));
        assert_eq!(recovered.entry.incarnation, "inc-p1");
        assert_eq!(plan.displaced.len(), 1);
        assert_eq!(plan.displaced[0].entry_id, "p1");
        assert_eq!(plan.displaced[0].text, "newer");
        assert_eq!(
            plan.orphan_claims,
            [HotExitCurrentClaim {
                entry_id: "orphan".into(),
                incarnation: "claim-orphan".into(),
            }]
        );
        assert!(plan.redundant.is_empty());
    }

    /// W7-7 (#1249): the error detail a host gets through the FFI is the
    /// detail core renders for the same error, variant by variant — the
    /// boundary's flattening and `vault_error_detail`'s re-mapping lose
    /// nothing and mis-route nothing. A mapping that swapped two arms, or
    /// passed a structured variant's field dump through, fails here.
    #[test]
    fn vault_error_detail_crosses_the_ffi_as_core_renders_it() {
        fn witnesses() -> Vec<core::VaultError> {
            type C = core::VaultError;
            vec![
                C::Io(std::io::Error::other("Access is denied. (os error 5)")),
                C::Db(core::db::DbError::UnsupportedVersion {
                    db_version: 9,
                    runner_max: 8,
                }),
                C::InvalidPath {
                    path: "../out.md".into(),
                    reason: "escapes the vault".into(),
                },
                C::Trash {
                    message: "refused".into(),
                },
                C::Cancelled,
                C::InvalidUtf8 {
                    path: "notes.md".into(),
                },
                C::FileTooLarge {
                    path: "notes.md".into(),
                    size: 7,
                },
                C::InvalidQuery {
                    message: "bad query".into(),
                },
                C::Unsupported {
                    feature: "Tag scope".into(),
                },
                C::InvalidArgument {
                    message: "out of range".into(),
                },
                C::TrashConfirmationChanged {
                    message: "changed".into(),
                },
                C::StructuralMutationIncomplete {
                    path: "a.md".into(),
                    message: "incomplete".into(),
                },
                C::DestinationExists {
                    path: "notes.md".into(),
                },
                C::WriteConflict {
                    current_content_hash: "a".repeat(64),
                    expected_content_hash: "b".repeat(64),
                    current_mtime_ms: 1_790_116_253_121,
                },
                C::SavedButUnindexed {
                    new_content_hash: "c".repeat(64),
                    detail: "locked.".into(),
                },
                C::HistoryUnavailable {
                    path: "notes.md".into(),
                    reason: "mismatch".into(),
                },
                C::MalformedFrontmatter {
                    path: "notes.md".into(),
                    reason: "bad yaml".into(),
                },
                C::BibSourceUnreadable {
                    path: "library.bib".into(),
                    reason: "missing".into(),
                },
                C::CslStyleUnreadable {
                    path: "ieee.csl".into(),
                    reason: "not xml".into(),
                },
                C::PrefsUnreadable {
                    path: "prefs.json".into(),
                    reason: "not json".into(),
                },
            ]
        }
        let mut seen = std::collections::BTreeSet::new();
        for (crossed, direct) in witnesses().into_iter().zip(witnesses()) {
            let variant: String = format!("{direct:?}")
                .chars()
                .take_while(char::is_ascii_alphanumeric)
                .collect();
            let expected = core::a11y::vault_error_detail(&direct);
            assert_eq!(
                vault_error_detail(VaultError::from(crossed)),
                expected,
                "{variant}"
            );
            assert!(!expected.contains('@'), "{variant}: {expected}");
            seen.insert(variant);
        }
        assert_eq!(
            seen.len(),
            20,
            "one witness per VaultError variant: {seen:?}"
        );
    }

    /// #1288: a host asks core what an embed's target is, and gets core's
    /// answer for every case of the extension.
    #[test]
    fn embed_target_kind_crosses_the_ffi() {
        for path in ["Projects.base", "PROJECTS.BASE", "note.md", "x.base.md"] {
            assert_eq!(
                embed_target_kind(path.into()),
                EmbedTargetKind::from(core::a11y::embed_target_kind(path)),
                "{path}"
            );
        }
        assert_eq!(
            embed_target_kind("Projects.base".into()),
            EmbedTargetKind::Base
        );
        assert_eq!(embed_target_kind("note.md".into()), EmbedTargetKind::Note);
    }

    /// #1278: the card title a host gets through the FFI is core's, and it
    /// is the title the EmbedPreviewShown announcement speaks.
    #[test]
    fn resolved_embed_title_crosses_the_ffi_as_core_renders_it() {
        for resolved in [
            ResolvedEmbed::Note {
                target_path: "a/b.md".into(),
            },
            ResolvedEmbed::Section {
                target_path: "a/b.md".into(),
                heading: "Plan".into(),
            },
            ResolvedEmbed::Block {
                target_path: "a/b.md".into(),
            },
            ResolvedEmbed::Image {
                target_path: "img/c.png".into(),
                alt: Some("Chart".into()),
            },
            ResolvedEmbed::Image {
                target_path: "img/c.png".into(),
                alt: None,
            },
            ResolvedEmbed::Base {
                target_path: "lists/Reading.base".into(),
            },
        ] {
            let direct = core::a11y::resolved_embed_title(&resolved.clone().into());
            assert_eq!(
                resolved_embed_title(resolved.clone()),
                direct,
                "{resolved:?}"
            );
            let event = A11yEvent::EmbedPreviewShown {
                target: "t".into(),
                resolved,
            };
            assert!(a11y_render(event).text.contains(&direct));
        }
    }

    /// W7-7 (#1249): the integrity detail a host gets through the FFI is
    /// core's sentence, byte for byte.
    #[test]
    fn editor_integrity_detail_crosses_the_ffi_as_core_renders_it() {
        assert_eq!(
            editor_integrity_detail(),
            core::a11y::editor_integrity_detail()
        );
        assert!(!editor_integrity_detail().trim().is_empty());
    }

    /// Plan 47 CB-17b (#1866, CD11): each member of `RunningWork` crosses
    /// the FFI as its own member, and the press on a button whose work is
    /// still running renders core's sentence at core's priority.
    #[test]
    fn work_still_running_crosses_the_ffi_as_core_renders_it() {
        use slate_core::a11y::RunningWork as CoreWork;
        for (ffi, core_work, sentence) in [
            (
                RunningWork::BulkRenamePreview,
                CoreWork::BulkRenamePreview,
                "The preview is still running.",
            ),
            (
                RunningWork::BulkRenameApply,
                CoreWork::BulkRenameApply,
                "The rename is still running.",
            ),
            (
                RunningWork::ExpandLoadedFolders,
                CoreWork::ExpandLoadedFolders,
                "Folders are still expanding.",
            ),
        ] {
            assert_eq!(CoreWork::from(ffi), core_work);
            let rendered = a11y_render(A11yEvent::WorkStillRunning { work: ffi });
            assert_eq!(rendered.text, sentence, "{ffi:?}");
            assert_eq!(rendered.priority, A11yPriority::High, "{ffi:?}");
        }
    }

    /// Plan 47 CB-16 (#1830, CD10): each member of `ImportPhase` crosses the
    /// FFI as its own member and gives core's line; the cancel event renders
    /// the Cancelling line at High, and the summary crosses field by field.
    #[test]
    fn each_import_phase_crosses_and_renders_cores_line() {
        use slate_core::a11y::ImportPhase as CorePhase;
        for (ffi, core_phase, line) in [
            (ImportPhase::Importing, CorePhase::Importing, "Importing…"),
            (
                ImportPhase::Finishing,
                CorePhase::Finishing,
                "Finishing import…",
            ),
            (ImportPhase::Moving, CorePhase::Moving, "Moving items…"),
            (
                ImportPhase::Cancelling,
                CorePhase::Cancelling,
                "Cancelling import…",
            ),
        ] {
            assert_eq!(CorePhase::from(ffi), core_phase);
            assert_eq!(import_status_line(ffi), line, "{ffi:?}");
        }
        let cancelling = a11y_render(A11yEvent::ImportCancelling);
        assert_eq!(cancelling.text, import_status_line(ImportPhase::Cancelling));
        assert_eq!(cancelling.priority, A11yPriority::High);
        let finished = a11y_render(A11yEvent::ImportFinished {
            copied_files: 3,
            copied_folders: 1,
            moved_items: 0,
            reconciled_items: 0,
            destination: "Projects/Inbox".into(),
            cancelled: true,
            not_imported: 0,
            warnings: 0,
            stopped_at_entry_limit: None,
        });
        assert_eq!(
            finished.text,
            "Copied 3 files and 1 folder to Inbox. Import cancelled; completed copies remain."
        );
        assert_eq!(finished.priority, A11yPriority::Medium);
    }

    /// The mac corpus mirror must stay in lockstep with `corpus()`.
    ///
    /// `A11yCorpusCensusTests.swift` hand-lists every corpus event in
    /// order and compares against the committed artifact. That check is
    /// real but it only runs in CI, so a vocabulary addition that forgets
    /// the Swift list costs a full round-trip to discover — which is
    /// exactly what it cost when this test did not exist. Parsing the
    /// Swift list here turns it into a local failure.
    ///
    /// Order matters: the Swift census compares index by index, so a
    /// correctly-populated list in the wrong order fails there too.
    ///
    /// SCOPE: case names and their order, NOT parameters — two entries
    /// of the same variant with swapped arguments read identically
    /// here. The Swift census still catches that (it compares full
    /// event identity against the artifact); this is the cheap local
    /// tripwire for the mistake that actually happens, which is
    /// forgetting the list entirely.
    ///
    /// ASYMMETRY WITH THE WINDOWS TWIN, deliberately: this parser is
    /// LINE-oriented (one entry per line, each starting with `.`),
    /// while `the_windows_corpus_mirror_lists_every_event_in_order`
    /// scans the whole slice and is robust to any wrapping. The
    /// difference is not an oversight — it follows the formatters. C#
    /// entries are re-wrapped by `dotnet format`, which runs in CI and
    /// would break a line-oriented parser; the Swift census is written
    /// one entry per line and `swift-format` leaves those lines alone.
    /// Should that ever change, a wrapped Swift entry fails LOUDLY
    /// (the continuation line does not start with `.`, so the entry
    /// count drops and the length assertion fires) rather than being
    /// skipped silently — the safe failure mode, and the reason the
    /// simpler parser is acceptable here.
    #[test]
    fn the_mac_corpus_mirror_lists_every_event_in_order() {
        /// The leading identifier of a Rust `Debug` rendering.
        fn debug_head(debug: &str) -> String {
            debug
                .chars()
                .take_while(|c| c.is_ascii_alphanumeric())
                .collect()
        }

        /// uniffi lower-camelises Swift case names; every name in this
        /// vocabulary is CamelCase, so lowering the first character is
        /// the same transform.
        fn lower_first(name: &str) -> String {
            let mut chars = name.chars();
            match chars.next() {
                Some(first) => first.to_ascii_lowercase().to_string() + chars.as_str(),
                None => String::new(),
            }
        }

        /// The leading Swift case name of `.someCase(…)`, already
        /// stripped of its dot.
        fn swift_case(rest: &str) -> String {
            rest.split(|c: char| !c.is_ascii_alphanumeric())
                .next()
                .unwrap_or_default()
                .to_string()
        }

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let swift = std::fs::read_to_string(
            manifest.join("../../apps/slate-mac/Tests/SlateMacTests/A11yCorpusCensusTests.swift"),
        )
        .expect("mac corpus census source");

        // Bounded to the corpus literal: the file's `corpusURL` helper
        // is a `.deletingLastPathComponent()` chain whose lines are
        // indistinguishable from entry heads by shape alone.
        let body = swift
            .split_once("var corpus: [A11yEvent] {")
            .expect("corpus declaration")
            .1;
        let body = body
            .split_once(
                "
        ]",
            )
            .expect("corpus terminator")
            .0;

        // Every `.someCase` at the head of a list element, in order.
        // A nested family (`.canvas(event: .canvasMovedTo(…))`) reports
        // `canvas/canvasMovedTo`: without the inner case the wrapper
        // would flatten 165 distinct entries into one indistinguishable
        // name and the order check would stop meaning anything.
        let listed: Vec<String> = body
            .lines()
            .map(str::trim)
            .filter(|line| line.starts_with('.'))
            .map(|line| {
                let head = swift_case(line.trim_start_matches('.'));
                match line.split_once("event: .") {
                    Some((_, rest)) => format!("{head}/{}", swift_case(rest)),
                    None => head,
                }
            })
            .filter(|name| !name.is_empty())
            .collect();

        // `corpus()` in the same shape: the Debug head, lower-camelised
        // the way uniffi names Swift cases.
        let expected: Vec<String> = core::a11y::corpus()
            .iter()
            .map(|event| {
                let debug = format!("{event:?}");
                let head = lower_first(&debug_head(&debug));
                match debug.split_once("event: ") {
                    Some((_, rest)) => format!("{head}/{}", lower_first(&debug_head(rest))),
                    None => head,
                }
            })
            .collect();

        assert_eq!(
            listed.len(),
            expected.len(),
            "the mac corpus mirror lists {} events, the vocabulary has {}",
            listed.len(),
            expected.len()
        );
        for (index, (got, want)) in listed.iter().zip(expected.iter()).enumerate() {
            assert_eq!(
                got, want,
                "mac corpus mirror diverges at index {index}: listed {got}, vocabulary has {want}"
            );
        }
    }

    /// The Windows twin of the tripwire above (W6-1 0a, #745).
    ///
    /// The C# census (`A11yCorpusCensus`) fails by design when the
    /// vocabulary grows without it — but only after
    /// `generate-bindings.ps1` has rebuilt the cdylib AND `dotnet test`
    /// has run, i.e. a full local round-trip later than the mac half,
    /// which fails right here in `cargo test`. That asymmetry is the
    /// whole reason this exists: forgetting the C# list is exactly as
    /// easy as forgetting the Swift one, and it should cost the same.
    ///
    /// SCOPE: variant names and their order, NOT parameters — the C#
    /// census still compares full event identity against the artifact.
    #[test]
    fn the_windows_corpus_mirror_lists_every_event_in_order() {
        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let census = std::fs::read_to_string(manifest.join(
            "../../apps/slate-windows/tests/SlateWindows.Tests/Censuses/A11yCorpusCensus.cs",
        ))
        .expect("windows corpus census source");

        // Bounded to the mirror literal so a doc comment or an
        // assertion message naming a variant cannot be counted.
        let body = census
            .split_once("private static readonly A11yEvent[] Corpus =")
            .expect("corpus declaration")
            .1;
        let body = body.split_once("\n    ];").expect("corpus terminator").0;

        fn head(text: &str) -> String {
            text.chars()
                .take_while(|c| c.is_ascii_alphanumeric())
                .collect()
        }

        // `new A11yEvent.X(` heads, in order. An `A11yEvent` never
        // nests inside another, so scanning the whole slice is safe
        // under any line wrapping the formatter chooses. A nested
        // family reports `Canvas/CanvasMovedTo`: without the inner
        // variant the wrapper would flatten 165 distinct entries into
        // one name and the order check would stop meaning anything.
        let listed: Vec<String> = body
            .match_indices("new A11yEvent.")
            .map(|(at, marker)| {
                let rest = &body[at + marker.len()..];
                let outer = head(rest);
                // A nested family's inner constructor is named after its
                // wrapper (`new CanvasA11yEvent.` under `Canvas`, `new
                // GraphA11yEvent.` under `Graph`) — W6-2 0a generalised the
                // marker so a second family cannot satisfy a first's slot.
                let inner_marker = format!("new {outer}A11yEvent.");
                match rest.split_once(inner_marker.as_str()) {
                    Some((before, inner)) if !before.contains("new A11yEvent.") => {
                        format!("{outer}/{}", head(inner))
                    }
                    _ => outer,
                }
            })
            .collect();

        let expected: Vec<String> = core::a11y::corpus()
            .iter()
            .map(|event| {
                let debug = format!("{event:?}");
                let outer = head(&debug);
                match debug.split_once("event: ") {
                    Some((_, inner)) => format!("{outer}/{}", head(inner)),
                    None => outer,
                }
            })
            .collect();

        assert_eq!(
            listed.len(),
            expected.len(),
            "the Windows corpus mirror lists {} events, the vocabulary has {}",
            listed.len(),
            expected.len()
        );
        for (index, (got, want)) in listed.iter().zip(expected.iter()).enumerate() {
            assert_eq!(
                got, want,
                "Windows corpus mirror diverges at index {index}: listed {got}, \
                 vocabulary has {want}"
            );
        }
    }

    /// The mac coalescer's class switch must agree with the ONE list
    /// core pins (contracts doc 0a-8, and 0b-17 which adds this test).
    ///
    /// Coalescing TIMING is host-side by design — a pure render has no
    /// clock — but the class MEMBERSHIP is not: both hosts collapse the
    /// same bursts only if they route the same events into the same
    /// classes. 0a-8 put that list in one Rust doc comment and asked
    /// the hosts to copy it, and nothing checked that the copy stayed
    /// faithful. A core event added to the navigation or filter class
    /// that mac's switch does not route now fails `cargo test`, in the
    /// same fast lane as the two corpus-mirror tripwires — rather than
    /// after a full `generate-bindings` + host round trip, or never.
    ///
    /// SCOPE: membership per class, both directions. The 200 ms window,
    /// the latest-wins rule and the High-flushes-and-drops rule stay
    /// the hosts' own tests (`CanvasAnnouncerTests`).
    /// uniffi lower-camelises Swift case names; every name in this
    /// vocabulary is CamelCase, so lowering the first character is the
    /// same transform. C# keeps the Rust spelling, so the C# side
    /// lower-cases too and the two tripwires compare in one alphabet.
    fn lower_first(name: &str) -> String {
        let mut chars = name.chars();
        match chars.next() {
            Some(first) => first.to_ascii_lowercase().to_string() + chars.as_str(),
            None => String::new(),
        }
    }

    /// The ONE pinned coalescing-class list, read out of core's own doc
    /// comment (0a-8) and checked against the enum it names.
    ///
    /// Shared by BOTH host tripwires, deliberately: two copies of this
    /// parser would be the same curated-list defect one level up, which
    /// is the class this programme keeps closing rather than patching.
    /// Remove C# line and block comments, so a scrape over the result
    /// reads CODE rather than prose about code.
    ///
    /// Bounded to what the caller needs and honest about it: the slice
    /// this runs over is a `switch` expression's arms, which contain no
    /// string or character literals, so the scanner does not track them.
    /// A literal introduced there would need that added — the assertion
    /// below the call site would start failing rather than passing
    /// wrongly, because a stripped literal removes routes rather than
    /// inventing them.
    fn strip_csharp_comments(source: &str) -> String {
        let bytes = source.as_bytes();
        let mut out = String::with_capacity(source.len());
        let mut at = 0usize;
        while at < bytes.len() {
            if bytes[at..].starts_with(b"//") {
                match source[at..].find('\n') {
                    Some(end) => at += end,
                    None => break,
                }
            } else if bytes[at..].starts_with(b"/*") {
                match source[at + 2..].find("*/") {
                    Some(end) => at += 2 + end + 2,
                    None => break,
                }
            } else {
                let ch = source[at..].chars().next().expect("a char boundary");
                out.push(ch);
                at += ch.len_utf8();
            }
        }
        out
    }

    #[test]
    fn the_csharp_comment_stripper_removes_decoys_and_keeps_code() {
        let stripped = strip_csharp_comments(
            "CanvasA11yEvent.Real => EventClass.Navigation,\n             // CanvasA11yEvent.LineDecoy => EventClass.Navigation,\n             /* CanvasA11yEvent.BlockDecoy => EventClass.Filter, */\n             CanvasA11yEvent.AlsoReal => EventClass.Filter,\n",
        );
        assert!(stripped.contains("CanvasA11yEvent.Real"));
        assert!(stripped.contains("CanvasA11yEvent.AlsoReal"));
        assert!(
            !stripped.contains("Decoy"),
            "a name that appears only in a comment must not survive into \
             the scrape: {stripped}"
        );
    }

    fn pinned_coalescing_classes(
        core_source: &str,
        family: &str,
    ) -> std::collections::BTreeMap<String, std::collections::BTreeSet<String>> {
        use std::collections::{BTreeMap, BTreeSet};

        // Bounded to the class-key section so a variant named anywhere
        // else in the module doc cannot be counted.
        let pinned_section = core_source
            .split_once("// ## Coalescing class keys")
            .expect("the coalescing class-key section")
            .1;
        let pinned_section = pinned_section
            .split_once("// - Everything else posts immediately")
            .expect("the section's terminator")
            .0;

        let mut pinned: BTreeMap<String, BTreeSet<String>> = BTreeMap::new();
        let mut found_a_class = false;
        for chunk in pinned_section.split("// - **`") {
            let Some((class, rest)) = chunk.split_once("`**") else {
                continue;
            };
            found_a_class = true;
            let entry = pinned.entry(class.to_string()).or_default();
            // FAMILY-QUALIFIED (W6-2 0a): the one list carries both the
            // canvas's and the graph's members under shared class names,
            // and each host switch is compared against its own family.
            let family_marker = format!("[`{family}::");
            for (at, marker) in rest.match_indices(family_marker.as_str()) {
                let name: String = rest[at + marker.len()..]
                    .chars()
                    .take_while(|c| c.is_ascii_alphanumeric())
                    .collect();
                entry.insert(lower_first(&name));
            }
        }
        // A class the other family alone populates is not this family's.
        pinned.retain(|_, names| !names.is_empty());
        assert!(
            found_a_class && !pinned.is_empty(),
            "the class-key doc comment parsed to nothing for {family}; its shape changed"
        );

        // Every name the doc comment carries must still BE a variant —
        // a rename that misses the comment is the other way this rots.
        let variants: BTreeSet<String> = {
            let needle = format!("pub enum {family} {{");
            let decl = core_source
                .find(needle.as_str())
                .unwrap_or_else(|| panic!("{family} declaration"));
            let body = &core_source[decl..];
            let body = &body[..body.find("\n}\n").expect("enum terminator")];
            body.lines()
                .map(str::trim)
                .filter(|line| line.starts_with(|c: char| c.is_ascii_uppercase()))
                .map(|line| {
                    lower_first(
                        &line
                            .chars()
                            .take_while(|c| c.is_ascii_alphanumeric())
                            .collect::<String>(),
                    )
                })
                .collect()
        };
        for (class, names) in &pinned {
            for name in names {
                assert!(
                    variants.contains(name),
                    "the {class} class lists {name}, which is not a {family} variant"
                );
            }
        }
        pinned
    }

    #[test]
    fn the_mac_coalescing_switch_matches_the_pinned_class_list() {
        use std::collections::{BTreeMap, BTreeSet};

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let core_source = std::fs::read_to_string(manifest.join("../slate-core/src/a11y.rs"))
            .expect("core a11y source");
        let swift = std::fs::read_to_string(
            manifest.join("../../apps/slate-mac/Sources/SlateMac/Canvas/CanvasAnnouncer.swift"),
        )
        .expect("mac announcer source");

        let pinned = pinned_coalescing_classes(&core_source, "CanvasA11yEvent");

        // --- The copy: mac's switch ----------------------------------
        let switch = swift
            .split_once("func coalescingClass(of event: CanvasA11yEvent) -> EventClass?")
            .expect("mac coalescing switch")
            .1;
        let switch = switch
            .split_once("default:")
            .expect("the switch's default arm")
            .0;

        let mut mac: BTreeMap<String, BTreeSet<String>> = BTreeMap::new();
        for arm in switch.split("case ").skip(1) {
            let (cases, tail) = arm.split_once(':').expect("case arm ends in a colon");
            let class: String = tail
                .split_once("return .")
                .expect("case arm returns a class")
                .1
                .chars()
                .take_while(|c| c.is_ascii_alphanumeric())
                .collect();
            let entry = mac.entry(class).or_default();
            for (at, _) in cases.match_indices('.') {
                let name: String = cases[at + 1..]
                    .chars()
                    .take_while(|c| c.is_ascii_alphanumeric())
                    .collect();
                if !name.is_empty() {
                    entry.insert(name);
                }
            }
        }

        assert_eq!(
            mac, pinned,
            "mac's coalescing switch and the class list core pins (0a-8) disagree. \
             Left is CanvasAnnouncer.swift, right is the a11y.rs doc comment; a core \
             event in either class that the switch does not route is spoken \
             uncoalesced on mac and coalesced on Windows, which is a §W-D difference \
             no corpus entry can show."
        );
    }

    /// The graph family's copy of the same tripwire (W6-2 0a, #746;
    /// contracts doc 0a-9): mac's `GraphAnnouncer` switch routes exactly
    /// the four graph classes the one list pins. The Windows twin arrives
    /// with PR A's `GraphAnnouncer.cs`; until then the Windows assertion
    /// covers the canvas file alone, by design.
    #[test]
    fn the_mac_graph_coalescing_switch_matches_the_pinned_class_list() {
        use std::collections::{BTreeMap, BTreeSet};

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let core_source = std::fs::read_to_string(manifest.join("../slate-core/src/a11y.rs"))
            .expect("core a11y source");
        let swift = std::fs::read_to_string(
            manifest.join("../../apps/slate-mac/Sources/SlateMac/Graph/GraphAnnouncer.swift"),
        )
        .expect("mac graph announcer source");

        let pinned = pinned_coalescing_classes(&core_source, "GraphA11yEvent");
        assert_eq!(pinned.len(), 4, "the graph family pins four classes (0a-9)");

        let switch = swift
            .split_once("func coalescingClass(of event: GraphA11yEvent) -> EventClass?")
            .expect("mac graph coalescing switch")
            .1;
        let switch = switch
            .split_once("default:")
            .expect("the switch's default arm")
            .0;

        let mut mac: BTreeMap<String, BTreeSet<String>> = BTreeMap::new();
        for arm in switch.split("case ").skip(1) {
            let (cases, tail) = arm.split_once(':').expect("case arm ends in a colon");
            let class: String = tail
                .split_once("return .")
                .expect("case arm returns a class")
                .1
                .chars()
                .take_while(|c| c.is_ascii_alphanumeric())
                .collect();
            let entry = mac.entry(class).or_default();
            for (at, _) in cases.match_indices('.') {
                let name: String = cases[at + 1..]
                    .chars()
                    .take_while(|c| c.is_ascii_alphanumeric())
                    .collect();
                if !name.is_empty() {
                    entry.insert(name);
                }
            }
        }

        assert_eq!(
            mac, pinned,
            "mac's graph coalescing switch and the class list core pins (0a-9) disagree. \
             Left is GraphAnnouncer.swift, right is the a11y.rs doc comment."
        );
    }

    /// The Windows twin of the tripwire above (W6-1 PR C, #745).
    ///
    /// 0b-17 pinned the MAC copy of the one class list and its own
    /// failure message assumed the Windows copy was faithful — which
    /// nothing checked. That is the asymmetry 0a-3 already closed for
    /// the corpus mirrors ("two tripwires, symmetric"), reappearing one
    /// subsystem over: forgetting the C# switch is exactly as easy as
    /// forgetting the Swift one, and until now it cost a full
    /// `generate-bindings` + `dotnet test` round trip to find, or
    /// nothing at all — the C# side has no behavioural test that can see
    /// a MISSING class, only that the classes it has behave.
    ///
    /// SCOPE: membership per class, both directions, exactly as the mac
    /// half. The 200 ms window, latest-wins and the High-flushes rule
    /// stay `CanvasAnnouncerTests`'.
    #[test]
    fn the_windows_coalescing_switch_matches_the_pinned_class_list() {
        use std::collections::{BTreeMap, BTreeSet};

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let core_source = std::fs::read_to_string(manifest.join("../slate-core/src/a11y.rs"))
            .expect("core a11y source");
        let csharp = std::fs::read_to_string(
            manifest.join("../../apps/slate-windows/src/SlateWindows/Canvas/CanvasAnnouncer.cs"),
        )
        .expect("windows announcer source");

        let pinned = pinned_coalescing_classes(&core_source, "CanvasA11yEvent");

        // --- The copy: the C# switch expression ----------------------
        // Bounded to the switch body, and terminated at the discard arm
        // for the same reason mac's is bounded at `default:` — an arm
        // past it routes nothing.
        let switch = csharp
            .split_once("CoalescingClassOf(CanvasA11yEvent @event) => @event switch")
            .expect("windows coalescing switch")
            .1;
        let switch = switch
            .split_once("_ => null,")
            .expect("the switch's discard arm")
            .0;

        // COMMENTS OUT FIRST. A scrape reads text, and text includes the
        // text somebody wrote to explain the code — so an arm named only
        // in a `// CanvasA11yEvent.Foo routes here` note would satisfy
        // this tripwire while the switch routed nothing. That is the
        // 0a round-6 decoy class exactly (an unused declaration carrying
        // the words a scrape looks for), and it is one function to close.
        let switch = strip_csharp_comments(switch);
        let switch = switch.as_str();

        // Each arm is `⟨patterns⟩ => EventClass.⟨Class⟩,`; the patterns
        // are `CanvasA11yEvent.X` joined by `or`, wrapped freely by
        // `dotnet format`, so the arm is split on its RESULT rather
        // than on lines (the recorded reason the Windows corpus mirror's
        // parser is slice-oriented too).
        let mut windows: BTreeMap<String, BTreeSet<String>> = BTreeMap::new();
        let mut cursor = 0usize;
        for (at, marker) in switch.match_indices("=> EventClass.") {
            let class: String = switch[at + marker.len()..]
                .chars()
                .take_while(|c| c.is_ascii_alphanumeric())
                .collect();
            let entry = windows.entry(lower_first(&class)).or_default();
            let patterns = &switch[cursor..at];
            for (name_at, name_marker) in patterns.match_indices("CanvasA11yEvent.") {
                let name: String = patterns[name_at + name_marker.len()..]
                    .chars()
                    .take_while(|c| c.is_ascii_alphanumeric())
                    .collect();
                if !name.is_empty() {
                    entry.insert(lower_first(&name));
                }
            }
            cursor = at + marker.len();
        }

        assert_eq!(
            windows, pinned,
            "the Windows coalescing switch and the class list core pins (0a-8) \
             disagree. Left is CanvasAnnouncer.cs, right is the a11y.rs doc comment; \
             a core event in either class that the switch does not route is spoken \
             coalesced on mac and uncoalesced on Windows, which is a §W-D difference \
             no corpus entry can show."
        );
    }

    /// The Windows GRAPH twin (W6-2 PR A, #746, contract A-10): the graph
    /// relay's switch against the four classes core pins on the graph
    /// family (0a-9), membership per class in both directions — the same
    /// scrape as the canvas twin above, keyed on `Graph/GraphAnnouncer.cs`.
    #[test]
    fn the_windows_graph_coalescing_switch_matches_the_pinned_class_list() {
        use std::collections::{BTreeMap, BTreeSet};

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let core_source = std::fs::read_to_string(manifest.join("../slate-core/src/a11y.rs"))
            .expect("core a11y source");
        let csharp = std::fs::read_to_string(
            manifest.join("../../apps/slate-windows/src/SlateWindows/Graph/GraphAnnouncer.cs"),
        )
        .expect("windows graph announcer source");

        let pinned = pinned_coalescing_classes(&core_source, "GraphA11yEvent");
        assert_eq!(pinned.len(), 4, "the graph family pins four classes (0a-9)");

        let switch = csharp
            .split_once("CoalescingClassOf(GraphA11yEvent @event) => @event switch")
            .expect("windows graph coalescing switch")
            .1;
        let switch = switch
            .split_once("_ => null,")
            .expect("the switch's discard arm")
            .0;
        let switch = strip_csharp_comments(switch);
        let switch = switch.as_str();

        let mut windows: BTreeMap<String, BTreeSet<String>> = BTreeMap::new();
        let mut cursor = 0usize;
        for (at, marker) in switch.match_indices("=> EventClass.") {
            let class: String = switch[at + marker.len()..]
                .chars()
                .take_while(|c| c.is_ascii_alphanumeric())
                .collect();
            let entry = windows.entry(lower_first(&class)).or_default();
            let patterns = &switch[cursor..at];
            for (name_at, name_marker) in patterns.match_indices("GraphA11yEvent.") {
                let name: String = patterns[name_at + name_marker.len()..]
                    .chars()
                    .take_while(|c| c.is_ascii_alphanumeric())
                    .collect();
                if !name.is_empty() {
                    entry.insert(lower_first(&name));
                }
            }
            cursor = at + marker.len();
        }

        assert_eq!(
            windows, pinned,
            "the Windows graph coalescing switch and the class list core pins (0a-9) \
             disagree. Left is Graph/GraphAnnouncer.cs, right is the a11y.rs doc comment."
        );
    }

    /// Plan 47 CB-26 (#1775): a callout block crosses the FFI field for
    /// field, every kind and fold by its own name, the chord target maps to
    /// core's, and `callout_words` hands a host core's words unchanged.
    #[test]
    fn the_reading_block_kind_mirror_carries_a_callout() {
        use slate_core::callout::{CalloutFold as CF, CalloutKind as CK};
        let kinds = [
            (CK::Note, CalloutKind::Note),
            (CK::Abstract, CalloutKind::Abstract),
            (CK::Info, CalloutKind::Info),
            (CK::Todo, CalloutKind::Todo),
            (CK::Tip, CalloutKind::Tip),
            (CK::Success, CalloutKind::Success),
            (CK::Question, CalloutKind::Question),
            (CK::Warning, CalloutKind::Warning),
            (CK::Failure, CalloutKind::Failure),
            (CK::Danger, CalloutKind::Danger),
            (CK::Bug, CalloutKind::Bug),
            (CK::Example, CalloutKind::Example),
            (CK::Quote, CalloutKind::Quote),
            (CK::Custom, CalloutKind::Custom),
        ];
        let folds = [
            (CF::None, CalloutFold::None),
            (CF::Expanded, CalloutFold::Expanded),
            (CF::Collapsed, CalloutFold::Collapsed),
        ];
        for (core_kind, ffi_kind) in kinds {
            for (core_fold, ffi_fold) in folds {
                let mirrored = ReadingBlockKind::from(core::reading::ReadingBlockKind::Callout {
                    kind: core_kind,
                    type_name: "Faq".into(),
                    title_is_default: true,
                    fold: core_fold,
                    depth: 3,
                    level: 2,
                    end: 4242,
                });
                assert_eq!(
                    mirrored,
                    ReadingBlockKind::Callout {
                        kind: ffi_kind,
                        type_name: "Faq".into(),
                        title_is_default: true,
                        fold: ffi_fold,
                        depth: 3,
                        level: 2,
                        end: 4242,
                    }
                );
            }
        }
        assert_eq!(
            core::a11y::ReadingNavTarget::from(ReadingNavTarget::Callout),
            core::a11y::ReadingNavTarget::Callout
        );

        let words = callout_words("warning".into(), "Careful".into(), false, 1, Some(true));
        let core_words = core::callout::callout_words("warning", "Careful", false, 1, Some(true));
        assert_eq!(words.landing, core_words.landing);
        assert_eq!(words.peer_name, core_words.peer_name);
        assert_eq!(words.peer_type, core_words.peer_type);
        assert_eq!(words.role, core_words.role);
        assert_eq!(
            words.line,
            vec![
                CalloutLinePart::VisibleType {
                    text: "Warning".into()
                },
                CalloutLinePart::Hidden {
                    text: " callout, collapsed, ".into()
                },
                CalloutLinePart::Spacer,
                CalloutLinePart::Space,
                CalloutLinePart::Title,
                CalloutLinePart::Arrow,
            ]
        );
    }

    /// The FFI mirror must carry EVERY core variant.
    ///
    /// `From<A11yEvent> for core::a11y::A11yEvent` is exhaustive, so the
    /// compiler already proves mirror SUBSET-OF core and always has. Nothing
    /// proved the other direction, and that gap is silent in the worst
    /// way: a variant added to core alone builds clean here, builds
    /// clean for the C# host (whose code does not name the new case
    /// yet), and only fails when a host finally writes
    /// `.someNewCase` and the generated bindings do not have it. That
    /// is a full CI round-trip to learn about a one-line omission,
    /// and #969 has five more families to convert.
    #[test]
    fn the_ffi_mirror_covers_every_core_a11y_variant() {
        fn enum_body_of(source: &str, enum_name: &str) -> String {
            let needle = format!("pub enum {enum_name} {{");
            let decl = source
                .find(&needle)
                .unwrap_or_else(|| panic!("{enum_name} declaration"));
            let open = decl + source[decl..].find('{').expect("opening brace");
            let mut depth = 0usize;
            for (offset, ch) in source[open..].char_indices() {
                match ch {
                    '{' => depth += 1,
                    '}' => {
                        depth -= 1;
                        if depth == 0 {
                            return source[open + 1..open + offset].to_string();
                        }
                    }
                    _ => {}
                }
            }
            panic!("unterminated {enum_name} declaration");
        }

        fn variant_names_of(source: &str, enum_name: &str) -> std::collections::BTreeSet<String> {
            let body = enum_body_of(source, enum_name);
            let mut names = std::collections::BTreeSet::new();
            let mut depth = 0usize;
            for line in body.lines() {
                let trimmed = line.trim();
                if depth == 0 && !trimmed.starts_with("//") && !trimmed.starts_with('#') {
                    // The leading identifier of a variant line, so the
                    // single-line payload form (`Card { title: String },`)
                    // parses the same as the multi-line one. Matching the
                    // whole trimmed line would skip single-line variants
                    // in BOTH sources — a silent false pass.
                    let name: String = trimmed
                        .chars()
                        .take_while(char::is_ascii_alphanumeric)
                        .collect();
                    let tail = trimmed[name.len()..].trim_start();
                    let delimited = tail.is_empty()
                        || tail.starts_with(',')
                        || tail.starts_with('{')
                        || tail.starts_with('(');
                    if !name.is_empty()
                        && name.starts_with(|c: char| c.is_ascii_uppercase())
                        && delimited
                    {
                        names.insert(name);
                    }
                }
                depth += trimmed.matches('{').count();
                depth -= trimmed.matches('}').count().min(depth);
            }
            names
        }

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let mirror = std::fs::read_to_string(manifest.join("src/lib.rs")).expect("mirror source");
        let core_source = std::fs::read_to_string(manifest.join("../slate-core/src/a11y.rs"))
            .expect("core a11y source");

        // Both the top-level vocabulary AND every nested family enum:
        // a family that lives one level down (W6-1 0a's
        // `Canvas { event: CanvasA11yEvent }`) is exactly as invisible
        // to a host if the mirror misses one of its variants.
        //
        // The floor is PER ENUM, not shared: one number covering both
        // would be the smaller family's, and a parser that silently
        // stopped seeing (say) half of `A11yEvent`'s ~198 variants
        // would still clear a 40-variant bar while the difference-set
        // assertion below quietly compared two truncated sets.
        for (enum_name, floor) in [
            ("A11yEvent", 100usize),
            ("CanvasA11yEvent", 40),
            ("GraphA11yEvent", 15),
        ] {
            let mirror_variants = variant_names_of(&mirror, enum_name);
            let core_variants = variant_names_of(&core_source, enum_name);
            assert!(
                core_variants.len() >= floor,
                "parsed only {} core {enum_name} variants (floor {floor}) — the \
                 parser broke, not the mirror",
                core_variants.len()
            );
            assert!(
                mirror_variants.len() >= floor,
                "parsed only {} mirror {enum_name} variants (floor {floor}) — the \
                 parser broke, not the mirror",
                mirror_variants.len()
            );

            let missing: Vec<&String> = core_variants.difference(&mirror_variants).collect();
            assert!(
                missing.is_empty(),
                "these core {enum_name} variants are missing from the FFI mirror, \
                 so no host can name them: {missing:?}"
            );
        }

        // W6-1 PR E13 (IE13-14, IE13-15): every closed nested family the
        // core inventory lists — the list read from CANVAS_NESTED_ENUMS
        // in core's own source and its count asserted, so a family
        // added there is compared here without anyone remembering to —
        // with the arm count pinned EXACTLY for the four families this
        // slice names (a skipped arm in both parses changes a number)
        // and mirror equality for all eighteen.
        fn nested_families_of(core_source: &str) -> Vec<String> {
            let decl = core_source
                .find("const CANVAS_NESTED_ENUMS")
                .expect("core's nested-enum inventory");
            // Past the type signature — its own parentheses are not tuples.
            let start = decl
                + core_source[decl..]
                    .find("= &[")
                    .expect("the inventory's table")
                + 4;
            let end = start
                + core_source[start..]
                    .find("\n    ];")
                    .expect("the inventory's terminator");
            let code: String = core_source[start..end]
                .lines()
                .filter(|line| !line.trim_start().starts_with("//"))
                .collect::<Vec<_>>()
                .join("\n");
            let mut families = Vec::new();
            let mut depth = 0usize;
            let bytes: Vec<char> = code.chars().collect();
            let mut i = 0;
            while i < bytes.len() {
                match bytes[i] {
                    '(' => {
                        depth += 1;
                        if depth == 1 {
                            let mut j = i + 1;
                            while j < bytes.len() && bytes[j].is_whitespace() {
                                j += 1;
                            }
                            assert_eq!(bytes[j], '"', "a family tuple opens with its name");
                            let mut k = j + 1;
                            while bytes[k] != '"' {
                                k += 1;
                            }
                            families.push(bytes[j + 1..k].iter().collect());
                            i = k;
                        }
                    }
                    ')' => depth -= 1,
                    _ => {}
                }
                i += 1;
            }
            families
        }
        /// One row of the graph's inventory (W6-2 0a, contracts doc 0a-3 —
        /// the round-3 design pass): read BY KEY out of core's
        /// `GRAPH_NESTED_ENUMS`, whose rows are `NestedEnum { core, mirror,
        /// path, sites }` with named fields, so this consumer takes exactly
        /// the three facts it needs and nothing positional.
        struct GraphInventoryRow {
            core: String,
            mirror: String,
            path: String,
        }
        fn graph_inventory_rows(core_source: &str) -> Vec<GraphInventoryRow> {
            fn field(row: &str, key: &str) -> String {
                let marker = format!("{key}: \"");
                let at = row
                    .find(&marker)
                    .unwrap_or_else(|| panic!("an inventory row lacks `{key}`: {row}"));
                let rest = &row[at + marker.len()..];
                rest[..rest.find('"').expect("closing quote")].to_string()
            }
            let decl = core_source
                .find("const GRAPH_NESTED_ENUMS")
                .expect("core's graph nested-enum inventory");
            let start = decl
                + core_source[decl..]
                    .find("= &[")
                    .expect("the inventory's table")
                + 4;
            let end = start
                + core_source[start..]
                    .find("\n    ];")
                    .expect("the inventory's terminator");
            let code: String = core_source[start..end]
                .lines()
                .filter(|line| !line.trim_start().starts_with("//"))
                .collect::<Vec<_>>()
                .join("\n");
            code.split("NestedEnum {")
                .skip(1)
                .map(|row| GraphInventoryRow {
                    core: field(row, "core"),
                    mirror: field(row, "mirror"),
                    path: field(row, "path"),
                })
                .collect()
        }

        let canvas_families = nested_families_of(&core_source);
        assert_eq!(
            canvas_families.len(),
            18,
            "core's canvas nested-enum inventory lists {} families; this test knows eighteen — \
             extend both or neither",
            canvas_families.len()
        );
        let graph_rows = graph_inventory_rows(&core_source);
        assert_eq!(
            graph_rows.len(),
            9,
            "core's graph nested-enum inventory lists {} rows; this test knows nine",
            graph_rows.len()
        );
        let exact: std::collections::BTreeMap<&str, usize> = [
            ("CanvasStatusNote", 28usize),
            ("CanvasBlockedReason", 18),
            ("CanvasFailedAction", 12),
            ("CanvasMutationRefusal", 7),
            ("GraphVerbosity", 3),
            ("GraphPresetOutcome", 4),
            ("GraphForceControl", 4),
            ("GraphSurfaceMode", 2),
            ("GraphWhereAmISelection", 2),
            ("GraphWhereAmIFilter", 2),
            ("GraphStatusNote", 6),
            ("GraphBlockedReason", 3),
            ("NodeKind", 3),
        ]
        .into_iter()
        .collect();
        // (core, mirror, source): the canvas's families mirror under their
        // own names in a11y.rs; the graph's rows say so themselves.
        let families: Vec<(String, String, Option<String>)> = canvas_families
            .into_iter()
            .map(|name| (name.clone(), name, None))
            .chain(
                graph_rows
                    .into_iter()
                    .map(|row| (row.core, row.mirror, Some(row.path))),
            )
            .collect();
        for (family, mirror_name, path) in &families {
            let family_source = match path {
                Some(path) => std::fs::read_to_string(manifest.join("../slate-core").join(path))
                    .unwrap_or_else(|_| panic!("{family}'s source at {path}")),
                None => core_source.clone(),
            };
            let core_variants = variant_names_of(&family_source, family);
            let mirror_variants = variant_names_of(&mirror, mirror_name);
            match exact.get(family.as_str()) {
                Some(&count) => assert_eq!(
                    core_variants.len(),
                    count,
                    "{family} parses to {} arms in core; the pin says {count} — an arm the \
                     line parser skipped, or a pin to bump on purpose",
                    core_variants.len()
                ),
                None => assert!(
                    core_variants.len() >= 2,
                    "parsed only {} core {family} arms — the parser broke, not the vocabulary",
                    core_variants.len()
                ),
            }
            let missing: Vec<&String> = core_variants.difference(&mirror_variants).collect();
            assert!(
                missing.is_empty(),
                "these core {family} arms are missing from the FFI mirror, so no host can \
                 name them: {missing:?}"
            );
            let extra: Vec<&String> = mirror_variants.difference(&core_variants).collect();
            assert!(
                extra.is_empty(),
                "the FFI mirror of {family} carries arms core does not: {extra:?}"
            );
        }
    }

    /// The brace-matched body of `pub <kind> <name> {` in `source`.
    fn graph_decl_body<'a>(source: &'a str, kind: &str, name: &str) -> &'a str {
        let needle = format!("pub {kind} {name} {{");
        let decl = source
            .find(&needle)
            .unwrap_or_else(|| panic!("{name} declaration"));
        let open = decl + source[decl..].find('{').expect("opening brace");
        let mut depth = 0usize;
        for (offset, ch) in source[open..].char_indices() {
            match ch {
                '{' => depth += 1,
                '}' => {
                    depth -= 1;
                    if depth == 0 {
                        return &source[open + 1..open + offset];
                    }
                }
                _ => {}
            }
        }
        panic!("{name}: unbalanced braces");
    }

    /// W6-2 PR 0b (contracts doc 0b-15): every closed set the structural
    /// queries carry is mirrored both ways, with each arm count pinned —
    /// the a11y mirror test's parser over the two query modules.
    #[test]
    fn the_ffi_mirror_covers_every_graph_query_enum() {
        fn variant_names_of(source: &str, enum_name: &str) -> std::collections::BTreeSet<String> {
            let body = graph_decl_body(source, "enum", enum_name);
            let mut names = std::collections::BTreeSet::new();
            let mut depth = 0usize;
            for line in body.lines() {
                let trimmed = line.trim();
                if depth == 0 && !trimmed.starts_with("//") && !trimmed.starts_with('#') {
                    let name: String = trimmed
                        .chars()
                        .take_while(char::is_ascii_alphanumeric)
                        .collect();
                    let tail = trimmed[name.len()..].trim_start();
                    let delimited = tail.is_empty()
                        || tail.starts_with(',')
                        || tail.starts_with('{')
                        || tail.starts_with('(');
                    if !name.is_empty()
                        && name.starts_with(|c: char| c.is_ascii_uppercase())
                        && delimited
                    {
                        names.insert(name);
                    }
                }
                depth += trimmed.matches('{').count();
                depth -= trimmed.matches('}').count().min(depth);
            }
            names
        }
        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let mirror = std::fs::read_to_string(manifest.join("src/lib.rs")).expect("mirror source");
        let queries = std::fs::read_to_string(manifest.join("../slate-core/src/graph_queries.rs"))
            .expect("graph_queries");
        let config = std::fs::read_to_string(manifest.join("../slate-core/src/graph_config.rs"))
            .expect("graph_config");
        for (source, family, count) in [
            (&queries, "GraphRowAction", 5usize),
            (&queries, "GraphTableColumn", 9),
            (&config, "GraphColorToken", 8),
            (&config, "GraphRingStyle", 4),
            (&config, "GraphConfigError", 2),
        ] {
            let core_variants = variant_names_of(source, family);
            let mirror_variants = variant_names_of(&mirror, family);
            assert_eq!(
                core_variants.len(),
                count,
                "{family} parses to {} core arms; the pin says {count}",
                core_variants.len()
            );
            assert_eq!(
                core_variants, mirror_variants,
                "{family}: core and the FFI mirror disagree"
            );
        }
    }

    /// 0b-15: every name in core's `GRAPH_QUERY_SURFACE` is exported here
    /// — a free `pub fn` under `#[uniffi::export]` or a `VaultSession`
    /// method — so a query cannot exist in core without a binding.
    #[test]
    fn the_ffi_mirror_exports_every_graph_query() {
        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let mirror = std::fs::read_to_string(manifest.join("src/lib.rs")).expect("mirror source");
        let surface = core::graph_queries::GRAPH_QUERY_SURFACE;
        // W6-2 PR A: twenty-four; PR B (B-15): twenty-six; PR C (C-2):
        // twenty-eight.
        assert!(
            surface.len() >= 28,
            "the surface list shrank to {}",
            surface.len()
        );
        for name in surface {
            let declared = format!("pub fn {name}(");
            let at = mirror
                .find(&declared)
                .unwrap_or_else(|| panic!("{name} is not exported from lib.rs"));
            let preceding = &mirror[..at];
            let exported = preceding.trim_end().ends_with("#[uniffi::export]")
                || preceding
                    .rfind("impl VaultSession {")
                    .is_some_and(|i| !preceding[i..].contains("\n}\n"));
            assert!(
                exported,
                "{name} is declared but neither exported nor a session method"
            );
        }
    }

    /// 0b-15: every `pub struct` in the two core modules, and `GraphNode`
    /// in `graph.rs`, has a mirror of the same name here with the SAME
    /// `(field, type)` pairs in the SAME order — the types compared as
    /// text after the one alias map core→FFI — so a field, a width or an
    /// `Option` that drifts fails here, not in a host. `GraphConfigError`'s
    /// variant payloads are compared the same way.
    #[test]
    fn the_ffi_records_mirror_core_field_for_field() {
        fn structs_of(source: &str) -> Vec<String> {
            source
                .lines()
                .filter_map(|line| line.trim().strip_prefix("pub struct "))
                .filter_map(|rest| {
                    rest.split(|c: char| !c.is_ascii_alphanumeric() && c != '_')
                        .next()
                })
                .map(str::to_string)
                .collect()
        }
        /// Core type text under the alias map: path prefixes dropped,
        /// `NodeKind` → `GraphNodeKind`; `usize` never crosses.
        fn normalise(ty: &str) -> String {
            let ty = ty.trim().trim_end_matches(',').trim();
            let ty = ty
                .replace("crate::graph::", "")
                .replace("crate::graph_config::", "");
            assert!(!ty.contains("usize"), "usize is not an FFI width: {ty}");
            ty.split_inclusive(|c: char| !c.is_ascii_alphanumeric() && c != '_')
                .flat_map(|piece| {
                    let (word, sep) = match piece.char_indices().last() {
                        Some((i, c)) if !c.is_ascii_alphanumeric() && c != '_' => {
                            (&piece[..i], &piece[i..])
                        }
                        _ => (piece, ""),
                    };
                    let word = match word {
                        "NodeKind" => "GraphNodeKind",
                        "EdgeKind" => "GraphEdgeKind",
                        other => other,
                    };
                    [word.to_string(), sep.to_string()]
                })
                .collect()
        }
        fn fields_of(source: &str, name: &str) -> Vec<(String, String)> {
            let body = graph_decl_body(source, "struct", name);
            body.lines()
                .filter_map(|line| line.trim().strip_prefix("pub "))
                .filter_map(|rest| rest.split_once(':'))
                .map(|(f, ty)| (f.trim().to_string(), normalise(ty)))
                .collect()
        }
        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let mirror = std::fs::read_to_string(manifest.join("src/lib.rs")).expect("mirror source");
        let queries = std::fs::read_to_string(manifest.join("../slate-core/src/graph_queries.rs"))
            .expect("graph_queries");
        let config = std::fs::read_to_string(manifest.join("../slate-core/src/graph_config.rs"))
            .expect("graph_config");
        let graph =
            std::fs::read_to_string(manifest.join("../slate-core/src/graph.rs")).expect("graph");
        let mut seen = 0;
        let mut names: Vec<(&String, String)> = Vec::new();
        for source in [&queries, &config] {
            for name in structs_of(source) {
                names.push((source, name));
            }
        }
        // Every `graph.rs` record the surface reuses (0b-15).
        for reused in [
            "GraphNode",
            "GraphEdge",
            "GraphFilter",
            "GraphNeighborhoodCounts",
        ] {
            names.push((&graph, reused.to_string()));
        }
        for (source, name) in names {
            assert!(
                mirror.contains(&format!("pub struct {name} {{")),
                "{name} has no FFI mirror"
            );
            assert_eq!(
                fields_of(source, &name),
                fields_of(&mirror, &name),
                "{name}: the mirror's (field, type) pairs differ from core's"
            );
            seen += 1;
        }
        assert!(
            seen >= 28,
            "only {seen} records parsed; the parser lost the modules"
        );
        // The error enum's payloads, variant for variant.
        fn payloads_of(source: &str) -> Vec<String> {
            graph_decl_body(source, "enum", "GraphConfigError")
                .lines()
                .map(str::trim)
                .filter(|l| l.starts_with(|c: char| c.is_ascii_uppercase()) && l.contains('{'))
                .map(|l| l.split_whitespace().collect::<Vec<_>>().join(" "))
                .collect()
        }
        assert_eq!(
            payloads_of(&config),
            payloads_of(&mirror),
            "GraphConfigError payloads differ"
        );
        assert_eq!(payloads_of(&config).len(), 2);
    }

    #[test]
    fn a11y_event_identity_is_the_corpus_artifact_event_string() {
        assert_eq!(
            a11y_event_identity(A11yEvent::OpenedAtLine {
                filename: "notes.md".into(),
                line: 40,
            }),
            "OpenedAtLine { filename: \"notes.md\", line: 40 }"
        );
        assert_eq!(
            a11y_event_identity(A11yEvent::NoItemsSelected),
            "NoItemsSelected"
        );
        // Same rendered text, different identity — the census must be able
        // to tell these apart (that is this accessor's whole job).
        let file = a11y_event_identity(A11yEvent::OpenedFile {
            filename: "notes.md".into(),
        });
        let nav = a11y_event_identity(A11yEvent::InternalNavigated {
            kind: "Opened".into(),
            filename: "notes.md".into(),
        });
        assert_ne!(file, nav);
    }

    fn ffi_batch_item(path: &str, is_directory: bool) -> StructuralBatchItem {
        StructuralBatchItem {
            path: path.to_string(),
            is_directory,
        }
    }

    fn core_batch_item(
        path: &str,
        is_directory: bool,
    ) -> core::structural_batch::StructuralBatchItem {
        core::structural_batch::StructuralBatchItem {
            path: path.to_string(),
            is_directory,
        }
    }

    fn core_batch_failure(
        item: Option<core::structural_batch::StructuralBatchItem>,
        stage: core::structural_batch::BatchFailureStage,
        message: &str,
    ) -> core::structural_batch::BatchItemFailure {
        core::structural_batch::BatchItemFailure {
            item,
            stage,
            message: message.to_string(),
        }
    }

    fn rich_core_batch_envelope() -> core::structural_batch::StructuralBatchEnvelope {
        core::structural_batch::StructuralBatchEnvelope {
            planned: vec![
                core_batch_item("planned-z", true),
                core_batch_item("planned-a.md", false),
            ],
            skipped: vec![
                core::structural_batch::BatchSkippedItem {
                    item: core_batch_item("skipped-z.md", false),
                    reason: core::structural_batch::BatchSkipReason::Duplicate,
                    detail: "skip-z".into(),
                },
                core::structural_batch::BatchSkippedItem {
                    item: core_batch_item("skipped-a", true),
                    reason: core::structural_batch::BatchSkipReason::CoveredBySelectedFolder,
                    detail: "skip-a".into(),
                },
            ],
            preflight_failures: vec![
                core_batch_failure(
                    None,
                    core::structural_batch::BatchFailureStage::Preflight,
                    "preflight-global-z",
                ),
                core_batch_failure(
                    Some(core_batch_item("preflight-a.md", false)),
                    core::structural_batch::BatchFailureStage::RecoveryBarrier,
                    "preflight-item-a",
                ),
            ],
        }
    }

    #[test]
    fn batch_move_request_conversion_preserves_utf8_order_and_kind() {
        let request = BatchMoveRequest {
            items: vec![
                ffi_batch_item("β.md", false),
                ffi_batch_item("Empty Folder", true),
                ffi_batch_item("a/猫.md", false),
            ],
            new_parent: "目的地/β".into(),
        };

        let converted: core::structural_batch::BatchMoveRequest = request.into();

        assert_eq!(
            converted.items,
            vec![
                core_batch_item("β.md", false),
                core_batch_item("Empty Folder", true),
                core_batch_item("a/猫.md", false),
            ]
        );
        assert_eq!(converted.new_parent, "目的地/β");
    }

    #[test]
    fn batch_item_conversion_is_bidirectional() {
        let ffi_item = ffi_batch_item("Empty Folder", true);
        let core_item: core::structural_batch::StructuralBatchItem = ffi_item.clone().into();
        assert_eq!(core_item, core_batch_item("Empty Folder", true));

        let round_trip: StructuralBatchItem = core_item.into();
        assert_eq!(round_trip, ffi_item);
    }

    #[test]
    fn batch_enum_conversions_are_exhaustive_including_no_op() {
        use slate_core::structural_batch as c;

        for (source, expected) in [
            (c::BatchSkipReason::Duplicate, BatchSkipReason::Duplicate),
            (
                c::BatchSkipReason::CoveredBySelectedFolder,
                BatchSkipReason::CoveredBySelectedFolder,
            ),
            (
                c::BatchSkipReason::AlreadyInDestination,
                BatchSkipReason::AlreadyInDestination,
            ),
        ] {
            assert_eq!(BatchSkipReason::from(source), expected);
        }

        for (source, expected) in [
            (
                c::BatchFailureStage::Preflight,
                BatchFailureStage::Preflight,
            ),
            (c::BatchFailureStage::Move, BatchFailureStage::Move),
            (c::BatchFailureStage::Index, BatchFailureStage::Index),
            (
                c::BatchFailureStage::LinkRewrite,
                BatchFailureStage::LinkRewrite,
            ),
            (
                c::BatchFailureStage::LinkRewriteRestore,
                BatchFailureStage::LinkRewriteRestore,
            ),
            (c::BatchFailureStage::Journal, BatchFailureStage::Journal),
            (c::BatchFailureStage::Rollback, BatchFailureStage::Rollback),
            (c::BatchFailureStage::Trash, BatchFailureStage::Trash),
            (
                c::BatchFailureStage::Cancelled,
                BatchFailureStage::Cancelled,
            ),
            (
                c::BatchFailureStage::Reconciliation,
                BatchFailureStage::Reconciliation,
            ),
            (
                c::BatchFailureStage::RecoveryBarrier,
                BatchFailureStage::RecoveryBarrier,
            ),
        ] {
            assert_eq!(BatchFailureStage::from(source), expected);
        }

        for (source, expected) in [
            (c::BatchMoveState::Rejected, BatchMoveState::Rejected),
            (c::BatchMoveState::NoOp, BatchMoveState::NoOp),
            (c::BatchMoveState::Succeeded, BatchMoveState::Succeeded),
            (c::BatchMoveState::RolledBack, BatchMoveState::RolledBack),
            (
                c::BatchMoveState::RollbackIncomplete,
                BatchMoveState::RollbackIncomplete,
            ),
        ] {
            assert_eq!(BatchMoveState::from(source), expected);
        }

        for (source, expected) in [
            (c::BatchTrashState::Rejected, BatchTrashState::Rejected),
            (c::BatchTrashState::NoOp, BatchTrashState::NoOp),
            (c::BatchTrashState::Succeeded, BatchTrashState::Succeeded),
            (c::BatchTrashState::Partial, BatchTrashState::Partial),
            (c::BatchTrashState::Failed, BatchTrashState::Failed),
        ] {
            assert_eq!(BatchTrashState::from(source), expected);
        }
    }

    #[test]
    fn batch_failure_conversion_preserves_global_none_and_item_some() {
        let global = BatchItemFailure::from(core_batch_failure(
            None,
            core::structural_batch::BatchFailureStage::RecoveryBarrier,
            "global recovery failure",
        ));
        assert_eq!(global.item, None);
        assert_eq!(global.stage, BatchFailureStage::RecoveryBarrier);
        assert_eq!(global.message, "global recovery failure");

        let item = BatchItemFailure::from(core_batch_failure(
            Some(core_batch_item("Empty Folder", true)),
            core::structural_batch::BatchFailureStage::Trash,
            "item failure",
        ));
        assert_eq!(item.item, Some(ffi_batch_item("Empty Folder", true)));
        assert_eq!(item.stage, BatchFailureStage::Trash);
        assert_eq!(item.message, "item failure");
    }

    #[test]
    fn batch_move_report_conversion_preserves_order_state_and_optional_op_id() {
        use slate_core::structural_batch as c;

        for (source_state, expected_state, op_id) in [
            (c::BatchMoveState::Rejected, BatchMoveState::Rejected, None),
            (c::BatchMoveState::NoOp, BatchMoveState::NoOp, None),
            (
                c::BatchMoveState::Succeeded,
                BatchMoveState::Succeeded,
                Some(i64::MAX),
            ),
            (
                c::BatchMoveState::RolledBack,
                BatchMoveState::RolledBack,
                None,
            ),
            (
                c::BatchMoveState::RollbackIncomplete,
                BatchMoveState::RollbackIncomplete,
                Some(i64::MAX),
            ),
        ] {
            let converted = BatchMoveReport::from(c::BatchMoveReport {
                envelope: rich_core_batch_envelope(),
                state: source_state,
                op_id,
                standing: vec![
                    c::BatchPathChange {
                        old_path: "standing-z".into(),
                        new_path: "destination-z".into(),
                        is_directory: true,
                    },
                    c::BatchPathChange {
                        old_path: "standing-a.md".into(),
                        new_path: "destination-a.md".into(),
                        is_directory: false,
                    },
                ],
                rolled_back: vec![
                    c::BatchPathChange {
                        old_path: "rolled-z.md".into(),
                        new_path: "restored-z.md".into(),
                        is_directory: false,
                    },
                    c::BatchPathChange {
                        old_path: "rolled-a".into(),
                        new_path: "restored-a".into(),
                        is_directory: true,
                    },
                ],
                failure: Some(core_batch_failure(
                    None,
                    c::BatchFailureStage::LinkRewrite,
                    "forward-global",
                )),
                rollback_failures: vec![
                    core_batch_failure(
                        Some(core_batch_item("rollback-z", true)),
                        c::BatchFailureStage::Rollback,
                        "rollback-z",
                    ),
                    core_batch_failure(
                        Some(core_batch_item("rollback-a.md", false)),
                        c::BatchFailureStage::LinkRewriteRestore,
                        "rollback-a",
                    ),
                ],
                rewritten: vec![
                    core::structural::RewriteOutcome {
                        path: "rewritten-z.md".into(),
                        hash_before: "before-z".into(),
                        hash_after: "after-z".into(),
                    },
                    core::structural::RewriteOutcome {
                        path: "rewritten-a.md".into(),
                        hash_before: "before-a".into(),
                        hash_after: "after-a".into(),
                    },
                ],
                rewrite_failures: vec![
                    core::structural::RewriteFailure {
                        path: "rewrite-failure-z.md".into(),
                        kind: core::structural::RewriteFailureKind::Other("z-detail".into()),
                    },
                    core::structural::RewriteFailure {
                        path: "rewrite-failure-a.md".into(),
                        kind: core::structural::RewriteFailureKind::Cancelled,
                    },
                ],
                requires_rescan: true,
            });

            assert_eq!(converted.state, expected_state);
            assert_eq!(converted.op_id, op_id);
            assert_eq!(
                converted
                    .envelope
                    .planned
                    .iter()
                    .map(|item| item.path.as_str())
                    .collect::<Vec<_>>(),
                vec!["planned-z", "planned-a.md"]
            );
            assert_eq!(
                converted
                    .envelope
                    .skipped
                    .iter()
                    .map(|skip| (skip.item.path.as_str(), skip.detail.as_str()))
                    .collect::<Vec<_>>(),
                vec![("skipped-z.md", "skip-z"), ("skipped-a", "skip-a")]
            );
            assert_eq!(
                converted
                    .envelope
                    .preflight_failures
                    .iter()
                    .map(|failure| failure.message.as_str())
                    .collect::<Vec<_>>(),
                vec!["preflight-global-z", "preflight-item-a"]
            );
            assert_eq!(
                converted
                    .standing
                    .iter()
                    .map(|change| change.old_path.as_str())
                    .collect::<Vec<_>>(),
                vec!["standing-z", "standing-a.md"]
            );
            assert_eq!(
                converted
                    .rolled_back
                    .iter()
                    .map(|change| change.old_path.as_str())
                    .collect::<Vec<_>>(),
                vec!["rolled-z.md", "rolled-a"]
            );
            assert_eq!(converted.failure.as_ref().unwrap().item, None);
            assert_eq!(
                converted
                    .rollback_failures
                    .iter()
                    .map(|failure| failure.message.as_str())
                    .collect::<Vec<_>>(),
                vec!["rollback-z", "rollback-a"]
            );
            assert_eq!(
                converted
                    .rewritten
                    .iter()
                    .map(|outcome| outcome.path.as_str())
                    .collect::<Vec<_>>(),
                vec!["rewritten-z.md", "rewritten-a.md"]
            );
            assert_eq!(
                converted
                    .rewrite_failures
                    .iter()
                    .map(|failure| failure.path.as_str())
                    .collect::<Vec<_>>(),
                vec!["rewrite-failure-z.md", "rewrite-failure-a.md"]
            );
            assert!(converted.requires_rescan);
        }
    }

    #[test]
    fn batch_trash_report_conversion_keeps_all_outcome_buckets_distinct() {
        use slate_core::structural_batch as c;

        for (source_state, expected_state, op_id) in [
            (
                c::BatchTrashState::Rejected,
                BatchTrashState::Rejected,
                None,
            ),
            (c::BatchTrashState::NoOp, BatchTrashState::NoOp, None),
            (
                c::BatchTrashState::Succeeded,
                BatchTrashState::Succeeded,
                Some(i64::MAX),
            ),
            (
                c::BatchTrashState::Partial,
                BatchTrashState::Partial,
                Some(i64::MAX),
            ),
            (c::BatchTrashState::Failed, BatchTrashState::Failed, None),
        ] {
            let converted = BatchTrashReport::from(c::BatchTrashReport {
                envelope: rich_core_batch_envelope(),
                state: source_state,
                op_id,
                trashed: vec![
                    core_batch_item("trashed-z", true),
                    core_batch_item("trashed-a.md", false),
                ],
                untrashed: vec![
                    c::BatchTrashRemainder {
                        item: core_batch_item("untrashed-z.md", false),
                        failure: core_batch_failure(
                            Some(core_batch_item("untrashed-z.md", false)),
                            c::BatchFailureStage::Trash,
                            "untrashed-z-failure",
                        ),
                    },
                    c::BatchTrashRemainder {
                        item: core_batch_item("untrashed-a", true),
                        failure: core_batch_failure(
                            None,
                            c::BatchFailureStage::Reconciliation,
                            "untrashed-a-global-failure",
                        ),
                    },
                ],
                unknown: vec![c::BatchTrashRemainder {
                    item: core_batch_item("unknown.md", false),
                    failure: core_batch_failure(
                        Some(core_batch_item("unknown.md", false)),
                        c::BatchFailureStage::Reconciliation,
                        "physical Trash verification failed",
                    ),
                }],
                bookkeeping_failures: vec![
                    core_batch_failure(None, c::BatchFailureStage::Journal, "bookkeeping-z"),
                    core_batch_failure(
                        Some(core_batch_item("bookkeeping-a.md", false)),
                        c::BatchFailureStage::Index,
                        "bookkeeping-a",
                    ),
                ],
                requires_rescan: true,
            });

            assert_eq!(converted.state, expected_state);
            assert_eq!(converted.op_id, op_id);
            assert_eq!(
                converted
                    .envelope
                    .planned
                    .iter()
                    .map(|item| item.path.as_str())
                    .collect::<Vec<_>>(),
                vec!["planned-z", "planned-a.md"]
            );
            assert_eq!(
                converted
                    .trashed
                    .iter()
                    .map(|item| item.path.as_str())
                    .collect::<Vec<_>>(),
                vec!["trashed-z", "trashed-a.md"]
            );
            assert_eq!(
                converted
                    .untrashed
                    .iter()
                    .map(|remainder| {
                        (
                            remainder.item.path.as_str(),
                            remainder.failure.message.as_str(),
                            remainder
                                .failure
                                .item
                                .as_ref()
                                .map(|item| item.path.as_str()),
                        )
                    })
                    .collect::<Vec<_>>(),
                vec![
                    (
                        "untrashed-z.md",
                        "untrashed-z-failure",
                        Some("untrashed-z.md")
                    ),
                    ("untrashed-a", "untrashed-a-global-failure", None),
                ]
            );
            assert_eq!(
                converted
                    .unknown
                    .iter()
                    .map(|remainder| {
                        (
                            remainder.item.path.as_str(),
                            remainder.failure.message.as_str(),
                            remainder.failure.stage,
                        )
                    })
                    .collect::<Vec<_>>(),
                vec![(
                    "unknown.md",
                    "physical Trash verification failed",
                    BatchFailureStage::Reconciliation,
                )]
            );
            assert_eq!(
                converted
                    .bookkeeping_failures
                    .iter()
                    .map(|failure| failure.message.as_str())
                    .collect::<Vec<_>>(),
                vec!["bookkeeping-z", "bookkeeping-a"]
            );
            assert!(converted.requires_rescan);
        }
    }

    #[test]
    fn batch_ffi_wrapper_move_and_dedicated_undo_return_batch_reports() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::create_dir_all(tmp.path().join("left")).unwrap();
        std::fs::create_dir_all(tmp.path().join("right/Empty Folder")).unwrap();
        std::fs::create_dir_all(tmp.path().join("destination")).unwrap();
        std::fs::write(tmp.path().join("left/a.md"), "# A\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        let moved = session
            .batch_move(BatchMoveRequest {
                items: vec![
                    ffi_batch_item("right/Empty Folder", true),
                    ffi_batch_item("left/a.md", false),
                ],
                new_parent: "destination".into(),
            })
            .expect("batch rejection/recovery states are report data");

        assert_eq!(moved.state, BatchMoveState::Succeeded);
        let op_id = moved.op_id.expect("successful batch move has a journal id");
        assert_eq!(
            moved
                .standing
                .iter()
                .map(|change| {
                    (
                        change.old_path.as_str(),
                        change.new_path.as_str(),
                        change.is_directory,
                    )
                })
                .collect::<Vec<_>>(),
            vec![
                ("left/a.md", "destination/a.md", false),
                ("right/Empty Folder", "destination/Empty Folder", true),
            ]
        );
        assert!(tmp.path().join("destination/a.md").is_file());
        assert!(tmp.path().join("destination/Empty Folder").is_dir());

        let undone = session
            .undo_batch_move(op_id)
            .expect("dedicated batch undo returns a batch report");
        assert_eq!(undone.state, BatchMoveState::Succeeded);
        assert!(undone.op_id.is_some());
        assert_eq!(
            undone
                .standing
                .iter()
                .map(|change| (change.old_path.as_str(), change.new_path.as_str()))
                .collect::<Vec<_>>(),
            vec![
                ("destination/Empty Folder", "right/Empty Folder"),
                ("destination/a.md", "left/a.md"),
            ]
        );
        assert!(tmp.path().join("left/a.md").is_file());
        assert!(tmp.path().join("right/Empty Folder").is_dir());
        assert!(!tmp.path().join("destination/a.md").exists());
        assert!(!tmp.path().join("destination/Empty Folder").exists());
    }

    #[test]
    fn batch_ffi_rejection_is_report_data() {
        let tmp = tempfile::tempdir().expect("tempdir");
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");

        let report = session
            .batch_move(BatchMoveRequest {
                items: Vec::new(),
                new_parent: String::new(),
            })
            .expect("an expected request rejection must not be a thrown VaultError");

        assert_eq!(report.state, BatchMoveState::Rejected);
        assert_eq!(report.op_id, None);
        assert_eq!(report.envelope.preflight_failures.len(), 1);
        assert_eq!(report.envelope.preflight_failures[0].item, None);
    }

    #[test]
    fn file_summary_conversion_preserves_enrichment() {
        let converted = FileSummary::from(core::FileSummary {
            path: "notes/a.md".into(),
            name: "a.md".into(),
            mtime_ms: 17,
            size_bytes: 23,
            is_markdown: true,
            display_name: Some("Authored".into()),
            created_date: Some("2024-02-29".into()),
            created_ms: Some(1_700_000_000_000),
            word_count: Some(42),
            preview: Some("Preview".into()),
            task_total: 3,
            task_open: 2,
        });

        assert_eq!(converted.path, "notes/a.md");
        assert_eq!(converted.name, "a.md");
        assert_eq!(converted.mtime_ms, 17);
        assert_eq!(converted.size_bytes, 23);
        assert!(converted.is_markdown);
        assert_eq!(converted.display_name.as_deref(), Some("Authored"));
        assert_eq!(converted.created_date.as_deref(), Some("2024-02-29"));
        assert_eq!(converted.created_ms, Some(1_700_000_000_000));
        assert_eq!(converted.word_count, Some(42));
        assert_eq!(converted.preview.as_deref(), Some("Preview"));
        assert_eq!((converted.task_total, converted.task_open), (3, 2));
    }

    #[test]
    fn file_summary_lookup_drives_over_ffi_wrapper() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(
            tmp.path().join("target.md"),
            "---\ntitle: Target\n---\nFresh preview.\n- [ ] open\n",
        )
        .unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        let summary = session
            .get_file_summary("target.md".into())
            .unwrap()
            .unwrap();
        assert_eq!(summary.path, "target.md");
        assert_eq!(summary.display_name.as_deref(), Some("Target"));
        assert!(
            summary
                .preview
                .as_deref()
                .unwrap()
                .contains("Fresh preview")
        );
        assert_eq!((summary.task_total, summary.task_open), (1, 1));
    }

    // ---------------------------------------------------------------
    // text_* conversions (#378) — rope-backed offset/line FFI smoke.
    // ---------------------------------------------------------------

    #[test]
    fn text_conversions_handle_multibyte_and_lines() {
        // "a😀\n中b": a(1B/1u16) 😀(4B/2u16) \n(1B/1u16) 中(3B/1u16) b.
        // bytes a=0 😀=1..5 \n=5 中=6..9 b=9 ; len 10 bytes, 6 utf16, 2 lines.
        let text = "a😀\n中b".to_string();
        // byte 6 (中) → utf16 4 (a=0, 😀=1..3, \n=3, 中=4).
        assert_eq!(text_byte_to_utf16(text.clone(), 6), 4);
        // utf16 4 sits on line 2 (after the \n).
        assert_eq!(text_utf16_to_line(text.clone(), 4), 2);
        // line 2's first char (中) is at utf16 4; line 1 at utf16 0.
        assert_eq!(text_line_to_utf16(text.clone(), 2), 4);
        assert_eq!(text_line_to_utf16(text.clone(), 1), 0);
        // A line past EOF parks at the buffer end (utf16 len = 6).
        assert_eq!(text_line_to_utf16(text, 99), 6);
    }

    #[test]
    fn text_utf16_to_byte_inverts_byte_to_utf16_and_clamps() {
        // Same "a😀\n中b" fixture: 10 bytes, 6 utf16 units.
        let text = "a😀\n中b".to_string();
        // utf16 4 (中) → byte 6; the inverse of text_byte_to_utf16(6)==4.
        assert_eq!(text_utf16_to_byte(text.clone(), 4), 6);
        assert_eq!(text_utf16_to_byte(text.clone(), 0), 0);
        // Round-trips at every code-unit boundary.
        for byte in [0u32, 1, 5, 6, 9, 10] {
            let u16 = text_byte_to_utf16(text.clone(), byte);
            assert_eq!(text_utf16_to_byte(text.clone(), u16), byte);
        }
        // Past-the-end clamps to the byte length (10).
        assert_eq!(text_utf16_to_byte(text, 99), 10);
    }

    // ---------------------------------------------------------------
    // editor_highlight_spans_in_range (#379) — ranged-highlight FFI:
    // a window that maps to a doc-space sub-range, and the whole-doc
    // fallback sentinel. The exhaustive correctness proptest lives in
    // slate-core; here we only smoke the FFI plumbing + sentinel.
    // ---------------------------------------------------------------

    #[test]
    fn editor_highlight_spans_in_range_windows_a_middle_paragraph() {
        let text = "alpha para\n\nbeta has **bold**\n\ngamma para\n".to_string();
        let dirty = text.find("bold").unwrap() as u32;
        let ranged = editor_highlight_spans_in_range(text.clone(), dirty, dirty);

        // A blank-bounded middle paragraph: the window neither starts at
        // byte 0 nor runs to EOF, so this is not the fallback sentinel.
        assert!(ranged.applied_start > 0);
        assert!((ranged.applied_end as usize) < text.len());

        // The ranged spans are exactly the whole-document spans that fall
        // inside the applied window (offsets already in document space).
        let whole = editor_highlight_spans(text);
        let expected: Vec<_> = whole
            .into_iter()
            .filter(|s| s.start_byte >= ranged.applied_start && s.end_byte <= ranged.applied_end)
            .collect();
        assert_eq!(ranged.spans, expected);
        assert!(
            ranged
                .spans
                .iter()
                .any(|s| s.kind == EditorSpanKind::Strong),
            "the windowed **bold** must carry a Strong span"
        );
    }

    #[test]
    fn editor_highlight_spans_in_range_falls_back_inside_frontmatter() {
        let text = "---\ntitle: x\n---\n\nbody text\n".to_string();
        let dirty = text.find("title").unwrap() as u32;
        let ranged = editor_highlight_spans_in_range(text.clone(), dirty, dirty);

        // Editing inside the top-of-document frontmatter can't be windowed
        // (the composed extractors re-derive it from byte 0), so the core
        // signals fallback: applied == 0..len with the whole-doc spans.
        assert_eq!(ranged.applied_start, 0);
        assert_eq!(ranged.applied_end as usize, text.len());
        assert_eq!(ranged.spans, editor_highlight_spans(text));
    }

    // ---------------------------------------------------------------
    // DocumentBuffer (#404) — stateful buffer FFI smoke: a fed delta
    // updates the length + windows, the stateful highlight matches the
    // stateless free function, and reset re-syncs to a fresh buffer.
    // ---------------------------------------------------------------

    #[test]
    fn document_buffer_apply_edit_updates_length_and_windows() {
        let initial = "alpha para\n\nbeta para\n\ngamma para\n";
        let buf = DocumentBuffer::new(initial.to_string());
        assert_eq!(buf.len_utf16(), initial.encode_utf16().count() as u32);

        // Insert into the middle paragraph (ASCII ⇒ UTF-16 == byte offsets).
        let at = "alpha para\n\nbeta".encode_utf16().count() as u32;
        buf.apply_edit(at, 0, " EDIT".to_string());
        let expected = "alpha para\n\nbeta EDIT para\n\ngamma para\n";
        assert_eq!(buf.len_utf16(), expected.encode_utf16().count() as u32);

        // A blank-bounded middle-paragraph edit windows — not the fallback
        // sentinel (which always reports applied_start == 0).
        let ranged = buf.highlight_in_range(at, at + 5);
        assert!(ranged.applied_start > 0);
        assert!((ranged.applied_end as usize) < expected.len());
    }

    #[test]
    fn document_buffer_highlight_matches_the_stateless_path() {
        // ASCII ⇒ UTF-16 offsets equal byte offsets, so the same dirty
        // position feeds the stateful buffer (UTF-16 in) and the stateless
        // free function (bytes in); the results must be identical.
        let text = "alpha para\n\nbeta has **bold**\n\ngamma para\n".to_string();
        let dirty = text.find("bold").unwrap() as u32;
        let buf = DocumentBuffer::new(text.clone());
        assert_eq!(
            buf.highlight_in_range(dirty, dirty),
            editor_highlight_spans_in_range(text, dirty, dirty)
        );
    }

    #[test]
    fn document_buffer_reset_matches_a_fresh_buffer() {
        let buf = DocumentBuffer::new("stale\n\ncontents\n".to_string());
        buf.apply_edit(0, 5, "x".to_string()); // mutate so reset must override
        let fresh_text = "# New\n\nReset body with **bold**.\n";
        buf.reset(fresh_text.to_string());
        let fresh = DocumentBuffer::new(fresh_text.to_string());
        assert_eq!(buf.len_utf16(), fresh.len_utf16());
        let n = fresh_text.encode_utf16().count() as u32;
        assert_eq!(buf.highlight_in_range(0, n), fresh.highlight_in_range(0, n));
    }

    #[test]
    fn document_buffer_content_snapshot_and_hash_track_edits_and_reset() {
        let buf = DocumentBuffer::new("alpha x omega\n".to_string());
        buf.apply_edit(6, 1, "中 😀".to_string());
        let expected = "alpha 中 😀 omega\n";

        assert_eq!(buf.text(), expected);
        assert_eq!(
            buf.content_hash(),
            editor_text_content_hash(expected.into())
        );

        let reset = "reset with\r\nmixed\nendings 😀\n";
        buf.reset(reset.to_string());
        assert_eq!(buf.text(), reset);
        assert_eq!(buf.content_hash(), editor_text_content_hash(reset.into()));
    }

    #[test]
    fn document_buffer_hash_detects_same_length_divergence() {
        let left = DocumentBuffer::new("café 😀\n".to_string());
        let right = DocumentBuffer::new("cafè 😀\n".to_string());

        assert_eq!(left.len_utf16(), right.len_utf16());
        assert_ne!(left.content_hash(), right.content_hash());
    }

    // ---------------------------------------------------------------
    // truncate_action_message — trust-boundary truncation for the
    // foreign-controlled CommandError::ActionFailed.message field.
    // ---------------------------------------------------------------

    #[test]
    fn truncate_action_message_passes_short_messages_through() {
        let msg = "ordinary error message".to_string();
        let original = msg.clone();
        assert_eq!(truncate_action_message(msg), original);
    }

    #[test]
    fn truncate_action_message_truncates_at_cap_with_marker() {
        let big = "a".repeat(MAX_ACTION_ERROR_MSG_LEN * 4);
        let out = truncate_action_message(big);
        // The truncated body is <= the cap, plus the marker suffix
        // which is allowed to push the total slightly past.
        assert!(out.starts_with(&"a".repeat(MAX_ACTION_ERROR_MSG_LEN)));
        assert!(out.ends_with("(truncated)"));
        // Hard upper bound — the marker is ~14 ASCII bytes; anything
        // wildly larger means truncation regressed.
        assert!(out.len() < MAX_ACTION_ERROR_MSG_LEN + 32);
    }

    #[test]
    fn truncate_action_message_respects_utf8_boundaries() {
        // Build a string that would split a 4-byte codepoint right
        // at MAX_ACTION_ERROR_MSG_LEN if the truncation were
        // byte-naïve.
        let mut s = "x".repeat(MAX_ACTION_ERROR_MSG_LEN - 2);
        // 4-byte codepoint (U+1F389 PARTY POPPER) straddling the cap.
        s.push('🎉');
        s.push_str(&"y".repeat(64));
        let out = truncate_action_message(s);
        // Result must be valid UTF-8 (Rust String invariant — if
        // truncate had split the codepoint we'd have panicked on
        // the String::truncate call, but the assertion is the
        // contract).
        assert!(out.is_char_boundary(out.find('…').unwrap_or(out.len())));
        assert!(out.ends_with("(truncated)"));
    }

    #[test]
    fn foreign_action_adapter_truncates_action_failed_message() {
        struct HostileAction;
        impl CommandAction for HostileAction {
            fn invoke(&self) -> Result<(), CommandError> {
                Err(CommandError::ActionFailed {
                    message: "x".repeat(MAX_ACTION_ERROR_MSG_LEN * 8),
                })
            }
        }

        let reg = CommandRegistry::new();
        let cmd = Command {
            id: "test.hostile".into(),
            label: "hostile".into(),
            accessibility_hint: None,
            hotkey_hint: None,
            section: CommandSection::Plugins,
        };
        let replaced = reg.register(cmd, Arc::new(HostileAction));
        assert!(!replaced);

        let err = reg.invoke_by_id("test.hostile".into()).unwrap_err();
        let CommandError::ActionFailed { message } = err else {
            panic!("expected ActionFailed");
        };
        assert!(message.len() < MAX_ACTION_ERROR_MSG_LEN + 32);
        assert!(message.ends_with("(truncated)"));
    }

    #[test]
    fn slate_query_fence_classifier_crosses_ffi_boundary() {
        let classified =
            classify_slate_query_fence(r#"{query: "Saved Notes", view: 'Main'}"#.to_string())
                .unwrap();
        assert_eq!(classified.query.as_deref(), Some("Saved Notes"));
        assert_eq!(classified.view.as_deref(), Some("Main"));

        let error = classify_slate_query_fence("query: [not, scalar]".to_string()).unwrap_err();
        assert!(matches!(error, VaultError::InvalidQuery { .. }));
    }

    #[test]
    fn bases_api_drives_over_the_ffi_wrapper() {
        let tmp = tempfile::tempdir().unwrap();
        std::fs::create_dir(tmp.path().join("Queries")).unwrap();
        std::fs::create_dir(tmp.path().join("Notes")).unwrap();
        std::fs::write(
            tmp.path().join("Queries/Reading.base"),
            r#"views:
  - type: table
    name: Reading
    filters: "file.inFolder(\"Notes\")"
    order:
      - file.name
      - status
"#,
        )
        .unwrap();
        std::fs::write(
            tmp.path().join("Notes/Alpha.md"),
            "---\nstatus: active\n---\n# Alpha\n",
        )
        .unwrap();
        std::fs::write(
            tmp.path().join("Notes/Beta.md"),
            "---\nstatus: done\n---\n# Beta\n",
        )
        .unwrap();

        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        let summaries = session.bases_list().unwrap();
        assert_eq!(summaries[0].path, "Queries/Reading.base");

        let handle = session.open_base("Queries/Reading.base".into()).unwrap();
        let views = session.base_views(handle).unwrap();
        assert_eq!(views[0].status, BaseViewStatus::Executable);

        let result = session
            .base_execute(handle, 0, None, Some("done".into()), CancelToken::new())
            .unwrap();
        assert_eq!(result.total_count, 1);
        assert_eq!(result.unfiltered_shown_count, 2);
        assert_eq!(result.rows[0].values[0].display, "Beta.md");
        assert!(
            !result.rows[0].values[0].sort_key.is_empty(),
            "the Core sort key must cross the UniFFI record mirror"
        );

        let csv = session
            .base_export(handle, 0, ExportFormat::Csv, Some("done".into()))
            .unwrap();
        assert_eq!(csv, "file.name,status\r\nBeta.md,done\r\n");

        session
            .base_set_transient_sort(handle, 0, Some("status".into()), false)
            .unwrap();
        let sorted = session
            .base_execute(handle, 0, None, None, CancelToken::new())
            .unwrap();
        assert_eq!(
            sorted
                .rows
                .iter()
                .map(|row| row.file_path.as_str())
                .collect::<Vec<_>>(),
            ["Notes/Beta.md", "Notes/Alpha.md"]
        );
        session
            .base_set_transient_sort(handle, 0, None, false)
            .unwrap();

        let (base, warnings) = core::bases::parse_base(
            r#"views:
  - type: table
    name: Reading
    filters: "file.inFolder(\"Notes\")"
    order:
      - file.name
      - status
"#,
        );
        assert!(warnings.is_empty(), "{warnings:?}");
        let query_json = serde_json::to_string(&core::bases::view_query(&base, 0)).unwrap();
        let saved_id = session
            .save_query(
                "Saved reading".into(),
                Some("From FFI".into()),
                query_json,
                SavedQuerySourceSyntax::Builder,
            )
            .unwrap();
        let saved = session.get_saved_query(saved_id.clone()).unwrap();
        assert_eq!(saved.name, "Saved reading");
        assert_eq!(saved.description.as_deref(), Some("From FFI"));
        assert!(saved.warning.is_none());

        let saved_handle = session.open_saved_query(saved_id.clone()).unwrap();
        assert_eq!(
            session
                .base_execute(
                    saved_handle,
                    0,
                    None,
                    Some("active".into()),
                    CancelToken::new()
                )
                .unwrap()
                .rows[0]
                .file_path,
            "Notes/Alpha.md"
        );

        session
            .export_saved_query_as_base(saved_id.clone(), "Queries/Saved.base".into())
            .unwrap();
        assert!(
            session
                .bases_list()
                .unwrap()
                .iter()
                .any(|summary| summary.path == "Queries/Saved.base")
        );

        let dashboard_id = session
            .save_dashboard(
                "Reading dashboard".into(),
                vec![DashboardSection {
                    saved_query_id: saved_id.clone(),
                    heading_override: Some("Active".into()),
                    view_override: None,
                }],
            )
            .unwrap();
        let dashboard = session.get_dashboard(dashboard_id).unwrap();
        assert_eq!(
            dashboard.sections[0].saved_query_name.as_deref(),
            Some("Saved reading")
        );
        assert!(!dashboard.sections[0].missing);

        session
            .update_dashboard(
                dashboard.id.clone(),
                "Updated dashboard".into(),
                vec![DashboardSection {
                    saved_query_id: saved_id.clone(),
                    heading_override: Some("Updated heading".into()),
                    view_override: Some("Reading".into()),
                }],
            )
            .unwrap();
        let updated_dashboard = session.get_dashboard(dashboard.id).unwrap();
        assert_eq!(updated_dashboard.name, "Updated dashboard");
        assert_eq!(
            updated_dashboard.sections[0].heading_override.as_deref(),
            Some("Updated heading")
        );
        assert_eq!(
            updated_dashboard.sections[0].view_override.as_deref(),
            Some("Reading")
        );

        session
            .base_apply_edit(
                handle,
                BaseEdit::RenameView {
                    view: 0,
                    name: "Renamed".into(),
                },
            )
            .unwrap();
        assert_eq!(session.base_views(handle).unwrap()[0].name, "Renamed");
        session
            .base_apply_edits(
                handle,
                vec![
                    BaseEdit::RenameView {
                        view: 0,
                        name: "Batch draft".into(),
                    },
                    BaseEdit::RenameView {
                        view: 0,
                        name: "Batched".into(),
                    },
                ],
            )
            .unwrap();
        assert_eq!(session.base_views(handle).unwrap()[0].name, "Batched");
        session
            .base_apply_edit(
                handle,
                BaseEdit::SetSlateSort {
                    view: 0,
                    yaml: Some("- expr: status\n  direction: desc".into()),
                },
            )
            .unwrap();
        let saved_base = std::fs::read_to_string(tmp.path().join("Queries/Reading.base")).unwrap();
        assert!(saved_base.contains("    slate:\n      sort:\n        - expr: status"));

        let converted = session
            .dql_as_base("TABLE WITHOUT ID file.name AS \"Name\"\nFROM \"Notes\"\n".into())
            .unwrap();
        let inline = session.open_base_inline(converted, None).unwrap();
        assert_eq!(
            session
                .base_execute(inline, 0, None, None, CancelToken::new())
                .unwrap()
                .columns[0]
                .label,
            "Name"
        );
    }

    #[test]
    fn command_section_round_trips_through_core() {
        for sec in [
            CommandSection::File,
            CommandSection::Navigation,
            CommandSection::View,
            CommandSection::Vault,
            CommandSection::Editor,
            CommandSection::Tasks,
            CommandSection::Settings,
            CommandSection::Plugins,
            CommandSection::Canvas,
            CommandSection::Bases,
            CommandSection::Graph,
            CommandSection::Sidebar,
        ] {
            let core: core::CommandSection = sec.into();
            let back: CommandSection = core.into();
            assert_eq!(sec, back);
        }
    }

    #[test]
    fn save_query_as_base_preserves_create_only_errors_through_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::create_dir_all(tmp.path().join("Queries")).unwrap();
        std::fs::write(
            tmp.path().join("Queries/Source.base"),
            b"views:\n  - type: table\n    name: Source\n    order:\n      - file.name\n",
        )
        .unwrap();
        std::fs::write(
            tmp.path().join("Queries/Occupied.base"),
            b"external occupant\n",
        )
        .unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();
        let handle = session.open_base("Queries/Source.base".into()).unwrap();
        let query_json = session.base_view_query_json(handle, 0).unwrap();

        assert!(matches!(
            session.save_query_as_base(query_json.clone(), "Queries/Wrong.md".into()),
            Err(VaultError::InvalidArgument { .. })
        ));
        assert!(matches!(
            session.save_query_as_base(query_json, "Queries/Occupied.base".into()),
            Err(VaultError::DestinationExists { .. })
        ));
        assert_eq!(
            std::fs::read(tmp.path().join("Queries/Occupied.base")).unwrap(),
            b"external occupant\n"
        );
    }

    /// The core `CommandSection` discriminants are a wire contract (the
    /// palette sorts by them). Graph is 11, and 9 stays reserved for
    /// Excalidraw (Milestone XD) — never reused (P1-3 #556).
    #[test]
    fn command_section_discriminants_are_pinned() {
        assert_eq!(core::CommandSection::Canvas as u8, 8);
        assert_eq!(core::CommandSection::Bases as u8, 10);
        assert_eq!(core::CommandSection::Graph as u8, 11);
        assert_eq!(core::CommandSection::Sidebar as u8, 12);
        // 9 is the Excalidraw reservation: no variant claims it.
        for sec in [
            core::CommandSection::Canvas,
            core::CommandSection::Bases,
            core::CommandSection::Graph,
            core::CommandSection::Sidebar,
        ] {
            assert_ne!(sec as u8, 9, "discriminant 9 is reserved for Excalidraw");
        }
    }

    #[test]
    fn wikilink_for_path_round_trips_through_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::create_dir_all(tmp.path().join("Notes")).unwrap();
        std::fs::write(tmp.path().join("Notes/Target.md"), b"# Target").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        assert_eq!(
            session.wikilink_for_path("Notes/Target.md".into()).unwrap(),
            Some("[[Target]]".into())
        );
    }

    #[test]
    fn registry_register_returns_replaced_flag() {
        struct NoOp;
        impl CommandAction for NoOp {
            fn invoke(&self) -> Result<(), CommandError> {
                Ok(())
            }
        }
        let reg = CommandRegistry::new();
        let cmd = Command {
            id: "test.dup".into(),
            label: "dup".into(),
            accessibility_hint: None,
            hotkey_hint: None,
            section: CommandSection::Plugins,
        };
        let first = reg.register(cmd.clone(), Arc::new(NoOp));
        let second = reg.register(cmd, Arc::new(NoOp));
        assert!(!first, "first registration is not a replacement");
        assert!(second, "second registration must signal replacement");
    }

    #[test]
    fn palette_sections_ranks_and_blends_through_ffi_shapes() {
        let commands = vec![
            Command {
                id: "test.save".into(),
                label: "Save".into(),
                accessibility_hint: None,
                hotkey_hint: None,
                section: CommandSection::File,
            },
            Command {
                id: "test.scatter".into(),
                label: "Slate Add Various Everythings".into(),
                accessibility_hint: None,
                hotkey_hint: None,
                section: CommandSection::File,
            },
        ];

        // Ranked: prefix match first, label spans carried for bolding.
        let ranked = palette_sections(commands.clone(), "save".into(), vec![], vec![]);
        assert_eq!(ranked.len(), 1);
        assert_eq!(ranked[0].kind, Some(CommandSection::File));
        assert_eq!(ranked[0].rows[0].command.id, "test.save");
        assert_eq!(
            ranked[0].rows[0].label_match_spans,
            vec![MatchSpan {
                start_byte: 0,
                end_byte: 4
            }]
        );

        // Empty query: Recent section synthesized, shown ids excluded
        // from their native section.
        let recents = palette_recents_add(vec![], "test.save".into());
        let sections = palette_sections(commands, String::new(), recents, vec![]);
        assert_eq!(sections[0].title, "Recent");
        assert_eq!(sections[0].kind, None);
        assert_eq!(sections[0].rows[0].command.id, "test.save");
        assert_eq!(sections[1].rows[0].command.id, "test.scatter");

        // Recents byte format round-trips through the FFI mirrors.
        let bytes = palette_recents_encode(vec!["a".into(), "b".into()]);
        assert_eq!(palette_recents_decode(bytes), vec!["a", "b"]);
        assert!(palette_recents_remove(vec!["a".into(), "b".into()], "a".into()) == vec!["b"]);
    }

    #[test]
    fn switcher_rank_blends_recency_through_ffi_shapes() {
        let files = vec![
            SwitcherFile {
                path: "alpha/note.md".into(),
                name: "note.md".into(),
            },
            SwitcherFile {
                path: "beta/note.md".into(),
                name: "note.md".into(),
            },
            SwitcherFile {
                path: "diagram.png".into(),
                name: "diagram.png".into(),
            },
        ];

        // Empty query: still-present recents first, rest in incoming order.
        let rows = switcher_rank(files.clone(), String::new(), vec!["beta/note.md".into()]);
        assert_eq!(rows[0].path, "beta/note.md");
        assert_eq!(rows.len(), 3);
        assert_eq!(rows[0].display_name, "note");
        assert_eq!(rows[2].display_name, "diagram.png");

        // Ranked: identical scores tie-break by recency, spans carried
        // for the display-name match.
        let rows = switcher_rank(files, "note".into(), vec!["beta/note.md".into()]);
        assert_eq!(rows.len(), 2);
        assert_eq!(rows[0].path, "beta/note.md");
        assert_eq!(
            rows[0].display_name_match_spans,
            vec![MatchSpan {
                start_byte: 0,
                end_byte: 4
            }]
        );
        assert!(rows[0].score > 0);
        assert_eq!(
            switcher_display_name("2026.01.notes.md".into()),
            "2026.01.notes"
        );

        let page = switcher_rank_top(
            (0..75)
                .map(|index| SwitcherFile {
                    path: format!("folder/note-{index:02}.md"),
                    name: format!("note-{index:02}.md"),
                })
                .collect(),
            "note".into(),
            vec![],
            50,
        );
        assert_eq!(page.total, 75);
        assert_eq!(page.rows.len(), 50);
    }

    #[test]
    fn extract_headings_passes_through_to_core() {
        let headings = extract_headings("# Foo\n## Bar".to_string());
        assert_eq!(headings.len(), 2);
        assert_eq!(headings[0].level, 1);
        assert_eq!(headings[0].text, "Foo");
        assert_eq!(headings[1].level, 2);
        assert_eq!(headings[1].text, "Bar");
    }

    #[test]
    fn read_headings_returns_io_error_for_missing_path() {
        let result = read_headings("/does/not/exist.md".to_string());
        match result {
            Err(VaultError::Io { message }) => {
                // Message text is OS strerror: unix says "No such file",
                // Windows says "The system cannot find the file/path".
                assert!(
                    message.contains("No such file")
                        || message.contains("not found")
                        || message.contains("cannot find"),
                    "unexpected io message: {message}"
                );
            }
            other => panic!("expected Io error, got {other:?}"),
        }
    }

    #[test]
    fn cancel_token_round_trips_through_scan_initial() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("a.md"), b"# a").unwrap();

        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        let cancel = CancelToken::new();
        cancel.cancel();
        assert!(cancel.is_cancelled());

        match session.scan_initial(cancel) {
            Err(VaultError::Cancelled) => {}
            Err(other) => panic!("expected Cancelled, got error {other:?}"),
            Ok(_) => panic!("expected Cancelled, scan returned Ok"),
        }
    }

    #[test]
    fn cancel_token_shared_state_visible_to_scan() {
        // Mirrors the host UI pattern: the caller keeps a strong
        // reference (e.g. on a view model) and hands a second reference
        // to the worker, then triggers cancel from the UI side. Both
        // sides see the same flag because uniffi gives back the same
        // Arc<CancelToken>.
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("a.md"), b"# a").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");

        let cancel = CancelToken::new();
        let cancel_for_worker = Arc::clone(&cancel);
        cancel.cancel();

        match session.scan_initial(cancel_for_worker) {
            Err(VaultError::Cancelled) => {}
            Err(other) => panic!("expected Cancelled, got error {other:?}"),
            Ok(_) => panic!("expected Cancelled, scan returned Ok"),
        }
    }

    #[test]
    fn list_property_keys_carries_sorted_kinds_through_ffi_conversion() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("a.md"), "---\nmixed: 42\n---\n").unwrap();
        std::fs::write(tmp.path().join("b.md"), "---\nmixed: true\n---\n").unwrap();
        std::fs::write(tmp.path().join("c.md"), "---\nmixed: 7\n---\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        let keys = session.list_property_keys().unwrap();
        let mixed = keys.iter().find(|summary| summary.key == "mixed").unwrap();
        assert_eq!(mixed.file_count, 3);
        assert_eq!(mixed.value_kinds, vec!["boolean", "number"]);
    }

    #[test]
    fn save_text_returns_save_report_through_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");

        let report = session
            .save_text("note.md".into(), "# Hi\n".into(), None)
            .expect("save_text should succeed");
        assert_eq!(report.new_size_bytes, "# Hi\n".len() as u64);
        assert!(!report.new_content_hash.is_empty());
        assert!(report.new_mtime_ms > 0);
    }

    #[test]
    fn write_conflict_round_trips_through_ffi() {
        // Mac UI calls save_text with an expected hash; another writer
        // changed the file underneath; FFI must surface the typed
        // WriteConflict so the host can drive a resolution UI.
        let tmp = tempfile::tempdir().expect("tempdir");
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session
            .save_text("note.md".into(), "v1".into(), None)
            .unwrap();
        // External write directly to disk, behind the session's back.
        std::fs::write(tmp.path().join("note.md"), b"external").unwrap();

        let stale = slate_core::content_hash(b"v1");
        match session.save_text("note.md".into(), "v2".into(), Some(stale.clone())) {
            Err(VaultError::WriteConflict {
                current_content_hash,
                expected_content_hash,
                current_mtime_ms,
            }) => {
                assert_eq!(current_content_hash, slate_core::content_hash(b"external"));
                assert_eq!(expected_content_hash, stale);
                assert!(current_mtime_ms > 0);
            }
            other => panic!("expected WriteConflict, got {other:?}"),
        }
    }

    #[test]
    fn tasks_for_file_round_trips_through_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(
            tmp.path().join("n.md"),
            "- [ ] open\n- [x] done 📅 2026-06-01\n",
        )
        .unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();
        let tasks = session.tasks_for_file("n.md".into()).unwrap();
        assert_eq!(tasks.len(), 2);
        assert_eq!(tasks[0].status_char, " ");
        assert_eq!(
            (tasks[0].checkbox_start_byte, tasks[0].checkbox_end_byte),
            (2, 5)
        );
        assert_eq!(tasks[1].status_char, "x");
        assert_eq!(
            (tasks[1].checkbox_start_byte, tasks[1].checkbox_end_byte),
            (13, 16)
        );
        assert!(tasks[1].completed);
        assert!(tasks[1].due_ms.is_some());
    }

    #[test]
    fn toggle_task_status_round_trips_through_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("n.md"), "- [ ] thing\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        let report = session
            .toggle_task_status("n.md".into(), 0, "x".into(), None)
            .expect("toggle ok");
        assert!(!report.new_content_hash.is_empty());

        let after = std::fs::read_to_string(tmp.path().join("n.md")).unwrap();
        assert_eq!(after, "- [x] thing\n");
    }

    #[test]
    fn toggle_task_status_multi_char_status_string_returns_invalid_argument() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("n.md"), "- [ ] thing\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        match session.toggle_task_status("n.md".into(), 0, "xy".into(), None) {
            Err(VaultError::InvalidArgument { message }) => {
                assert!(
                    message.contains("printable ASCII"),
                    "expected printable-ASCII message; got: {message}"
                );
            }
            other => panic!("expected InvalidArgument, got {other:?}"),
        }
    }

    // --- #147: tighter status-char allowlist on the FFI ---
    //
    // The previous shape accepted any single Unicode scalar, so a
    // caller passing "\n" / "[" / "🇺🇸" / "\u{200D}" could either
    // corrupt the file outright (newline splits the task line) or
    // produce a task that no renderer recognises. The Mac UI never
    // exercises these — it hardcodes ' ' / 'x' / '/' / '-' — but
    // scripted callers and tester explorations get a clean error
    // instead of silent on-disk damage.

    #[test]
    fn toggle_task_status_rejects_newline_status_char() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("n.md"), "- [ ] thing\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        match session.toggle_task_status("n.md".into(), 0, "\n".into(), None) {
            Err(VaultError::InvalidArgument { message }) => {
                assert!(
                    message.contains("printable ASCII"),
                    "expected allowlist rejection; got: {message}"
                );
            }
            other => panic!("expected InvalidArgument for newline, got {other:?}"),
        }
        // File untouched — the rejection must happen before any IO.
        let on_disk = std::fs::read_to_string(tmp.path().join("n.md")).unwrap();
        assert_eq!(on_disk, "- [ ] thing\n");
    }

    #[test]
    fn toggle_task_status_rejects_bracket_status_chars() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("n.md"), "- [ ] thing\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        for bad in ["[", "]"] {
            match session.toggle_task_status("n.md".into(), 0, bad.into(), None) {
                Err(VaultError::InvalidArgument { .. }) => {}
                other => panic!("expected InvalidArgument for {bad:?}, got {other:?}"),
            }
        }
    }

    #[test]
    fn toggle_task_status_rejects_non_ascii_status_char() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("n.md"), "- [ ] thing\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        for bad in ["✓", "é", "\u{200D}"] {
            match session.toggle_task_status("n.md".into(), 0, bad.into(), None) {
                Err(VaultError::InvalidArgument { .. }) => {}
                other => panic!("expected InvalidArgument for {bad:?}, got {other:?}"),
            }
        }
    }

    #[test]
    fn toggle_task_status_accepts_the_common_status_set() {
        // Document the canonical accepted set so the contract is
        // visible in tests, not just doc comments. Each call must
        // succeed; the resulting status_char is what we asked for.
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::write(tmp.path().join("n.md"), "- [ ] thing\n").unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();

        for ch in [" ", "x", "X", "/", "-", "!", "?"] {
            session
                .toggle_task_status("n.md".into(), 0, ch.into(), None)
                .unwrap_or_else(|e| {
                    panic!("expected {ch:?} to be accepted by the allowlist; got {e:?}")
                });
        }
    }

    /// Plan 43 PR 22a (#940, owner decision Q4): the display path crosses
    /// the FFI. It names the vault folder the session opened, and on macOS
    /// and Linux, where the session holds its root open, it follows a rename
    /// of that folder; elsewhere it is the opened spelling.
    #[test]
    fn root_display_path_follows_a_renamed_vault_folder_across_the_ffi() {
        let outer = tempfile::tempdir().expect("tempdir");
        let vault = outer.path().join("vault");
        std::fs::create_dir(&vault).unwrap();
        let session = VaultSession::open_filesystem(vault.to_string_lossy().into_owned())
            .expect("open vault");
        let shown = session
            .root_display_path()
            .expect("a filesystem session has a root");
        #[cfg(not(any(target_os = "macos", target_os = "linux")))]
        assert_eq!(shown, vault.to_string_lossy());
        #[cfg(any(target_os = "macos", target_os = "linux"))]
        {
            use std::os::unix::fs::MetadataExt as _;
            let identity = |path: &std::path::Path| {
                std::fs::metadata(path)
                    .map(|meta| (meta.dev(), meta.ino()))
                    .ok()
            };
            let anchor = identity(&vault);
            assert_eq!(identity(std::path::Path::new(&shown)), anchor, "{shown}");
            let moved = outer.path().join("moved");
            std::fs::rename(&vault, &moved).unwrap();
            let shown = session.root_display_path().unwrap();
            assert!(shown.ends_with("moved"), "{shown}");
            assert_eq!(identity(std::path::Path::new(&shown)), anchor);
        }
    }

    #[test]
    fn read_oplog_round_trips_entries_through_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        session
            .save_text("note.md".into(), "v1".into(), None)
            .unwrap();
        session
            .save_text("note.md".into(), "v2".into(), None)
            .unwrap();

        let entries = session.read_oplog("note.md".into()).unwrap();
        assert_eq!(entries.len(), 2);
        assert!(matches!(entries[0].op_kind, OpKind::WholeFileReplace));
        assert_eq!(entries[0].payload_bytes, b"v1");
        assert_eq!(entries[1].payload_bytes, b"v2");
    }

    #[test]
    fn read_oplog_surfaces_edit_batch_kind_through_ffi() {
        // A small edit in a larger note logs a fine-grained EditBatch; the
        // new kind must cross the FFI (#378).
        let tmp = tempfile::tempdir().expect("tempdir");
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");
        let v1 = "# Note\n\nFirst paragraph line here.\nSecond paragraph line here.\n\
                  Third paragraph line here.\nFourth line here.\n";
        let r1 = session
            .save_text("note.md".into(), v1.into(), None)
            .unwrap();
        let v2 = v1.replace("Second paragraph line here.", "Second line was CHANGED.");
        session
            .save_text("note.md".into(), v2, Some(r1.new_content_hash))
            .unwrap();

        let entries = session.read_oplog("note.md".into()).unwrap();
        assert_eq!(entries.len(), 2);
        assert!(matches!(entries[0].op_kind, OpKind::WholeFileReplace));
        assert!(
            matches!(entries[1].op_kind, OpKind::EditBatch),
            "a fine-grained edit must surface as EditBatch across the FFI"
        );
    }

    #[test]
    fn extract_template_metadata_round_trips_through_ffi() {
        let meta = extract_template_metadata(
            "# {{title}}\n\nTopic: {{prompt:Topic}}\nAgain: {{prompt:Topic}}\n".to_string(),
        );
        assert_eq!(meta.prompts.len(), 1);
        assert_eq!(meta.prompts[0].key, "topic");
        assert_eq!(meta.prompts[0].label, "Topic");
    }

    #[test]
    fn list_templates_and_render_template_round_trip_through_ffi() {
        let tmp = tempfile::tempdir().expect("tempdir");
        std::fs::create_dir(tmp.path().join("Templates")).unwrap();
        // Note: no frontmatter on the template body itself — the
        // create-from-template flow renders the source verbatim, so
        // anything in the template (frontmatter included) lands in
        // the new note. The picker's description comes from the
        // separate `description:` lookup the picker test below covers.
        std::fs::write(
            tmp.path().join("Templates/Meeting.md"),
            b"# Meeting: {{prompt:Topic}}\n\n{{cursor}}\n",
        )
        .unwrap();
        std::fs::write(
            tmp.path().join("Templates/Daily.md"),
            b"---\ndescription: Daily-note layout\n---\n",
        )
        .unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");

        let cancelled = CancelToken::new();
        cancelled.cancel();
        assert!(matches!(
            session.list_templates(cancelled),
            Err(VaultError::Cancelled)
        ));

        let templates = session
            .list_templates(CancelToken::new())
            .expect("list_templates");
        assert_eq!(templates.len(), 2);
        assert_eq!(templates[0].path, "Templates/Daily.md");
        assert_eq!(templates[0].name, "Daily");
        assert_eq!(
            templates[0].description.as_deref(),
            Some("Daily-note layout")
        );
        assert_eq!(templates[1].name, "Meeting");

        let mut prompt_values = HashMap::new();
        prompt_values.insert("topic".to_string(), "Q1 sync".to_string());
        let ctx = TemplateContext {
            now_ms: 1_700_000_000_000,
            title: "ignored".into(),
            vault_name: "MyVault".into(),
            prompt_values,
        };
        let rendered = session
            .render_template("Templates/Meeting.md".into(), ctx)
            .expect("render");
        assert_eq!(rendered.body, "# Meeting: Q1 sync\n\n\n");
        assert_eq!(
            rendered.cursor_byte_offset,
            Some("# Meeting: Q1 sync\n\n".len() as u64)
        );
    }

    /// #1455: the child half of
    /// `routing_the_trash_sends_every_later_vaults_deletions_to_the_scratch_bin`.
    /// It routes its own process into the bin in `SLATE_UNIFFI_SCRATCH_BIN`,
    /// then trashes `doomed.md` from the vault in `SLATE_UNIFFI_SCRATCH_VAULT`
    /// through a session opened the way a host opens one. Without those
    /// variables it does nothing.
    #[test]
    fn routed_trash_child() {
        let (Some(bin), Some(vault)) = (
            std::env::var_os("SLATE_UNIFFI_SCRATCH_BIN"),
            std::env::var_os("SLATE_UNIFFI_SCRATCH_VAULT"),
        ) else {
            return;
        };
        let bin = bin.to_string_lossy().into_owned();
        let vault = vault.to_string_lossy().into_owned();
        assert_eq!(scratch_trash_bin_for_tests(), None, "not routed yet");
        assert!(matches!(
            route_trash_to_scratch_bin_for_tests("relative/bin".into()),
            Err(VaultError::InvalidPath { .. })
        ));
        route_trash_to_scratch_bin_for_tests(bin.clone()).unwrap();
        route_trash_to_scratch_bin_for_tests(bin.clone()).unwrap();
        assert!(matches!(
            route_trash_to_scratch_bin_for_tests(vault.clone()),
            Err(VaultError::InvalidArgument { .. })
        ));
        assert_eq!(scratch_trash_bin_for_tests().as_deref(), Some(bin.as_str()));
        // Before anything is trashed: a provider built now holds the bin, so
        // a broken routing fails here and never reaches the system Trash.
        let provider = core::FsVaultProvider::new(std::path::PathBuf::from(&vault));
        assert!(
            format!("{provider:?}").contains("ScratchTrash"),
            "{provider:?}"
        );

        let session = VaultSession::open_filesystem(vault).unwrap();
        session.scan_initial(CancelToken::new()).unwrap();
        session.delete_file("doomed.md".into()).unwrap();
    }

    /// #1455: once a process calls `route_trash_to_scratch_bin_for_tests`,
    /// every vault it opens trashes into that bin, not the system Trash. The
    /// routing is for the whole process and cannot be undone, so the routed
    /// half runs in a child of this test binary and this process keeps the
    /// shipping default.
    #[test]
    fn routing_the_trash_sends_every_later_vaults_deletions_to_the_scratch_bin() {
        let scratch = tempfile::tempdir().expect("tempdir");
        let bin = scratch.path().join("bin");
        let vault = scratch.path().join("vault");
        std::fs::create_dir(&bin).unwrap();
        std::fs::create_dir(&vault).unwrap();
        std::fs::write(vault.join("doomed.md"), "doomed\n").unwrap();

        let status = std::process::Command::new(std::env::current_exe().unwrap())
            .args(["tests::routed_trash_child", "--exact", "--nocapture"])
            .env("SLATE_UNIFFI_SCRATCH_BIN", &bin)
            .env("SLATE_UNIFFI_SCRATCH_VAULT", &vault)
            .status()
            .unwrap();
        assert!(status.success(), "the routed child failed");

        assert!(!vault.join("doomed.md").exists(), "the note left the vault");
        assert_eq!(
            std::fs::read_to_string(bin.join("doomed.md")).unwrap(),
            "doomed\n"
        );
        assert_eq!(
            scratch_trash_bin_for_tests(),
            None,
            "this process was never routed"
        );
    }
}

#[cfg(test)]
mod canvas_mirror_tests {
    //! Type-mirror parity (#361): every canvas FFI shape converts from
    //! its core counterpart without loss, and the full read API is
    //! drivable through the FFI wrapper against a real vault.

    use super::*;

    /// The handle-free constants mirror core field by field (0b-4), the
    /// one string included: the visual board's reserved container name
    /// (contract 34 D5, W7-7 #1276) crosses here so no host re-types the
    /// spelling core's speakable-name allocator holds occupied.
    #[test]
    fn canvas_constants_mirror_core_and_carry_the_reserved_board_name() {
        let placement = slate_core::canvas::placement::constants();
        let ffi = canvas_constants();
        assert_eq!(ffi.grid_step, placement.grid_step);
        assert_eq!(ffi.grid_step_large, placement.grid_step_large);
        assert_eq!(ffi.default_card_w, placement.default_card_w);
        assert_eq!(ffi.default_card_h, placement.default_card_h);
        assert_eq!(ffi.default_group_w, placement.default_group_w);
        assert_eq!(ffi.default_group_h, placement.default_group_h);
        assert_eq!(ffi.default_gap, placement.default_gap);
        assert_eq!(ffi.min_card_size, placement.min_card_size);
        assert_eq!(
            ffi.visual_board_name,
            slate_core::canvas::model::VISUAL_BOARD_NAME
        );
    }

    #[test]
    fn enum_mirrors_are_total() {
        use slate_core::canvas::model::EdgeDirection as D;
        for (c, f) in [
            (D::Outgoing, CanvasEdgeDirection::Outgoing),
            (D::Incoming, CanvasEdgeDirection::Incoming),
            (D::Bidirectional, CanvasEdgeDirection::Bidirectional),
            (D::Undirected, CanvasEdgeDirection::Undirected),
        ] {
            assert_eq!(CanvasEdgeDirection::from(c), f);
        }
        use slate_core::canvas::Side as S;
        for (c, f) in [
            (S::Top, CanvasSide::Top),
            (S::Right, CanvasSide::Right),
            (S::Bottom, CanvasSide::Bottom),
            (S::Left, CanvasSide::Left),
        ] {
            assert_eq!(CanvasSide::from(c), f);
        }
        use slate_core::canvas::placement::RelativeDesc as R;
        assert_eq!(
            CanvasRelativeDesc::from(R::Below("A".into())),
            CanvasRelativeDesc::Below {
                anchor_title: "A".into()
            }
        );
        assert_eq!(
            CanvasRelativeDesc::from(R::AtOrigin),
            CanvasRelativeDesc::AtOrigin
        );
    }

    #[test]
    fn recovered_canvas_ffi_exposes_read_capability_and_refuses_editor_writes() {
        for (core_disposition, ffi_disposition) in [
            (
                core::CanvasLoadDisposition::Editable,
                CanvasLoadDisposition::Editable,
            ),
            (
                core::CanvasLoadDisposition::RecoveredReadOnly,
                CanvasLoadDisposition::RecoveredReadOnly,
            ),
            (
                core::CanvasLoadDisposition::Unavailable,
                CanvasLoadDisposition::Unavailable,
            ),
        ] {
            assert_eq!(
                CanvasLoadDisposition::from(core_disposition),
                ffi_disposition
            );
        }
        let tmp = tempfile::tempdir().unwrap();
        let source =
            include_str!("../../slate-core/tests/fixtures/canvas/recovered-readonly.canvas");
        std::fs::write(tmp.path().join("recovered.canvas"), source).unwrap();
        let session =
            VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned()).unwrap();
        let info = session.open_canvas("recovered.canvas".into()).unwrap();
        assert_eq!(info.disposition, CanvasLoadDisposition::RecoveredReadOnly);
        assert_eq!((info.node_count, info.edge_count), (3, 0));
        assert_eq!(session.canvas_outline(info.handle).unwrap().len(), 3);
        assert_eq!(session.canvas_table_rows(info.handle).unwrap().len(), 3);
        assert_eq!(
            session
                .canvas_node_text(info.handle, "recovered-text".into())
                .unwrap()
                .as_deref(),
            Some("Readable original text")
        );
        assert!(
            session
                .canvas_editor_seed(info.handle, "recovered-text".into())
                .is_err()
        );
        assert!(
            session
                .canvas_apply(
                    info.handle,
                    CanvasAction {
                        name: "No-op must refuse".into(),
                        ops: vec![]
                    }
                )
                .is_err()
        );
        let snapshot = session.canvas_current_text(info.handle).unwrap();
        assert_eq!(snapshot.text, source);
        assert_eq!(snapshot.content_hash, info.content_hash);
        assert_eq!(
            std::fs::read_to_string(tmp.path().join("recovered.canvas")).unwrap(),
            source
        );
        session.close_canvas(info.handle);
        assert!(session.canvas_outline(info.handle).is_err());
    }

    #[test]
    fn read_api_drives_over_the_ffi_wrapper() {
        let tmp = tempfile::tempdir().unwrap();
        std::fs::write(
            tmp.path().join("b.canvas"),
            include_str!("../../slate-core/tests/fixtures/canvas/sample.canvas"),
        )
        .unwrap();
        let session = VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned())
            .expect("open vault");

        let info = session.open_canvas("b.canvas".into()).expect("open canvas");
        assert_eq!(info.disposition, CanvasLoadDisposition::Editable);
        assert_eq!(info.node_count, 9);

        let outline = session.canvas_outline(info.handle).unwrap();
        assert_eq!(outline.len(), 9);
        assert_eq!(outline[0].node_id, "grp-research");

        let rows = session.canvas_table_rows(info.handle).unwrap();
        assert_eq!(rows.len(), 9);

        let neighbors = session
            .canvas_neighbors(info.handle, "card-question".into())
            .unwrap();
        assert_eq!(neighbors.len(), 3);

        let ctx = session
            .canvas_where_am_i(info.handle, "card-question".into())
            .unwrap();
        assert_eq!(ctx.title, "Core question");

        let p = session
            .canvas_place_new(
                info.handle,
                Some("card-loose".into()),
                260.0,
                140.0,
                Some(CanvasPlaceDirection::RightOf),
                Vec::new(),
            )
            .unwrap();
        assert!(matches!(p.relative, CanvasRelativeDesc::RightOf { .. }));

        let sp = session
            .canvas_place_set(
                info.handle,
                Some("card-loose".into()),
                vec![CanvasRect {
                    x: 0.0,
                    y: 0.0,
                    width: 100.0,
                    height: 50.0,
                }],
                None,
                Vec::new(),
            )
            .unwrap();
        assert_eq!(sp.origins.len(), 1);

        let overlaps = session
            .canvas_check_overlap(
                info.handle,
                CanvasRect {
                    x: 0.0,
                    y: 0.0,
                    width: 10.0,
                    height: 10.0,
                },
                vec!["card-question".into()],
            )
            .unwrap();
        assert!(overlaps.is_empty());

        session.close_canvas(info.handle);
        assert!(session.canvas_outline(info.handle).is_err());
    }

    // --- Layout session FFI (Milestone P #558) -------------------------

    const LAYOUT_FILTER: GraphFilter = GraphFilter {
        include_attachments: false,
        include_ghosts: true,
        orphans_only: false,
    };
    const LAYOUT_FORCES: LayoutForces = LayoutForces {
        center: 0.5,
        repel: 0.5,
        link: 0.5,
        link_distance: 0.5,
    };
    const LAYOUT_CONFIG: LayoutConfig = LayoutConfig {
        seed: 0,
        max_iterations: 300,
        warm_iterations: 60,
    };

    /// A tiny fixed link graph: a → b, a → c, b → c, plus an orphan d.
    fn seed_layout_vault(dir: &std::path::Path) {
        std::fs::write(dir.join("a.md"), "# A\n[[b]] and [[c]]\n").unwrap();
        std::fs::write(dir.join("b.md"), "# B\n[[c]]\n").unwrap();
        std::fs::write(dir.join("c.md"), "# C\n").unwrap();
        std::fs::write(dir.join("d.md"), "# D, an orphan\n").unwrap();
    }

    fn open_layout_vault(dir: &std::path::Path) -> Arc<VaultSession> {
        seed_layout_vault(dir);
        let session =
            VaultSession::open_filesystem(dir.to_string_lossy().into_owned()).expect("open vault");
        session.scan_initial(CancelToken::new()).unwrap();
        session
    }

    #[test]
    fn layout_frame_is_2n_f32s_and_locks_to_the_snapshot_order() {
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());
        let layout = session
            .clone()
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();

        let ids = layout.node_ids();
        let snapshot = session.graph_snapshot(LAYOUT_FILTER).unwrap();
        let snapshot_ids: Vec<u64> = snapshot.nodes.iter().map(|n| n.id).collect();
        // The layout's node order IS the P0-3 snapshot's key-sorted order —
        // so positions[2i], positions[2i+1] name node_ids()[i] == snapshot
        // row i. This is the id↔position order lock.
        assert_eq!(ids, snapshot_ids);
        assert_eq!(layout.edges().len(), snapshot.edges.len());

        let frame = layout.tick(1);
        assert_eq!(frame.positions.len(), ids.len() * 2, "frame is exactly 2×n");
        assert_eq!(frame.generation, snapshot.generation);
        assert!(frame.positions.iter().all(|c| c.is_finite()));
    }

    #[test]
    fn layout_is_bit_identical_across_two_sessions() {
        let t1 = tempfile::tempdir().unwrap();
        let t2 = tempfile::tempdir().unwrap();
        let s1 = open_layout_vault(t1.path());
        let s2 = open_layout_vault(t2.path());
        let l1 = s1
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();
        let l2 = s2
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();

        // Same content, same insertion order ⇒ same ids and, on a given
        // platform, bit-identical frames after the same budget (DoD §P-C
        // reaching through the FFI).
        assert_eq!(l1.node_ids(), l2.node_ids());
        let f1 = l1.tick(120);
        let f2 = l2.tick(120);
        assert_eq!(f1.iteration, f2.iteration);
        assert_eq!(f1.positions, f2.positions);
    }

    #[test]
    fn run_to_convergence_honors_cancel() {
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());

        // (a) Pre-cancelled from a COLD start: the loop checks before the
        // first step, so zero iterations run.
        let layout = session
            .clone()
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();
        let token = CancelToken::new();
        token.cancel();
        assert_eq!(layout.run_to_convergence(token).iteration, 0);

        // (b) Pre-cancelled from a WARM start ⇒ zero ADDITIONAL iterations,
        // proving the top-of-loop cancel gate holds at any iteration count
        // (a concrete instance of the "≤10 iterations after cancel" bound;
        // the loop never steps more than 10 between cancel checks).
        let layout = session
            .clone()
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();
        let warm = layout.tick(37);
        let token = CancelToken::new();
        token.cancel();
        assert_eq!(layout.run_to_convergence(token).iteration, warm.iteration);

        // (c) Cancelled DURING a live solve from another thread: with a
        // huge ceiling the run would never stop on its own, so returning
        // far below the cap proves the in-loop cancel check interrupts it.
        let cfg = LayoutConfig {
            seed: 0,
            max_iterations: 100_000,
            warm_iterations: 60,
        };
        let layout = session
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, cfg)
            .unwrap();
        let token = CancelToken::new();
        let canceller = {
            let t = token.clone();
            std::thread::spawn(move || t.cancel())
        };
        let frame = layout.run_to_convergence(token);
        canceller.join().unwrap();
        assert!(
            frame.iteration < cfg.max_iterations,
            "a live cancel interrupts the solve well before the ceiling"
        );
    }

    #[test]
    fn run_to_convergence_ceiling_is_exact_for_awkward_caps() {
        // The 4-node graph never reaches the tight convergence tolerance,
        // so the per-call iteration ceiling is exactly what bounds each
        // run — proving the loop honors caps that aren't multiples of 10
        // (and 0), never overshooting by up to a chunk.
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());
        for cap in [0u32, 1, 10, 11] {
            let cfg = LayoutConfig {
                seed: 0,
                max_iterations: cap,
                warm_iterations: 60,
            };
            let layout = session
                .clone()
                .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, cfg)
                .unwrap();
            let frame = layout.run_to_convergence(CancelToken::new());
            assert_eq!(frame.iteration, cap, "cold cap {cap} honored exactly");
        }

        // The ceiling is per-call ADDITIONAL work, exact from a warm start
        // too: a second run adds exactly `cap` more, never overshooting.
        let cfg = LayoutConfig {
            seed: 0,
            max_iterations: 11,
            warm_iterations: 60,
        };
        let layout = session
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, cfg)
            .unwrap();
        assert_eq!(layout.run_to_convergence(CancelToken::new()).iteration, 11);
        assert_eq!(layout.run_to_convergence(CancelToken::new()).iteration, 22);
    }

    #[test]
    fn run_to_convergence_reports_convergence_on_a_settling_graph() {
        // One isolated node seeds AT the origin (golden-angle radius 0)
        // with zero net force, so the convergence predicate holds on the
        // very first step — proving `converged` is wired through the FFI.
        let tmp = tempfile::tempdir().unwrap();
        std::fs::write(tmp.path().join("solo.md"), "# Solo\n").unwrap();
        let session =
            VaultSession::open_filesystem(tmp.path().to_string_lossy().into_owned()).unwrap();
        session.scan_initial(CancelToken::new()).unwrap();
        let layout = session
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();

        let settled = layout.run_to_convergence(CancelToken::new());
        assert!(settled.converged);
        assert!(settled.iteration <= LAYOUT_CONFIG.max_iterations);
    }

    #[test]
    fn pin_node_holds_a_slot_fixed_until_unpinned() {
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());
        let layout = session
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();
        let target = layout.node_ids()[0];

        layout.pin_node(target, 42.0, -7.0);
        let pinned = layout.tick(80);
        assert_eq!((pinned.positions[0], pinned.positions[1]), (42.0, -7.0));

        layout.unpin_node(target);
        let released = layout.tick(80);
        assert!(
            (released.positions[0], released.positions[1]) != (42.0, -7.0),
            "an unpinned node is free to move under the forces"
        );
    }

    #[test]
    fn refresh_is_a_noop_until_the_graph_changes_then_reflects_churn() {
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());
        let layout = session
            .clone()
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();

        let ids_before = layout.node_ids();
        let gen_before = session.graph_generation();
        // No change ⇒ cheap None probe, ids untouched.
        assert!(layout.refresh().unwrap().is_none());
        assert_eq!(layout.node_ids(), ids_before);

        // Add a new note linking an existing one — the hooked write bumps
        // the graph generation.
        session
            .save_text("e.md".into(), "# E\n[[a]]\n".into(), None)
            .unwrap();
        let gen_after = session.graph_generation();
        assert!(gen_after > gen_before);

        let frame = layout
            .refresh()
            .unwrap()
            .expect("generation moved ⇒ a fresh frame");
        assert_eq!(frame.generation, gen_after);

        // The topology re-fetch reflects the new node, still in snapshot
        // order (order lock preserved across churn), and the frame is 2×n.
        let ids_after = layout.node_ids();
        assert_eq!(ids_after.len(), ids_before.len() + 1);
        assert_eq!(frame.positions.len(), ids_after.len() * 2);
        let snapshot_ids: Vec<u64> = session
            .graph_snapshot(LAYOUT_FILTER)
            .unwrap()
            .nodes
            .iter()
            .map(|n| n.id)
            .collect();
        assert_eq!(ids_after, snapshot_ids);
    }

    /// Map each node's path to its `(x, y)` in `frame`, joining the frame's
    /// position slots (in `ids` order) to paths via the current snapshot.
    /// Ghost nodes (no path) are skipped.
    fn coords_by_path(
        session: &VaultSession,
        ids: &[u64],
        frame: &LayoutFrame,
    ) -> std::collections::HashMap<String, (f32, f32)> {
        let snapshot = session.graph_snapshot(LAYOUT_FILTER).unwrap();
        let id_to_path: std::collections::HashMap<u64, String> = snapshot
            .nodes
            .iter()
            .filter_map(|n| n.path.clone().map(|p| (n.id, p)))
            .collect();
        ids.iter()
            .enumerate()
            .filter_map(|(i, id)| {
                id_to_path.get(id).map(|p| {
                    (
                        p.clone(),
                        (frame.positions[2 * i], frame.positions[2 * i + 1]),
                    )
                })
            })
            .collect()
    }

    #[test]
    fn forces_and_pins_reject_non_finite_inputs() {
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());
        let nan = f32::NAN;
        let inf = f32::INFINITY;

        // Non-finite force sliders are folded to the default at the FFI
        // boundary, so cold positions stay finite — P2-1's no-NaN/Inf
        // invariant, defended against foreign input (a NaN link_distance
        // would otherwise make k, and every position, NaN).
        let poison = LayoutForces {
            center: nan,
            repel: inf,
            link: -inf,
            link_distance: nan,
        };
        let layout = session
            .clone()
            .start_graph_layout(LAYOUT_FILTER, poison, LAYOUT_CONFIG)
            .unwrap();
        assert!(layout.tick(40).positions.iter().all(|c| c.is_finite()));

        layout.set_forces(poison);
        assert!(layout.tick(40).positions.iter().all(|c| c.is_finite()));

        // A non-finite pin is ignored — otherwise it would plant NaN/∞ in
        // the very next frame and contaminate neighbors through the forces.
        let id = layout.node_ids()[0];
        layout.pin_node(id, nan, inf);
        assert!(layout.tick(20).positions.iter().all(|c| c.is_finite()));

        // A finite pin still takes effect (the guard rejects only non-finite).
        layout.pin_node(id, 5.0, 5.0);
        let pinned = layout.tick(20);
        assert_eq!((pinned.positions[0], pinned.positions[1]), (5.0, 5.0));
    }

    #[test]
    fn refresh_carries_survivor_positions_by_key_across_slot_churn() {
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());
        let layout = session
            .clone()
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();

        // Move positions off the deterministic spiral so a wrongly-keyed
        // carry-over would be detectable.
        let before_frame = layout.tick(60);
        let before = coords_by_path(&session, &layout.node_ids(), &before_frame);

        // Add a note whose path sorts BEFORE every existing one, shifting
        // every survivor's key-sorted slot by +1. If positions were carried
        // by slot (the bug), survivors would inherit a neighbor's
        // coordinates; carried by KEY (correct), each keeps its own.
        session
            .save_text("0_new.md".into(), "# New\n[[a]]\n".into(), None)
            .unwrap();
        let after_frame = layout
            .refresh()
            .unwrap()
            .expect("added node bumps the generation");
        let after_ids = layout.node_ids();
        assert_eq!(after_ids.len(), before.len() + 1);
        let after = coords_by_path(&session, &after_ids, &after_frame);

        for note in ["a.md", "b.md", "c.md", "d.md"] {
            assert_eq!(
                before.get(note),
                after.get(note),
                "{note} kept its coordinates under its NEW slot (carry by key, not slot)"
            );
        }

        // The rebuilt id_to_slot is correct: pinning a survivor by its NEW
        // id fixes the RIGHT position slot.
        let snapshot = session.graph_snapshot(LAYOUT_FILTER).unwrap();
        let c_id = snapshot
            .nodes
            .iter()
            .find(|n| n.path.as_deref() == Some("c.md"))
            .unwrap()
            .id;
        let c_slot = after_ids.iter().position(|&id| id == c_id).unwrap();
        layout.pin_node(c_id, 123.0, -45.0);
        let pinned = layout.tick(50);
        assert_eq!(
            (
                pinned.positions[2 * c_slot],
                pinned.positions[2 * c_slot + 1]
            ),
            (123.0, -45.0),
            "pin landed on c's rebuilt slot"
        );
    }

    /// Map each note path to its current backend id via the snapshot.
    fn id_by_path(session: &VaultSession) -> std::collections::HashMap<String, u64> {
        session
            .graph_snapshot(LAYOUT_FILTER)
            .unwrap()
            .nodes
            .iter()
            .filter_map(|n| n.path.clone().map(|p| (p, n.id)))
            .collect()
    }

    #[test]
    fn refresh_after_node_removal_rekeys_survivors_by_key() {
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path()); // a,b,c,d
        let layout = session
            .clone()
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, LAYOUT_CONFIG)
            .unwrap();

        let before_frame = layout.tick(60);
        let before_ids = layout.node_ids();
        let before_coords = coords_by_path(&session, &before_ids, &before_frame);
        let ids_before = id_by_path(&session);

        // Delete `a.md` — the source-only node at backend index 0 that
        // nobody links to (so its removal creates no dangling ghost) — then
        // reconcile it out of the cache and force a rebuild. Removing the
        // FIRST index compacts every survivor's StableGraph index down by
        // one, so b/c/d all get REASSIGNED backend ids. This is the case
        // the previous test couldn't reach (its ids never changed).
        std::fs::remove_file(tmp.path().join("a.md")).unwrap();
        session.scan_initial(CancelToken::new()).unwrap();
        session.inner.graph_drop_for_bench();

        let after_frame = layout
            .refresh()
            .unwrap()
            .expect("removal + rebuild moves the generation");
        let after_ids = layout.node_ids();

        // a is gone; b/c/d survive, still in fresh-snapshot order.
        let snapshot_ids: Vec<u64> = session
            .graph_snapshot(LAYOUT_FILTER)
            .unwrap()
            .nodes
            .iter()
            .map(|n| n.id)
            .collect();
        assert_eq!(after_ids, snapshot_ids);
        assert_eq!(after_ids.len(), before_ids.len() - 1);

        // The hole-compacting rebuild reassigned survivor ids — so this
        // genuinely exercises re-sync BY KEY, not stale-id reuse.
        let ids_after = id_by_path(&session);
        assert!(
            ["b.md", "c.md", "d.md"]
                .iter()
                .any(|p| ids_before.get(*p) != ids_after.get(*p)),
            "a hole-compacting rebuild must reassign at least one survivor id"
        );

        // Positions stayed associated by KEY across the rekey; a's are gone.
        let after_coords = coords_by_path(&session, &after_ids, &after_frame);
        for note in ["b.md", "c.md", "d.md"] {
            assert_eq!(
                before_coords.get(note),
                after_coords.get(note),
                "{note} kept its coordinates across removal + rekey"
            );
        }
        assert!(!after_coords.contains_key("a.md"));

        // Pinning a survivor by its NEW id lands on its new slot (id_to_slot
        // rebuilt against the reassigned ids).
        let c_id = *ids_after.get("c.md").unwrap();
        let c_slot = after_ids.iter().position(|&id| id == c_id).unwrap();
        layout.pin_node(c_id, 88.0, -88.0);
        let pinned = layout.tick(40);
        assert_eq!(
            (
                pinned.positions[2 * c_slot],
                pinned.positions[2 * c_slot + 1]
            ),
            (88.0, -88.0),
            "pin landed on c's rebuilt slot"
        );
    }

    #[test]
    fn run_to_convergence_runs_at_most_one_chunk_after_a_mid_flight_cancel() {
        // The normative "≤10 iterations after cancel" bound: a cancel that
        // arrives AFTER a top-of-loop check has passed must let the
        // in-flight chunk finish (≤10) and then stop at the next check. The
        // test seam fires the cancel at exactly that point, deterministically
        // (no unsynchronized thread that might cancel before the run starts).
        let tmp = tempfile::tempdir().unwrap();
        let session = open_layout_vault(tmp.path());
        let cfg = LayoutConfig {
            seed: 0,
            max_iterations: 1000,
            warm_iterations: 60,
        };
        let layout = session
            .start_graph_layout(LAYOUT_FILTER, LAYOUT_FORCES, cfg)
            .unwrap();
        layout.arm_cancel_after_next_check();
        let frame = layout.run_to_convergence(CancelToken::new());
        // The in-flight chunk ran (>0) and nothing beyond it did (≤10). The
        // 4-node graph never converges, so only the cancel could stop it.
        assert!(
            frame.iteration > 0 && frame.iteration <= 10,
            "at most one ≤10 chunk runs after a mid-flight cancel (got {})",
            frame.iteration
        );
    }

    /// Every mac call of a canvas READ query routes through the one
    /// state mapping, or is named as an exclusion with a reason.
    ///
    /// **Why this is a parser and not a list.** VA-1/VA-2 membership and
    /// the per-state responses were handwritten in four places, and
    /// three consecutive review rounds found the same class of defect:
    /// a member missing from a list, a state missing from a response
    /// set, two lists disagreeing. Red-team protocol rule 4 says stop
    /// fixing the sentences and implement the invariant. Membership is
    /// DERIVED here: a Swift function that calls a canvas read query
    /// either mentions `canvasReadTarget` / `canvasReadContext` /
    /// `canvasReadRefusal` in its body, or it is on `EXCLUSIONS` with a
    /// stated reason. Adding an ungated read verb fails this test and
    /// names the function.
    ///
    /// Scope is the canvas READ set — the queries whose answer depends
    /// on a live handle. Mutating entry points (`canvas_apply`,
    /// `open_canvas`) are outside it: they are gated by
    /// `admitCanvasMutation`, a different ladder with its own spoken
    /// refusals.
    ///
    /// **What it catches, and what it cannot** — stated rather than
    /// implied, the same doctrine 0a's source scan settled on.
    ///
    /// It matches the query as a MEMBER TOKEN on a session-ish
    /// receiver, with no call paren required: `let read =
    /// session.canvasBounds` then `try? read(handle)` is a use, and
    /// requiring the paren let exactly that shape past (codex 0b round
    /// 4). The receiver is the discriminator because these are
    /// `VaultSession` methods — which is also what keeps
    /// `appState?.canvasTracePath()`, the navigator's own verb of the
    /// same name, out of the results.
    ///
    /// It CANNOT follow indirect flow: a session handed to a helper
    /// that calls the query, a method reference stored in a property
    /// and invoked elsewhere, or a closure capturing either. Answering
    /// those needs symbol resolution across functions — a real
    /// front end, which this text scan is not and should not grow into.
    /// The bound on the damage is the same as every scan here: it can
    /// miss a NEW evasion, it cannot go quietly green on the code it
    /// does see, because it asserts it found call sites at all and that
    /// every exclusion still calls one.
    #[test]
    fn every_mac_canvas_read_is_gated_or_named() {
        use std::collections::{BTreeMap, BTreeSet};

        /// The generated Swift names of the handle-based canvas read
        /// queries — the ones whose answer depends on a live handle, so
        /// the ones a state mapping can have an opinion about.
        ///
        /// `canvasAutoSides` is deliberately absent: it takes no handle
        /// and cannot fail, so there is no state for a mapping to
        /// answer about and nothing to gate.
        const READ_QUERIES: &[&str] = &[
            "canvasParentOf",
            "canvasChildrenOf",
            "canvasTracePath",
            "canvasOrderNodes",
            "canvasFilter",
            "canvasBounds",
            "canvasDescribeRelative",
            "canvasNeighbors",
            "canvasGroupRectAround",
            "canvasWhereAmI",
        ];

        /// The one place membership is allowed to be a list — and every
        /// entry states why the mapping does not apply. Function names,
        /// not files, so moving a function does not silently excuse it.
        /// An entry that stops calling a scanned query fails the
        /// anti-rot assertion below, because a stale excuse is how the
        /// next ungated verb hides.
        ///
        /// `canvasSelectAdjacent` is NOT here, and that is a decision
        /// rather than an omission: it reaches `canvas_filter` only
        /// through `filteredOutline`, so this scan never sees it, and
        /// `FilterView.current` already separates a live answer from a
        /// retained one — which is what keeps arrow movement working on
        /// the displayed rows in the reopening window, as VA-1's tests
        /// require. Recorded in the contracts (codex 0b round 3).
        const EXCLUSIONS: &[(&str, &str)] = &[
            // The document's own data layer RETURNS un-answerability
            // (`FilterView.current`, `neighborsIfKnown`'s `nil`) rather
            // than announcing it, so its callers can route through the
            // mapping. Gating here too would announce twice.
            (
                "filterView",
                "returns `current: false`; the caller announces",
            ),
            ("neighborsIfKnown", "returns nil; the caller announces"),
            // Write verbs sit behind `admitCanvasMutation`, a different
            // ladder with its own spoken refusals; routing them through
            // the read mapping would double-announce.
            (
                "canvasRemoveFromGroup",
                "write verb behind admitCanvasMutation",
            ),
            ("canvasGroupMarked", "write verb behind admitCanvasMutation"),
            ("canvasDuplicate", "write verb behind admitCanvasMutation"),
            (
                "canvasInReadingOrder",
                "projection for write verbs behind admission",
            ),
            (
                "canvasRelativeDescription",
                "move-mode narration behind admission",
            ),
        ];

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let root = manifest.join("../../apps/slate-mac/Sources/SlateMac");
        let mut sources: Vec<std::path::PathBuf> = Vec::new();
        let mut stack = vec![root.clone()];
        while let Some(dir) = stack.pop() {
            for entry in std::fs::read_dir(&dir).expect("mac sources") {
                let path = entry.expect("dir entry").path();
                if path.is_dir() {
                    stack.push(path);
                } else if path.extension().and_then(|e| e.to_str()) == Some("swift")
                    // The generated bindings DECLARE the queries; they
                    // are not a host call site.
                    && path.file_name().and_then(|n| n.to_str()) != Some("slate_uniffi.swift")
                {
                    sources.push(path);
                }
            }
        }
        assert!(
            !sources.is_empty(),
            "no mac Swift sources found under {}; this guard would pass vacuously",
            root.display()
        );

        // Enclosing `func` per line, by brace depth: a function owns
        // every line until its body closes.
        let mut callers: BTreeMap<String, Vec<String>> = BTreeMap::new();
        let mut bodies: BTreeMap<String, String> = BTreeMap::new();
        for path in &sources {
            let text = std::fs::read_to_string(path).expect("swift source");
            let file = path
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or_default()
                .to_string();
            let lines: Vec<&str> = text.lines().collect();
            let mut current: Option<(String, i32)> = None;
            // A Swift signature may put its opening brace on a later
            // line, so "the body closed" only means something once the
            // body has been ENTERED — without this, every such function
            // was dropped on its own declaration line and its calls
            // went unattributed.
            let mut entered = false;
            let mut depth: i32 = 0;
            for line in &lines {
                let trimmed = line.trim_start();
                let code = trimmed.split("//").next().unwrap_or("");
                if current.is_none()
                    && let Some(rest) = code.split_once("func ")
                    && let Some(name) = rest
                        .1
                        .split(|c: char| !(c.is_alphanumeric() || c == '_'))
                        .find(|s| !s.is_empty())
                {
                    current = Some((name.to_string(), depth));
                    entered = false;
                }
                if let Some((name, _)) = &current {
                    let name = name.clone();
                    for query in READ_QUERIES {
                        // `.canvasFoo(` — a CALL, not the declaration.
                        // A MEMBER TOKEN, with no call paren required:
                        // `let read = session.canvasBounds` followed by
                        // `try? read(handle)` is a use of the query, and
                        // demanding the paren let exactly that shape
                        // walk past the guard (codex 0b round 4).
                        //
                        // The receiver is the discriminator instead —
                        // these are `VaultSession` methods, so a
                        // session-ish receiver is what separates the FFI
                        // query from a host verb that happens to share
                        // its name (`appState?.canvasTracePath()` is the
                        // navigator's own).
                        for (offset, _) in code.match_indices(&format!(".{query}")) {
                            let after = offset + 1 + query.len();
                            // `.canvasBounds` must not match
                            // `.canvasBoundsSomethingElse`.
                            if code[after..].starts_with(|c: char| c.is_alphanumeric() || c == '_')
                            {
                                continue;
                            }
                            let before = &code[..offset];
                            let before = before.strip_suffix('?').unwrap_or(before);
                            let receiver: String = before
                                .chars()
                                .rev()
                                .take_while(|c| c.is_alphanumeric() || *c == '_')
                                .collect::<Vec<char>>()
                                .into_iter()
                                .rev()
                                .collect();
                            if !receiver.to_ascii_lowercase().contains("session") {
                                continue;
                            }
                            callers
                                .entry(name.clone())
                                .or_default()
                                .push(format!("{file}: {}", trimmed.trim_end()));
                        }
                    }
                    bodies.entry(name).or_default().push_str(code);
                }
                depth += code.matches('{').count() as i32;
                depth -= code.matches('}').count() as i32;
                if let Some((_, opened)) = &current {
                    if depth > *opened {
                        entered = true;
                    } else if entered {
                        current = None;
                    }
                }
            }
        }

        assert!(
            !callers.is_empty(),
            "no canvas read-query call sites found in the mac tree; the query names or \
             the scan are wrong, and this guard would pass vacuously"
        );

        let gated = |name: &str| -> bool {
            bodies.get(name).is_some_and(|body| {
                body.contains("canvasReadTarget")
                    || body.contains("canvasReadContext")
                    || body.contains("canvasReadRefusal")
            })
        };
        let excluded: BTreeMap<&str, &str> = EXCLUSIONS.iter().copied().collect();

        let mut ungated: Vec<String> = Vec::new();
        for (name, sites) in &callers {
            if gated(name) || excluded.contains_key(name.as_str()) {
                continue;
            }
            ungated.push(format!("{name} — {}", sites.join("; ")));
        }
        assert!(
            ungated.is_empty(),
            "these mac functions call a canvas read query without routing through the \
             state mapping (`canvasReadTarget`/`canvasReadContext`/`canvasReadRefusal`) \
             and are not on the named exclusion list: {ungated:#?}"
        );

        // Anti-rot: an exclusion that no longer calls a read query is a
        // stale excuse, and a stale excuse is how the next ungated verb
        // hides.
        let stale: Vec<&str> = EXCLUSIONS
            .iter()
            .map(|(name, _)| *name)
            .filter(|name| !callers.contains_key(*name))
            .collect();
        assert!(
            stale.is_empty(),
            "these exclusions no longer call any canvas read query — delete them: {stale:?}"
        );

        // The selection question and the document question are a
        // PRECEDENCE, not two independent checks. A verb that can say
        // "Nothing selected." must ask that FIRST, through the one gate
        // that consults the snapshot-visibility predicate; announcing it
        // on some other path is how a verb ends up reciting the state's
        // sentence at a user who is looking at rows.
        const ANNOUNCER: &str = "canvasAnnounceSelectionUnresolvable";
        const PRECEDENCE_GATE: &str = "canvasAnsweredMissingSelection";

        // **A verb is selection-first iff it CALLS THE GATE.** That is
        // the behaviour: the gate announces, so calling it is what makes
        // "Nothing selected." reachable from a verb, whether or not the
        // verb also names the announcer itself. Deriving instead from
        // announcer mentions described only the verbs with their own
        // throw arms, and left a verb that adopted the gate alone —
        // most plausibly one already in `selectionFree` — changing no
        // set anyone compared (codex 0b round 7).
        //
        // The gate is excluded from its own set: its declaration line
        // names it, and it announces by construction, which is also how
        // the round-6 floor was satisfiable by the gate plus one fewer
        // verb.
        let gate_call = format!("{PRECEDENCE_GATE}(");
        let selection_first: BTreeSet<&str> = bodies
            .iter()
            .filter(|(name, body)| name.as_str() != PRECEDENCE_GATE && body.contains(&gate_call))
            .map(|(name, _)| name.as_str())
            .collect();

        // The converse direction, kept: naming the announcer WITHOUT
        // calling the gate is the original round-5 fault — a verb that
        // can say "Nothing selected." on some path that never consults
        // the snapshot-visibility predicate.
        let unordered: Vec<&str> = bodies
            .iter()
            .filter(|(name, body)| {
                name.as_str() != ANNOUNCER
                    && name.as_str() != PRECEDENCE_GATE
                    && body.contains(ANNOUNCER)
                    && !body.contains(&gate_call)
            })
            .map(|(name, _)| name.as_str())
            .collect();
        assert!(
            unordered.is_empty(),
            "these mac verbs can say \"Nothing selected.\" without asking the selection \
             question first via `{PRECEDENCE_GATE}`, so on a state whose snapshot is on \
             screen they would answer with the state's sentence instead: {unordered:?}"
        );

        // The mac two-column test needs to know which verbs are
        // selection-first, and it had that as a handwritten array —
        // a third copy of a fact this guard already derives, free to
        // drift in either direction: a verb could vanish from the
        // matrix, or gain the gate in source, with nothing failing
        // (codex 0b round 6). So the array is read and required to
        // AGREE, both ways. That equality also replaces the old `>= 4`
        // floor, which was a constant guessing at the same number.
        let test_path =
            manifest.join("../../apps/slate-mac/Tests/SlateMacTests/CanvasNavigatorTests.swift");
        let test_source = std::fs::read_to_string(&test_path)
            .unwrap_or_else(|err| panic!("{}: {err}", test_path.display()));

        /// The `canvasFoo` receivers named inside one `[(String, () ->
        /// Void)]` array literal — the verb each row drives.
        fn verbs_in_array(source: &str, binding: &str, path: &std::path::Path) -> BTreeSet<String> {
            let anchor = format!("let {binding}: [(String, () -> Void)] = [");
            let start = source.find(&anchor).unwrap_or_else(|| {
                panic!(
                    "{}: `{anchor}` not found — the two-column test's verb groups were \
                     renamed or reshaped, and this guard will not silently stop checking \
                     what it can no longer find",
                    path.display()
                )
            }) + anchor.len();
            let mut depth = 1usize;
            let mut end = None;
            for (offset, ch) in source[start..].char_indices() {
                match ch {
                    '[' => depth += 1,
                    ']' => {
                        depth -= 1;
                        if depth == 0 {
                            end = Some(start + offset);
                            break;
                        }
                    }
                    _ => {}
                }
            }
            let end = end.unwrap_or_else(|| {
                panic!(
                    "{}: `{binding}`'s array literal never closes",
                    path.display()
                )
            });
            let mut verbs = BTreeSet::new();
            for line in source[start..end].lines() {
                let code = line.split("//").next().unwrap_or("");
                for (offset, _) in code.match_indices(".canvas") {
                    verbs.insert(
                        code[offset + 1..]
                            .chars()
                            .take_while(|c| c.is_alphanumeric() || *c == '_')
                            .collect::<String>(),
                    );
                }
            }
            verbs
        }

        let test_bearing = verbs_in_array(&test_source, "selectionBearing", &test_path);
        let test_free = verbs_in_array(&test_source, "selectionFree", &test_path);
        assert!(
            !test_bearing.is_empty() && !test_free.is_empty(),
            "one of the two-column test's verb groups parsed empty ({test_bearing:?} / \
             {test_free:?}); the comparison below would pass vacuously"
        );

        let derived: BTreeSet<String> = selection_first
            .iter()
            .map(|name| (*name).to_owned())
            .collect();
        let untested: Vec<&String> = derived.difference(&test_bearing).collect();
        let unbacked: Vec<&String> = test_bearing.difference(&derived).collect();
        assert!(
            untested.is_empty() && unbacked.is_empty(),
            "`selectionBearing` in {} disagrees with the source-derived selection-first \
             set. A verb missing from the test is a matrix row nobody drives; a verb in \
             the test that is no longer selection-first is an expectation that will pass \
             for the wrong reason. Selection-first in source, absent from the test: \
             {untested:?}. In the test, not selection-first in source: {unbacked:?}",
            test_path.display()
        );

        let miscategorized: Vec<&String> = test_free.intersection(&derived).collect();
        assert!(
            miscategorized.is_empty(),
            "`selectionFree` claims these never ask the selection question, but they call \
             `{PRECEDENCE_GATE}` in source, so the test expects the state's sentence \
             where the verb says \"Nothing selected.\": {miscategorized:?}"
        );
        let unknown: Vec<&String> = test_free
            .iter()
            .chain(test_bearing.iter())
            .filter(|name| !bodies.contains_key(name.as_str()))
            .collect();
        assert!(
            unknown.is_empty(),
            "the two-column test drives verbs with no such function in the mac sources — \
             renamed, or the scan is broken: {unknown:?}"
        );
        let ungated: Vec<&String> = test_free
            .iter()
            .filter(|name| !gated(name.as_str()))
            .collect();
        assert!(
            ungated.is_empty(),
            "`selectionFree` drives these as members of the state mapping, but they do \
             not route through it, so the test's per-state expectations are not theirs \
             to hold: {ungated:?}"
        );

        // Coverage, stated separately from the equality above: no gate
        // caller may sit outside the two-column matrix entirely. Today
        // the equality implies it — `selectionBearing` IS the gate
        // callers — and it is asserted anyway, because the equality is
        // the sort of thing a later round relaxes to a subset relation
        // when some verb wants an exception, and this is the property
        // that must survive that: a verb able to say "Nothing selected."
        // is driven in both selection columns by name.
        let undriven: Vec<&String> = derived
            .iter()
            .filter(|name| !test_bearing.contains(*name) && !test_free.contains(*name))
            .collect();
        assert!(
            undriven.is_empty(),
            "these mac verbs call `{PRECEDENCE_GATE}`, so they can say \"Nothing \
             selected.\", but the two-column test drives them in neither group — nothing \
             checks which question they answer per state: {undriven:?}"
        );
    }

    /// The snapshot-visibility predicate says what the container's
    /// switch actually does.
    ///
    /// `LoadState.rendersRetainedSnapshot` decides whether a verb's
    /// selection question outranks the state's, and its truth is a
    /// claim about the VIEW: does `CanvasContainerView` render retained
    /// rows for this state? Written out by hand it was wrong —
    /// `.retargetFailed` renders its snapshot read-only and the
    /// predicate said otherwise (codex 0b round 5). So it is pinned
    /// against the switch here instead of trusted.
    ///
    /// The reachability is transitive within the one file: an arm calls
    /// a helper, the helper may call another, and reaching `canvasBody`
    /// is what "renders rows" means. Same doctrine as the other scans —
    /// it can be defeated by indirection this file does not contain,
    /// and it cannot go quietly green, because it asserts it found
    /// every case arm and that both sides are non-empty.
    #[test]
    fn the_snapshot_visibility_predicate_matches_the_container_switch() {
        use std::collections::{BTreeMap, BTreeSet};

        let manifest = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let mac = manifest.join("../../apps/slate-mac/Sources/SlateMac/Canvas");
        let view = std::fs::read_to_string(mac.join("CanvasContainerView.swift"))
            .expect("container source");
        let document =
            std::fs::read_to_string(mac.join("CanvasDocument.swift")).expect("document source");

        // --- the view: state -> the identifiers its arm reaches -------
        let body = view
            .split_once("switch document.state {")
            .expect("the container's state switch")
            .1;
        let body = body.split_once("\n        }").expect("switch end").0;

        let mut arms: BTreeMap<String, Vec<String>> = BTreeMap::new();
        let mut current: Option<String> = None;
        for line in body.lines() {
            let trimmed = line.trim();
            if let Some(rest) = trimmed.strip_prefix("case .") {
                let name: String = rest
                    .chars()
                    .take_while(|c| c.is_alphanumeric() || *c == '_')
                    .collect();
                current = Some(name.clone());
                arms.entry(name).or_default();
                continue;
            }
            if let Some(name) = &current {
                let mut identifier = String::new();
                for character in trimmed.chars() {
                    if character.is_alphanumeric() || character == '_' {
                        identifier.push(character);
                    } else {
                        if !identifier.is_empty() {
                            arms.get_mut(name).expect("arm").push(identifier.clone());
                            identifier.clear();
                        }
                    }
                }
                if !identifier.is_empty() {
                    arms.get_mut(name).expect("arm").push(identifier);
                }
            }
        }
        assert_eq!(
            arms.len(),
            5,
            "expected one arm per LoadState case in the container switch, found {:?}",
            arms.keys().collect::<Vec<_>>()
        );

        // --- transitive reachability to `canvasBody` ------------------
        // Every `func`/`var` in the view file, with the identifiers its
        // own body mentions.
        let mut definitions: BTreeMap<String, Vec<String>> = BTreeMap::new();
        let mut defining: Option<(String, i32)> = None;
        let mut entered = false;
        let mut depth: i32 = 0;
        for line in view.lines() {
            let code = line.trim().split("//").next().unwrap_or("");
            if defining.is_none() {
                for keyword in ["func ", "var "] {
                    if let Some(rest) = code.split_once(keyword)
                        && let Some(name) = rest
                            .1
                            .split(|c: char| !(c.is_alphanumeric() || c == '_'))
                            .find(|s| !s.is_empty())
                    {
                        defining = Some((name.to_string(), depth));
                        entered = false;
                        break;
                    }
                }
            } else if let Some((name, _)) = &defining {
                let name = name.clone();
                let mut identifier = String::new();
                for character in code.chars() {
                    if character.is_alphanumeric() || character == '_' {
                        identifier.push(character);
                    } else {
                        if !identifier.is_empty() {
                            definitions
                                .entry(name.clone())
                                .or_default()
                                .push(std::mem::take(&mut identifier));
                        }
                    }
                }
                if !identifier.is_empty() {
                    definitions.entry(name).or_default().push(identifier);
                }
            }
            depth += code.matches('{').count() as i32;
            depth -= code.matches('}').count() as i32;
            if let Some((_, opened)) = &defining {
                if depth > *opened {
                    entered = true;
                } else if entered {
                    defining = None;
                }
            }
        }
        assert!(
            definitions.contains_key("canvasBody"),
            "the container no longer defines `canvasBody`; this guard is measuring nothing"
        );

        fn reaches(
            start: &[String],
            target: &str,
            definitions: &BTreeMap<String, Vec<String>>,
            seen: &mut BTreeSet<String>,
        ) -> bool {
            for name in start {
                if name == target {
                    return true;
                }
                if !seen.insert(name.clone()) {
                    continue;
                }
                if let Some(body) = definitions.get(name)
                    && reaches(body, target, definitions, seen)
                {
                    return true;
                }
            }
            false
        }

        let mut rendered: BTreeSet<String> = BTreeSet::new();
        for (state, mentions) in &arms {
            let mut seen = BTreeSet::new();
            if reaches(mentions, "canvasBody", &definitions, &mut seen) {
                rendered.insert(state.clone());
            }
        }

        // --- the predicate's own true set ----------------------------
        let predicate = document
            .split_once("var rendersRetainedSnapshot: Bool {")
            .expect("the predicate")
            .1;
        let predicate = predicate
            .split_once("return true")
            .expect("the predicate's true arm")
            .0;
        let declared: BTreeSet<String> = predicate
            .split(".case")
            .flat_map(|chunk| chunk.split("case "))
            .flat_map(|chunk| chunk.split(','))
            .filter_map(|chunk| {
                let chunk = chunk.trim();
                chunk.strip_prefix('.').map(|name| {
                    name.chars()
                        .take_while(|c| c.is_alphanumeric() || *c == '_')
                        .collect::<String>()
                })
            })
            .filter(|name| !name.is_empty())
            .collect();

        assert!(
            !rendered.is_empty() && !declared.is_empty(),
            "one side of the comparison is empty, so this guard would pass vacuously: \
             view {rendered:?}, predicate {declared:?}"
        );
        assert_eq!(
            declared, rendered,
            "`LoadState.rendersRetainedSnapshot` disagrees with what \
             `CanvasContainerView` renders. The view is the authority: a state whose arm \
             reaches `canvasBody` shows retained rows and its selection question outranks \
             the state's sentence."
        );
    }
}
