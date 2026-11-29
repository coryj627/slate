// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Canonical accessibility-event vocabulary (W0.5-3, #719).
//!
//! Every screen-reader announcement Slate makes is a typed event here:
//! kind, parameters, priority, and the **message template** all live
//! core-side, so the mac (`postAccessibilityAnnouncement`) and Windows
//! (`RaiseNotificationEvent`, §W-D) hosts speak the same rendered text
//! from the same event. Hosts own *when* an event fires (trigger
//! conditions stay at the interaction sites — WGA-7); this module owns
//! *what it says* and *how urgently*.
//!
//! ## Scope and the `HostComposed` residue
//!
//! The W0.5-3 inventory (148 call expressions across 30 files at
//! execution time) migrates in treatment classes. Literal, templated,
//! and simple-builder announcements are typed variants below — their
//! Swift string originals are deleted. A minority of sites relay text
//! composed by dedicated engines (Bases result summaries, filename
//! advisories) or by
//! availability logic whose copy serves double duty in dialogs/hints;
//! those post [`A11yEvent::HostComposed`] carrying their text verbatim,
//! each call site marked `// W0.5-3 residue:` with the owning engine.
//! A source census (mac: `A11yResidueCensusTests`) pins the marker/site
//! count so residue shrinks deliberately (engine-level vocabularies are
//! follow-on batches) and keeps direct string-primitive calls at zero,
//! so no NEW announcement can bypass the vocabulary.
//!
//! The CANVAS announcer was such an engine and is no longer: W6-1 PR 0a
//! gave it the typed family below and Task 0a-2 moved the mac host onto
//! it, so `CanvasAnnouncer` posts rendered events and its residue site
//! is gone (the mac census drops 30 → 29). The GRAPH announcer followed
//! in W6-2 PR 0a (#746): its family is below, `GraphAnnouncer` relays
//! rendered events, and its residue site is gone too (29 → 28). W7-2
//! (#748) gives the scan-progress family its three VaultScan events,
//! removing that adapter too (28 → 27); its timing remains host-side.
//! Remaining host-composed sites are enumerated with their producing
//! engines in docs/plans/38_notification_dispatcher_contracts.md, rather
//! than inferred from these migration counts. One shared residue
//! site survives those migrations: the
//! structural-mutation builder the mac reaches through
//! `postMutationAnnouncement`, which serves every authoring surface —
//! the canvas and graph call sites left it, the marker stays.
//!
//! ## Copy rules
//!
//! Templates are the shipped mac strings, moved verbatim — this issue
//! deliberately does not redesign wording or verbosity policy. Plain
//! en-US in V1 (#264 owns localisation). Chord placeholders render
//! per-platform (program decision 12): the few templates that carry a
//! chord take the host's DISPLAY chord string as a parameter
//! (`undo_chord`, `new_card_chord`, `palette_chord` — mac `"⌘Z"`,
//! Windows `"Ctrl+Z"`), because the chord table is host-owned. The
//! §W-D census normalizes those parameters; they are the one recorded
//! platform difference in the corpus. Key NAMES that are spelled
//! identically on both platforms (`Return`, `Escape`) stay literal in
//! the template — they are not chords.

use crate::canvas::CanvasColor;
use crate::canvas::model::EdgeDirection;
use crate::canvas::placement::RelativeDesc;
use crate::{EmbedUnresolvedReason, VaultError};

/// How urgently a host should speak an event. `High` interrupts
/// current speech (assertive); `Medium` queues politely — mirroring the
/// two `NSAccessibilityPriorityLevel`s the mac app uses and the
/// equivalent Windows notification processing levels.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum A11yPriority {
    Medium,
    High,
}

/// One announcement, as data. Rendering ([`A11yEvent::render`]) and
/// priority ([`A11yEvent::priority`]) are canonical; hosts post the
/// rendered pair through their platform notifier verbatim.
/// The structure kind a reading-view navigation command searched for
/// (W3-1, gap_analysis G21). Core owns the SPOKEN NAME of each kind so
/// the host never composes announcement fragments (WGA-7 boundary).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ReadingNavTarget {
    Heading,
    /// A specific level, 1-6 (the `1`..`6` chords).
    HeadingLevel {
        level: u8,
    },
    Link,
    List,
    Table,
    Embed,
    CodeBlock,
    /// W3-2: math blocks (the `M` chord).
    Math,
    /// W3-3: diagram blocks (the `D` chord).
    Diagram,
    /// Plan 47 CB-26 (#1775): callouts (the `O` chord). The landing text is
    /// core's own landing words ([`crate::callout::callout_words`]), taken
    /// whole.
    Callout,
}

impl ReadingNavTarget {
    fn spoken(&self) -> String {
        use ReadingNavTarget::*;
        match self {
            Heading => "heading".to_owned(),
            HeadingLevel { level } => format!("level {level} heading"),
            Link => "link".to_owned(),
            List => "list".to_owned(),
            Table => "table".to_owned(),
            Embed => "embed".to_owned(),
            CodeBlock => "code block".to_owned(),
            Math => "math".to_owned(),
            Diagram => "diagram".to_owned(),
            Callout => "callout".to_owned(),
        }
    }
}

// ---------------------------------------------------------------------------
// Canvas announcement vocabulary (W6-1 PR 0a, #745 — t0 §1 grammar,
// #518). The whole grammar used to live in Swift: a 248-line
// `CanvasAnnouncer` whose twelve cases were eight free-text
// passthroughs, plus ~140 prose call sites composing the sentences at
// the interaction site. It moves here verbatim so both hosts speak one
// canvas. The enums below are the CLOSED parameter sets the templates
// switch on; open-ended payload (titles, labels, group paths, file
// paths, URL hosts, OS error detail, host chord strings, counts and
// dimensions) stays `String`/number, and no variant carries a whole
// sentence.
//
// ## Coalescing class keys (host-side timing, ONE list)
//
// Timing stays with the hosts — a pure render has no clock — but the
// class keys are pinned here so mac and Windows collapse identical
// bursts (t0 §1.5; mac `CanvasAnnouncer.EventClass`, 200 ms
// latest-wins, each class independent):
//
// - **`navigation`** — [`CanvasA11yEvent::CanvasMovedTo`],
//   [`CanvasA11yEvent::CanvasGroupEntered`], [`CanvasA11yEvent::CanvasGroupLeft`],
//   [`CanvasA11yEvent::CanvasConnectionTraversed`],
//   [`CanvasA11yEvent::CanvasMoveRelative`],
//   [`CanvasA11yEvent::CanvasResizeGeometry`].
// - **`filter`** — [`CanvasA11yEvent::CanvasFilterCount`],
//   [`CanvasA11yEvent::CanvasFilterCleared`].
//
// The graph family (W6-2 0a, #746) shares the list, family-qualified
// (mac `GraphAnnouncer.EventClass`; contracts doc 0a-9):
//
// - **`navigation`** — [`GraphA11yEvent::GraphRow`].
// - **`filter`** — [`GraphA11yEvent::GraphFilterCount`].
// - **`forceValue`** — [`GraphA11yEvent::GraphForceValue`].
// - **`settle`** — [`GraphA11yEvent::GraphLayoutSettled`].
// - Everything else posts immediately, uncoalesced.
// - A canvas event whose [`CanvasA11yEvent::priority`] is
//   [`A11yPriority::High`] FLUSHES both pending classes and DROPS
//   them (never posts them): the error supersedes, and navigation
//   context is re-derivable by moving again. A `High` graph event
//   ([`GraphA11yEvent::GraphBlocked`], announced or relayed) does the
//   same to the graph's four.

/// Canvas announcement verbosity (t0 §1.2). Deliberately a PARAMETER
/// on the two families that vary — the moved-to family and the
/// destructive family — rather than module state: core stays pure and
/// each host owns its own persisted, live-switchable preference.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasVerbosity {
    Terse,
    Standard,
    Verbose,
}

/// An overlap transition crossed by a transient move/resize step (t4
/// G20: silent stacking is invisible to a non-visual author).
/// Deliberately NOT its own event: mac appends it as a clause to the
/// geometry line so the coalescer emits one utterance, and two
/// utterances would be a behaviour change (contracts doc 0a-D2).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasOverlapTransition {
    Onset,
    Cleared,
}

/// A canvas mode (t0 §2). Core owns each mode's spoken NAME and its
/// exit instructions; the host supplies only the object acted on.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasMode {
    Move,
    Resize,
    Connect,
}

impl CanvasMode {
    /// The mode's spoken name — also the lead of the M3 inspectable
    /// container value and of the Where-am-I mode clause.
    fn name(&self) -> &'static str {
        match self {
            CanvasMode::Move => "Move mode",
            CanvasMode::Resize => "Resize mode",
            CanvasMode::Connect => "Connect mode",
        }
    }

    /// The bare verb, for the lifecycle sentences that do not say
    /// "mode" (`Move cancelled.`, `Resize ended — …`).
    fn verb(&self) -> &'static str {
        match self {
            CanvasMode::Move => "Move",
            CanvasMode::Resize => "Resize",
            CanvasMode::Connect => "Connect",
        }
    }

    /// The M1 exit instructions. `Return`/`Escape` are KEY NAMES, not
    /// chords — spelled identically on both platforms — so they stay
    /// literal here (unlike the undo hint, which takes the host's
    /// display chord as a parameter).
    fn exits(&self) -> &'static str {
        match self {
            CanvasMode::Move => {
                "Arrows to move, Shift for big steps, Return to place, Escape to cancel."
            }
            CanvasMode::Resize => {
                "Left and Right arrows change width, Up and Down change height, \
                 Return to apply, Escape to cancel."
            }
            CanvasMode::Connect => {
                "Navigate to the target with the usual movements, Return to connect, \
                 Escape to cancel."
            }
        }
    }
}

/// What a mode acts on (t0 §2 M1). Move mode takes the marked set as a
/// rigid unit, so the object is either one titled card or a count.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CanvasModeObject {
    Card { title: String },
    Cards { count: u32 },
}

/// The two modes that hold transient geometry. Connect is absent by
/// design: it has no rects, so `Placed …`/`Resized …` is only ever
/// spoken for these two.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasTransientVerb {
    Move,
    Resize,
}

/// What a cancelled mode put back (t0 §2 M2: Esc restores prior state
/// and says so). `None` is the degenerate path where the document went
/// away before the restore could run.
#[derive(Debug, Clone, PartialEq, Eq)]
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

/// The two single-card structural placements that share one template
/// (`⟨Verb⟩ "title" ⟨relative⟩.`).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasPlaceVerb {
    Moved,
    Duplicated,
}

/// Where a card's target was handed off to (t5 #525).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasOpenTarget {
    DefaultApp,
    Browser,
}

/// A resize preset (t4 #521). Core owns the spoken label; the host
/// owns the geometry (Fit to Content is a recorded placeholder
/// formula shared by both hosts — owner decision D-5).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasResizePreset {
    DefaultSize,
    FitToContent,
}

/// The three canvas projections (t2 #369).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasSurfaceKind {
    Outline,
    Table,
    Visual,
}

/// What produced a zoom announcement (#520): a bare zoom step carries
/// no context, while Fit Canvas and Zoom to Selection each prefix
/// their own sentence.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasZoomContext {
    FitCanvas,
    ZoomedToSelection,
}

/// What a destructive confirmation removed (t0 §1.3). Four arms
/// because four different tails ship, not because the verb varies —
/// deleting a group is spoken as *ungrouping* because the cards
/// survive.
#[derive(Debug, Clone, PartialEq, Eq)]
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
    /// The connection's own reference, spoken as the picker row reads
    /// it lower-cased into the sentence (`to "Ideas", labelled
    /// "supports"`). Structural rather than a pre-lowered string:
    /// mac lower-cased the whole row, which mangled the author's card
    /// title and label (contracts doc 0a-D5).
    Connection {
        direction: EdgeDirection,
        other_title: String,
        label: Option<String>,
    },
}

/// The canvas verbs that wrap a backend failure in the shipped
/// `⟨Verb⟩ failed: ⟨detail⟩` sentence. A closed set, not prose: the
/// only open-ended part is the OS/FFI `detail`.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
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

impl CanvasFailedAction {
    fn verb(&self) -> &'static str {
        match self {
            CanvasFailedAction::NewCard => "New card",
            CanvasFailedAction::NewGroup => "New group",
            CanvasFailedAction::NewCanvas => "New canvas",
            CanvasFailedAction::MoveIntoGroup => "Move",
            CanvasFailedAction::Placement => "Placement",
            CanvasFailedAction::Align => "Align",
            CanvasFailedAction::Create => "Create",
            CanvasFailedAction::RemoveFromGroup => "Remove",
            CanvasFailedAction::Duplicate => "Duplicate",
            CanvasFailedAction::CreateConnectedCard => "Create connected card",
            CanvasFailedAction::CanvasAction => "Canvas action",
            CanvasFailedAction::WhereAmI => "Where am I",
        }
    }
}

/// Why a canvas refuses mutations (the admission ladder). Closed
/// rather than prose because the SAME sentence serves the
/// announcement, every disabled command's reason, and the sheet's
/// read-only copy — three surfaces that drifted while it was a
/// host-side constant.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasMutationRefusal {
    Opening,
    Reopening,
    RetargetFailed,
    Unavailable,
    ReadOnly,
    CardEditorUnavailable,
    /// A commit landed but its refresh could not present it (the
    /// COMMITTED-BUT-UNPRESENTED admission arm, W6-1 §E TE-11c /
    /// IE-10): writes stay refused until a REFRESH shows the change.
    /// The sentence says Refresh, not Reload — the recovery re-runs
    /// the refresh, never the committed action.
    RefreshPending,
}

/// Undo or redo — for the Edit-menu title, which is LABEL class, not
/// speech (§2 row G: the title is rendered here so both hosts compose
/// it identically from core's action name).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasHistoryVerb {
    Undo,
    Redo,
}

impl CanvasHistoryVerb {
    /// The menu-title base.
    fn base(&self) -> &'static str {
        match self {
            CanvasHistoryVerb::Undo => "Undo",
            CanvasHistoryVerb::Redo => "Redo",
        }
    }

    /// The spoken past tense (t0 §1.3: undo/redo announce the op name).
    fn past(&self) -> &'static str {
        match self {
            CanvasHistoryVerb::Undo => "Undid",
            CanvasHistoryVerb::Redo => "Redid",
        }
    }
}

/// The polite "why that did nothing" sentences — preconditions,
/// navigation dead ends, and the empty-history notes. One closed set
/// because mac retyped the same fourteen sentences across ten files
/// (`Nothing selected.` alone appears sixteen times) and they are all
/// the same speech act at the same priority.
#[derive(Debug, Clone, PartialEq, Eq)]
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
    /// Where-am-I on a document that never opened cleanly.
    NotReadable,
    /// Where-am-I with no rows — deliberately NOT the onboarding copy,
    /// which advertises the create chord.
    Empty,
    EndOfCanvas,
    StartOfCanvas,
    AtCanvasLevel,
    NoCardsMatchFilter,
    NothingToUndo,
    NothingToRedo,
    GroupIsEmpty {
        label: String,
    },
    NoOutgoingPath {
        title: String,
    },
    NotInAGroup {
        title: String,
    },
    /// Follow-connection found nothing. `ordinal` is `None` when the
    /// card has no connection in that direction at all, and `Some(n)`
    /// when it has some but not an nth.
    NoConnection {
        forward: bool,
        ordinal: Option<u32>,
    },
    /// A structural READ verb — enter group, exit group, trace path,
    /// fit canvas — asked while the canvas is between a physical move
    /// landing and its background reopen. Those verbs answer from
    /// queries that need the native handle, and in that window the
    /// handle is deliberately detached so nothing can save through the
    /// moved-away path, so there is no answer to give.
    ///
    /// **New copy, not a migrated string** (W6-1 0b-2 fix round 2).
    /// The alternative was silence, and t0's never-silent principle
    /// says a keypress that does nothing must say so: the window is
    /// transient but user-reachable, and the canvas commands carry no
    /// enablement predicate (rule R1). Distinct from
    /// [`CanvasMutationRefusal::Reopening`], which is the same window's
    /// WRITE refusal and keeps its "before making changes" tail — this
    /// one is reached by a user who changed nothing and is told when to
    /// try again instead.
    Reopening,
    /// The same read verbs, on a canvas that is still LOADING — a first
    /// open, or a prepared replacement installed over an already-open
    /// tab (`beginPreparedReplacement`). The host's `LoadState` is
    /// `loading`, `ready`, `degraded`, `failed`, `retargetFailed`, and
    /// this covers the first; the window `Reopening` names is a REopen,
    /// so its copy would be false the first time a canvas is opened.
    ///
    /// Same shape as its sibling for the same reason (W6-1 0b-2, codex
    /// round 1): distinct from `CanvasMutationRefusal::Opening`, which
    /// covers this state for WRITES and keeps its "before making
    /// changes" tail.
    Loading,
}

/// The assertive refusals and failures that are not the
/// `⟨Verb⟩ failed: ⟨detail⟩` family (t0 §1.5: errors are assertive).
/// One closed set so a new canvas error cannot inherit the polite
/// default by omission.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CanvasBlockedReason {
    /// An out-of-band mutation (apply, undo, redo, convert) refused
    /// while a move or resize holds transient geometry.
    ModeBusy,
    UndoBlocked,
    RedoBlocked,
    /// W6-1 §E TE-2 (IE-13): the QUARANTINE — entries exist but the
    /// top applies to an earlier revision than the attached document,
    /// so it is disabled rather than offered. Truthful copy: nothing
    /// re-enables it except that exact revision returning; "try
    /// again" would be a lie here, unlike the Blocked pair above.
    UndoQuarantined,
    RedoQuarantined,
    LinkOpenFailed,
    AlignWouldOverlap,
    NotAUrl,
    CardTextUnreadable,
    NotePathMustEndInMd,
    NoFreeSpaceInGroup {
        label: String,
    },
    /// Convert-to-note collision. `on_disk` distinguishes the cheap
    /// snapshot bail from the backend's create-if-absent refusal — two
    /// different sentences, because only the second proves it.
    NotePathExists {
        path: String,
        on_disk: bool,
    },
    NoteReadFailed {
        message: String,
    },
    NoteCreateFailed {
        path: String,
        message: String,
    },
    /// The partial-failure arm: the note landed, the card did not
    /// follow. Naming the created file is the whole point.
    NoteRetargetFailed {
        path: String,
        message: String,
    },
    HeadingNotFound {
        heading: String,
        filename: String,
    },
    ReopenFailed {
        message: String,
    },
    /// W6-1 PR E13 (#1174, E13-1): the shell-execution gate's typed
    /// reason — a file card whose target is neither a note nor media is
    /// not opened from the canvas (CD-38). `target` is the vault-relative
    /// path as the card carries it (E13D-4), the same string
    /// `CanvasFileNotFound` speaks for the same kind of card.
    FileTypeNotOpenable {
        target: String,
    },
}

/// The filter clause Where-am-I discloses (t0 §1.4). One spelling —
/// t0's `⟨matched⟩ of ⟨total⟩ shown` — replaces the two mac shipped
/// (contracts doc 0a-D3).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CanvasFilterState {
    Inactive,
    Active { matched: u32, total: u32 },
}

/// A shell sidebar the keyboard resize commands step (W7-7 PR 4b,
/// #1247: the splitters are out of the Tab order, so Widen/Narrow Files
/// Sidebar and Widen/Narrow Right Pane are the keyboard's resize route).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ShellSidebar {
    Files,
    RightPane,
}

/// A sidebar width limit a resize step was refused at.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SidebarWidthLimit {
    Narrowest,
    Widest,
}

/// Why a rescan of the open vault ran (W7-7 PR 7, #1252; R-9; plan 43
/// PR 20a, #1267). Hosts own the trigger and the gate — an explicit
/// Refresh always speaks its outcome, a foreground or watcher rescan only
/// when something changed or the scan was incomplete, and a watcher
/// rescan at most once a minute (`WATCHER_SENTENCE_SPACING_MS`) — and core
/// owns the sentence, which is the same for every reason (the owner's
/// decision Q4 of 2026-10-17: no watcher-specific copy). Joined as
/// Explicit > Foreground > Watcher when a request meets a pending one.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RescanReason {
    /// Files Sidebar → Refresh (the button, the menu item, the command).
    Explicit,
    /// The main window came back to the foreground after being away.
    Foreground,
    /// The vault watcher saw files change outside Slate
    /// (`VaultEventListener::on_external_change`).
    Watcher,
}

/// The work a button started that is still running when the button is
/// pressed again (plan 47 CB-17b, #1866, CD11). The host keeps such a
/// button available while its work runs, so the keys stay on it, and a
/// press made meanwhile speaks `A11yEvent::WorkStillRunning` and does
/// nothing else.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RunningWork {
    /// The bulk rename sheet's Preview: the dry run is still counting.
    BulkRenamePreview,
    /// The bulk rename sheet's Apply: the rename is still writing.
    BulkRenameApply,
    /// The Files sidebar's Expand Loaded Folders.
    ExpandLoadedFolders,
}

/// The phase of a running import (plan 47 CB-16, #1830, CD10): what the
/// import's status text says while it runs. The members are the Mac
/// import strip's four titles; choosing `Finishing` over `Importing`
/// stays the Mac's rule. Windows uses `Importing` and `Cancelling`.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ImportPhase {
    /// Items are being copied in.
    Importing,
    /// The last provider is done and the import is settling.
    Finishing,
    /// Items inside the vault are being moved.
    Moving,
    /// A cancel was asked for and the import is stopping.
    Cancelling,
}

/// The status text a running import shows for its phase (plan 47 CB-16,
/// #1830, CD10). `A11yEvent::ImportCancelling` speaks the `Cancelling`
/// line, so the status text and the sentence are one string.
pub fn import_status_line(phase: ImportPhase) -> String {
    match phase {
        ImportPhase::Importing => "Importing…",
        ImportPhase::Finishing => "Finishing import…",
        ImportPhase::Moving => "Moving items…",
        ImportPhase::Cancelling => "Cancelling import…",
    }
    .to_owned()
}

/// Where an import went, as its summary names it: "the vault root" for
/// the root, else the destination's last segment, trailing slashes
/// ignored (Windows' `Path.GetFileName(destination.TrimEnd('/'))`, the
/// Mac's `lastPathComponent`).
fn import_location(destination: &str) -> &str {
    let trimmed = destination.trim_end_matches('/');
    if trimmed.is_empty() {
        return "the vault root";
    }
    trimmed.rsplit_once('/').map_or(trimmed, |(_, last)| last)
}

/// `A11yEvent::ImportFinished`'s sentence. The clause order, the first
/// clause's capital and the cancel's precedence over the items not
/// imported are both hosts' rules; every count is grouped.
#[allow(clippy::too_many_arguments)]
fn import_summary(
    copied_files: u32,
    copied_folders: u32,
    moved_items: u32,
    reconciled_items: u32,
    destination: &str,
    cancelled: bool,
    not_imported: u32,
    warnings: u32,
    stopped_at_entry_limit: Option<u32>,
) -> String {
    let mut copied: Vec<String> = Vec::new();
    if copied_files > 0 {
        copied.push(counted(copied_files, "file", "files"));
    }
    if copied_folders > 0 {
        copied.push(counted(copied_folders, "folder", "folders"));
    }
    let mut clauses: Vec<String> = Vec::new();
    if !copied.is_empty() {
        clauses.push(format!("Copied {}", copied.join(" and ")));
    }
    if moved_items > 0 {
        let verb = if clauses.is_empty() { "Moved" } else { "moved" };
        clauses.push(format!("{verb} {}", counted(moved_items, "item", "items")));
    }
    if reconciled_items > 0 {
        let verb = if clauses.is_empty() { "Found" } else { "found" };
        clauses.push(format!(
            "{verb} {} during reconciliation",
            counted(reconciled_items, "destination item", "destination items")
        ));
    }
    let mut message = if clauses.is_empty() {
        "No items were imported".to_owned()
    } else {
        clauses.join(" and ")
    };
    message.push_str(" to ");
    message.push_str(import_location(destination));
    message.push('.');
    if cancelled {
        message.push_str(" Import cancelled; completed copies remain.");
    } else if not_imported > 0 {
        message.push(' ');
        message.push_str(&counted(not_imported, "item was", "items were"));
        message.push_str(" not imported.");
    }
    if warnings > 0 {
        message.push(' ');
        message.push_str(&counted(
            warnings,
            "import warning needs",
            "import warnings need",
        ));
        message.push_str(" attention.");
    }
    if let Some(limit) = stopped_at_entry_limit {
        message.push_str(" Import stopped at the ");
        message.push_str(&crate::sidebar_filter::group_thousands(u64::from(limit)));
        message.push_str("-item safety limit; remaining entries were not enumerated.");
    }
    message
}

/// The shell regions F6 cycling names that carry no other event.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ShellRegion {
    MenuBar,
    EmptyEditor,
    RightPaneRail,
    /// The status bar, with its current status text (may be empty).
    StatusBar {
        text: String,
    },
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum A11yEvent {
    // --- Regions, panes, tabs, workspace (U4) ---
    /// ⌘⌥← entered the file-tree region.
    FilesRegionFocused,
    /// A right-pane leaf was shown or the leaf region was entered —
    /// entering and switching read identically by design.
    LeafPanelShown {
        title: String,
    },
    /// F6 / Shift+F6 landed on a shell region that has no event of its
    /// own (W7-6, #1240). Files, tab bar, editor and right-pane leaf
    /// landings reuse `FilesRegionFocused`, `TabFocused`,
    /// `EditorPaneFocused` and `LeafPanelShown`.
    ShellRegionFocused {
        region: ShellRegion,
    },
    /// Focus moved to an editor pane (⌘⌥ arrows / pane cycling).
    EditorPaneFocused {
        ordinal: u32,
        total: u32,
        title: String,
        /// Optional lead-in (e.g. `"Left pane. "`); empty for none.
        prefix: String,
    },
    /// The active tab changed (⌘⇧] / ⌘⇧[ / ⌘1…9).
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
    /// A sidebar resize command stepped the width, or — `limit` set — was
    /// refused because the sidebar is already at that limit (W7-7 PR 4b).
    /// `width` is the sidebar's width in device-independent pixels.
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

    // --- Reopen (⌘⇧T) ---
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

    // --- Vault lifecycle, gates, welcome ---
    VaultOpened {
        vault_title: String,
        /// Suffix notice about sidebar state; empty for none. Composed
        /// by the host today (advisory copy) — refined in the sweep.
        sidebar_notice: String,
    },
    RemovedRecentVault {
        display_name: String,
    },
    /// The welcome screen appeared (no vault open). The recent-vault
    /// count appends its own sentence when nonzero.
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
    /// The open scan finished (OD-6, W7-7 PR 7 — contract 38 D-3 as
    /// amended): both counts, `files_changed` being core's hash-
    /// authoritative "new or changed" count and never the read count, so
    /// a touched-but-unchanged vault says "0 new or changed".
    VaultScanFinished {
        files_seen: u64,
        files_changed: u64,
    },
    /// A rescan of the open vault reconciled what changed outside Slate
    /// (R-9): its one completion sentence, from the counts this rescan's
    /// own scan made in the index (new or changed, removed).
    VaultRescanFinished {
        reason: RescanReason,
        changed: u64,
        removed: u64,
    },
    /// A rescan whose change-feed window could not be counted (plan 43 PR
    /// 21a, #1293; design 21 §4.7): a gap (a cursor reaped or trimmed, a
    /// rebuilt or restored cache) or more than 10,000 rows since the last
    /// run, so the host ran today's full re-sync. The counts are this
    /// rescan's own scan's; the sentence says other sessions' changes were
    /// not counted (owner decision Q1 of 2026-10-17).
    VaultRescanFinishedUncounted {
        reason: RescanReason,
        changed: u64,
        removed: u64,
    },
    /// A rescan that was partial — the walk, a per-file stat / read /
    /// index, a step of the host's re-sync from the index, or the scan
    /// call itself failed — with an honest error count. Never "No
    /// changes".
    VaultRescanIncomplete {
        errors: u64,
    },

    // --- Links, search, embeds, headings, navigation ---
    /// The search panel's result-count summary. This is the §W-D
    /// anchor for `search_db::summary_for`, which renders THROUGH it —
    /// the count is the data, the wording lives here once, and the
    /// spoken and displayed strings cannot drift apart.
    SearchResultsSummary {
        count: u32,
    },
    /// A search that failed, carrying the host's human-readable
    /// reason (the same shape as the other `{ reason }` failures).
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
    /// Internal navigation: `kind` is the verb the host chose
    /// ("Opened", "Showing", …) — the observed set is pinned by the
    /// census.
    InternalNavigated {
        kind: String,
        filename: String,
    },
    CitationNotLoaded,
    NoResolvedEmbedAtCursor,
    NoEmbedAtCursor,
    /// The editor's activate-at-cursor verb (`slate.editor.activateAtCaret`,
    /// #1431) found no link, tag, citation, embed or task under the
    /// cursor: the refusal, so the verb is never silent.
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
    /// Plain open echo (no line target). Renders the same words as an
    /// `InternalNavigated { kind: "Opened", .. }` but stays Medium: this is
    /// a routine action confirmation, not an interrupt-worthy navigation.
    OpenedFile {
        filename: String,
    },
    ShowingNote {
        display_name: String,
    },

    // --- Popover and sheet outcomes (W7-7, #1251) ---
    // A screen reader does not speak a pane's name when focus lands on a
    // control inside it, so an editor popover or a citation sheet that
    // opens on its Close button says its outcome as an announcement.
    // The Windows host posts these; mac's popovers and sheets speak their
    // accessibility labels on appear and construct none of them.
    /// An activated citation popover. `speech` is the preview's speech as
    /// it arrived (core's rendered citation speech, or the unstyled
    /// placeholder), never host-prefixed: the sentence names itself a
    /// citation exactly once, verbatim when the speech already begins
    /// with "Citation" and prefixed otherwise. The popover's UIA name is
    /// rendered from this same event, so the two cannot drift.
    CitationPopoverShown {
        speech: String,
    },
    /// An embed preview's result landed. `resolved` is WHAT it resolved
    /// to — the kind and its identifying fields, never a title — and core
    /// words the card title from it ([`resolved_embed_title`], #1278), so
    /// no host sentence rides inside the event. Announced when the result
    /// lands, not at open, where the only outcome is "Loading".
    EmbedPreviewShown {
        target: String,
        resolved: ResolvedEmbed,
    },
    /// An embed preview resolved to nothing. `reason` is the resolver's
    /// SEMANTIC reason, not its card's text: core renders the sentence
    /// for every case, so no host wording reaches speech. There is always
    /// one: a resolver that throws is `ReadError` carrying the error's
    /// detail as core renders it ([`vault_error_detail`]), which is how
    /// mac's preview already reports a thrown resolve.
    EmbedPreviewUnavailable {
        target: String,
        reason: EmbedUnresolvedReason,
    },
    /// The citation summary sheet opened on its counts.
    CitationSummaryShown {
        citations: u32,
        sources: u32,
    },
    /// The citation details sheet opened on a resolved citation or a
    /// bibliography entry: the expanded entry's title (empty for none).
    CitationDetailsShown {
        title: String,
    },
    /// The citation details sheet opened on a key no bibliography holds:
    /// there is nothing expanded, so it says so. The sheet's own spoken
    /// sentence (mac `CitationPopover`'s label, verbatim), moved into
    /// core so the sheet's name and its announcement are one rendering.
    CitationDetailsUnresolved {
        key: String,
    },

    // --- Tasks ---
    TaskToggleUnsaved {
        filename: String,
    },
    TaskToggleConflict {
        filename: String,
    },
    /// A task the editor's activate-at-cursor verb toggled (#1431): its
    /// new state, in the words Windows' editor toggle speaks
    /// (`WorkspaceTabViewModel.PublishTaskToggleThroughTab`). The editor
    /// has no checkbox whose state VoiceOver could read instead.
    TaskToggled {
        completed: bool,
    },
    /// That toggle's write failed for a reason other than a conflict
    /// (`TaskToggleConflict`): the error's own detail.
    TaskToggleFailed {
        detail: String,
    },
    /// A toggle whose bytes LANDED but whose index commit failed
    /// (`VaultError::SavedButUnindexed`; plan 47 CB-14, #1660, owner
    /// decision CD8): the toggle happened, so it says so, then the save
    /// twin's index caveat. `detail` is the error's own detail field; the
    /// sentence speaks its innermost message. Medium, as `TaskToggled` is:
    /// the write is a commit.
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

    // --- Saves ---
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
    /// A write conflict at the Windows save boundary (W7-7, #1249;
    /// contract 38 D-10 as amended): mac's `SaveConflict` sentence
    /// without its dialog clause, because Windows has no resolve dialog
    /// and the edits stay in the editor. Carrying the conflict as a
    /// `NoteSaveBlocked` detail read out the binding's error text — two
    /// content hashes and a modification time.
    NoteSaveConflict {
        filename: String,
    },
    /// A create-if-absent write that LANDED but was not indexed (#1123's
    /// `CreateExclusiveOutcome::PublishedUnindexed`; #1140, owner decision
    /// D9): the create twin of the save path's `SavedButUnindexed` detail.
    /// Spoken after the create's own sentence, never instead of it — the
    /// file is real and opens, only the index lags, and the one thing the
    /// user must not do is recreate it. `name` is the created file's leaf
    /// name; `reason` is the post-publish failure core reported, closed as a
    /// sentence once (plan 47 CB-14, #1395; a blank one drops the colon
    /// instead). Windows' `CreateOutcomes.PublishedUnindexedCaveat` moved
    /// here (#1140), so both hosts render it from core.
    CreatePublishedUnindexed {
        name: String,
        reason: String,
    },

    // --- History restore (O-3) ---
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

    // --- Print (#869) ---
    PrintNeedsNote,
    PrintDialogOpened {
        name: String,
    },

    // --- Sidebar batch actions + settings lifecycle ---
    /// Preflight start for a multi-item sidebar action. The count is
    /// pre-formatted by the host (locale digit grouping is a
    /// per-platform concern, like chord rendering — decision 12).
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

    // --- Files sidebar import (plan 47 CB-16, #1830, CD10) ---
    /// Plan 47 CB-16 (#1830, CD10): an import's outcome, spoken when the
    /// import settles. One sentence for both hosts' importers: Windows'
    /// picker import and the Mac's Finder drop, whose moved and reconciled
    /// items and warnings Windows never has, and whose entry limit the Mac
    /// reports per item. Below 1,000 it is each host's sentence as it was;
    /// every count is grouped (`1,032`).
    ImportFinished {
        copied_files: u32,
        copied_folders: u32,
        moved_items: u32,
        reconciled_items: u32,
        /// The vault-relative folder the import went into; "" for the
        /// vault root.
        destination: String,
        cancelled: bool,
        /// Items not imported; not said when `cancelled`, as both hosts
        /// do.
        not_imported: u32,
        warnings: u32,
        /// The entry limit the walk stopped at, when it did.
        stopped_at_entry_limit: Option<u32>,
    },
    /// Plan 47 CB-16 (#1830, CD10): a cancel was asked for while an import
    /// ran. Spoken at the press, before the import settles and
    /// `ImportFinished` says what it copied; the words are the `Cancelling`
    /// status line (`import_status_line`), the owner's approved wording.
    /// High, as `WorkStillRunning` is: a press is answered at once, not
    /// queued behind the focus line it moved.
    ImportCancelling,

    // --- Vault close ---
    VaultClosed,
    VaultClosedAllSaved,
    VaultClosedChangesDiscarded,

    // --- Properties ---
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
    /// The note changed again mid-edit; `detail` is the stored error
    /// when one exists, else the canonical fallback renders.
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
    /// One-line bulk-rename outcome (also the rename sheet's footer
    /// copy — the mac builder delegates here so the two can't drift).
    /// `applied == false` is the dry-run preview, where `renamed`
    /// carries the will-rename count and `failed` is unused.
    RenameSummary {
        applied: bool,
        renamed: u32,
        skipped: u32,
        failed: u32,
    },
    DuplicateFilesOnly,

    // --- Settings / preference toggles ---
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

    // --- Counts and selection echoes ---
    CitationsCount {
        count: u32,
    },
    OutlineCount {
        count: u32,
    },
    /// The Files filter's result count. W7-7 (#1250): a tag scope never
    /// shows in the filter field, so it rides along and the count names
    /// the tag that is filtering.
    FileListCount {
        count: u32,
        scope_tag: Option<String>,
    },
    /// Clear Sidebar Filter emptied the Files filter's text and tag scope
    /// (W7-7 #1250). Windows shows it in the sidebar status line, which
    /// otherwise kept the cleared filter's summary, and speaks it once.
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
    /// Quick-switcher result counts (#963, the #718 core-rendered
    /// follow-up): the opening recents count, the no-match case, and
    /// the per-keystroke match count. Strings moved verbatim from
    /// `QuickSwitcherModel.refreshAnnouncement`.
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
    /// Palette selection echo: the command label, plus its
    /// unavailability reason when the row is disabled (the reason
    /// copy is host availability logic, carried as data).
    PaletteCommandSelected {
        label: String,
        disabled_reason: Option<String>,
    },
    /// Palette filter feedback: how many commands the query matched.
    /// `count == 0` is the no-match phrasing.
    PaletteFilterCount {
        count: u32,
        query: String,
    },
    /// A palette command that ran and failed. `detail == None` is the
    /// defensive branch where the registry gave no message.
    PaletteCommandFailed {
        label: String,
        detail: Option<String>,
    },
    PaletteCommandNotFound {
        id: String,
    },
    /// An availability REJECTION, spoken verbatim: the reason is host
    /// availability copy carried as data (the `PaletteCommandSelected`
    /// precedent) and the row already exposes this exact sentence, so
    /// prefixing it would make VoiceOver say it twice differently.
    PaletteCommandUnavailable {
        reason: String,
    },
    /// Plan 47 CB-17b (#1866, CD11): a press on a button whose work is
    /// still running. The host keeps the button available so the keys stay
    /// on it; the press starts nothing and speaks this sentence, which
    /// names the work. At the tier of `PaletteCommandUnavailable`: both
    /// answer a keystroke that did nothing.
    WorkStillRunning {
        work: RunningWork,
    },
    /// DS-10: a command replaced the palette's rows with a list of choices.
    /// The caret stays in the search field, so nothing else says the list
    /// changed, and it opens on the current choice.
    PaletteChoicesOpened {
        prompt: String,
        current: String,
    },
    /// DS-10: the selection moved in a list of choices. `is_current` is the
    /// one the setting holds now, the check mark a reader can't see.
    PaletteChoiceSelected {
        label: String,
        is_current: bool,
    },
    /// DS-10: `PaletteFilterCount` for a list of choices, which aren't
    /// commands. `count == 0` is the no-match phrasing.
    PaletteChoiceFilterCount {
        count: u32,
        query: String,
    },
    /// DS-10: a theme chosen. NVDA doesn't reliably speak a closed combo box's
    /// change, so Settings posts this as well as the palette's list.
    ThemeChosen {
        label: String,
    },
    /// DS-11: an accent chosen, for the same reason. It names the choice, which is what
    /// shows: a Windows accent is drawn as Windows gives it.
    AccentChosen {
        label: String,
    },
    /// DS-10: the Settings sheet opened. NVDA doesn't read an in-window pane's
    /// name, so the sheet says it, as `AddPropertySheetShown` does.
    SettingsSheetShown,
    RecentSearchFocused {
        query: String,
    },
    /// Quick-switcher result count. `query == None` is the opening,
    /// recents-first list; a present query is the filtered state.
    QuickSwitcherCount {
        count: u32,
        query: Option<String>,
    },

    // --- Bases ---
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
    /// The Bases "where am I" readback, composed from PARTS so the
    /// joining and the optional clauses live here rather than in the
    /// host: "Base: X", plus ", view: Y" and ", quick filter: Z" when
    /// those are present.
    BaseWhereAmI {
        base: String,
        view: Option<String>,
        quick_filter: Option<String>,
    },
    /// The results popover. `audio_summary` is core-composed already
    /// (`bases::engine::audio_summary`) and carried as data; the
    /// readback is appended only while a quick filter is active.
    BaseResultsPopover {
        audio_summary: String,
        where_am_i: Option<String>,
    },
    /// Quick-filter result count, "{shown} of {total} result(s)".
    /// Both Bases document types built this string identically and
    /// separately; the counts are the data.
    BaseQuickFilterResult {
        shown: u64,
        total: u64,
    },
    /// Keyboard row reorder (Option+Arrow) in the Bases query builder
    /// and the dashboard editor. ONE host builder composed all three
    /// sentences for three call sites — sort rows, column rows and
    /// dashboard sections — so the row's label and its position are the
    /// data and the wording lives here.
    BaseRowReorderRefused {
        label: String,
    },
    /// The row is already at the end it was asked to move toward.
    BaseRowReorderAtBoundary {
        label: String,
        /// True at the top of the list ("first"), false at the bottom
        /// ("last"). The host does not get a say in the noun.
        at_first: bool,
    },
    /// A completed move. `position` is 1-BASED, exactly as spoken.
    BaseRowReorderMoved {
        label: String,
        moved_up: bool,
        position: u64,
        count: u64,
    },
    /// The query builder's preview readback — one variant per state the
    /// host branched on.
    BaseQueryPreviewIdle,
    BaseQueryPreviewLoading,
    /// `first_result` is present only when the top row carries a
    /// non-blank description; the host decides that (it is a data
    /// question), the joining lives here.
    ///
    /// The join no longer doubles the period. `bases::engine::
    /// audio_summary` always terminates with `.`, and the shipped mac
    /// code appended `". First result: …"` to it, so users heard
    /// "12 notes.. First result: Alpha" for as long as the readback has
    /// existed. #969 moved the string verbatim and pinned the defect in
    /// a golden; this is the deliberate follow-up that fixes it.
    ///
    /// The separator is chosen from the summary rather than assumed:
    /// terminal punctuation gets a single space, anything else gets
    /// ". ", so a caller that passes an unterminated summary still
    /// produces one well-formed sentence.
    BaseQueryPreviewReady {
        audio_summary: String,
        first_result: Option<String>,
    },
    /// Distinct from `BasesPreviewFailed` ("Base preview failed: …"):
    /// this is the BUILDER's shorter sentence, kept verbatim rather
    /// than folded into its neighbour.
    BaseQueryPreviewFailed {
        detail: String,
    },
    /// A transient column sort, and the same sort persisted into the
    /// view. The two sentences differ deliberately — the transient one
    /// carries NO terminal period, the saved one does. Preserved as
    /// shipped; #969 moves strings, it does not redesign copy.
    BaseSortedByColumn {
        column: String,
        ascending: bool,
    },
    BaseSortSavedToView {
        column: String,
        ascending: bool,
    },
    /// The saved-query action family. These all reached AT through the
    /// host's `postBaseActionAnnouncement(String)` funnel; #969 gives
    /// each its own case so the Windows twin renders the same sentence
    /// rather than re-typing it.
    ///
    /// Note the near-neighbours that are deliberately NOT reused:
    /// `BasesSavedQueryNameNeeded` is "…before saving.",
    /// `BasesSavedQueryRenameNameNeeded` is "…before renaming.".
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
    /// The dashboard action family — the second group behind the same
    /// `postBaseActionAnnouncement` funnel.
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
    /// The section moved under the editor's feet — a stale-index
    /// refusal, not a failure with a reason to relay.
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
    /// The last group behind the `postBaseActionAnnouncement` funnel:
    /// row actions, clipboard/export, and cell editing. With these the
    /// funnel is deleted and the Bases family is fully converted.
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
    /// Why a cell refuses editing. `file_metadata` picks the noun; the
    /// host used to choose between two literals.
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
    /// Deliberately has NO terminal period — preserved as shipped.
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
    /// Distinct from `DataviewConversionFailed` ("Dataview conversion
    /// failed: …"): this one is the SAVE step of the conversion.
    BasesDataviewConversionSaveFailed {
        detail: String,
    },
    /// The quick-filter scope prompt, dismissed. `verb` is the caller's
    /// action word ("Copy", "Export") and stays data — the prompt is
    /// reused by both.
    BasesQuickFilterChoiceCanceled {
        verb: String,
    },
    /// Cell-edit validation refusals. These reached AT through the same
    /// funnel via `BaseCellEditValidationError.message`.
    BasesCellMustBeFiniteNumber,
    BasesCellMustBeWholeNumber,
    BasesCellMustBeFiniteDecimal,
    BasesCellMustBeBoolean,
    BasesCellMustBeDate,
    /// A visible base whose row membership changed under a background
    /// refresh. `audio_summary` is core-composed already
    /// (`bases::engine::audio_summary`); only the "Updated: " prefix
    /// was host-side.
    BasesRefreshUpdated {
        audio_summary: String,
    },
    DataviewConversionFailed {
        detail: String,
    },

    // --- One-offs ---
    CitationInsertUnavailable,
    CitationWalkThrough,
    CodeCopied,

    /// Text composed by a host-side engine that has not yet been given
    /// its own vocabulary (see module docs). Carries its priority as
    /// data because the composing engines post at differing levels.
    /// Every producing call site is marked `// W0.5-3 residue:`.
    // --- Reading view structural navigation (W3-1, G21) ---
    /// A chorded reading-navigation command found no target in the
    /// requested direction. The LANDING case is deliberately not an
    /// event: moving the caret makes the AT speak the landing line
    /// itself, and a second notification would double-speak.
    ReadingNavNoTarget {
        target: ReadingNavTarget,
        forward: bool,
    },
    /// A chorded reading-navigation command landed. Measured 2026-07-27
    /// (NVDA 2026.1.1): a PROGRAMMATIC caret move produces no speech —
    /// NVDA echoes lines only for keys it recognizes as caret movement —
    /// so the landing must be announced, and core owns the phrasing.
    /// `text` is the landing target's own document text, captured by the
    /// host at the landmark (content, not composition).
    ReadingNavLanded {
        target: ReadingNavTarget,
        text: String,
    },
    /// The reading view's source chord on a math block (#1591, plan 45
    /// XB-9): the authored LaTeX is spoken on request, never on focus and
    /// never by line reading, which speak the MathCAT speech. `source` is
    /// `None` when the block has no source to speak: an empty formula, or
    /// a caret on a math block the host holds no element for.
    MathSourceSpoken {
        source: Option<String>,
    },
    /// The reading view's source chord on a diagram (plan 47 CB-20b, CD12(d),
    /// the twin of #1591): the authored Mermaid source is spoken on request,
    /// never on focus or by Tab, which speak the diagram's description and
    /// role. `source` is `None` when the fence holds nothing to speak; the
    /// source keeps its line breaks and has no cap, as math's does.
    DiagramSourceSpoken {
        source: Option<String>,
    },
    /// A callout in the reading view folded or unfolded (plan 47 CB-26,
    /// #1775, the owner's answer 5): "Collapsed." or "Expanded.". The keys
    /// stay on the text, not on the callout, so a reader hears nothing of
    /// the fold without it (step 0, S2 and S3).
    ReadingCalloutToggled {
        collapsed: bool,
    },

    // --- Accessible data grid (W4-1, the #969 grid announce family) ---
    /// A grid column sort was applied (keyboard or header click).
    GridSorted {
        column: String,
        ascending: bool,
    },
    /// Vertical navigation landed on a DIFFERENT row: the engine's row
    /// `audio_description` deduplicated against the focused cell label
    /// (spoken alone when it already contains the cell, case-folded;
    /// mac's pre-conversion rule also folded diacritics -- the core
    /// rule is case-only, a recorded refinement both twins now share).
    GridRowMoved {
        description: String,
        focused_cell: String,
    },
    /// Horizontal / within-row navigation: the "Header: value" label.
    GridCellMoved {
        column: String,
        value: String,
    },
    /// A group heading row.
    GridGroup {
        label: String,
        row_count: u32,
        summary: Option<String>,
    },

    // --- Templates (W5-3, #743) ---
    /// The template picker presented with its enumeration result. The
    /// three count arms are mac's `templatePickerOpenAnnouncement`
    /// verbatim (the 0 arm is carried for completeness; mac's empty
    /// present speaks its availability reason instead — contracts doc
    /// T10).
    TemplatePickerOpened {
        count: u32,
    },
    /// Create-from-template succeeded. High priority (mac #421 F-H1:
    /// the created announcement must win over the tab-switch
    /// announcement that immediately follows the open).
    TemplateNoteCreated {
        name: String,
        template: String,
    },

    /// The whole canvas announcement family (W6-1 0a, #745), nested
    /// so one engine costs ONE top-level variant. uniffi caps an enum
    /// at 256 variants and this vocabulary was at 197 before canvas;
    /// a flat family would have spent a fifth of the remaining budget
    /// on one surface and left none for the graph announcer (the other
    /// named residue engine). Nesting per engine is the pattern every
    /// later family copies.
    Canvas {
        event: CanvasA11yEvent,
    },
    /// The whole graph announcement family (W6-2 0a, #746), nested for
    /// the same reason as the canvas's: one engine, ONE top-level
    /// variant — the second family to copy the pattern.
    Graph {
        event: GraphA11yEvent,
    },

    // --- Hot exit (plan 44 WB-29a, #1525) ---
    /// Unsaved notes came back in their tabs when the vault reopened.
    UnsavedNotesRestored {
        count: u32,
    },
    /// A restored note's file changed on disk after its edits were kept;
    /// its next save stops at the conflict.
    RestoredNoteChangedOnDisk {
        name: String,
    },
    /// A restored note's file is gone; its edits are a new note there.
    RestoredNoteMissingOnDisk {
        name: String,
    },
    /// Another file now sits at a restored note's path; its edits are a
    /// new note whose save will not overwrite that file.
    RestoredNoteExistsOnDisk {
        name: String,
    },
    /// A restored note whose path no longer validates, restored under a
    /// recovered name.
    RestoredNoteRecovered {
        name: String,
    },
    /// Application close or a vault switch fell back to the prompt.
    /// `reason` is one of core's `HOT_EXIT_REASON_*` fragments.
    UnsavedNotesNotKept {
        reason: String,
    },
    /// A close the store could not finish (a discard or retirement not
    /// confirmed): the message of the discard-pending prompt, whose
    /// choices are `HOT_EXIT_CHOICE_*` (plan 44 WB-29 §4; owner call D-1).
    UnsavedNotesNotDiscarded,

    HostComposed {
        text: String,
        priority: A11yPriority,
    },
}

/// Everything the canvas may say out loud (t0 §1 grammars), reached
/// through [`A11yEvent::Canvas`]. Its own enum rather than 51 more
/// top-level variants: see that variant's note for why, and the
/// section comment above for the closed parameter sets and the
/// coalescing class keys.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CanvasA11yEvent {
    // --- Canvas: selection and navigation (W6-1 0a, #745; t0 §1.2) ---
    /// Selection landed on a card. The one event whose template is a
    /// verbosity MATRIX (t0 §1.2): terse speaks the bare title for
    /// rapid arrowing, standard adds the card reference and the
    /// n-of-m fix, verbose adds connections, colour, and the mark.
    /// `container` is the innermost group label; `None` speaks the
    /// literal lowercase word `canvas`.
    ///
    /// `color_name` stays a `String` — unlike
    /// [`CanvasA11yEvent::CanvasColorSet`]'s typed `CanvasColor` —
    /// because it is core's OWN `canvas::color_name` output arriving
    /// back through `CanvasOutlineRow.color_name`: the host relays it,
    /// it never derives it. Typing it here would force a host to parse
    /// a spoken name back into a colour, which is the re-derivation the
    /// typed payload exists to prevent (contracts doc 0a-11).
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
    /// Crossed INTO a group. `count` is the group's own card count —
    /// mac spoke the entered row's SIBLING count, a miscount this
    /// migration fixes (contracts doc 0a-D4).
    CanvasGroupEntered {
        label: String,
        count: u32,
    },
    CanvasGroupLeft {
        label: String,
    },
    /// Followed a connection. The direction phrase comes from the
    /// model's `EdgeDirection` (derived from `fromEnd`/`toEnd`), never
    /// from geometry; `kind_label`/`title` describe the card ARRIVED
    /// AT, so a group or file target is never introduced as a text
    /// card (Codoki #613).
    CanvasConnectionTraversed {
        direction: EdgeDirection,
        kind_label: String,
        title: String,
        label: Option<String>,
    },
    /// The whole traced chain in ONE utterance — mac deliberately does
    /// not narrate hop by hop, and the visited count is the tail of
    /// the same sentence, so a separate end event would double-speak.
    ///
    /// `titles` is the ONLY payload on purpose: the tail count is
    /// `titles.len()`, so the list and the number it claims can never
    /// disagree. Mac spoke `visited.count` while listing the titles it
    /// could resolve to outline rows — two numbers from one walk
    /// (contracts doc CD-13).
    CanvasTracePathEnd {
        titles: Vec<String>,
    },

    // --- Canvas: transient geometry (t4 #521; `navigation` class) ---
    /// Move-mode narration: the nearest-neighbour fix, coalesced so a
    /// held arrow announces the resting position. `descs` is core's
    /// own relative description list (empty = nothing to fix against);
    /// the first phrase is capitalised and the rest join lower-cased.
    CanvasMoveRelative {
        descs: Vec<RelativeDesc>,
        overlap: Option<CanvasOverlapTransition>,
    },
    /// Resize-mode narration. `preset` is `None` for an arrow step and
    /// names the preset when one was applied; both carry the overlap
    /// clause because a preset can land on another card too.
    CanvasResizeGeometry {
        preset: Option<CanvasResizePreset>,
        width: u32,
        height: u32,
        overlap: Option<CanvasOverlapTransition>,
    },
    /// A resize step refused at the minimum card size.
    CanvasResizeClamped,

    // --- Canvas: mode stack (t0 §2, M1-M7) ---
    /// M1 entry: name, object, exits — the three things a mode must
    /// disclose before it swallows the arrow keys.
    CanvasModeEntered {
        mode: CanvasMode,
        object: CanvasModeObject,
    },
    /// M7: a second mode was refused while one is active.
    CanvasModeRejected {
        active_mode: CanvasMode,
    },
    /// M2 commit that changed geometry.
    CanvasModeCommitted {
        verb: CanvasTransientVerb,
        object: CanvasModeObject,
    },
    /// M2 commit that wrote nothing — no ops for move/resize, no
    /// target for connect. The user must hear that rather than a
    /// false confirmation.
    CanvasModeEndedWithoutEffect {
        mode: CanvasMode,
    },
    /// M2 cancel: prior state restored, and the restoration named.
    CanvasModeCancelled {
        mode: CanvasMode,
        restoration: CanvasModeRestoration,
    },

    // --- Canvas: authoring confirmations (t0 §1.3) ---
    /// A card or group was created at a computed placement. One
    /// template for both: mac's group arm hand-rolled a string that
    /// was byte-identical to the builder's group rendering.
    CanvasCreated {
        kind_label: String,
        title: String,
        relative: RelativeDesc,
    },
    /// A `.canvas` FILE was created (the File-section verb), not a
    /// card on one.
    CanvasFileCreated {
        name: String,
    },
    /// The mind-mapping loop's compound verb: create + connect in one
    /// action, so it is one confirmation.
    CanvasConnectedCardCreated {
        relative: RelativeDesc,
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
    /// Names the group left behind — a payload-less variant could not
    /// render the shipped sentence.
    CanvasRemovedFromGroup {
        label: String,
    },
    /// The host hands over the colour it just SET — core's own
    /// [`CanvasColor`], not a name it phrased itself — and
    /// [`canvas::color_name`] does the phrasing here. `None` speaks
    /// the literal `no color` (the clear-colour arm). Typing the
    /// payload is what deletes mac's preset dictionaries: a host
    /// cannot spell `"red"` at this seam even by accident.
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
    /// Locate… repointed a file card at a new vault path.
    CanvasCardRetargeted {
        title: String,
        path: String,
    },
    /// The two single-card structural placements that share one
    /// template (Place Below/Above/Left Of/Right Of…, and Duplicate).
    CanvasCardPlaced {
        verb: CanvasPlaceVerb,
        title: String,
        relative: RelativeDesc,
    },
    CanvasCardAligned {
        title: String,
        target_title: String,
    },
    CanvasConvertedToNote {
        path: String,
    },

    // --- Canvas: destructive confirmations (t0 §1.3) ---
    /// The one destructive family. The undo hint rides at standard+
    /// only (terse users asked for minimum chrome), and `undo_chord`
    /// is the host's DISPLAY chord — the first chord-bearing template
    /// in this vocabulary.
    CanvasDeleted {
        target: CanvasDeleteTarget,
        verbosity: CanvasVerbosity,
        undo_chord: String,
    },

    // --- Canvas: bulk over the marked set (t0 §1.5: one summary) ---
    /// Four typed bulk variants, not one `{verb, count}`: the shipped
    /// tails are a relative description, a colour name, a group label,
    /// and a fixed clause — they do not share a shape. None of them
    /// carries the undo hint (only the destructive family does).
    CanvasBulkMoved {
        count: u32,
        relative: RelativeDesc,
    },
    /// Typed like [`CanvasA11yEvent::CanvasColorSet`] — the bulk verb
    /// hands over the same `CanvasColor` it wrote.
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

    // --- Canvas: marks (t4 #524) ---
    CanvasMarkToggled {
        marked: bool,
        title: String,
        count: u32,
    },
    /// Clearing marks with nothing marked speaks the precondition
    /// instead — mac's ternary, kept inside the template.
    CanvasMarksCleared {
        count: u32,
    },

    // --- Canvas: filter (t5 #373; `filter` class) ---
    /// The debounced result count. Carries `matched` only: the
    /// m-of-n form is the static summary LABEL, not speech.
    CanvasFilterCount {
        matched: u32,
    },
    CanvasFilterCleared {
        total: u32,
    },

    // --- Canvas: viewport and surfaces (#520, #369) ---
    CanvasZoom {
        context: Option<CanvasZoomContext>,
        percent: u32,
    },
    CanvasFollowSelectionToggled {
        following: bool,
    },
    /// A viewport verb reached a document with NO addressable canvas
    /// view — no initiating renderer and no last owner (W6-1 §D D7,
    /// obligation ID-7): a restored, never-focused tab receiving Zoom
    /// from the palette. The presentation-address refusal is its own
    /// arm because the load-state mapping admits a Ready document and
    /// has nothing honest to say about panes.
    CanvasViewportNoPane,
    CanvasSurfaceShown {
        surface: CanvasSurfaceKind,
    },

    // --- Canvas: undo and redo (t3 #372) ---
    /// `Undid: ⟨name⟩` / `Redid: ⟨name⟩` — the op name is core's own
    /// `CanvasAction.name`, spoken verbatim.
    CanvasHistoryApplied {
        verb: CanvasHistoryVerb,
        name: String,
    },
    /// LABEL class, not speech: the Edit menu's item title. Only the
    /// leading character is upper-cased — core's action names embed
    /// user-typed card titles that must pass through verbatim.
    CanvasUndoMenuTitle {
        verb: CanvasHistoryVerb,
        name: String,
    },
    /// LABEL class: the menu title while the top entry is QUARANTINED
    /// (W6-1 §E TE-2, IE-13) — entries exist, none is offered, and
    /// the title says why instead of naming an entry a click cannot
    /// take back.
    CanvasHistoryQuarantinedTitle {
        verb: CanvasHistoryVerb,
    },

    // --- Canvas: polite notes and assertive refusals ---
    /// A command that could not run, or a movement with nowhere to go.
    CanvasStatus {
        note: CanvasStatusNote,
    },
    /// The assertive refusals and failures outside the
    /// `⟨Verb⟩ failed:` family.
    CanvasBlocked {
        reason: CanvasBlockedReason,
    },
    /// The `⟨Verb⟩ failed: ⟨detail⟩` family. Twelve verbs ship; the
    /// detail is the OS/FFI message.
    CanvasActionFailed {
        action: CanvasFailedAction,
        detail: String,
    },
    /// t0 §5 save conflict: the file changed under us and nothing was
    /// applied. Its own variant because the whole conflict SURFACE
    /// (Reload / Overwrite / Save a Copy) keys off it.
    CanvasSaveConflict,
    /// A file card whose target is gone. `target` is the vault-relative
    /// path, falling back to the card title when the node carries no
    /// target at all.
    CanvasFileNotFound {
        target: String,
    },
    /// A file or link card handed off to the OS.
    CanvasOpened {
        title: String,
        target: CanvasOpenTarget,
    },

    // --- Canvas: admission (the mutation ladder) ---
    /// The six refusal reasons that used to bypass the canvas funnel
    /// entirely as host-composed text.
    CanvasMutationRefused {
        reason: CanvasMutationRefusal,
    },

    // --- Canvas: load states and Where-am-I (t0 §1.4, §5) ---
    /// t0 §5 tolerant-parse notice, polite. Mac ships this as a
    /// static banner only; t0 requires the announcement, so the
    /// event exists and mac gains the post.
    CanvasLoadedDegraded {
        skipped: u32,
    },
    /// Read-only recovery notice. Available counts modeled nodes,
    /// including groups, never unreadable source entries or warnings.
    CanvasLoadedReadOnly {
        available: u32,
    },
    /// The empty-canvas onboarding region — LABEL grade (region text,
    /// never spoken). Renders the spelled-out AX form, which is the
    /// one a screen reader gets; the glyph form stays a host label.
    CanvasEmptyOnboarding {
        new_card_chord: String,
        palette_chord: String,
    },
    /// t0 §1.4: the pull-based readback, ALWAYS verbose-grade
    /// regardless of the verbosity setting — which is why it takes no
    /// `verbosity` parameter. `color_name` is a relayed `String` for
    /// the same reason as [`CanvasA11yEvent::CanvasMovedTo`]'s: it
    /// arrives from `CanvasWhereAmI.color_name`, already core's.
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

impl A11yEvent {
    /// The urgency this event is spoken at — pinned per variant (the
    /// shipped mac priorities, moved verbatim).
    pub fn priority(&self) -> A11yPriority {
        use A11yEvent::*;
        match self {
            NoteSaveBlocked { .. }
            | NoteSaveConflict { .. }
            | FileReopenFailed { .. }
            | BasesDashboardLoadFailed { .. }
            | CommandPaletteNeedsVault
            | PaletteCommandFailed { .. }
            | PaletteCommandNotFound { .. }
            | PaletteCommandUnavailable { .. }
            | WorkStillRunning { .. }
            // Plan 47 CB-16: a cancel's press is answered at once, not queued
            // behind the focus line the press moved (the lead's ruling of
            // 2026-11-25), at the tier of WorkStillRunning.
            | ImportCancelling
            | InternalNavigated { .. }
            | TaskToggleUnsaved { .. }
            | TaskToggleFailed { .. }
            | PropertiesSourceRejected { .. }
            | PropertyEditFailed { .. }
            | PropertiesReloadedBodyChanged
            | NoteChangedAgain { .. }
            | PropertiesReloadFailed { .. }
            | PropertyRecoveryUnverified { .. }
            | PropertyRetainedReapplyFailed { .. }
            | PropertyReloadStillFailed { .. }
            | PropertyLoadCurrentFailed { .. }
            | AddPropertySheetShown
            | BulkRenameSheetShown
            // Opening outcomes, at the sheet-shown pair's tier: each one
            // answers the keystroke that opened its surface (#1251).
            | CitationPopoverShown { .. }
            | EmbedPreviewShown { .. }
            | EmbedPreviewUnavailable { .. }
            | CitationSummaryShown { .. }
            | CitationDetailsShown { .. }
            | CitationDetailsUnresolved { .. }
            | RenameReloadFailed { .. }
            | RenameFailed { .. }
            | RestoredVersionFrom { .. }
            | RestoredFile { .. }
            | RestoredFileAs { .. }
            | TemplateNoteCreated { .. }
            | UnsavedNotesNotKept { .. }
            | UnsavedNotesNotDiscarded => A11yPriority::High,
            // The canvas family owns its own tiering (t0 §1.5).
            Canvas { event } => event.priority(),
            Graph { event } => event.priority(),
            HostComposed { priority, .. } => *priority,
            _ => A11yPriority::Medium,
        }
    }

    /// The canonical spoken text — the shipped mac strings, verbatim.
    pub fn render(&self) -> String {
        use A11yEvent::*;
        match self {
            FilesRegionFocused => "Files.".to_owned(),
            LeafPanelShown { title } => format!("{title} panel."),
            ShellRegionFocused { region } => match region {
                ShellRegion::MenuBar => "Menu bar.".to_owned(),
                ShellRegion::EmptyEditor => "Editor pane. Empty.".to_owned(),
                ShellRegion::RightPaneRail => "Right pane panels.".to_owned(),
                ShellRegion::StatusBar { text } if text.trim().is_empty() => {
                    "Status bar.".to_owned()
                }
                ShellRegion::StatusBar { text } => {
                    // The trailing punctuation the renderer supplies itself:
                    // a period, or the ellipsis a progress line ends with
                    // ("Scanning 120 files…") - which
                    // `trim_end_matches('.')` left in place, giving
                    // "Status bar. Scanning 120 files….".
                    format!("Status bar. {}.", text.trim().trim_end_matches(['.', '…']))
                }
            },
            EditorPaneFocused {
                ordinal,
                total,
                title,
                prefix,
            } => {
                format!("{prefix}Editor pane {ordinal} of {total}, {title}.")
            }
            TabFocused {
                prefix,
                filename,
                index,
                count,
            } => {
                // One space between the prefix and the name, whichever way
                // a host spells the prefix: Windows sends "" and "Tab bar. ",
                // the Mac "Opened new tab." (plan 47 CB-16).
                let prefix = prefix.trim();
                if prefix.is_empty() {
                    format!("{filename}, tab {index} of {count}.")
                } else {
                    format!("{prefix} {filename}, tab {index} of {count}.")
                }
            }
            TabClosed {
                closed_title,
                successor,
            } => match successor {
                Some(successor) => format!("Closed {closed_title}. {successor} is active."),
                None => format!("Closed {closed_title}."),
            },
            NoSplitPanesToResize => "No split panes to resize.".to_owned(),
            PaneResized { percent } => format!("Pane resized, {percent} percent."),
            SidebarResized {
                sidebar,
                width,
                limit,
            } => {
                let name = match sidebar {
                    ShellSidebar::Files => "Files sidebar",
                    ShellSidebar::RightPane => "Right pane",
                };
                match limit {
                    None => format!("{name} resized, {width} pixels."),
                    Some(SidebarWidthLimit::Narrowest) => {
                        format!("{name} at its narrowest, {width} pixels.")
                    }
                    Some(SidebarWidthLimit::Widest) => {
                        format!("{name} at its widest, {width} pixels.")
                    }
                }
            }
            GraphOpensSinglePane => {
                "The graph opens in a single pane. Split from a note instead.".to_owned()
            }
            RightPaneShown => "Right pane shown.".to_owned(),
            RightPaneHidden => "Right pane hidden.".to_owned(),
            FilesSidebarShown => "Files sidebar shown.".to_owned(),
            FilesSidebarHidden => "Files sidebar hidden.".to_owned(),
            HistoryPanelShown => "History panel.".to_owned(),

            ReopenTargetMissing { filename } => format!("{filename} no longer exists."),
            FileReopenFailed { filename, detail } => {
                format!("Could not reopen {filename}: {detail}")
            }
            ReopenedFile { filename } => format!("Reopened {filename}."),
            ReopenedNamed { name } => format!("Reopened {name}."),
            ReopenedGraph => "Reopened Graph.".to_owned(),

            VaultOpened {
                vault_title,
                sidebar_notice,
            } => format!(
                "Vault {vault_title} opened. Scanning files for the sidebar.{sidebar_notice}"
            ),
            RemovedRecentVault { display_name } => {
                format!("Removed {display_name} from recent vaults.")
            }
            WelcomeShown { recent_vault_count } => {
                let base = "Welcome to Slate. Open Vault button focused. Press Return \
                            or Command-O to choose a folder of Markdown files.";
                if *recent_vault_count == 0 {
                    base.to_owned()
                } else {
                    format!(
                        "{base} {recent_vault_count} recent {} listed below.",
                        plural(*recent_vault_count, "vault", "vaults")
                    )
                }
            }
            CommandPaletteNeedsVault => "Open a vault to use the command palette.".to_owned(),
            SearchNeedsVault => "Open a vault first. Search works inside a vault.".to_owned(),
            VaultScanStarted { total_files } => format!(
                "Scanning vault. {total_files} {} to index.",
                plural_u64(*total_files, "file", "files")
            ),
            VaultScanProgress { indexed, total } => format!(
                "Indexed {indexed} of {total} {}.",
                plural_u64(*total, "file", "files")
            ),
            VaultScanFinished {
                files_seen,
                files_changed,
            } => format!(
                "Scan complete. {files_seen} {}, {files_changed} new or changed.",
                plural_u64(*files_seen, "file", "files")
            ),
            VaultRescanFinished {
                changed, removed, ..
            } => {
                if *changed == 0 && *removed == 0 {
                    "Files refreshed. No changes.".to_owned()
                } else {
                    format!("Files refreshed. {changed} new or changed, {removed} removed.")
                }
            }
            VaultRescanFinishedUncounted {
                changed, removed, ..
            } => {
                if *changed == 0 && *removed == 0 {
                    "Files refreshed. No changes found; changes from other Slate sessions \
                     were not counted."
                        .to_owned()
                } else {
                    format!(
                        "Files refreshed. {changed} new or changed, {removed} removed; \
                         changes from other Slate sessions were not counted."
                    )
                }
            }
            VaultRescanIncomplete { errors } => format!(
                "Files refreshed with errors. {errors} {}; results may be incomplete.",
                plural_u64(*errors, "error", "errors")
            ),
            SearchResultsSummary { count } => match *count {
                0 => "Search returned no results.".to_owned(),
                1 => "Search returned 1 result.".to_owned(),
                n => format!("Search returned {n} results."),
            },
            SearchFailed { message } => format!("Search error: {message}"),

            SearchResultOpened {
                filename,
                line,
                snippet,
            } => {
                format!("Opened {filename}, line {line}: {snippet}")
            }
            ExternalLinkUnsupported { target } => format!(
                "Cannot open external link {target}. Only web and mail links are supported."
            ),
            ExternalLinkOpened => "Opened external link in default browser.".to_owned(),
            ExternalLinkFailed { target } => format!("Could not open external link {target}."),
            LinkUnresolved { target } => format!("{target} is unresolved. Cannot open."),
            HelpOpened => "Opened Help in your default browser.".to_owned(),
            HelpFailed => "Could not open Help.".to_owned(),
            InternalNavigated { kind, filename } => format!("{kind} {filename}."),
            CitationNotLoaded => "Citation is not loaded yet.".to_owned(),
            NoResolvedEmbedAtCursor => "No resolved embed at cursor.".to_owned(),
            NoEmbedAtCursor => "No embed at cursor.".to_owned(),
            NothingToActivateAtCursor => "Nothing to activate at cursor.".to_owned(),
            HeadingNotFound => "Could not find that heading.".to_owned(),
            HeadingScrollFailed { heading } => format!("Could not scroll to {heading}."),
            ScrolledToHeading { heading } => format!("Scrolled to {heading}."),
            ScrolledToLine { filename, line } => format!("Scrolled to {filename}, line {line}."),
            OpenedAtLine { filename, line } => format!("Opened {filename}, line {line}."),
            OpenedFile { filename } => format!("Opened {filename}."),
            ShowingNote { display_name } => format!("Showing {display_name}."),

            CitationPopoverShown { speech } => {
                // Core's citation speech usually names itself ("Citation:
                // Mack et al. 2021"); an unresolved key's does not
                // ("Unresolved citation: smith2020"). One prefix, never
                // two, and never the host's to add.
                if speech
                    .get(..8)
                    .is_some_and(|head| head.eq_ignore_ascii_case("citation"))
                {
                    speech.clone()
                } else {
                    format!("Citation. {speech}")
                }
            }
            EmbedPreviewShown { target, resolved } => lead_then_sentence(
                &format!("Embed preview for {target}."),
                &resolved_embed_title(resolved),
            ),
            EmbedPreviewUnavailable { target, reason } => lead_then_sentence(
                &format!("Embed preview for {target}."),
                &embed_unavailable_reason(reason),
            ),
            CitationSummaryShown { citations, sources } => format!(
                "Citation summary. {citations} {} referencing {sources} unique {}.",
                plural(*citations, "citation", "citations"),
                plural(*sources, "source", "sources")
            ),
            CitationDetailsShown { title } => lead_then_sentence("Citation expanded.", title),
            CitationDetailsUnresolved { key } => {
                format!("Unresolved citation: {key}. This key isn't in any bibliography source.")
            }

            TaskToggleUnsaved { filename } => format!(
                "Cannot toggle task. The editor has unsaved changes in {filename}. \
                 Save the note first."
            ),
            TaskToggleConflict { filename } => format!(
                "Toggle blocked. {filename} was modified externally. Resolve in the dialog."
            ),
            TaskToggled { completed: true } => "Task completed.".to_owned(),
            TaskToggled { completed: false } => "Task reopened.".to_owned(),
            TaskToggleFailed { detail } if detail.trim().is_empty() => {
                "Task could not be toggled.".to_owned()
            }
            TaskToggleFailed { detail } => lead_then_sentence("Task could not be toggled:", detail),
            // Plan 47 CB-14 (#1660, CD8): the toggle's own sentence, then the
            // save twin's clause with the innermost error's message.
            TaskToggledUnindexed { completed, detail } => format!(
                "{} {}",
                TaskToggled {
                    completed: *completed
                }
                .render(),
                saved_but_unindexed(innermost_error_message(detail))
            ),
            TasksReviewShown { filter_name } => format!("Tasks review. {filter_name}."),
            TasksFilterSet { filter_name } => format!("Filter set to {filter_name}."),

            NoteSaved { filename } => format!("Saved {filename}."),
            // The detail closes its own sentence (W7-7, #1249): an error's
            // text often ends in a period already, and "…there.. Your
            // edits" is not a sentence either. No detail at all drops the
            // colon rather than leave "notes.md: Your edits".
            NoteSaveBlocked { filename, detail } if detail.trim().is_empty() => {
                format!("Save blocked. Could not save {filename}. Your edits remain in the editor.")
            }
            NoteSaveBlocked { filename, detail } => format!(
                "{} Your edits remain in the editor.",
                lead_then_sentence(&format!("Save blocked. Could not save {filename}:"), detail)
            ),
            SaveConflict { filename } => {
                format!("Save blocked. {filename} was modified externally. Resolve in the dialog.")
            }
            NoteSaveConflict { filename } => format!(
                "Save blocked. {filename} was modified externally. Your edits remain in the editor."
            ),
            // A blank reason drops the colon rather than leave "indexed:  It
            // will …" (`NoteSaveBlocked`'s rule for a missing detail).
            CreatePublishedUnindexed { name, reason } if reason.trim().is_empty() => format!(
                "{name} was written but not indexed. It will appear in listings after the \
                 next scan; do not recreate it."
            ),
            // Otherwise the reason is closed once before the next sentence
            // (plan 47 CB-14, #1395), as the save twin's detail is.
            CreatePublishedUnindexed { name, reason } => format!(
                "{} It will appear in listings after the next scan; do not recreate it.",
                lead_then_sentence(&format!("{name} was written but not indexed:"), reason)
            ),

            RestoredVersionFrom { formatted_date } => {
                format!("Restored version from {formatted_date}.")
            }
            RestoredFile { filename } => format!("Restored {filename}."),
            RestoredFileAs {
                source_name,
                filename,
            } => {
                format!("Restored {source_name} as {filename}.")
            }

            PrintNeedsNote => "Open a note to print.".to_owned(),
            PrintDialogOpened { name } => format!("Print dialog opened for {name}."),

            BatchCheckStarted {
                formatted_count,
                action_name,
            } => {
                format!("Checking {formatted_count} selected items before {action_name}.")
            }
            SelectionCopied => "Copied.".to_owned(),
            SidebarSettingsStillDefaults { detail } => {
                format!("Sidebar settings still use defaults. {detail}")
            }
            SidebarSettingsReloadedStaleRefs => {
                "Sidebar settings reloaded. Some pinned notes or sort overrides \
                 may still reference old locations."
                    .to_owned()
            }
            SidebarSettingsReloaded => "Sidebar settings reloaded.".to_owned(),

            ImportFinished {
                copied_files,
                copied_folders,
                moved_items,
                reconciled_items,
                destination,
                cancelled,
                not_imported,
                warnings,
                stopped_at_entry_limit,
            } => import_summary(
                *copied_files,
                *copied_folders,
                *moved_items,
                *reconciled_items,
                destination,
                *cancelled,
                *not_imported,
                *warnings,
                *stopped_at_entry_limit,
            ),
            ImportCancelling => import_status_line(ImportPhase::Cancelling),

            VaultClosed => "Vault closed. Returned to the welcome screen.".to_owned(),
            VaultClosedAllSaved => {
                "All changes saved. Vault closed. Returned to the welcome screen.".to_owned()
            }
            VaultClosedChangesDiscarded => {
                "Changes discarded. Vault closed. Returned to the welcome screen.".to_owned()
            }

            PropertiesUpdated => "Properties updated.".to_owned(),
            PropertyChanged { key, deleted } => {
                let action = if *deleted { "deleted" } else { "updated" };
                format!("Property {key} {action}.")
            }
            PropertyEditConflict { filename } => format!(
                "Property edit blocked. {filename} was modified externally. \
                 Resolve in the dialog."
            ),
            PropertiesSourceRejected { reason } => {
                format!("Properties source not applied: {reason}")
            }
            PropertyEditFailed { detail } => format!("Property edit failed: {detail}"),
            PropertiesReloaded => "Properties reloaded.".to_owned(),
            PropertiesReloadedBodyChanged => {
                "Properties reloaded. The note body also changed externally; \
                 saving it will require conflict resolution."
                    .to_owned()
            }
            NoteChangedAgain { detail } => detail
                .clone()
                .unwrap_or_else(|| "The note changed again.".to_owned()),
            PropertiesReloadFailed { reason } => {
                format!("Properties could not be reloaded: {reason}")
            }
            PropertyRetainedCopied => "Retained property update copied.".to_owned(),
            PropertyRecoveryUnverified { display_name } => format!(
                "The saved property update in {display_name} could not be verified. \
                 Reopen the note to copy or resolve the retained update."
            ),
            PropertyRetainedDiscarded => {
                "Using the current saved properties. The retained update was discarded.".to_owned()
            }
            PropertyRetainedReapplyFailed { detail } => detail.clone().unwrap_or_else(|| {
                "The retained property update could not be reapplied.".to_owned()
            }),
            PropertyReloadStillFailed { reason } => {
                format!("Slate still could not reload the saved property update. {reason}")
            }
            PropertyLoadCurrentFailed { reason } => format!(
                "Slate couldn\u{2019}t load the current properties. \
                 The retained update is still available. {reason}"
            ),
            AddPropertySheetShown => "Add property".to_owned(),
            SourceChangesDiscarded => "Source changes discarded.".to_owned(),
            BulkRenameSheetShown => "Bulk rename property".to_owned(),
            RenameReloadFailed { detail } => detail
                .clone()
                .unwrap_or_else(|| "Some open notes could not be reloaded.".to_owned()),
            RenameFailed { detail } => format!("Rename failed: {detail}"),
            RenameSummary {
                applied,
                renamed,
                skipped,
                failed,
            } => {
                if *applied {
                    format!("{renamed} renamed, {skipped} skipped, {failed} failed.")
                } else {
                    format!(
                        "{renamed} {} will be renamed, {skipped} skipped, 0 errors.",
                        plural(*renamed, "file", "files")
                    )
                }
            }
            DuplicateFilesOnly => "Duplicate applies to files only.".to_owned(),

            MathSpeechStyle { name } => format!("Math speech style: {name}."),
            MathVerbosity { name } => format!("Math verbosity: {name}."),
            MathBrailleCode { name } => format!("Math braille code: {name}."),
            CodePreambleVerbosity { name } => format!("Code preamble verbosity: {name}."),
            EditorTextSize { percent } => format!("Editor text size {percent} percent."),
            SpellCheckToggled { enabled } => if *enabled {
                "Check spelling while typing on."
            } else {
                "Check spelling while typing off."
            }
            .to_owned(),
            CitationStyleChanged { title } => format!("Citation style: {title}."),

            CitationsCount { count } => {
                format!(
                    "Citations, {count} {}.",
                    plural(*count, "citation", "citations")
                )
            }
            OutlineCount { count } => {
                format!(
                    "Outline, {count} {}.",
                    plural(*count, "heading", "headings")
                )
            }
            FileListCount { count, scope_tag } => {
                let listed = format!("File list, {count} {}", plural(*count, "item", "items"));
                match scope_tag {
                    Some(tag) => format!("{listed}. Filtered by tag {tag}."),
                    None => listed,
                }
            }
            SidebarFilterCleared => "Filter cleared.".to_owned(),
            ItemsSelected { count } => {
                format!("{count} {} selected", plural(*count, "item", "items"))
            }
            NoItemsSelected => "No items selected".to_owned(),
            TreeFolderSelected { name } => format!("Selected: {name}, folder"),
            RowSelected { name } => format!("Selected: {name}"),
            SwitcherRecentCount { count } => {
                format!("{count} recent {}", plural(*count, "file", "files"))
            }
            SwitcherNoMatches { query } => format!("No files matching \"{query}\""),
            SwitcherMatchCount { count, query } => format!(
                "{count} {} matching \"{query}\"",
                plural(*count, "file", "files")
            ),
            PaletteCommandSelected {
                label,
                disabled_reason,
            } => match disabled_reason {
                Some(reason) => format!("Selected: {label}. Unavailable: {reason}"),
                None => format!("Selected: {label}"),
            },
            PaletteFilterCount { count, query } => {
                if *count == 0 {
                    format!("No commands match \"{query}\"")
                } else {
                    format!(
                        "{count} {} matching \"{query}\"",
                        plural(*count, "command", "commands")
                    )
                }
            }
            PaletteCommandFailed { label, detail } => match detail {
                Some(detail) => format!("{label} failed: {detail}"),
                None => format!("{label} failed."),
            },
            PaletteCommandNotFound { id } => format!("Command not found: {id}"),
            PaletteCommandUnavailable { reason } => reason.clone(),
            WorkStillRunning { work } => match work {
                RunningWork::BulkRenamePreview => "The preview is still running.",
                RunningWork::BulkRenameApply => "The rename is still running.",
                RunningWork::ExpandLoadedFolders => "Folders are still expanding.",
            }
            .to_owned(),
            PaletteChoicesOpened { prompt, current } => {
                format!("{prompt}. Selected: {current}, current.")
            }
            PaletteChoiceSelected { label, is_current } => {
                if *is_current {
                    format!("Selected: {label}, current")
                } else {
                    format!("Selected: {label}")
                }
            }
            PaletteChoiceFilterCount { count, query } => {
                if *count == 0 {
                    format!("No choices match \"{query}\"")
                } else {
                    format!(
                        "{count} {} matching \"{query}\"",
                        plural(*count, "choice", "choices")
                    )
                }
            }
            ThemeChosen { label } => format!("Theme: {label}."),
            AccentChosen { label } => format!("Accent color: {label}."),
            SettingsSheetShown => "Settings".to_owned(),
            RecentSearchFocused { query } => format!("Recent search: {query}"),
            QuickSwitcherCount { count, query } => match query {
                None => format!("{count} recent {}", plural(*count, "file", "files")),
                Some(query) if *count == 0 => format!("No files matching \"{query}\""),
                Some(query) => format!(
                    "{count} {} matching \"{query}\"",
                    plural(*count, "file", "files")
                ),
            },

            BaseViewMode { mode } => format!("Base view as {mode}."),
            BaseViewSwitcher { view_count } => format!(
                "Base view switcher. {view_count} {}.",
                plural(*view_count, "view", "views")
            ),
            BasesNewQueryBuilder => "New Bases query builder.".to_owned(),
            BasesEditingFilters { view_name } => format!("Editing filters for {view_name}."),
            BasesFiltersOpenFailed { detail } => {
                format!("Base filters could not be opened in the builder: {detail}")
            }
            BasesPreviewFailed { detail } => format!("Base preview failed: {detail}"),
            BasesBuilderSaved => "Saved builder changes to view.".to_owned(),
            BasesViewSaveFailed { detail } => format!("Base view could not be saved: {detail}"),
            BasesSavedQueryNameNeeded => "Enter a saved query name before saving.".to_owned(),
            BasesSavedQueryCreated { name } => format!("Saved query {name}."),
            BasesSavedQueryCreateFailed { detail } => {
                format!("Saved query could not be created: {detail}")
            }
            BasesSavedQueryUpdated { name } => format!("Updated saved query {name}."),
            BasesSavedQueryUpdateFailed { detail } => {
                format!("Saved query could not be updated: {detail}")
            }
            BasesViewSelected { name } => format!("Base view: {name}."),
            BasesSortSaveFailed { detail } => format!("Base sort could not be saved: {detail}"),
            BaseRefreshed => "Base refreshed.".to_owned(),
            BaseWhereAmI {
                base,
                view,
                quick_filter,
            } => {
                let mut parts = vec![format!("Base: {base}")];
                if let Some(view) = view {
                    parts.push(format!("view: {view}"));
                }
                if let Some(quick_filter) = quick_filter {
                    parts.push(format!("quick filter: {quick_filter}"));
                }
                parts.join(", ")
            }
            BaseResultsPopover {
                audio_summary,
                where_am_i,
            } => match where_am_i {
                Some(where_am_i) => format!("{audio_summary} {where_am_i}."),
                None => audio_summary.clone(),
            },
            BaseQuickFilterResult { shown, total } => format!(
                "{shown} of {total} {}",
                crate::sidebar_filter::noun(*total, "result", "results")
            ),
            BaseRowReorderRefused { label } => format!("{label} cannot be moved."),
            BaseRowReorderAtBoundary { label, at_first } => {
                format!(
                    "{label} is already {}.",
                    if *at_first { "first" } else { "last" }
                )
            }
            BaseRowReorderMoved {
                label,
                moved_up,
                position,
                count,
            } => format!(
                "{label} moved {} to position {position} of {count}.",
                if *moved_up { "up" } else { "down" }
            ),
            BaseQueryPreviewIdle => "Preview not loaded.".to_owned(),
            BaseQueryPreviewLoading => "Preview loading.".to_owned(),
            BaseQueryPreviewReady {
                audio_summary,
                first_result,
            } => match first_result {
                Some(first) => {
                    let head = audio_summary.trim_end();
                    let separator = if head.ends_with(['.', '!', '?']) {
                        " "
                    } else {
                        ". "
                    };
                    format!("{head}{separator}First result: {first}")
                }
                None => audio_summary.clone(),
            },
            BaseQueryPreviewFailed { detail } => format!("Preview failed: {detail}"),
            BaseSortedByColumn { column, ascending } => format!(
                "Sorted by {column}, {}",
                if *ascending {
                    "ascending"
                } else {
                    "descending"
                }
            ),
            BaseSortSavedToView { column, ascending } => format!(
                "Saved sort by {column}, {}.",
                if *ascending {
                    "ascending"
                } else {
                    "descending"
                }
            ),
            BasesSavedQueryReferenceMissing { reference } => {
                format!("Saved query {reference} is no longer available.")
            }
            BasesSavedQueryMissing => "Saved query is no longer available.".to_owned(),
            BasesQueriesRefreshFailed { detail } => {
                format!("Queries could not be refreshed: {detail}")
            }
            BasesSavedQueryEditing { name } => format!("Editing {name} in builder."),
            BasesSavedQueryEditFailed { detail } => {
                format!("Saved query could not be edited: {detail}")
            }
            BasesSavedQueryRenameNameNeeded => {
                "Enter a saved query name before renaming.".to_owned()
            }
            BasesSavedQueryRenamed { name } => format!("Renamed saved query to {name}."),
            BasesSavedQueryRenameFailed { detail } => {
                format!("Saved query could not be renamed: {detail}")
            }
            BasesSavedQueryDeleted => "Deleted saved query.".to_owned(),
            BasesSavedQueryDeleteFailed { detail } => {
                format!("Saved query could not be deleted: {detail}")
            }
            BasesSavedQueryExportPathNeeded => "Choose a .base path before exporting.".to_owned(),
            BasesSavedQueryExported { name } => format!("Exported saved query as {name}."),
            BasesSavedQueryExportFailed { detail } => {
                format!("Saved query could not be exported: {detail}")
            }
            BasesPathOutsideVault => "Choose a path inside the vault.".to_owned(),
            BasesDashboardNameNeeded => "Enter a dashboard name before saving.".to_owned(),
            BasesDashboardSaved { name } => format!("Saved dashboard {name}."),
            BasesDashboardSaveFailed { detail } => {
                format!("Dashboard could not be saved: {detail}")
            }
            BasesDashboardUpdated { name } => format!("Updated dashboard {name}."),
            BasesDashboardUpdateFailed { detail } => {
                format!("Dashboard could not be updated: {detail}")
            }
            BasesDashboardSectionStale => {
                "Dashboard section changed; reload and try again.".to_owned()
            }
            BasesDashboardSectionRemoveFailed { detail } => {
                format!("Dashboard section could not be removed: {detail}")
            }
            BasesDashboardSectionReplaceFailed { detail } => {
                format!("Dashboard section could not be replaced: {detail}")
            }
            BasesDashboardDeleted => "Deleted dashboard.".to_owned(),
            BasesDashboardDeleteFailed { detail } => {
                format!("Dashboard could not be deleted: {detail}")
            }
            BasesDashboardEditFailed { detail } => {
                format!("Dashboard could not be edited: {detail}")
            }
            BasesDashboardMissing => "Dashboard is no longer available.".to_owned(),
            BasesDashboardLoadFailed { name, detail } => {
                format!("Dashboard {name} could not be loaded: {detail}")
            }
            BasesDockUpdatedForNote => "Base dock updated for active note.".to_owned(),
            BasesLinkCopied { name } => format!("Copied link to {name}."),
            BasesBacklinksFor { name } => format!("Backlinks for {name}."),
            BasesViewCopyNoActiveBase => {
                "Base view could not be copied: No active base.".to_owned()
            }
            BasesViewCopiedAsMarkdown => "Copied base view as Markdown.".to_owned(),
            BasesViewCopyFailed { detail } => {
                format!("Base view could not be copied: {detail}")
            }
            BasesRowSelectionNeeded => "Select a base row first.".to_owned(),
            BasesNoEditableProperty => {
                "No editable property is available for the selected row.".to_owned()
            }
            BasesCellReadOnly { file_metadata } => if *file_metadata {
                "read-only: file metadata"
            } else {
                "read-only: computed"
            }
            .to_owned(),
            BasesCellSaved { column, value } => format!("Saved. {column}: {value}"),
            BasesCellCleared { column } => format!("Saved. {column}: empty"),
            BasesCellRowNoLongerMatches => "Saved. Row no longer matches this view".to_owned(),
            BasesCellEditFailed { detail } => format!("Base edit failed: {detail}"),
            BasesCellEditCanceled => "Edit canceled.".to_owned(),
            BasesViewExported => "Exported base view.".to_owned(),
            BasesViewExportFailed { detail } => {
                format!("Base view could not be exported: {detail}")
            }
            BasesDataviewConverted => "Converted Dataview block to .base.".to_owned(),
            BasesDataviewConversionSaveFailed { detail } => {
                format!("Dataview conversion could not be saved: {detail}")
            }
            BasesQuickFilterChoiceCanceled { verb } => format!("{verb} canceled."),
            BasesCellMustBeFiniteNumber => "Must be a finite number.".to_owned(),
            BasesCellMustBeWholeNumber => "Must be a whole number.".to_owned(),
            BasesCellMustBeFiniteDecimal => "Must be a finite decimal number.".to_owned(),
            BasesCellMustBeBoolean => "Must be true or false.".to_owned(),
            BasesCellMustBeDate => "Date must be YYYY-MM-DD.".to_owned(),
            BasesRefreshUpdated { audio_summary } => format!("Updated: {audio_summary}"),
            DataviewConversionFailed { detail } => {
                format!("Dataview conversion failed: {detail}")
            }

            CitationInsertUnavailable => {
                "Insert citation lands in V1.x. See Milestone L.".to_owned()
            }
            CitationWalkThrough => {
                "Walk through citations. Switch to the Citations sidebar tab and \
                 arrow through the list."
                    .to_owned()
            }
            CodeCopied => "Code copied.".to_owned(),

            ReadingNavNoTarget { target, forward } => {
                let direction = if *forward { "next" } else { "previous" };
                format!("No {direction} {}.", target.spoken())
            }
            ReadingNavLanded { target, text } => {
                let text = text.trim();
                if text.is_empty() {
                    // Capitalized kind alone — an embed card with no name
                    // still announces as something.
                    let spoken = target.spoken();
                    let mut chars = spoken.chars();
                    match chars.next() {
                        Some(first) => {
                            format!("{}{}.", first.to_uppercase(), chars.as_str())
                        }
                        None => String::new(),
                    }
                } else if matches!(target, ReadingNavTarget::Embed | ReadingNavTarget::Callout) {
                    // Embed card names already carry their kind
                    // ("Embedded note X"), and a callout's landing is core's
                    // own words ("Careful, warning callout, collapsed",
                    // plan 47 CB-26); a suffix would stutter.
                    format!("{text}.")
                } else {
                    format!("{text}, {}.", target.spoken())
                }
            }
            // One rule for a formula's source and a diagram's (plan 47
            // CB-20b): trimmed at its ends, its line breaks kept.
            MathSourceSpoken { source } | DiagramSourceSpoken { source } => {
                match source.as_deref().map(str::trim) {
                    Some(source) if !source.is_empty() => format!("Source: {source}."),
                    _ => "Source not available.".to_owned(),
                }
            }
            ReadingCalloutToggled { collapsed } => {
                if *collapsed {
                    "Collapsed.".to_owned()
                } else {
                    "Expanded.".to_owned()
                }
            }

            GridSorted { column, ascending } => format!(
                "Sorted by {column}, {}",
                if *ascending {
                    "ascending"
                } else {
                    "descending"
                }
            ),
            GridRowMoved {
                description,
                focused_cell,
            } => {
                let description = description.trim();
                if description.is_empty() {
                    focused_cell.clone()
                } else if contains_field(description, focused_cell) {
                    description.to_owned()
                } else if description.ends_with('.') {
                    format!("{description} {focused_cell}")
                } else {
                    format!("{description}. {focused_cell}")
                }
            }
            GridCellMoved { column, value } => format!("{column}: {value}"),
            GridGroup {
                label,
                row_count,
                summary,
            } => {
                let rows = format!("{row_count} {}", plural(*row_count, "row", "rows"));
                match summary {
                    Some(summary) if !summary.is_empty() => {
                        format!("Group: {label}, {rows}. Summary: {summary}")
                    }
                    _ => format!("Group: {label}, {rows}"),
                }
            }

            TemplatePickerOpened { count } => match *count {
                0 => "Template picker opened. No templates found. \
                      Add a Markdown file to the configured template folder."
                    .to_owned(),
                1 => "Template picker opened. 1 template available.".to_owned(),
                n => format!("Template picker opened. {n} templates available."),
            },
            TemplateNoteCreated { name, template } => {
                format!("Created {name} from {template}.")
            }

            UnsavedNotesRestored { count } => match count {
                1 => "Restored 1 unsaved note.".to_owned(),
                n => format!("Restored {n} unsaved notes."),
            },
            RestoredNoteChangedOnDisk { name } => format!(
                "{name} changed on disk after its unsaved edits were kept. The edits are \
                 restored; saving will stop and say so before anything is overwritten."
            ),
            RestoredNoteMissingOnDisk { name } => format!(
                "{name} is no longer on disk. Its unsaved edits are restored as a new note."
            ),
            RestoredNoteExistsOnDisk { name } => format!(
                "Another file is now at {name}. Its unsaved edits are restored as a new \
                 note, and saving will not overwrite that file."
            ),
            RestoredNoteRecovered { name } => format!(
                "An unsaved note whose place is no longer in the vault is restored as {name}."
            ),
            UnsavedNotesNotKept { reason } => {
                format!("Your unsaved notes cannot be kept for next time: {reason}.")
            }
            UnsavedNotesNotDiscarded => "Slate could not yet discard the kept copies of your \
                 unsaved notes. If you close anyway, any copies not yet discarded are kept, \
                 and they come back as unsaved notes the next time you open this vault."
                .to_owned(),

            Canvas { event } => event.render(),
            Graph { event } => event.render(),

            HostComposed { text, .. } => text.clone(),
        }
    }
}

impl CanvasA11yEvent {
    /// The urgency this canvas event is spoken at. Exactly mac's
    /// `.error` case is `High` (t0 §1.5: "navigation = polite;
    /// errors/conflicts = assertive"); every other canvas event rode
    /// `.status`/`.confirmation`/`.mode`/`.bulk` and is `Medium`. The
    /// members are listed explicitly because the catch-all below makes
    /// a forgotten one silently polite.
    pub fn priority(&self) -> A11yPriority {
        use CanvasA11yEvent::*;
        match self {
            CanvasModeRejected { .. }
            | CanvasBlocked { .. }
            | CanvasActionFailed { .. }
            | CanvasSaveConflict
            | CanvasFileNotFound { .. } => A11yPriority::High,
            _ => A11yPriority::Medium,
        }
    }

    /// The canonical spoken text — the shipped mac strings, verbatim.
    pub fn render(&self) -> String {
        use CanvasA11yEvent::*;
        match self {
            CanvasMovedTo {
                verbosity,
                kind_label,
                title,
                ordinal_n,
                total_m,
                container,
                connection_count,
                color_name,
                marked,
            } => match verbosity {
                CanvasVerbosity::Terse => title.clone(),
                _ => {
                    let mut parts = vec![
                        card_ref(kind_label, title),
                        format!(
                            "{ordinal_n} of {total_m} in {}",
                            container.as_deref().unwrap_or("canvas")
                        ),
                    ];
                    if matches!(verbosity, CanvasVerbosity::Verbose) {
                        parts.push(format!(
                            "{connection_count} {}",
                            plural(*connection_count, "connection", "connections")
                        ));
                        if let Some(color_name) = color_name {
                            parts.push(color_name.clone());
                        }
                        if *marked {
                            parts.push("marked".to_owned());
                        }
                    }
                    parts.join(", ")
                }
            },
            CanvasGroupEntered { label, count } => format!(
                "Entering group \"{label}\", {count} {}",
                plural(*count, "card", "cards")
            ),
            CanvasGroupLeft { label } => format!("Leaving group \"{label}\""),
            CanvasConnectionTraversed {
                direction,
                kind_label,
                title,
                label,
            } => {
                let phrase = capitalize_first(connection_words(*direction));
                let reference = card_ref(kind_label, title);
                match label {
                    Some(label) => format!("{phrase} {reference}, labelled \"{label}\""),
                    None => format!("{phrase} {reference}"),
                }
            }
            CanvasTracePathEnd { titles } => {
                let tail = format!(
                    "End of path — {} {} visited.",
                    titles.len(),
                    plural_len(titles.len(), "card", "cards")
                );
                if titles.is_empty() {
                    // The `Path: …` clause is omitted when it has no
                    // content, like every other optional clause here —
                    // `Path: . End of path — 0 cards visited.` is not a
                    // sentence. Unreachable from mac (the walk always
                    // seeds with the selected card and returns
                    // `NoOutgoingPath` below two), but the arm is total
                    // over the payload (contract 0a-14).
                    tail
                } else {
                    format!("Path: {}. {tail}", titles.join(", then "))
                }
            }

            CanvasMoveRelative { descs, overlap } => {
                let fix = if descs.is_empty() {
                    "Alone on the canvas".to_owned()
                } else {
                    descs
                        .iter()
                        .enumerate()
                        .map(|(index, desc)| {
                            let phrase = relative_phrase(desc);
                            if index == 0 {
                                capitalize_first(&phrase)
                            } else {
                                phrase
                            }
                        })
                        .collect::<Vec<_>>()
                        .join(", ")
                };
                format!("{fix}{}", overlap_clause(overlap))
            }
            CanvasResizeGeometry {
                preset,
                width,
                height,
                overlap,
            } => {
                let size = match preset {
                    None => format!("{width} by {height}"),
                    Some(CanvasResizePreset::DefaultSize) => {
                        format!("Resized to default size: {width} by {height}")
                    }
                    Some(CanvasResizePreset::FitToContent) => {
                        format!("Resized to fit to content: {width} by {height}")
                    }
                };
                format!("{size}{}", overlap_clause(overlap))
            }
            CanvasResizeClamped => "Minimum size.".to_owned(),

            CanvasModeEntered { mode, object } => format!(
                "{} — {}. {}",
                mode.name(),
                mode_object(object),
                mode.exits()
            ),
            CanvasModeRejected { active_mode } => format!(
                "{} is active. Return to commit or Escape to cancel first.",
                active_mode.name()
            ),
            CanvasModeCommitted { verb, object } => match verb {
                CanvasTransientVerb::Move => format!("Placed {}.", mode_object(object)),
                CanvasTransientVerb::Resize => format!("Resized {}.", mode_object(object)),
            },
            CanvasModeEndedWithoutEffect { mode } => match mode {
                // Connect's "no effect" is a different fact: nothing
                // was chosen, rather than nothing changed.
                CanvasMode::Connect => "Connect ended — no target chosen.".to_owned(),
                _ => format!("{} ended — nothing changed.", mode.verb()),
            },
            CanvasModeCancelled { mode, restoration } => {
                let head = format!("{} cancelled", mode.verb());
                match restoration {
                    CanvasModeRestoration::Unstated => format!("{head}."),
                    CanvasModeRestoration::CardsReturned { count } => {
                        format!("{head} — {} returned.", plural(*count, "card", "cards"))
                    }
                    CanvasModeRestoration::SizeRestored => format!("{head} — size restored."),
                    CanvasModeRestoration::BackAt { title } => {
                        format!("{head} — back at \"{title}\".")
                    }
                }
            }

            CanvasCreated {
                kind_label,
                title,
                relative,
            } => format!(
                "Created {} {}",
                lower_first(&card_ref(kind_label, title)),
                relative_phrase(relative)
            ),
            CanvasFileCreated { name } => format!("Created canvas \"{name}\"."),
            CanvasConnectedCardCreated {
                relative,
                origin_title,
            } => format!(
                "Created connected card {} — connected from \"{origin_title}\".",
                relative_phrase(relative)
            ),
            CanvasConnected {
                from_title,
                to_title,
                label,
            } => match label {
                Some(label) => {
                    format!("Connected \"{from_title}\" to \"{to_title}\", labelled \"{label}\".")
                }
                None => format!("Connected \"{from_title}\" to \"{to_title}\"."),
            },
            CanvasConnectionUpdated { label } => match label {
                Some(label) => format!("Connection updated, labelled \"{label}\"."),
                None => "Connection updated.".to_owned(),
            },
            CanvasMovedIntoGroup { label } => format!("Moved into group \"{label}\"."),
            CanvasRemovedFromGroup { label } => format!("Removed from group \"{label}\"."),
            CanvasColorSet { title, color } => {
                format!("Set \"{title}\" to {}.", spoken_color(color))
            }
            CanvasRenamedGroup { label } => format!("Renamed group to \"{label}\"."),
            CanvasCardUpdated { title } => format!("Updated \"{title}\"."),
            CanvasCardRetargeted { title, path } => {
                format!("\"{title}\" now points at {path}.")
            }
            CanvasCardPlaced {
                verb,
                title,
                relative,
            } => format!(
                "{} \"{title}\" {}.",
                match verb {
                    CanvasPlaceVerb::Moved => "Moved",
                    CanvasPlaceVerb::Duplicated => "Duplicated",
                },
                relative_phrase(relative)
            ),
            CanvasCardAligned {
                title,
                target_title,
            } => format!("Aligned \"{title}\" with \"{target_title}\"."),
            CanvasConvertedToNote { path } => {
                format!("Converted to note {path}. The card now points at it.")
            }

            CanvasDeleted {
                target,
                verbosity,
                undo_chord,
            } => {
                let body = match target {
                    CanvasDeleteTarget::Card { kind_label, title } => {
                        format!("Deleted {}", card_ref(kind_label, title))
                    }
                    CanvasDeleteTarget::Group { label } => {
                        format!("Ungrouped {} — cards kept", card_ref("group", label))
                    }
                    CanvasDeleteTarget::Cards { count } => {
                        format!("Deleted {}", counted(*count, "card", "cards"))
                    }
                    CanvasDeleteTarget::Connection {
                        direction,
                        other_title,
                        label,
                    } => {
                        let preposition = match direction {
                            EdgeDirection::Outgoing => "to",
                            EdgeDirection::Incoming => "from",
                            EdgeDirection::Bidirectional | EdgeDirection::Undirected => "with",
                        };
                        match label {
                            Some(label) => format!(
                                "Deleted connection {preposition} \"{other_title}\", \
                                 labelled \"{label}\""
                            ),
                            None => {
                                format!("Deleted connection {preposition} \"{other_title}\"")
                            }
                        }
                    }
                };
                match verbosity {
                    // The undo hint rides at standard+ (t0 §1.3);
                    // terse users asked for minimum chrome.
                    CanvasVerbosity::Terse => body,
                    _ => format!("{body} — {undo_chord} to undo"),
                }
            }

            CanvasBulkMoved { count, relative } => format!(
                "Moved {count} {} {}.",
                plural(*count, "card", "cards"),
                relative_phrase(relative)
            ),
            CanvasBulkColorSet { count, color } => format!(
                "Set {} to {}.",
                counted(*count, "card", "cards"),
                spoken_color(color)
            ),
            CanvasGrouped { count, label } => format!(
                "Grouped {} into \"{label}\".",
                counted(*count, "card", "cards")
            ),
            CanvasBulkDuplicated { count } => format!(
                "Duplicated {count} {} — one undo restores.",
                plural(*count, "card", "cards")
            ),

            CanvasMarkToggled {
                marked,
                title,
                count,
            } => format!(
                "{} \"{title}\". {count} marked.",
                if *marked { "Marked" } else { "Unmarked" }
            ),
            CanvasMarksCleared { count } => {
                if *count == 0 {
                    "No marks.".to_owned()
                } else {
                    format!("Cleared {}.", counted(*count, "mark", "marks"))
                }
            }

            CanvasFilterCount { matched } => {
                format!("{matched} {} match.", plural(*matched, "card", "cards"))
            }
            CanvasFilterCleared { total } => {
                format!("Filter cleared — {}.", counted(*total, "card", "cards"))
            }

            CanvasZoom { context, percent } => match context {
                None => format!("Zoom {percent} percent."),
                Some(CanvasZoomContext::FitCanvas) => {
                    format!("Fit canvas. Zoom {percent} percent.")
                }
                Some(CanvasZoomContext::ZoomedToSelection) => {
                    format!("Zoomed to selection. Zoom {percent} percent.")
                }
            },
            CanvasFollowSelectionToggled { following } => if *following {
                "Viewport follows selection."
            } else {
                "Viewport stays put."
            }
            .to_owned(),
            CanvasViewportNoPane => "No canvas view to act on.".to_owned(),
            CanvasSurfaceShown { surface } => format!(
                "Canvas {} view.",
                match surface {
                    CanvasSurfaceKind::Outline => "outline",
                    CanvasSurfaceKind::Table => "table",
                    CanvasSurfaceKind::Visual => "visual",
                }
            ),

            CanvasHistoryApplied { verb, name } => format!("{}: {name}", verb.past()),
            CanvasUndoMenuTitle { verb, name } => {
                if name.is_empty() {
                    verb.base().to_owned()
                } else {
                    format!("{} {}", verb.base(), capitalize_first(name))
                }
            }
            CanvasHistoryQuarantinedTitle { verb } => {
                format!("{} unavailable — canvas changed on disk", verb.base())
            }

            CanvasStatus { note } => match note {
                CanvasStatusNote::NothingSelected => "Nothing selected.".to_owned(),
                CanvasStatusNote::NoMarks => "No marks.".to_owned(),
                CanvasStatusNote::NotAGroup => "Not a group.".to_owned(),
                CanvasStatusNote::NotATextCard => "Not a text card.".to_owned(),
                CanvasStatusNote::NotAFileCard => "Not a file card.".to_owned(),
                CanvasStatusNote::NoGroups => "This canvas has no groups.".to_owned(),
                CanvasStatusNote::NoNotesInVault => "This vault has no notes yet.".to_owned(),
                CanvasStatusNote::NoMediaInVault => "This vault has no media files.".to_owned(),
                CanvasStatusNote::NoFilesToPointAt => {
                    "This vault has no files to point at.".to_owned()
                }
                CanvasStatusNote::OnlyTextCardsConvert => {
                    "Only text cards convert to notes.".to_owned()
                }
                CanvasStatusNote::NoConnections => {
                    "The selected card has no connections.".to_owned()
                }
                CanvasStatusNote::PickOutsideMovingSet => {
                    "Pick a card outside the moving set.".to_owned()
                }
                CanvasStatusNote::PickDifferentTarget => {
                    "Pick a different card to connect to.".to_owned()
                }
                CanvasStatusNote::NoChanges => "No changes.".to_owned(),
                CanvasStatusNote::NotReadable => "Canvas is not readable.".to_owned(),
                CanvasStatusNote::Empty => "Canvas is empty.".to_owned(),
                CanvasStatusNote::EndOfCanvas => "End of canvas.".to_owned(),
                CanvasStatusNote::StartOfCanvas => "Start of canvas.".to_owned(),
                CanvasStatusNote::AtCanvasLevel => "At canvas level.".to_owned(),
                CanvasStatusNote::NoCardsMatchFilter => "No cards match the filter.".to_owned(),
                CanvasStatusNote::NothingToUndo => "Nothing to undo.".to_owned(),
                CanvasStatusNote::NothingToRedo => "Nothing to redo.".to_owned(),
                CanvasStatusNote::GroupIsEmpty { label } => {
                    format!("Group \"{label}\" is empty.")
                }
                CanvasStatusNote::NoOutgoingPath { title } => {
                    format!("No outgoing path from \"{title}\".")
                }
                CanvasStatusNote::NotInAGroup { title } => {
                    format!("\"{title}\" is not in a group.")
                }
                CanvasStatusNote::NoConnection { forward, ordinal } => {
                    let base = if *forward {
                        "No outgoing connection"
                    } else {
                        "No incoming connection"
                    };
                    match ordinal {
                        Some(ordinal) => format!("{base} {ordinal}."),
                        None => format!("{base}."),
                    }
                }
                CanvasStatusNote::Reopening => {
                    "This canvas is reopening. Try again in a moment.".to_owned()
                }
                CanvasStatusNote::Loading => {
                    "This canvas is loading. Try again in a moment.".to_owned()
                }
            },
            CanvasBlocked { reason } => match reason {
                CanvasBlockedReason::ModeBusy => {
                    "A move or resize is in progress. Return to place it or Escape to \
                     cancel first."
                        .to_owned()
                }
                CanvasBlockedReason::UndoBlocked => {
                    "Undo blocked: the canvas changed on disk. Reload it and try again.".to_owned()
                }
                CanvasBlockedReason::RedoBlocked => {
                    "Redo blocked: the canvas changed on disk. Reload it and try again.".to_owned()
                }
                CanvasBlockedReason::UndoQuarantined => {
                    "Undo unavailable: the canvas changed on disk, and this entry \
                     applies to an earlier revision."
                        .to_owned()
                }
                CanvasBlockedReason::RedoQuarantined => {
                    "Redo unavailable: the canvas changed on disk, and this entry \
                     applies to an earlier revision."
                        .to_owned()
                }
                CanvasBlockedReason::LinkOpenFailed => "The link could not be opened.".to_owned(),
                CanvasBlockedReason::AlignWouldOverlap => {
                    "Aligning would overlap another card — not moved.".to_owned()
                }
                CanvasBlockedReason::NotAUrl => "That doesn't look like a URL.".to_owned(),
                CanvasBlockedReason::CardTextUnreadable => {
                    "The card's text could not be read.".to_owned()
                }
                CanvasBlockedReason::NotePathMustEndInMd => {
                    "The note path must end in .md.".to_owned()
                }
                CanvasBlockedReason::NoFreeSpaceInGroup { label } => {
                    format!("No free space inside \"{label}\".")
                }
                CanvasBlockedReason::NotePathExists { path, on_disk } => {
                    if *on_disk {
                        format!("{path} already exists on disk. Pick another name.")
                    } else {
                        format!("{path} already exists. Pick another name.")
                    }
                }
                CanvasBlockedReason::NoteReadFailed { message } => {
                    format!("Could not read the card text: {message}")
                }
                CanvasBlockedReason::NoteCreateFailed { path, message } => {
                    format!("Could not create {path}: {message}")
                }
                CanvasBlockedReason::NoteRetargetFailed { path, message } => {
                    format!("Created {path}, but could not retarget the card: {message}")
                }
                CanvasBlockedReason::HeadingNotFound { heading, filename } => {
                    format!("Heading {heading} was not found in {filename}.")
                }
                CanvasBlockedReason::ReopenFailed { message } => format!(
                    "Canvas could not be reopened. The previous snapshot is read-only. \
                     {message}"
                ),
                CanvasBlockedReason::FileTypeNotOpenable { target } => {
                    format!(
                        "{target} is not a note or media file, so it was not opened from the canvas."
                    )
                }
            },
            CanvasActionFailed { action, detail } => {
                format!("{} failed: {detail}", action.verb())
            }
            CanvasSaveConflict => {
                "The canvas changed on disk. Reload it to continue — your action was \
                 not applied."
                    .to_owned()
            }
            CanvasFileNotFound { target } => {
                format!("{target} is missing from the vault. Use Locate File to repoint this card.")
            }
            CanvasOpened { title, target } => match target {
                CanvasOpenTarget::DefaultApp => {
                    format!("Opened {title} in its default app.")
                }
                CanvasOpenTarget::Browser => format!("Opened {title} in your browser."),
            },

            CanvasMutationRefused { reason } => match reason {
                CanvasMutationRefusal::Opening => {
                    "This canvas is still opening. Wait for it to finish before making \
                     changes."
                }
                CanvasMutationRefusal::Reopening => {
                    "This canvas is reopening. Wait for it to finish before making changes."
                }
                CanvasMutationRefusal::RetargetFailed => {
                    "This canvas could not be reopened. Choose Retry before making changes."
                }
                CanvasMutationRefusal::Unavailable => {
                    "This canvas is no longer available. Copy any draft before closing."
                }
                CanvasMutationRefusal::ReadOnly => {
                    "This canvas is read-only because it could not be opened safely."
                }
                CanvasMutationRefusal::CardEditorUnavailable => {
                    "This canvas is no longer available. Copy your draft before closing \
                     the editor."
                }
                CanvasMutationRefusal::RefreshPending => {
                    "Your last change is saved but not shown yet. Refresh to see it \
                     before making more changes."
                }
            }
            .to_owned(),

            CanvasLoadedDegraded { skipped } => format!(
                "Canvas loaded. {skipped} unsupported {} are preserved in the file but \
                 not shown.",
                plural(*skipped, "item", "items")
            ),
            CanvasLoadedReadOnly { available } => format!(
                "Canvas opened read-only. {} available to inspect. \
                 Repair the file and retry to edit.",
                counted(*available, "card", "cards")
            ),
            CanvasEmptyOnboarding {
                new_card_chord,
                palette_chord,
            } => format!(
                "Canvas is empty. Press {new_card_chord} to create your first card. \
                 Every other canvas action is in the Command Palette, {palette_chord}."
            ),
            CanvasWhereAmI {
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
            } => {
                let mut parts = vec![card_ref(kind_label, title)];
                parts.push(if group_path.is_empty() {
                    "at canvas level".to_owned()
                } else {
                    format!("in {}", group_path.join(" › "))
                });
                parts.push(format!("{ordinal_n} of {total_m}"));
                parts.push(format!(
                    "{connection_count} {} ({in_count} in, {out_count} out)",
                    plural(*connection_count, "connection", "connections")
                ));
                if let Some(color_name) = color_name {
                    parts.push(color_name.clone());
                }
                if *marked {
                    parts.push("marked".to_owned());
                }
                if let Some(mode) = mode {
                    parts.push(mode.name().to_owned());
                }
                if let CanvasFilterState::Active { matched, total } = filter {
                    parts.push(format!("{matched} of {total} shown"));
                }
                parts.join(", ")
            }
        }
    }
}

/// True when `haystack` already speaks `field` as a COMPLETE row
/// field — case-folded, bounded on each side by the start/end of the
/// description or a field separator (`.`/`,`/`;`, one optional space
/// before). A plain substring hit is NOT dedup: "Status: Open" must
/// not vanish into "Substatus: Opening" (mid-word) or "Status: Open
/// Questions remain" (the row's actual value keeps going) — both
/// adversarial round-1 findings.
fn contains_field(haystack: &str, field: &str) -> bool {
    let haystack = haystack.to_lowercase();
    let field = field.to_lowercase();
    if field.is_empty() {
        return true;
    }
    haystack.match_indices(&field).any(|(begin, matched)| {
        let end = begin + matched.len();
        let before = haystack[..begin].trim_end();
        let after = &haystack[end..];
        (before.is_empty() || before.ends_with(['.', ',', ';']))
            && (after.is_empty() || after.starts_with(['.', ',', ';']))
    })
}

/// `lead`, then carried text closed as a sentence (W7-7, #1251). An
/// embed resolver's reason arrives with or without its own terminal
/// punctuation ("Target not found: X" has none, the depth notice ends in
/// a period), and so does an authored title, so the template closes the
/// sentence only when the text has not: never "..", and the lead alone
/// for an empty text rather than a dangling separator.
fn lead_then_sentence(lead: &str, text: &str) -> String {
    let text = text.trim();
    if text.is_empty() {
        lead.to_owned()
    } else if text.ends_with(['.', '?', '!', '…']) {
        format!("{lead} {text}")
    } else {
        format!("{lead} {text}.")
    }
}

/// "Saved, but not indexed yet: <reason>. It will appear after the next
/// scan." (plan 47 CB-14, #1660, #1395): the reason closed as a sentence
/// once, and a blank one drops the colon. `vault_error_detail`'s
/// `SavedButUnindexed` arm and `A11yEvent::TaskToggledUnindexed` both render
/// it, so the save detail and the landed toggle cannot read differently.
fn saved_but_unindexed(reason: &str) -> String {
    let saved = if reason.trim().is_empty() {
        "Saved, but not indexed yet.".to_owned()
    } else {
        lead_then_sentence("Saved, but not indexed yet:", reason)
    };
    format!("{saved} It will appear after the next scan.")
}

/// The innermost error's own message in a `SavedButUnindexed` detail (plan
/// 47 CB-14, the lead's ruling on owner decision CD8's sentence). Core
/// flattens the failed step's error with `to_string()` where it creates the
/// error (`save_text_locked_checked`), so an index failure's detail reads
/// "database error: sqlite error: database is locked". This drops, from the
/// start and repeatedly, exactly the Display wrappers core puts in front of
/// an inner error: `VaultError::Io`'s, `VaultError::Db`'s and
/// `DbError::Sqlite`'s. Only the landed toggle's sentence uses it; every
/// other reader of the detail, `vault_error_detail` included, keeps it
/// verbatim.
fn innermost_error_message(detail: &str) -> &str {
    const WRAPPERS: [&str; 3] = ["io error: ", "database error: ", "sqlite error: "];
    let mut text = detail.trim_start();
    while let Some(inner) = WRAPPERS
        .iter()
        .find_map(|wrapper| text.strip_prefix(wrapper))
    {
        text = inner;
    }
    text
}

/// What a resolved embed card shows (#1278): the resolution's kind and
/// the fields that identify it — never its content and never a title. A
/// host hands this back to core, which words the card title from it
/// ([`resolved_embed_title`]) for the announcement, the visible card
/// header and its UIA name alike, in the preview and the reading view.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ResolvedEmbed {
    /// A whole note (`![[note]]`).
    Note { target_path: String },
    /// One heading's section (`![[note#Heading]]`); `heading` is the
    /// resolved heading's text.
    Section {
        target_path: String,
        heading: String,
    },
    /// One block (`![[note#^block]]`).
    Block { target_path: String },
    /// An image; `alt` is the authored alt text, if any. The path and alt
    /// are the semantic data — the "image descriptor" the title shows (the
    /// trimmed alt, else the file name) is core's rendering of them.
    Image {
        target_path: String,
        alt: Option<String>,
    },
    /// A `.base` file ([`embed_target_kind`], #1288): every card names its
    /// real kind, not "note"; the reading view's card for it is the layered
    /// summary of Bases contract C10.
    Base { target_path: String },
}

/// The display ceiling for AUTHORED text inside a card title (a heading,
/// an image's alt): a megabyte heading must not become a megabyte
/// announcement or UIA name. Paths are vault paths and stay whole.
const MAX_TITLE_FIELD_CHARS: usize = 4096;

fn bound_display_text(value: &str) -> std::borrow::Cow<'_, str> {
    match value.char_indices().nth(MAX_TITLE_FIELD_CHARS) {
        None => std::borrow::Cow::Borrowed(value),
        Some((cut, _)) => std::borrow::Cow::Owned(format!("{}\u{2026}", &value[..cut])),
    }
}

/// The last component of a vault path, on either separator.
fn path_file_name(target_path: &str) -> &str {
    target_path
        .rsplit(['/', '\\'])
        .next()
        .unwrap_or(target_path)
}

/// The card title of a resolved embed (#1278): mac `EmbedView`'s label
/// shapes, rendered here so the Windows host composes none of them. An
/// image is named by its trimmed alt text, or its file name when there is
/// none (mac audits #196/#198/#419). A base is named by its file name
/// without the extension (mac `BaseEmbedDocument`'s label; a leading dot is
/// not an extension).
pub fn resolved_embed_title(resolved: &ResolvedEmbed) -> String {
    match resolved {
        ResolvedEmbed::Note { target_path } => format!("Embedded note: {target_path}"),
        ResolvedEmbed::Section {
            target_path,
            heading,
        } => format!(
            "Embedded section: {} from {target_path}",
            bound_display_text(heading)
        ),
        ResolvedEmbed::Block { target_path } => format!("Embedded block from {target_path}"),
        ResolvedEmbed::Image { target_path, alt } => {
            match alt.as_deref().map(str::trim).filter(|alt| !alt.is_empty()) {
                Some(alt) => format!("Embedded image: {}", bound_display_text(alt)),
                None => format!("Embedded image: {}", path_file_name(target_path)),
            }
        }
        ResolvedEmbed::Base { target_path } => {
            let file_name = path_file_name(target_path);
            let name = match file_name.rfind('.') {
                Some(dot) if dot > 0 => &file_name[..dot],
                _ => file_name,
            };
            format!("Embedded base: {name}")
        }
    }
}

/// What an embed's resolved target is, for the card that titles it
/// (#1288): a `.base` file is a base (mac `BaseEmbedDocument`'s rule), never
/// a note, and every other target is a note. A host that resolved a whole
/// file asks this before it hands core a [`ResolvedEmbed`], so the preview,
/// its UIA name, the embeds leaf and the reading view agree.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EmbedTargetKind {
    Note,
    Base,
}

/// The kind of an embed's resolved target (#1288), by the scanner's own
/// extension rule (`session::classify_path`, case-folded), so a host and
/// the index never disagree on what a base is.
pub fn embed_target_kind(target_path: &str) -> EmbedTargetKind {
    match crate::session::classify_path(target_path).1.as_deref() {
        Some("base") => EmbedTargetKind::Base,
        _ => EmbedTargetKind::Note,
    }
}

/// Why an embed preview has nothing to show, from the resolver's own
/// reason (W7-7, #1251). The wording is the preview card's shipped copy,
/// moved here so the host passes the reason and never a sentence; the
/// match is exhaustive, so a reason core gains cannot reach speech
/// unphrased.
fn embed_unavailable_reason(reason: &EmbedUnresolvedReason) -> String {
    match reason {
        EmbedUnresolvedReason::TargetNotFound { target } => {
            format!("Target not found: {target}")
        }
        EmbedUnresolvedReason::HeadingNotFound {
            target_path,
            heading,
        } => format!("Heading not found: {heading} in {target_path}"),
        EmbedUnresolvedReason::BlockNotFound {
            target_path,
            block_id,
        } => format!("Block not found: {block_id} in {target_path}"),
        EmbedUnresolvedReason::DepthLimitReached => "Nested embed depth limit reached.".to_owned(),
        // An error with no message (an exception whose message is empty)
        // is core's own sentence, never "Could not read embed:.".
        EmbedUnresolvedReason::ReadError { message } => match message.trim() {
            "" => "Could not read embed.".to_owned(),
            message => format!("Could not read embed: {message}"),
        },
    }
}

/// Why a Windows vault does not open when its folder's volume answers
/// neither identity read (plan 44 WB-28, WD24): core's copy, carried in a
/// `VaultError::Io` whose message crosses the FFI verbatim, so the host
/// speaks it through `vault_error_detail` with no corpus or event change.
pub const VAULT_ROOT_IDENTITY_UNAVAILABLE: &str = "This folder's file system gives Slate no file identity for it, so Slate cannot keep the vault anchored to it.";

/// What a reader hears when core's full-text index refuses a search as a
/// query (the owner, 2026-11-20: "Plain words. Please change it."): an
/// operator with nothing to join, a quote left open, or a symbol the query
/// syntax refuses (`#`, an apostrophe, a period) or reads as an operator (a
/// colon or a hyphen, read as a column filter).
/// It completes the lead it lands after ("Search error: ",
/// "file.matches: ") and never restates the failure. Core's copy, carried
/// in a `VaultError::InvalidQuery` whose message crosses the FFI verbatim,
/// so a host speaks it through `vault_error_detail` with no corpus or
/// event change, as [`VAULT_ROOT_IDENTITY_UNAVAILABLE`]'s is.
pub const SEARCH_QUERY_UNREADABLE: &str = "Check the quotes, symbols and operators in your search.";

/// Why a rename that changes only the case of a name was not made (plan 47
/// CB-13, #1727, owner decision CD7): the volume reported the rename as done
/// and kept the old spelling, as FAT32 and exFAT have been seen to. `stored`
/// is the name the volume holds, as read back, and `requested` is the name
/// asked for. A folder's refusal uses the same sentence with the folder's
/// names. Core's copy, carried in a `VaultError::InvalidArgument` whose
/// message crosses the FFI verbatim, so the host speaks it through
/// `vault_error_detail` with no corpus or event change, as
/// [`VAULT_ROOT_IDENTITY_UNAVAILABLE`]'s is.
pub fn case_only_rename_refused(stored: &str, requested: &str) -> String {
    format!(
        "This drive keeps the capitalization a file was created with, \
         so {stored} was not renamed to {requested}."
    )
}

/// Why hot exit keeps nothing for a vault, or failed this time (plan 44
/// WB-29a §4): the `reason` of [`A11yEvent::UnsavedNotesNotKept`],
/// completing "Your unsaved notes cannot be kept for next time: …".
pub const HOT_EXIT_REASON_WEAK_ROOT: &str =
    "this folder's file system cannot keep a lasting identity for the vault";
pub const HOT_EXIT_REASON_REMOTE: &str = "this vault is on a network drive";
pub const HOT_EXIT_REASON_ENTRY_TOO_LARGE: &str = "a note is larger than the 8 MB the store keeps";
pub const HOT_EXIT_REASON_VAULT_FULL: &str = "the store for this vault is full";
pub const HOT_EXIT_REASON_TOO_MANY_VAULTS: &str = "the store holds notes for too many vaults";
pub const HOT_EXIT_REASON_STORE_UNWRITABLE: &str = "the store could not be written";
pub const HOT_EXIT_REASON_DAMAGED: &str = "the store's records for this vault are damaged";
pub const HOT_EXIT_REASON_TIMED_OUT: &str = "saving them took longer than 4 seconds";
/// Plan 44 WB-29 §7: the host's own reasons.
pub const HOT_EXIT_REASON_TAKEN_OVER: &str =
    "Slate no longer holds the kept copy of one of these notes";
pub const HOT_EXIT_REASON_DISCARD_PENDING: &str =
    "an earlier discard of the kept copies has not finished";
pub const HOT_EXIT_REASON_DISCARDED: &str = "you chose to discard them";
pub const HOT_EXIT_REASON_HELD_ELSEWHERE: &str =
    "another Slate window is still using this vault's kept copies";
pub const HOT_EXIT_REASON_EARLIER_WORK_PENDING: &str =
    "Slate is still finishing earlier work on this vault's kept copies";
/// Plan 43 PR 29 §4: a quit or switch with a draft that is not a tab
/// buffer (a property draft, a note recovered from the Trash) keeps the
/// prompt, since only tab buffers are kept.
pub const HOT_EXIT_REASON_DRAFTS_NOT_KEPT: &str =
    "unsaved property changes and notes recovered from the Trash are not kept";

/// The discard-pending prompt's choices (plan 44 WB-29 §4, §7; owner call
/// D-1): its message is [`A11yEvent::UnsavedNotesNotDiscarded`].
pub const HOT_EXIT_CHOICE_TRY_AGAIN: &str = "Try again";
pub const HOT_EXIT_CHOICE_CLOSE_KEEPING_COPIES: &str = "Close and keep the copies";
pub const HOT_EXIT_CHOICE_CANCEL: &str = "Cancel";
/// For a host whose dialog cannot relabel its buttons (Windows'
/// Yes/No/Cancel message box).
pub const HOT_EXIT_CHOICES_YES_NO_CANCEL: &str = "Choose Yes to try again, No to close and keep the \
     copies, or Cancel to keep the vault open.";

/// A vault error as the detail a person hears or reads (W7-7, #1249):
/// the words of mac's `humanReadableVaultError`, arm for arm, rendered
/// here so the Windows host spells none of them (mac keeps its own copy
/// until it adopts this). A host that catches an error hands it back
/// through the FFI (`vault_error_detail`) and speaks or shows the text it
/// gets, never the binding's field dump ("@message=…"). `Io` and `Db`
/// are the inner error's own text, which is what the FFI flattens them to
/// at the boundary. The match is exhaustive, so a variant core gains
/// cannot reach a host unphrased.
pub fn vault_error_detail(error: &VaultError) -> String {
    match error {
        VaultError::Io(error) => error.to_string(),
        VaultError::Db(error) => error.to_string(),
        VaultError::Trash { message }
        | VaultError::InvalidQuery { message }
        | VaultError::InvalidArgument { message }
        | VaultError::TrashConfirmationChanged { message }
        | VaultError::StructuralMutationIncomplete { message, .. } => message.clone(),
        VaultError::InvalidPath { path, reason } => format!("Invalid path {path}: {reason}"),
        VaultError::Cancelled => "Operation cancelled.".to_owned(),
        VaultError::InvalidUtf8 { path } => format!("File at {path} is not valid UTF-8."),
        VaultError::FileTooLarge { path, size } => format!(
            "File at {path} is {size} bytes \u{2014} larger than this build's refuse threshold."
        ),
        VaultError::Unsupported { feature } => format!("{feature} is not implemented yet."),
        VaultError::WriteConflict { .. } => "File changed externally.".to_owned(),
        VaultError::SavedButUnindexed { detail, .. } => saved_but_unindexed(detail),
        VaultError::HistoryUnavailable { path, .. } => {
            format!("History for {path} is unavailable: it failed an integrity check.")
        }
        VaultError::MalformedFrontmatter { path, reason } => {
            format!("Frontmatter at {path} is malformed: {reason}.")
        }
        VaultError::BibSourceUnreadable { path, reason } => {
            format!("Bibliography source {path} couldn't be opened: {reason}.")
        }
        VaultError::CslStyleUnreadable { path, reason } => {
            format!("Citation style {path} couldn't be loaded: {reason}.")
        }
        VaultError::PrefsUnreadable { path, reason } => {
            format!("Preferences file {path} couldn't be loaded: {reason}.")
        }
        VaultError::DestinationExists { path } => {
            format!("Something named {path} already exists there.")
        }
    }
}

/// The detail of a save the Windows host refused before it reached core
/// (W7-7, #1249): its editor produced no verified snapshot of the text —
/// the buffer integrity check failed, or the text kept changing while it
/// was being verified. Worded here like every other failed save's detail,
/// so the host passes it to `NoteSaveBlocked` and composes none of it.
pub fn editor_integrity_detail() -> String {
    "The editor's text failed its integrity check.".to_owned()
}

/// en-US count noun (this vocabulary is V1 English; #264 owns l10n).
/// Delegates so the singular-at-exactly-one rule has one definition;
/// the count is interpolated by the caller and stays ungrouped here.
fn plural<'a>(count: u32, one: &'a str, many: &'a str) -> &'a str {
    plural_u64(u64::from(count), one, many)
}

fn plural_u64<'a>(count: u64, one: &'a str, many: &'a str) -> &'a str {
    crate::sidebar_filter::noun(count, one, many)
}

/// The same rule over a COLLECTION LENGTH. Every count payload in this
/// vocabulary is a `u32`, but the arms that speak the size of a `Vec`
/// hold a `usize`; routing them here keeps the singular/plural rule at
/// one definition instead of casting (or hand-branching) at the site.
fn plural_len<'a>(len: usize, one: &'a str, many: &'a str) -> &'a str {
    crate::sidebar_filter::noun(len as u64, one, many)
}

/// The spoken name of a colour a host just wrote, or the literal
/// `no color` for the clear-colour arm. One line, but it is the whole
/// point of the typed `Option<CanvasColor>` payload: the preset table
/// lives in [`canvas::color_name`] and nowhere else, on either host.
fn spoken_color(color: &Option<CanvasColor>) -> String {
    match color {
        Some(color) => crate::canvas::color_name(color),
        None => "no color".to_owned(),
    }
}

/// A grouped count plus its noun (`"3 cards"`, `"1,024 cards"`). The
/// canvas templates that mac built with `CountCopy.counted` route here
/// instead: `CountCopy` deliberately does NOT group thousands, so the
/// two spellings diverge at ≥ 1000 and core's grouping wins (contracts
/// doc 0a-D6).
fn counted(count: u32, one: &str, many: &str) -> String {
    crate::sidebar_filter::count_noun(count as u64, one, many)
}

/// The words a connection is read in, from one endpoint's side: shared by
/// the walk's [`CanvasA11yEvent::CanvasConnectionTraversed`] and the board's
/// edge names ([`canvas_edge_phrase`]), so the two never drift apart.
fn connection_words(direction: EdgeDirection) -> &'static str {
    match direction {
        EdgeDirection::Outgoing => "connects to",
        EdgeDirection::Incoming => "connected from",
        EdgeDirection::Bidirectional | EdgeDirection::Undirected => "linked with",
    }
}

/// A labelled edge's name on the visual board (contract 34 D5, #1277): the
/// connection walk's sentence with BOTH endpoints, since the board has no
/// current card — `{from} connects to {to}, labelled "{label}"`, the
/// direction read from the from-node's side. The model makes it unique.
pub(crate) fn canvas_edge_phrase(
    from_kind: &str,
    from_name: &str,
    direction: EdgeDirection,
    to_kind: &str,
    to_name: &str,
    label: &str,
) -> String {
    format!(
        "{} {} {}, labelled \"{label}\"",
        card_ref(from_kind, from_name),
        connection_words(direction),
        card_ref(to_kind, to_name),
    )
}

/// The t0 §1.1 card reference: `Group "label"` for groups,
/// `⟨Kind⟩ card "title"` otherwise. ONE definition — mac spelled it in
/// `CanvasCardRef.phrase`, again (unquoted) in the renderer's peer
/// names, and again (with a hardcoded kind) in the outline's
/// connection rows, and the three drifted.
fn card_ref(kind_label: &str, title: &str) -> String {
    if kind_label == "group" {
        format!("Group \"{title}\"")
    } else {
        format!("{} card \"{title}\"", capitalize_first(kind_label))
    }
}

/// Upper-cases the LEADING character only — canvas payloads embed
/// user-typed titles that must pass through verbatim.
fn capitalize_first(text: &str) -> String {
    let mut chars = text.chars();
    match chars.next() {
        Some(first) => first.to_uppercase().collect::<String>() + chars.as_str(),
        None => String::new(),
    }
}

/// The inverse, for a card reference used mid-sentence
/// (`Created text card "X" …`).
fn lower_first(text: &str) -> String {
    let mut chars = text.chars();
    match chars.next() {
        Some(first) => first.to_lowercase().collect::<String>() + chars.as_str(),
        None => String::new(),
    }
}

/// Core's own placement description, spoken. Lower-case because every
/// shipped template places it mid-sentence; the move-mode narration
/// capitalises its leading phrase itself.
fn relative_phrase(relative: &RelativeDesc) -> String {
    match relative {
        RelativeDesc::Below(anchor) => format!("below \"{anchor}\""),
        RelativeDesc::RightOf(anchor) => format!("right of \"{anchor}\""),
        RelativeDesc::Above(anchor) => format!("above \"{anchor}\""),
        RelativeDesc::LeftOf(anchor) => format!("left of \"{anchor}\""),
        RelativeDesc::AtOrigin => "at the canvas origin".to_owned(),
    }
}

/// The overlap clause a transient geometry line carries (t4 G20). It
/// is a suffix, never a sentence of its own.
fn overlap_clause(overlap: &Option<CanvasOverlapTransition>) -> &'static str {
    match overlap {
        None => "",
        Some(CanvasOverlapTransition::Onset) => ". Overlapping another card",
        Some(CanvasOverlapTransition::Cleared) => ". Clear of overlaps",
    }
}

/// The object clause of a mode announcement (t0 §2 M1).
fn mode_object(object: &CanvasModeObject) -> String {
    match object {
        CanvasModeObject::Card { title } => format!("\"{title}\""),
        CanvasModeObject::Cards { count } => {
            format!("{count} {}", plural(*count, "card", "cards"))
        }
    }
}

// ---------------------------------------------------------------------------
// Graph announcement vocabulary (W6-2 PR 0a, #746 — Milestone P copy,
// P1 §"VoiceOver copy", P2-3/P2-4). The grammar used to live in Swift:
// a 239-line `GraphAnnouncer` whose five cases were three free-text
// passthroughs, plus three text-taking posters outside the event type
// and two summaries composed in `session.rs`. It moves here verbatim so
// both hosts speak one graph (contracts doc `35_graph_contracts.md` PR
// 0a). The enums below are the CLOSED parameter sets the templates
// switch on; open-ended payload (labels, file names, OS error detail,
// the name-filter needle, counts and percents) stays `String`/number,
// and no variant carries a whole sentence (0a-1).
//
// The graph family's coalescing classes are listed with the canvas's
// in the ONE class-key list above (0a-9): `navigation` =
// [`GraphA11yEvent::GraphRow`], `filter` = [`GraphA11yEvent::GraphFilterCount`],
// `forceValue` = [`GraphA11yEvent::GraphForceValue`], `settle` =
// [`GraphA11yEvent::GraphLayoutSettled`]; a `High` graph event flushes
// and drops every pending class.

/// The neighbour content speaks this many labels before it counts the
/// rest (P2-3 — "first 10 unique, then and k more"). Core's since W6-2
/// PR 0a: the host hands over the full visible list and never applies
/// the cap itself (contracts doc 0a-2b).
pub const GRAPH_NEIGHBOR_LABEL_CAP: usize = 10;

/// Graph announcement verbosity (P1 §"VoiceOver copy"; t0 §1.2). Its
/// own enum, not an alias of [`CanvasVerbosity`]: P intends the graph's
/// level in the vault file and the canvas's on the device (contracts
/// doc 0aD-2). A PARAMETER on the one family whose template varies —
/// [`GraphA11yEvent::GraphRow`] — never module state (0a-5).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GraphVerbosity {
    Terse,
    Standard,
    Verbose,
}

/// A graph node's row copy — P1's normative template data, carried by
/// the row-focus event and by Where-am-I's selection. Fields come
/// straight from a `GraphNode`; the host never re-derives labels or
/// counts (R-D). `kind` reuses `graph::NodeKind` (0aD-4) — a ghost is
/// phrased by `references`, notes and attachments by their degrees.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct GraphRowCopy {
    pub label: String,
    pub kind: crate::graph::NodeKind,
    pub in_links: u32,
    pub out_links: u32,
    /// Ghosts only: the inbound reference count.
    pub references: u32,
    /// True when the focused relationship is an embed (`![[…]]`).
    pub embed: bool,
}

/// What a preset announces (P1-3 normative copy): the shown count for
/// orphans and unresolved, the top row for most-linked — or the empty
/// case. Each arm carries only its own fields, so no combination the
/// template cannot render exists (0a-2b).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum GraphPresetOutcome {
    Orphans { count: u64 },
    Unresolved { count: u64 },
    MostLinked { label: String, in_links: u32 },
    NoNotesToRank,
}

/// The four Obsidian-parity force sliders, named as mac speaks them
/// (P2-4 finding 8; `forcesChangePhrase`).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GraphForceControl {
    Center,
    Repel,
    Link,
    LinkDistance,
}

/// The Graph tab's two projections (U3 toggle pattern; P2-3). Named
/// `GraphSurfaceMode` rather than mac's local `GraphTabMode`, which
/// Task 0a-2 deletes in this enum's favour (0a-18).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GraphSurfaceMode {
    Table,
    Diagram,
}

/// Where-am-I's selection clause: the selected node's row copy and
/// component, or none. `NoSelection` rather than `None` so the
/// generated Swift case does not collide with `Optional.none` (the
/// canvas's `Unstated` precedent).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum GraphWhereAmISelection {
    Node { row: GraphRowCopy, component: u32 },
    NoSelection,
}

/// Where-am-I's filter clause — the closed set of HOST-REACHABLE filter
/// states (contracts doc design B(i), 0aD-7). The three toggles of the
/// Normal arm are independent controls (every combination reachable);
/// the unresolved preset is ONE state whose backend flags are implied
/// (attachments hidden, ghosts shown, orphans off) and which any manual
/// toggle clears — so it is an arm, not a fourth flag.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum GraphWhereAmIFilter {
    Normal {
        orphans_only: bool,
        attachments_shown: bool,
        ghosts_shown: bool,
    },
    UnresolvedOnly,
}

/// The graph's polite status sentences — one closed set at one
/// priority. `NoConnections` and `LoadingConnections` are static
/// labels on mac and posted on Windows when the leaf takes focus in
/// that state (contracts doc 0a-D3).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum GraphStatusNote {
    Opened,
    AlreadyOpen,
    ConnectionsPanel,
    NoteCreated { name: String },
    NoConnections,
    LoadingConnections,
}

/// The graph's `High` tier — mac's `.error` case (0a-8). `message` is
/// the host's human-readable error detail, relayed verbatim.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum GraphBlockedReason {
    LoadFailed { message: String },
    ConnectionsLoadFailed { message: String },
    NoteCreateFailed { message: String },
}

/// Everything the graph may say out loud (Milestone P copy), reached
/// through [`A11yEvent::Graph`]. Seventeen variants over eight closed
/// sets plus the reused `graph::NodeKind`; templates are the shipped
/// mac strings moved verbatim (contracts doc 0a-16 records where the P
/// specs differ). `Medium` throughout except [`GraphA11yEvent::GraphBlocked`].
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum GraphA11yEvent {
    // --- Graph: navigation (P1 row copy; `navigation` class) ---
    /// Focus landed on a row — table, Connections leaf, or diagram
    /// node. The one event whose template is a verbosity MATRIX: terse
    /// speaks the bare label; standard and verbose speak the full row
    /// copy ([`graph_row_copy`]).
    GraphRow {
        verbosity: GraphVerbosity,
        row: GraphRowCopy,
    },
    /// The Connections leaf re-rooted on a node: label only — the
    /// authoritative neighbourhood summary follows from the load.
    GraphReRooted {
        label: String,
    },

    // --- Graph: the two summaries (P0-3 normative formats) ---
    /// The whole-graph summary, typed over the counts the session
    /// exports on `GraphSnapshot.summary_counts` and rendered by the
    /// ONE formatter that also fills `audio_summary` (0a-7).
    GraphSnapshotSummary {
        counts: crate::graph::GraphSnapshotCounts,
    },
    /// The neighbourhood summary, likewise over
    /// `GraphNeighborhood.summary_counts`.
    GraphNeighborhoodSummary {
        counts: crate::graph::GraphNeighborhoodCounts,
    },

    // --- Graph: presets, filters, forces, layout (P1-3, P2-4) ---
    GraphPreset {
        outcome: GraphPresetOutcome,
    },
    /// `filter` class; the host's fire-time relevance gate is a host
    /// rule, not an event (0aD-3).
    GraphFilterCount {
        shown: u32,
        total: u32,
    },
    /// `forceValue` class — a drag posts once at its resting value.
    GraphForceValue {
        control: GraphForceControl,
        percent: u32,
    },
    /// `settle` class — its own class so the settled message can
    /// neither cancel nor be cancelled by the value message.
    GraphLayoutSettled,

    // --- Graph: the diagram (P2-3) ---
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
    /// The Where-am-I readback: the selection clause, the zoom, the
    /// filter clause, then the client-side name needle and — under the
    /// unresolved preset — its closing clause. ALWAYS the full row copy
    /// — a recorded correction of mac's terse coupling (0a-6, 0a-D1).
    /// `name_filter` is spoken TRIMMED (Unicode white space at both
    /// ends) and only when non-empty after trimming. The selection's
    /// kind obeys the host's visibility invariant (a Ghost only while
    /// ghosts are shown, an Attachment only while attachments are).
    /// `zoom_percent` is the DIAGRAM's clause and `None` the TABLE's
    /// readback, which has no viewport (W6-2 PR C, 0a-2b as amended by
    /// the owner — CD-24): the clause renders only when present.
    GraphWhereAmI {
        selection: GraphWhereAmISelection,
        zoom_percent: Option<u32>,
        filter: GraphWhereAmIFilter,
        name_filter: Option<String>,
    },
    /// The large-graph tier was entered (P2-3 tier B).
    GraphTierEntered,
    /// LABEL class (0a-14): the tier-B summary element's name, read by
    /// assistive technology as an element, not actively posted. The
    /// count renders bare, as the shipped site interpolates it.
    GraphTierSummary {
        count: u32,
    },
    /// LABEL class: a diagram node's `Connects to` custom content over
    /// the FULL ordered list of visible unique neighbours — core speaks
    /// the first [`GRAPH_NEIGHBOR_LABEL_CAP`] and counts the rest (P2-3's
    /// rule, moved from the host: a host could otherwise hand over three
    /// labels and an overflow of one, a state it can never be in —
    /// contracts doc design B(i)). Empty labels render the empty string
    /// (the host attaches no content).
    GraphNeighborsContent {
        labels: Vec<String>,
    },

    // --- Graph: status and errors ---
    GraphStatus {
        note: GraphStatusNote,
    },
    /// `High` — mac's `.error` case.
    GraphBlocked {
        reason: GraphBlockedReason,
    },
}

/// P1's row copy at Standard grade — the ONE helper both the row-focus
/// event (after its terse check) and Where-am-I's selection clause
/// render through, so a node sounds identical in every projection
/// (0a-11). The shipped templates keep `links` and `references` plural
/// regardless of count — verbatim substitution, never re-pluralised
/// (P1 review round 1 finding 5; contracts doc 0a-15).
pub fn graph_row_copy(row: &GraphRowCopy) -> String {
    let mut text = match row.kind {
        crate::graph::NodeKind::Ghost => {
            format!("{}, unresolved, {} references", row.label, row.references)
        }
        crate::graph::NodeKind::Note | crate::graph::NodeKind::Attachment => format!(
            "{}, {} links in, {} links out",
            row.label, row.in_links, row.out_links
        ),
    };
    if row.embed {
        text.push_str(", embed");
    }
    text
}

impl GraphA11yEvent {
    /// The urgency this graph event is spoken at. Exactly mac's
    /// `.error` case is `High`; every other graph event — Where-am-I
    /// included (mac posted its `.summary` at medium; the comment that
    /// said "assertively" was wrong and is gone) — is `Medium` (0a-8).
    pub fn priority(&self) -> A11yPriority {
        match self {
            GraphA11yEvent::GraphBlocked { .. } => A11yPriority::High,
            _ => A11yPriority::Medium,
        }
    }

    /// The canonical spoken text — the shipped mac strings, verbatim.
    pub fn render(&self) -> String {
        use GraphA11yEvent::*;
        match self {
            GraphRow { verbosity, row } => match verbosity {
                GraphVerbosity::Terse => row.label.clone(),
                GraphVerbosity::Standard | GraphVerbosity::Verbose => graph_row_copy(row),
            },
            GraphReRooted { label } => format!("Connections: {label}"),
            GraphSnapshotSummary { counts } => crate::graph_summary::snapshot_summary(counts),
            GraphNeighborhoodSummary { counts } => {
                crate::graph_summary::neighborhood_summary(counts)
            }
            GraphPreset { outcome } => match outcome {
                GraphPresetOutcome::Orphans { count } => format!("{count} orphaned notes."),
                GraphPresetOutcome::Unresolved { count } => {
                    format!("{count} unresolved targets.")
                }
                GraphPresetOutcome::MostLinked { label, in_links } => {
                    format!("Most linked: {label}, {in_links} links in.")
                }
                GraphPresetOutcome::NoNotesToRank => "No notes to rank.".to_owned(),
            },
            GraphFilterCount { shown, total } => format!("{shown} of {total} shown"),
            GraphForceValue { control, percent } => {
                let name = match control {
                    GraphForceControl::Center => "Center force",
                    GraphForceControl::Repel => "Repel force",
                    GraphForceControl::Link => "Link force",
                    GraphForceControl::LinkDistance => "Link distance",
                };
                format!("{name} {percent} percent")
            }
            GraphLayoutSettled => "Graph layout settled.".to_owned(),
            GraphPinned { pinned } => if *pinned { "Pinned." } else { "Unpinned." }.to_owned(),
            GraphZoom { fit, percent } => {
                if *fit {
                    format!("Fit graph. Zoom {percent} percent.")
                } else {
                    format!("Zoom {percent} percent.")
                }
            }
            GraphMode { mode } => match mode {
                GraphSurfaceMode::Table => "Table mode.".to_owned(),
                GraphSurfaceMode::Diagram => "Diagram mode.".to_owned(),
            },
            GraphWhereAmI {
                selection,
                zoom_percent,
                filter,
                name_filter,
            } => {
                let mut parts: Vec<String> = Vec::new();
                match selection {
                    GraphWhereAmISelection::Node { row, component } => {
                        parts.push(graph_row_copy(row));
                        parts.push(format!("component {component}"));
                    }
                    GraphWhereAmISelection::NoSelection => {
                        parts.push("No node selected".to_owned());
                    }
                }
                if let Some(zoom_percent) = zoom_percent {
                    parts.push(format!("zoom {zoom_percent} percent"));
                }
                match filter {
                    GraphWhereAmIFilter::Normal {
                        orphans_only,
                        attachments_shown,
                        ghosts_shown,
                    } => {
                        let mut active: Vec<&str> = Vec::new();
                        if *orphans_only {
                            active.push("orphans only");
                        }
                        if *attachments_shown {
                            active.push("attachments shown");
                        }
                        active.push(if *ghosts_shown {
                            "unresolved shown"
                        } else {
                            "unresolved hidden"
                        });
                        parts.push(format!("filters: {}", active.join(", ")));
                    }
                    // The preset's backend flags are implied: attachments
                    // hidden, ghosts shown, orphans off — mac's phrase.
                    GraphWhereAmIFilter::UnresolvedOnly => {
                        parts.push("filters: unresolved shown".to_owned());
                    }
                }
                if let Some(needle) = name_filter {
                    let needle = needle.trim();
                    if !needle.is_empty() {
                        parts.push(format!("name filter \u{201C}{needle}\u{201D}"));
                    }
                }
                if matches!(filter, GraphWhereAmIFilter::UnresolvedOnly) {
                    parts.push("unresolved only".to_owned());
                }
                format!("{}.", parts.join(", "))
            }
            GraphTierEntered => {
                "Large graph: summary accessibility mode. Table mode has every node.".to_owned()
            }
            GraphTierSummary { count } => format!(
                "{count} nodes — too many for per-node navigation. \
                 Switch to Table mode for the full, navigable list."
            ),
            GraphNeighborsContent { labels } => {
                if labels.is_empty() {
                    return String::new();
                }
                let shown = labels.len().min(GRAPH_NEIGHBOR_LABEL_CAP);
                let mut value = labels[..shown].join(", ");
                if labels.len() > GRAPH_NEIGHBOR_LABEL_CAP {
                    value.push_str(&format!(
                        " and {} more",
                        labels.len() - GRAPH_NEIGHBOR_LABEL_CAP
                    ));
                }
                value
            }
            GraphStatus { note } => match note {
                GraphStatusNote::Opened => "Graph.".to_owned(),
                GraphStatusNote::AlreadyOpen => "The graph is already open.".to_owned(),
                GraphStatusNote::ConnectionsPanel => "Connections panel.".to_owned(),
                GraphStatusNote::NoteCreated { name } => format!("Created note {name}."),
                GraphStatusNote::NoConnections => "This note has no connections.".to_owned(),
                GraphStatusNote::LoadingConnections => "Loading connections.".to_owned(),
            },
            GraphBlocked { reason } => match reason {
                GraphBlockedReason::LoadFailed { message } => {
                    format!("Couldn't load the graph: {message}")
                }
                GraphBlockedReason::ConnectionsLoadFailed { message } => {
                    format!("Couldn't load connections: {message}")
                }
                GraphBlockedReason::NoteCreateFailed { message } => {
                    format!("Couldn't create note: {message}")
                }
            },
        }
    }
}

/// One representative event per variant (parameterized variants use
/// fixed sample values). This is the seed of the §W-D canonical corpus:
/// the goldens below pin every entry's (priority, text), and the
/// committed corpus artifact is generated from the same list, so the
/// Rust goldens, the fixture, and the Swift census can never drift
/// apart.
pub fn corpus() -> Vec<A11yEvent> {
    use A11yEvent::*;
    let mut events = vec![
        FilesRegionFocused,
        LeafPanelShown {
            title: "Outline".into(),
        },
        ShellRegionFocused {
            region: ShellRegion::MenuBar,
        },
        ShellRegionFocused {
            region: ShellRegion::EmptyEditor,
        },
        ShellRegionFocused {
            region: ShellRegion::RightPaneRail,
        },
        ShellRegionFocused {
            region: ShellRegion::StatusBar {
                text: "Scan finished: 90 files indexed.".into(),
            },
        },
        ShellRegionFocused {
            region: ShellRegion::StatusBar {
                text: String::new(),
            },
        },
        ShellRegionFocused {
            region: ShellRegion::StatusBar {
                text: "Scanning 120 files…".into(),
            },
        },
        EditorPaneFocused {
            ordinal: 2,
            total: 3,
            title: "notes.md".into(),
            prefix: String::new(),
        },
        TabFocused {
            prefix: "Now".into(),
            filename: "notes.md".into(),
            index: 1,
            count: 4,
        },
        // Plan 47 CB-16: Windows' tab activation sends no prefix, and its
        // F6 landing sends "Tab bar. " with its own trailing space.
        TabFocused {
            prefix: String::new(),
            filename: "notes.md".into(),
            index: 1,
            count: 1,
        },
        TabFocused {
            prefix: "Tab bar. ".into(),
            filename: "notes.md".into(),
            index: 2,
            count: 3,
        },
        TabClosed {
            closed_title: "draft.md".into(),
            successor: Some("notes.md".into()),
        },
        TabClosed {
            closed_title: "draft.md".into(),
            successor: None,
        },
        NoSplitPanesToResize,
        PaneResized { percent: 60 },
        SidebarResized {
            sidebar: ShellSidebar::Files,
            width: 310,
            limit: None,
        },
        SidebarResized {
            sidebar: ShellSidebar::RightPane,
            width: 200,
            limit: Some(SidebarWidthLimit::Narrowest),
        },
        SidebarResized {
            sidebar: ShellSidebar::Files,
            width: 600,
            limit: Some(SidebarWidthLimit::Widest),
        },
        GraphOpensSinglePane,
        RightPaneShown,
        RightPaneHidden,
        FilesSidebarShown,
        FilesSidebarHidden,
        HistoryPanelShown,
        ReopenTargetMissing {
            filename: "gone.md".into(),
        },
        FileReopenFailed { filename: "notes.md".into(), detail: "invalid UTF-8".into() },
        ReopenedFile {
            filename: "notes.md".into(),
        },
        ReopenedNamed {
            name: "Open tasks".into(),
        },
        ReopenedGraph,
        VaultOpened {
            vault_title: "Garden".into(),
            sidebar_notice: String::new(),
        },
        RemovedRecentVault {
            display_name: "Garden".into(),
        },
        WelcomeShown {
            recent_vault_count: 0,
        },
        WelcomeShown {
            recent_vault_count: 1,
        },
        WelcomeShown {
            recent_vault_count: 2,
        },
        CommandPaletteNeedsVault,
        SearchNeedsVault,
        VaultScanStarted { total_files: 1 },
        VaultScanStarted { total_files: 2 },
        VaultScanProgress { indexed: 1, total: 1 },
        VaultScanProgress { indexed: 1, total: 2 },
        VaultScanFinished {
            files_seen: 1,
            files_changed: 1,
        },
        VaultScanFinished {
            files_seen: 9,
            files_changed: 2,
        },
        VaultScanFinished {
            files_seen: 2,
            files_changed: 0,
        },
        VaultRescanFinished {
            reason: RescanReason::Explicit,
            changed: 1,
            removed: 0,
        },
        VaultRescanFinished {
            reason: RescanReason::Explicit,
            changed: 0,
            removed: 0,
        },
        VaultRescanFinished {
            reason: RescanReason::Foreground,
            changed: 2,
            removed: 1,
        },
        VaultRescanFinished {
            reason: RescanReason::Watcher,
            changed: 1,
            removed: 0,
        },
        VaultRescanFinished {
            reason: RescanReason::Watcher,
            changed: 0,
            removed: 2,
        },
        VaultRescanFinishedUncounted {
            reason: RescanReason::Explicit,
            changed: 1,
            removed: 0,
        },
        VaultRescanFinishedUncounted {
            reason: RescanReason::Explicit,
            changed: 0,
            removed: 0,
        },
        VaultRescanFinishedUncounted {
            reason: RescanReason::Foreground,
            changed: 2,
            removed: 1,
        },
        VaultRescanFinishedUncounted {
            reason: RescanReason::Watcher,
            changed: 0,
            removed: 2,
        },
        VaultRescanIncomplete { errors: 1 },
        VaultRescanIncomplete { errors: 3 },
        SearchResultsSummary { count: 0 },
        SearchResultsSummary { count: 1 },
        SearchResultsSummary { count: 7 },
        SearchFailed {
            message: "the index is unavailable".into(),
        },
        SearchResultOpened {
            filename: "notes.md".into(),
            line: 12,
            snippet: "the quick brown fox".into(),
        },
        ExternalLinkUnsupported {
            target: "ftp://example.com".into(),
        },
        ExternalLinkOpened,
        ExternalLinkFailed {
            target: "https://example.com".into(),
        },
        LinkUnresolved {
            target: "Missing Note".into(),
        },
        HelpOpened,
        HelpFailed,
        InternalNavigated {
            kind: "Opened".into(),
            filename: "notes.md".into(),
        },
        CitationNotLoaded,
        NoResolvedEmbedAtCursor,
        NoEmbedAtCursor,
        NothingToActivateAtCursor,
        HeadingNotFound,
        HeadingScrollFailed {
            heading: "Roadmap".into(),
        },
        ScrolledToHeading {
            heading: "Roadmap".into(),
        },
        ScrolledToLine {
            filename: "notes.md".into(),
            line: 40,
        },
        OpenedAtLine {
            filename: "notes.md".into(),
            line: 40,
        },
        OpenedFile {
            filename: "notes.md".into(),
        },
        ShowingNote {
            display_name: "notes".into(),
        },
        // Both prefix arms: speech that already names the citation, and
        // an unresolved key's speech that does not.
        CitationPopoverShown {
            speech: "Citation: Mack et al. 2021, page 42".into(),
        },
        CitationPopoverShown {
            speech: "Unresolved citation: smith2020".into(),
        },
        // Every resolved kind (#1278), and both image namings: the
        // trimmed alt, else the file name (a blank alt is no alt).
        EmbedPreviewShown {
            target: "Whipped cream".into(),
            resolved: ResolvedEmbed::Note {
                target_path: "recipes/Whipped cream.md".into(),
            },
        },
        EmbedPreviewShown {
            target: "recipes#Glaze".into(),
            resolved: ResolvedEmbed::Section {
                target_path: "recipes.md".into(),
                heading: "Glaze".into(),
            },
        },
        EmbedPreviewShown {
            target: "recipes".into(),
            resolved: ResolvedEmbed::Block {
                target_path: "recipes.md".into(),
            },
        },
        EmbedPreviewShown {
            target: "pie.png".into(),
            resolved: ResolvedEmbed::Image {
                target_path: "images/pie.png".into(),
                alt: Some("  A slice of pie  ".into()),
            },
        },
        EmbedPreviewShown {
            target: "pie.png".into(),
            resolved: ResolvedEmbed::Image {
                target_path: "images/pie.png".into(),
                alt: Some("   ".into()),
            },
        },
        EmbedPreviewShown {
            target: "Reading list.base".into(),
            resolved: ResolvedEmbed::Base {
                target_path: "lists/Reading list.base".into(),
            },
        },
        // Every resolver reason. A resolver that throws is a ReadError too,
        // carrying its error's core-rendered detail (the index witness).
        EmbedPreviewUnavailable {
            target: "Target".into(),
            reason: EmbedUnresolvedReason::TargetNotFound {
                target: "Target".into(),
            },
        },
        EmbedPreviewUnavailable {
            target: "recipes#Glaze".into(),
            reason: EmbedUnresolvedReason::HeadingNotFound {
                target_path: "recipes.md".into(),
                heading: "Glaze".into(),
            },
        },
        EmbedPreviewUnavailable {
            target: "recipes^step-3".into(),
            reason: EmbedUnresolvedReason::BlockNotFound {
                target_path: "recipes.md".into(),
                block_id: "step-3".into(),
            },
        },
        EmbedPreviewUnavailable {
            target: "Deep".into(),
            reason: EmbedUnresolvedReason::DepthLimitReached,
        },
        EmbedPreviewUnavailable {
            target: "Locked".into(),
            reason: EmbedUnresolvedReason::ReadError {
                message: "Access is denied. (os error 5)".into(),
            },
        },
        EmbedPreviewUnavailable {
            target: "Target".into(),
            reason: EmbedUnresolvedReason::ReadError {
                message: "sqlite error: database disk image is malformed".into(),
            },
        },
        // Each count takes its own number: one site can cite several
        // keys ([@a; @b]), so either count may be the singular one.
        CitationSummaryShown {
            citations: 0,
            sources: 0,
        },
        CitationSummaryShown {
            citations: 1,
            sources: 2,
        },
        CitationSummaryShown {
            citations: 2,
            sources: 1,
        },
        CitationDetailsShown {
            title: "VizWiz: Nearly Real-Time Answers to Visual Questions".into(),
        },
        CitationDetailsShown {
            title: String::new(),
        },
        CitationDetailsUnresolved {
            key: "smith2020".into(),
        },
        TaskToggleUnsaved {
            filename: "notes.md".into(),
        },
        TaskToggleConflict {
            filename: "notes.md".into(),
        },
        TaskToggled { completed: true },
        TaskToggled { completed: false },
        TaskToggleFailed {
            detail: "The disk is full".into(),
        },
        // No detail drops the colon.
        TaskToggleFailed {
            detail: String::new(),
        },
        // Plan 47 CB-14: the index step's detail, which the sentence speaks
        // by its innermost message; the commit step's bare one, reopened; a
        // detail that already closes its sentence; and none.
        TaskToggledUnindexed {
            completed: true,
            detail: "database error: sqlite error: database is locked".into(),
        },
        TaskToggledUnindexed {
            completed: false,
            detail: "database is locked".into(),
        },
        TaskToggledUnindexed {
            completed: true,
            detail: "the index is locked.".into(),
        },
        TaskToggledUnindexed {
            completed: true,
            detail: String::new(),
        },
        TasksReviewShown {
            filter_name: "Open tasks".into(),
        },
        TasksFilterSet {
            filter_name: "All tasks".into(),
        },
        NoteSaved {
            filename: "notes.md".into(),
        },
        SaveConflict {
            filename: "notes.md".into(),
        },
        NoteSaveBlocked { filename: "notes.md".into(), detail: "modified externally".into() },
        // A detail that already ends its sentence is not closed twice.
        NoteSaveBlocked {
            filename: "notes.md".into(),
            detail: "Something named notes.md already exists there.".into(),
        },
        NoteSaveConflict {
            filename: "notes.md".into(),
        },
        // The save twin's witness detail, so the two read side by side.
        CreatePublishedUnindexed {
            name: "notes.md".into(),
            reason: "the index is locked.".into(),
        },
        // Plan 47 CB-14 (#1395): a reason with no terminal punctuation.
        CreatePublishedUnindexed {
            name: "notes.md".into(),
            reason: "database error: disk I/O error".into(),
        },
        RestoredVersionFrom {
            formatted_date: "July 19, 2026 at 9:41 AM".into(),
        },
        RestoredFile {
            filename: "notes.md".into(),
        },
        RestoredFileAs {
            source_name: "notes.md".into(),
            filename: "notes-restored.md".into(),
        },
        PrintNeedsNote,
        PrintDialogOpened {
            name: "notes.md".into(),
        },
        BatchCheckStarted {
            formatted_count: "1,024".into(),
            action_name: "Move".into(),
        },
        SelectionCopied,
        SidebarSettingsStillDefaults {
            detail: "the file is malformed.".into(),
        },
        SidebarSettingsReloadedStaleRefs,
        SidebarSettingsReloaded,
        // Plan 47 CB-16 (#1830, CD10). Step 0's P1c: a completed import.
        ImportFinished {
            copied_files: 2,
            copied_folders: 0,
            moved_items: 0,
            reconciled_items: 0,
            destination: String::new(),
            cancelled: false,
            not_imported: 0,
            warnings: 0,
            stopped_at_entry_limit: None,
        },
        // P1a's shape: files and a folder to a named folder, cancelled.
        ImportFinished {
            copied_files: 3,
            copied_folders: 1,
            moved_items: 0,
            reconciled_items: 0,
            destination: "Inbox".into(),
            cancelled: true,
            not_imported: 0,
            warnings: 0,
            stopped_at_entry_limit: None,
        },
        // P1b's: cancelled before anything was copied.
        ImportFinished {
            copied_files: 0,
            copied_folders: 0,
            moved_items: 0,
            reconciled_items: 0,
            destination: String::new(),
            cancelled: true,
            not_imported: 0,
            warnings: 0,
            stopped_at_entry_limit: None,
        },
        // Items not imported, no cancel, into a nested folder.
        ImportFinished {
            copied_files: 4,
            copied_folders: 0,
            moved_items: 0,
            reconciled_items: 0,
            destination: "Projects/Notes".into(),
            cancelled: false,
            not_imported: 2,
            warnings: 0,
            stopped_at_entry_limit: None,
        },
        // Windows' entry limit.
        ImportFinished {
            copied_files: 120,
            copied_folders: 3,
            moved_items: 0,
            reconciled_items: 0,
            destination: "Inbox".into(),
            cancelled: false,
            not_imported: 0,
            warnings: 0,
            stopped_at_entry_limit: Some(10_000),
        },
        // The Mac's shapes: moved only, then found only.
        ImportFinished {
            copied_files: 0,
            copied_folders: 0,
            moved_items: 2,
            reconciled_items: 0,
            destination: "Notes".into(),
            cancelled: false,
            not_imported: 0,
            warnings: 0,
            stopped_at_entry_limit: None,
        },
        ImportFinished {
            copied_files: 0,
            copied_folders: 0,
            moved_items: 0,
            reconciled_items: 1,
            destination: "Notes".into(),
            cancelled: false,
            not_imported: 0,
            warnings: 0,
            stopped_at_entry_limit: None,
        },
        // Copied and moved, with a warning.
        ImportFinished {
            copied_files: 1,
            copied_folders: 0,
            moved_items: 2,
            reconciled_items: 0,
            destination: "Notes".into(),
            cancelled: false,
            not_imported: 0,
            warnings: 1,
            stopped_at_entry_limit: None,
        },
        // Copied, moved, found and warnings together.
        ImportFinished {
            copied_files: 2,
            copied_folders: 1,
            moved_items: 3,
            reconciled_items: 2,
            destination: "Projects/Notes".into(),
            cancelled: false,
            not_imported: 0,
            warnings: 2,
            stopped_at_entry_limit: None,
        },
        // Counts of 1,000 and up: Windows' clauses, then the Mac's.
        ImportFinished {
            copied_files: 1032,
            copied_folders: 1000,
            moved_items: 0,
            reconciled_items: 0,
            destination: "Archive".into(),
            cancelled: false,
            not_imported: 1500,
            warnings: 0,
            stopped_at_entry_limit: Some(10_000),
        },
        ImportFinished {
            copied_files: 1032,
            copied_folders: 0,
            moved_items: 1200,
            reconciled_items: 1001,
            destination: "Notes".into(),
            cancelled: false,
            not_imported: 0,
            warnings: 2000,
            stopped_at_entry_limit: None,
        },
        // The singulars: a file, a folder, a moved item, an item not
        // imported and a warning.
        ImportFinished {
            copied_files: 1,
            copied_folders: 1,
            moved_items: 1,
            reconciled_items: 0,
            destination: "Notes".into(),
            cancelled: false,
            not_imported: 1,
            warnings: 1,
            stopped_at_entry_limit: None,
        },
        ImportCancelling,
        VaultClosed,
        VaultClosedAllSaved,
        VaultClosedChangesDiscarded,
        PropertiesUpdated,
        PropertyChanged {
            key: "tags".into(),
            deleted: false,
        },
        PropertyChanged {
            key: "tags".into(),
            deleted: true,
        },
        PropertyEditConflict {
            filename: "notes.md".into(),
        },
        PropertiesSourceRejected {
            reason: "the YAML does not parse".into(),
        },
        PropertyEditFailed {
            detail: "io error".into(),
        },
        PropertiesReloaded,
        PropertiesReloadedBodyChanged,
        NoteChangedAgain { detail: None },
        NoteChangedAgain {
            detail: Some("The note changed while saving.".into()),
        },
        PropertiesReloadFailed {
            reason: "io error".into(),
        },
        PropertyRetainedCopied,
        PropertyRecoveryUnverified {
            display_name: "notes".into(),
        },
        PropertyRetainedDiscarded,
        PropertyRetainedReapplyFailed { detail: None },
        PropertyReloadStillFailed {
            reason: "io error".into(),
        },
        PropertyLoadCurrentFailed {
            reason: "io error".into(),
        },
        AddPropertySheetShown,
        SourceChangesDiscarded,
        BulkRenameSheetShown,
        RenameReloadFailed { detail: None },
        RenameFailed {
            detail: "io error".into(),
        },
        RenameSummary {
            applied: true,
            renamed: 3,
            skipped: 1,
            failed: 0,
        },
        RenameSummary {
            applied: false,
            renamed: 1,
            skipped: 0,
            failed: 0,
        },
        RenameSummary {
            applied: false,
            renamed: 3,
            skipped: 2,
            failed: 0,
        },
        DuplicateFilesOnly,
        MathSpeechStyle {
            name: "ClearSpeak".into(),
        },
        MathVerbosity {
            name: "Verbose".into(),
        },
        MathBrailleCode {
            name: "Nemeth".into(),
        },
        CodePreambleVerbosity {
            name: "Concise".into(),
        },
        EditorTextSize { percent: 110 },
        SpellCheckToggled { enabled: true },
        SpellCheckToggled { enabled: false },
        CitationStyleChanged {
            title: "APA".into(),
        },
        CitationsCount { count: 1 },
        CitationsCount { count: 3 },
        OutlineCount { count: 1 },
        OutlineCount { count: 5 },
        FileListCount {
            count: 1,
            scope_tag: None,
        },
        FileListCount {
            count: 12,
            scope_tag: None,
        },
        FileListCount {
            count: 1,
            scope_tag: Some("two words".into()),
        },
        FileListCount {
            count: 0,
            scope_tag: Some("project alpha".into()),
        },
        SidebarFilterCleared,
        ItemsSelected { count: 4 },
        ItemsSelected { count: 1 },
        NoItemsSelected,
        TreeFolderSelected {
            name: "Archive".into(),
        },
        RowSelected {
            name: "notes".into(),
        },
        SwitcherRecentCount { count: 2 },
        SwitcherRecentCount { count: 1 },
        // Zero recents announces too (shipped behavior): an empty vault's
        // switcher tells the user the recency list is empty rather than
        // staying silent.
        SwitcherRecentCount { count: 0 },
        SwitcherNoMatches {
            query: "zzz".into(),
        },
        SwitcherMatchCount {
            count: 2,
            query: "foo".into(),
        },
        SwitcherMatchCount {
            count: 1,
            query: "foo".into(),
        },
        PaletteCommandSelected {
            label: "Save".into(),
            disabled_reason: None,
        },
        PaletteCommandSelected {
            label: "Save".into(),
            disabled_reason: Some("A structural operation is in progress.".into()),
        },
        PaletteFilterCount {
            count: 0,
            query: "zzz".into(),
        },
        PaletteFilterCount {
            count: 1,
            query: "save".into(),
        },
        PaletteFilterCount {
            count: 4,
            query: "e".into(),
        },
        PaletteCommandFailed {
            label: "Save".into(),
            detail: Some("disk full".into()),
        },
        PaletteCommandFailed {
            label: "Save".into(),
            detail: None,
        },
        PaletteCommandNotFound {
            id: "slate.nope".into(),
        },
        PaletteCommandUnavailable {
            reason: "A structural operation is in progress.".into(),
        },
        WorkStillRunning {
            work: RunningWork::BulkRenamePreview,
        },
        WorkStillRunning {
            work: RunningWork::BulkRenameApply,
        },
        WorkStillRunning {
            work: RunningWork::ExpandLoadedFolders,
        },
        PaletteChoicesOpened {
            prompt: "Select a theme".into(),
            current: "Dark".into(),
        },
        PaletteChoiceSelected {
            label: "Dark".into(),
            is_current: true,
        },
        PaletteChoiceSelected {
            label: "Light".into(),
            is_current: false,
        },
        PaletteChoiceFilterCount {
            count: 0,
            query: "zzz".into(),
        },
        PaletteChoiceFilterCount {
            count: 1,
            query: "li".into(),
        },
        PaletteChoiceFilterCount {
            count: 2,
            query: "t".into(),
        },
        ThemeChosen {
            label: "Light".into(),
        },
        AccentChosen {
            label: "Slate gold".into(),
        },
        SettingsSheetShown,
        RecentSearchFocused {
            query: "fox".into(),
        },
        QuickSwitcherCount {
            count: 2,
            query: None,
        },
        QuickSwitcherCount {
            count: 1,
            query: None,
        },
        QuickSwitcherCount {
            count: 2,
            query: Some("foo".into()),
        },
        QuickSwitcherCount {
            count: 1,
            query: Some("foo".into()),
        },
        QuickSwitcherCount {
            count: 0,
            query: Some("zzz".into()),
        },
        BaseViewMode {
            mode: "cards".into(),
        },
        BaseViewSwitcher { view_count: 1 },
        BaseViewSwitcher { view_count: 2 },
        BasesNewQueryBuilder,
        BasesEditingFilters {
            view_name: "Table".into(),
        },
        BasesFiltersOpenFailed {
            detail: "io error".into(),
        },
        BasesPreviewFailed {
            detail: "bad expression".into(),
        },
        BasesBuilderSaved,
        BasesViewSaveFailed {
            detail: "io error".into(),
        },
        BasesSavedQueryNameNeeded,
        BasesSavedQueryCreated {
            name: "Open tasks".into(),
        },
        BasesSavedQueryCreateFailed {
            detail: "io error".into(),
        },
        BasesSavedQueryUpdated {
            name: "Open tasks".into(),
        },
        BasesSavedQueryUpdateFailed {
            detail: "io error".into(),
        },
        BasesViewSelected {
            name: "Cards".into(),
        },
        BasesSortSaveFailed {
            detail: "io error".into(),
        },
        BaseRefreshed,
        BaseWhereAmI {
            base: "Reading".into(),
            view: None,
            quick_filter: None,
        },
        BaseWhereAmI {
            base: "Reading".into(),
            view: Some("Table".into()),
            quick_filter: None,
        },
        BaseWhereAmI {
            base: "Reading".into(),
            view: Some("Table".into()),
            quick_filter: Some("CAFE".into()),
        },
        BaseResultsPopover {
            audio_summary: "12 results.".into(),
            where_am_i: None,
        },
        BaseResultsPopover {
            audio_summary: "12 results.".into(),
            where_am_i: Some("Base: Reading, quick filter: CAFE".into()),
        },
        BaseQuickFilterResult { shown: 0, total: 0 },
        BaseQuickFilterResult { shown: 1, total: 1 },
        BaseQuickFilterResult { shown: 1, total: 2 },
        BaseRowReorderRefused {
            label: "Sort 1".into(),
        },
        BaseRowReorderAtBoundary {
            label: "Sort 1".into(),
            at_first: true,
        },
        BaseRowReorderAtBoundary {
            label: "Sort 2".into(),
            at_first: false,
        },
        BaseRowReorderMoved {
            label: "Sort 1".into(),
            moved_up: false,
            position: 2,
            count: 3,
        },
        BaseRowReorderMoved {
            label: "Status column".into(),
            moved_up: true,
            position: 1,
            count: 3,
        },
        BaseQueryPreviewIdle,
        BaseQueryPreviewLoading,
        BaseQueryPreviewReady {
            audio_summary: "12 results.".into(),
            first_result: None,
        },
        // The unterminated-summary branch: the separator must supply
        // the period the summary lacks.
        BaseQueryPreviewReady {
            audio_summary: "12 results".into(),
            first_result: Some("Alpha".into()),
        },
        BaseQueryPreviewReady {
            audio_summary: "12 results.".into(),
            first_result: Some("Alpha".into()),
        },
        BaseQueryPreviewFailed {
            detail: "invalid expression".into(),
        },
        BaseSortedByColumn {
            column: "Status".into(),
            ascending: true,
        },
        BaseSortedByColumn {
            column: "Status".into(),
            ascending: false,
        },
        BaseSortSavedToView {
            column: "Status".into(),
            ascending: true,
        },
        BaseSortSavedToView {
            column: "Status".into(),
            ascending: false,
        },
        BasesSavedQueryReferenceMissing {
            reference: "Open tasks".into(),
        },
        BasesSavedQueryMissing,
        BasesQueriesRefreshFailed {
            detail: "io error".into(),
        },
        BasesSavedQueryEditing {
            name: "Open tasks".into(),
        },
        BasesSavedQueryEditFailed {
            detail: "io error".into(),
        },
        BasesSavedQueryRenameNameNeeded,
        BasesSavedQueryRenamed {
            name: "Open tasks".into(),
        },
        BasesSavedQueryRenameFailed {
            detail: "io error".into(),
        },
        BasesSavedQueryDeleted,
        BasesSavedQueryDeleteFailed {
            detail: "io error".into(),
        },
        BasesSavedQueryExportPathNeeded,
        BasesSavedQueryExported {
            name: "Open tasks.base".into(),
        },
        BasesSavedQueryExportFailed {
            detail: "io error".into(),
        },
        BasesPathOutsideVault,
        BasesDashboardNameNeeded,
        BasesDashboardSaved {
            name: "Reading".into(),
        },
        BasesDashboardSaveFailed {
            detail: "io error".into(),
        },
        BasesDashboardUpdated {
            name: "Reading".into(),
        },
        BasesDashboardUpdateFailed {
            detail: "io error".into(),
        },
        BasesDashboardSectionStale,
        BasesDashboardSectionRemoveFailed {
            detail: "io error".into(),
        },
        BasesDashboardSectionReplaceFailed {
            detail: "io error".into(),
        },
        BasesDashboardDeleted,
        BasesDashboardDeleteFailed {
            detail: "io error".into(),
        },
        BasesDashboardEditFailed {
            detail: "io error".into(),
        },
        BasesDashboardMissing,
        BasesDashboardLoadFailed { name: "Reading".into(), detail: "unknown dashboard".into() },
        BasesDockUpdatedForNote,
        BasesLinkCopied {
            name: "Reading".into(),
        },
        BasesBacklinksFor {
            name: "Reading".into(),
        },
        BasesViewCopyNoActiveBase,
        BasesViewCopiedAsMarkdown,
        BasesViewCopyFailed {
            detail: "io error".into(),
        },
        BasesRowSelectionNeeded,
        BasesNoEditableProperty,
        BasesCellReadOnly {
            file_metadata: true,
        },
        BasesCellReadOnly {
            file_metadata: false,
        },
        BasesCellSaved {
            column: "Status".into(),
            value: "Done".into(),
        },
        BasesCellCleared {
            column: "Status".into(),
        },
        BasesCellRowNoLongerMatches,
        BasesCellEditFailed {
            detail: "io error".into(),
        },
        BasesCellEditCanceled,
        BasesViewExported,
        BasesViewExportFailed {
            detail: "io error".into(),
        },
        BasesDataviewConverted,
        BasesDataviewConversionSaveFailed {
            detail: "io error".into(),
        },
        BasesQuickFilterChoiceCanceled {
            verb: "Export".into(),
        },
        BasesCellMustBeFiniteNumber,
        BasesCellMustBeWholeNumber,
        BasesCellMustBeFiniteDecimal,
        BasesCellMustBeBoolean,
        BasesCellMustBeDate,
        BasesRefreshUpdated {
            audio_summary: "1 note.".into(),
        },
        DataviewConversionFailed {
            detail: "unsupported query".into(),
        },
        CitationInsertUnavailable,
        CitationWalkThrough,
        CodeCopied,
        ReadingNavNoTarget {
            target: ReadingNavTarget::Heading,
            forward: true,
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::HeadingLevel { level: 2 },
            forward: false,
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::Link,
            forward: true,
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::List,
            forward: false,
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::Table,
            forward: true,
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::Embed,
            forward: false,
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::CodeBlock,
            forward: true,
        },
        ReadingNavLanded {
            target: ReadingNavTarget::HeadingLevel { level: 2 },
            text: "Lists and tasks".into(),
        },
        ReadingNavLanded {
            target: ReadingNavTarget::Link,
            text: "Target Note".into(),
        },
        ReadingNavLanded {
            target: ReadingNavTarget::List,
            text: "first bullet".into(),
        },
        ReadingNavLanded {
            target: ReadingNavTarget::Table,
            text: "column a".into(),
        },
        ReadingNavLanded {
            target: ReadingNavTarget::Embed,
            text: "Embedded note Target Note".into(),
        },
        ReadingNavLanded {
            target: ReadingNavTarget::CodeBlock,
            text: "fn spoken_interior() -> usize { 42 }".into(),
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::Math,
            forward: true,
        },
        ReadingNavLanded {
            target: ReadingNavTarget::Math,
            // The landing text is the MathCAT speech the host captured
            // from the landed block — content, not composition.
            text: "x equals negative b plus or minus the square root of b squared minus 4 a c, over 2 a".into(),
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::Diagram,
            forward: true,
        },
        ReadingNavLanded {
            target: ReadingNavTarget::Diagram,
            // The landing text is the canonical structured description
            // the host captured from the landed block, trailing period
            // stripped so the vocabulary's own punctuation composes —
            // content, not composition.
            text: "Flowchart with 3 steps".into(),
        },
        ReadingNavLanded {
            target: ReadingNavTarget::Embed,
            text: "".into(),
        },
        MathSourceSpoken {
            source: Some("\\nabla^2 f".into()),
        },
        MathSourceSpoken { source: None },
        // Plan 47 CB-20b: the diagram's source on request. The first witness
        // carries the leading spaces and trailing line break the trim takes
        // off; the second is a blank fence.
        DiagramSourceSpoken {
            source: Some("  flowchart LR\nA --> B\nB --> C\n".into()),
        },
        DiagramSourceSpoken {
            source: Some("  ".into()),
        },
        DiagramSourceSpoken { source: None },
        // Plan 47 CB-26 (#1775, CD17): the callout chord's miss both ways,
        // its landing on core's own landing words, and a fold both ways.
        ReadingNavNoTarget {
            target: ReadingNavTarget::Callout,
            forward: true,
        },
        ReadingNavNoTarget {
            target: ReadingNavTarget::Callout,
            forward: false,
        },
        ReadingNavLanded {
            target: ReadingNavTarget::Callout,
            text: "Careful, warning callout, collapsed".into(),
        },
        ReadingCalloutToggled { collapsed: true },
        ReadingCalloutToggled { collapsed: false },
        GridSorted {
            column: "Status".into(),
            ascending: true,
        },
        GridSorted {
            column: "Due".into(),
            ascending: false,
        },
        GridRowMoved {
            // Dedup hit: the description already carries the focused
            // cell label, so it is spoken alone.
            description: "Ship the plan. Status: Open. Due: Friday".into(),
            focused_cell: "Status: Open".into(),
        },
        GridRowMoved {
            // Dedup miss, no trailing period: ". " joins.
            description: "Ship the plan".into(),
            focused_cell: "Status: Open".into(),
        },
        GridRowMoved {
            // Dedup miss with a trailing period: a space joins.
            description: "Done reviewing.".into(),
            focused_cell: "Status: Open".into(),
        },
        GridRowMoved {
            // Substring near-collision (adversarial round 1): the
            // description does NOT speak the focused field — the hit
            // is inside longer words — so both are spoken.
            description: "Substatus: Opening".into(),
            focused_cell: "Status: Open".into(),
        },
        GridRowMoved {
            // Value continuation (adversarial round 1): the field
            // appears but the row's actual value keeps going, so the
            // focused cell is NOT already conveyed — both spoken.
            description: "Status: Open Questions remain".into(),
            focused_cell: "Status: Open".into(),
        },
        GridCellMoved {
            column: "Status".into(),
            value: "Open".into(),
        },
        GridGroup {
            label: "Open".into(),
            row_count: 1,
            summary: None,
        },
        GridGroup {
            label: "Done".into(),
            row_count: 12,
            summary: Some("Count: 12".into()),
        },
        TemplatePickerOpened { count: 0 },
        TemplatePickerOpened { count: 1 },
        TemplatePickerOpened { count: 7 },
        TemplateNoteCreated {
            name: "Meeting 2026-08-20.md".into(),
            template: "Meeting".into(),
        },
        HostComposed {
            text: "Composed by a host engine.".into(),
            priority: A11yPriority::High,
        },
        UnsavedNotesRestored { count: 1 },
        UnsavedNotesRestored { count: 3 },
        RestoredNoteChangedOnDisk {
            name: "Ideas.md".into(),
        },
        RestoredNoteMissingOnDisk {
            name: "Ideas.md".into(),
        },
        RestoredNoteExistsOnDisk {
            name: "Ideas.md".into(),
        },
        RestoredNoteRecovered {
            name: "Recovered note.md".into(),
        },
        UnsavedNotesNotKept {
            reason: HOT_EXIT_REASON_WEAK_ROOT.into(),
        },
        UnsavedNotesNotDiscarded,
    ];
    // The canvas family (W6-1 0a, #745) is APPENDED as one block, so
    // every pre-existing index — and therefore both host mirrors —
    // is untouched by it.
    events.extend(canvas_corpus().into_iter().map(|event| Canvas { event }));
    // The graph family (W6-2 0a, #746) follows the same discipline —
    // one appended block, no pre-existing index moves.
    events.extend(graph_corpus().into_iter().map(|event| Graph { event }));
    // #1173 preserves every prior corpus index, including the graph block.
    events.extend([3, 1, 0].map(|available| Canvas {
        event: CanvasA11yEvent::CanvasLoadedReadOnly { available },
    }));
    events
}

/// The canvas half of the corpus, in its own list because the family
/// is its own enum ([`A11yEvent::Canvas`]). One representative event
/// per variant, plus one per closed-set ARM whose template differs —
/// `every_canvas_variant_and_arm_is_represented_in_the_corpus` proves
/// the coverage.
fn canvas_corpus() -> Vec<CanvasA11yEvent> {
    use CanvasA11yEvent::*;
    vec![
        CanvasMovedTo {
            verbosity: CanvasVerbosity::Terse,
            kind_label: "text".into(),
            title: "Research".into(),
            ordinal_n: 2,
            total_m: 5,
            container: Some("Q3".into()),
            connection_count: 3,
            color_name: Some("red".into()),
            marked: true,
        },
        CanvasMovedTo {
            verbosity: CanvasVerbosity::Standard,
            kind_label: "text".into(),
            title: "Research".into(),
            ordinal_n: 2,
            total_m: 5,
            container: Some("Q3".into()),
            connection_count: 3,
            color_name: Some("red".into()),
            marked: true,
        },
        CanvasMovedTo {
            verbosity: CanvasVerbosity::Verbose,
            kind_label: "text".into(),
            title: "Research".into(),
            ordinal_n: 2,
            total_m: 5,
            container: Some("Q3".into()),
            connection_count: 3,
            color_name: Some("red".into()),
            marked: true,
        },
        CanvasMovedTo {
            verbosity: CanvasVerbosity::Standard,
            kind_label: "group".into(),
            title: "Q3".into(),
            ordinal_n: 1,
            total_m: 3,
            container: None,
            connection_count: 0,
            color_name: None,
            marked: false,
        },
        CanvasMovedTo {
            verbosity: CanvasVerbosity::Verbose,
            kind_label: "file".into(),
            title: "Notes.md".into(),
            ordinal_n: 1,
            total_m: 1,
            container: None,
            connection_count: 1,
            color_name: None,
            marked: false,
        },
        CanvasGroupEntered {
            label: "Q3".into(),
            count: 4,
        },
        CanvasGroupEntered {
            label: "Solo".into(),
            count: 1,
        },
        CanvasGroupLeft { label: "Q3".into() },
        CanvasViewportNoPane,
        CanvasConnectionTraversed {
            direction: EdgeDirection::Outgoing,
            kind_label: "text".into(),
            title: "Ideas".into(),
            label: Some("supports".into()),
        },
        CanvasConnectionTraversed {
            direction: EdgeDirection::Incoming,
            kind_label: "text".into(),
            title: "Research".into(),
            label: None,
        },
        CanvasConnectionTraversed {
            direction: EdgeDirection::Undirected,
            kind_label: "group".into(),
            title: "Q3".into(),
            label: None,
        },
        CanvasConnectionTraversed {
            direction: EdgeDirection::Bidirectional,
            kind_label: "link".into(),
            title: "example.com".into(),
            label: None,
        },
        CanvasTracePathEnd {
            titles: vec!["Research".into(), "Ideas".into(), "Draft".into()],
        },
        CanvasMoveRelative {
            descs: Vec::new(),
            overlap: None,
        },
        CanvasMoveRelative {
            descs: vec![RelativeDesc::Below("Research".into())],
            overlap: None,
        },
        CanvasMoveRelative {
            descs: vec![
                RelativeDesc::Below("Research".into()),
                RelativeDesc::RightOf("Ideas".into()),
            ],
            overlap: Some(CanvasOverlapTransition::Onset),
        },
        CanvasMoveRelative {
            descs: vec![RelativeDesc::Above("Ideas".into())],
            overlap: Some(CanvasOverlapTransition::Cleared),
        },
        CanvasResizeGeometry {
            preset: None,
            width: 320,
            height: 200,
            overlap: None,
        },
        CanvasResizeGeometry {
            preset: Some(CanvasResizePreset::DefaultSize),
            width: 260,
            height: 140,
            overlap: None,
        },
        CanvasResizeGeometry {
            preset: Some(CanvasResizePreset::FitToContent),
            width: 260,
            height: 88,
            overlap: Some(CanvasOverlapTransition::Onset),
        },
        CanvasResizeClamped,
        CanvasModeEntered {
            mode: CanvasMode::Move,
            object: CanvasModeObject::Card {
                title: "Research".into(),
            },
        },
        CanvasModeEntered {
            mode: CanvasMode::Move,
            object: CanvasModeObject::Cards { count: 3 },
        },
        CanvasModeEntered {
            mode: CanvasMode::Resize,
            object: CanvasModeObject::Card {
                title: "Research".into(),
            },
        },
        CanvasModeEntered {
            mode: CanvasMode::Connect,
            object: CanvasModeObject::Card {
                title: "Research".into(),
            },
        },
        CanvasModeRejected {
            active_mode: CanvasMode::Move,
        },
        CanvasModeCommitted {
            verb: CanvasTransientVerb::Move,
            object: CanvasModeObject::Card {
                title: "Research".into(),
            },
        },
        CanvasModeCommitted {
            verb: CanvasTransientVerb::Move,
            object: CanvasModeObject::Cards { count: 3 },
        },
        CanvasModeCommitted {
            verb: CanvasTransientVerb::Resize,
            object: CanvasModeObject::Card {
                title: "Research".into(),
            },
        },
        CanvasModeEndedWithoutEffect {
            mode: CanvasMode::Move,
        },
        CanvasModeEndedWithoutEffect {
            mode: CanvasMode::Resize,
        },
        CanvasModeEndedWithoutEffect {
            mode: CanvasMode::Connect,
        },
        CanvasModeCancelled {
            mode: CanvasMode::Move,
            restoration: CanvasModeRestoration::Unstated,
        },
        CanvasModeCancelled {
            mode: CanvasMode::Move,
            restoration: CanvasModeRestoration::CardsReturned { count: 1 },
        },
        CanvasModeCancelled {
            mode: CanvasMode::Move,
            restoration: CanvasModeRestoration::CardsReturned { count: 3 },
        },
        CanvasModeCancelled {
            mode: CanvasMode::Resize,
            restoration: CanvasModeRestoration::Unstated,
        },
        CanvasModeCancelled {
            mode: CanvasMode::Resize,
            restoration: CanvasModeRestoration::SizeRestored,
        },
        CanvasModeCancelled {
            mode: CanvasMode::Connect,
            restoration: CanvasModeRestoration::Unstated,
        },
        CanvasModeCancelled {
            mode: CanvasMode::Connect,
            restoration: CanvasModeRestoration::BackAt {
                title: "Research".into(),
            },
        },
        CanvasCreated {
            kind_label: "text".into(),
            title: "New idea".into(),
            relative: RelativeDesc::Below("Research".into()),
        },
        CanvasCreated {
            kind_label: "group".into(),
            title: "Q3".into(),
            relative: RelativeDesc::RightOf("Research".into()),
        },
        CanvasCreated {
            kind_label: "file".into(),
            title: "Notes.md".into(),
            relative: RelativeDesc::Above("Research".into()),
        },
        CanvasCreated {
            kind_label: "link".into(),
            title: "example.com".into(),
            relative: RelativeDesc::LeftOf("Research".into()),
        },
        CanvasCreated {
            kind_label: "text".into(),
            title: "Untitled".into(),
            relative: RelativeDesc::AtOrigin,
        },
        CanvasFileCreated {
            name: "Roadmap".into(),
        },
        CanvasConnectedCardCreated {
            relative: RelativeDesc::Below("Research".into()),
            origin_title: "Research".into(),
        },
        CanvasConnected {
            from_title: "Research".into(),
            to_title: "Ideas".into(),
            label: Some("supports".into()),
        },
        CanvasConnected {
            from_title: "Research".into(),
            to_title: "Ideas".into(),
            label: None,
        },
        CanvasConnectionUpdated {
            label: Some("supports".into()),
        },
        CanvasConnectionUpdated { label: None },
        CanvasMovedIntoGroup { label: "Q3".into() },
        CanvasRemovedFromGroup { label: "Q3".into() },
        CanvasColorSet {
            title: "Research".into(),
            color: Some(CanvasColor::Preset(1)),
        },
        CanvasColorSet {
            title: "Research".into(),
            color: None,
        },
        CanvasRenamedGroup { label: "Q3".into() },
        CanvasCardUpdated {
            title: "Research".into(),
        },
        CanvasCardRetargeted {
            title: "Research".into(),
            path: "notes/research.md".into(),
        },
        CanvasCardPlaced {
            verb: CanvasPlaceVerb::Moved,
            title: "Research".into(),
            relative: RelativeDesc::Below("Ideas".into()),
        },
        CanvasCardPlaced {
            verb: CanvasPlaceVerb::Duplicated,
            title: "Research".into(),
            relative: RelativeDesc::RightOf("Research".into()),
        },
        CanvasCardAligned {
            title: "Research".into(),
            target_title: "Ideas".into(),
        },
        CanvasConvertedToNote {
            path: "notes/research.md".into(),
        },
        CanvasDeleted {
            target: CanvasDeleteTarget::Card {
                kind_label: "text".into(),
                title: "Research".into(),
            },
            verbosity: CanvasVerbosity::Standard,
            undo_chord: "⌘Z".into(),
        },
        CanvasDeleted {
            target: CanvasDeleteTarget::Card {
                kind_label: "text".into(),
                title: "Research".into(),
            },
            verbosity: CanvasVerbosity::Terse,
            undo_chord: "⌘Z".into(),
        },
        CanvasDeleted {
            target: CanvasDeleteTarget::Group { label: "Q3".into() },
            verbosity: CanvasVerbosity::Standard,
            undo_chord: "⌘Z".into(),
        },
        // The chord parameter is the one recorded platform difference
        // in this corpus (§W-D): the Windows display chord renders
        // through the same template.
        CanvasDeleted {
            target: CanvasDeleteTarget::Cards { count: 3 },
            verbosity: CanvasVerbosity::Standard,
            undo_chord: "Ctrl+Z".into(),
        },
        CanvasDeleted {
            target: CanvasDeleteTarget::Cards { count: 1 },
            verbosity: CanvasVerbosity::Verbose,
            undo_chord: "⌘Z".into(),
        },
        CanvasDeleted {
            target: CanvasDeleteTarget::Connection {
                direction: EdgeDirection::Outgoing,
                other_title: "Ideas".into(),
                label: Some("supports".into()),
            },
            verbosity: CanvasVerbosity::Standard,
            undo_chord: "⌘Z".into(),
        },
        CanvasDeleted {
            target: CanvasDeleteTarget::Connection {
                direction: EdgeDirection::Incoming,
                other_title: "Research".into(),
                label: None,
            },
            verbosity: CanvasVerbosity::Terse,
            undo_chord: "⌘Z".into(),
        },
        CanvasDeleted {
            target: CanvasDeleteTarget::Connection {
                direction: EdgeDirection::Undirected,
                other_title: "Q3".into(),
                label: None,
            },
            verbosity: CanvasVerbosity::Standard,
            undo_chord: "⌘Z".into(),
        },
        CanvasBulkMoved {
            count: 3,
            relative: RelativeDesc::Below("Research".into()),
        },
        CanvasBulkColorSet {
            count: 3,
            color: Some(CanvasColor::Preset(5)),
        },
        CanvasBulkColorSet {
            count: 1,
            color: None,
        },
        CanvasGrouped {
            count: 3,
            label: "Q3".into(),
        },
        CanvasBulkDuplicated { count: 2 },
        CanvasMarkToggled {
            marked: true,
            title: "Research".into(),
            count: 2,
        },
        CanvasMarkToggled {
            marked: false,
            title: "Research".into(),
            count: 1,
        },
        CanvasMarksCleared { count: 0 },
        CanvasMarksCleared { count: 3 },
        CanvasFilterCount { matched: 3 },
        CanvasFilterCount { matched: 1 },
        CanvasFilterCleared { total: 40 },
        CanvasFilterCleared { total: 1 },
        CanvasZoom {
            context: None,
            percent: 100,
        },
        CanvasZoom {
            context: Some(CanvasZoomContext::FitCanvas),
            percent: 80,
        },
        CanvasZoom {
            context: Some(CanvasZoomContext::ZoomedToSelection),
            percent: 150,
        },
        CanvasFollowSelectionToggled { following: true },
        CanvasFollowSelectionToggled { following: false },
        CanvasSurfaceShown {
            surface: CanvasSurfaceKind::Outline,
        },
        CanvasSurfaceShown {
            surface: CanvasSurfaceKind::Table,
        },
        CanvasSurfaceShown {
            surface: CanvasSurfaceKind::Visual,
        },
        CanvasHistoryApplied {
            verb: CanvasHistoryVerb::Undo,
            name: "move \"Research\"".into(),
        },
        CanvasHistoryApplied {
            verb: CanvasHistoryVerb::Redo,
            name: "move \"Research\"".into(),
        },
        CanvasUndoMenuTitle {
            verb: CanvasHistoryVerb::Undo,
            name: "delete \"My Card\"".into(),
        },
        CanvasUndoMenuTitle {
            verb: CanvasHistoryVerb::Redo,
            name: String::new(),
        },
        CanvasStatus {
            note: CanvasStatusNote::NothingSelected,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoMarks,
        },
        CanvasStatus {
            note: CanvasStatusNote::NotAGroup,
        },
        CanvasStatus {
            note: CanvasStatusNote::NotATextCard,
        },
        CanvasStatus {
            note: CanvasStatusNote::NotAFileCard,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoGroups,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoNotesInVault,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoMediaInVault,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoFilesToPointAt,
        },
        CanvasStatus {
            note: CanvasStatusNote::OnlyTextCardsConvert,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoConnections,
        },
        CanvasStatus {
            note: CanvasStatusNote::PickOutsideMovingSet,
        },
        CanvasStatus {
            note: CanvasStatusNote::PickDifferentTarget,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoChanges,
        },
        CanvasStatus {
            note: CanvasStatusNote::NotReadable,
        },
        CanvasStatus {
            note: CanvasStatusNote::Empty,
        },
        CanvasStatus {
            note: CanvasStatusNote::EndOfCanvas,
        },
        CanvasStatus {
            note: CanvasStatusNote::StartOfCanvas,
        },
        CanvasStatus {
            note: CanvasStatusNote::AtCanvasLevel,
        },
        CanvasStatus {
            note: CanvasStatusNote::NoCardsMatchFilter,
        },
        CanvasStatus {
            note: CanvasStatusNote::NothingToUndo,
        },
        CanvasStatus {
            note: CanvasStatusNote::NothingToRedo,
        },
        CanvasStatus {
            note: CanvasStatusNote::GroupIsEmpty { label: "Q3".into() },
        },
        CanvasStatus {
            note: CanvasStatusNote::NoOutgoingPath {
                title: "Research".into(),
            },
        },
        CanvasStatus {
            note: CanvasStatusNote::NotInAGroup {
                title: "Research".into(),
            },
        },
        CanvasStatus {
            note: CanvasStatusNote::NoConnection {
                forward: true,
                ordinal: None,
            },
        },
        CanvasStatus {
            note: CanvasStatusNote::NoConnection {
                forward: true,
                ordinal: Some(2),
            },
        },
        CanvasStatus {
            note: CanvasStatusNote::NoConnection {
                forward: false,
                ordinal: None,
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::ModeBusy,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::UndoBlocked,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::RedoBlocked,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::UndoQuarantined,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::RedoQuarantined,
        },
        CanvasHistoryQuarantinedTitle {
            verb: CanvasHistoryVerb::Undo,
        },
        CanvasHistoryQuarantinedTitle {
            verb: CanvasHistoryVerb::Redo,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::LinkOpenFailed,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::AlignWouldOverlap,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NotAUrl,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::CardTextUnreadable,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NotePathMustEndInMd,
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NoFreeSpaceInGroup { label: "Q3".into() },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NotePathExists {
                path: "notes/research.md".into(),
                on_disk: false,
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NotePathExists {
                path: "notes/research.md".into(),
                on_disk: true,
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NoteReadFailed {
                message: "The card text is unavailable.".into(),
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NoteCreateFailed {
                path: "notes/research.md".into(),
                message: "io error".into(),
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::NoteRetargetFailed {
                path: "notes/research.md".into(),
                message: "io error".into(),
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::HeadingNotFound {
                heading: "Roadmap".into(),
                filename: "notes.md".into(),
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::ReopenFailed {
                message: "The file moved.".into(),
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::FileTypeNotOpenable {
                target: "setup.exe".into(),
            },
        },
        CanvasBlocked {
            reason: CanvasBlockedReason::FileTypeNotOpenable {
                target: "tools/setup.exe".into(),
            },
        },
        CanvasActionFailed {
            action: CanvasFailedAction::NewCard,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::NewGroup,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::NewCanvas,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::MoveIntoGroup,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::Placement,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::Align,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::Create,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::RemoveFromGroup,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::Duplicate,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::CreateConnectedCard,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::CanvasAction,
            detail: "the file is read-only".into(),
        },
        CanvasActionFailed {
            action: CanvasFailedAction::WhereAmI,
            detail: "the file is read-only".into(),
        },
        CanvasSaveConflict,
        CanvasFileNotFound {
            target: "media/diagram.png".into(),
        },
        CanvasOpened {
            title: "Notes.md".into(),
            target: CanvasOpenTarget::DefaultApp,
        },
        CanvasOpened {
            title: "example.com".into(),
            target: CanvasOpenTarget::Browser,
        },
        CanvasMutationRefused {
            reason: CanvasMutationRefusal::Opening,
        },
        CanvasMutationRefused {
            reason: CanvasMutationRefusal::Reopening,
        },
        CanvasMutationRefused {
            reason: CanvasMutationRefusal::RetargetFailed,
        },
        CanvasMutationRefused {
            reason: CanvasMutationRefusal::Unavailable,
        },
        CanvasMutationRefused {
            reason: CanvasMutationRefusal::ReadOnly,
        },
        CanvasMutationRefused {
            reason: CanvasMutationRefusal::CardEditorUnavailable,
        },
        CanvasMutationRefused {
            reason: CanvasMutationRefusal::RefreshPending,
        },
        CanvasLoadedDegraded { skipped: 3 },
        CanvasLoadedDegraded { skipped: 1 },
        CanvasEmptyOnboarding {
            new_card_chord: "Option Command N".into(),
            palette_chord: "Command Shift P".into(),
        },
        CanvasWhereAmI {
            kind_label: "text".into(),
            title: "Research".into(),
            group_path: vec!["Quarter".into(), "Q3".into()],
            ordinal_n: 2,
            total_m: 5,
            connection_count: 3,
            in_count: 1,
            out_count: 2,
            color_name: Some("red".into()),
            marked: true,
            mode: Some(CanvasMode::Move),
            filter: CanvasFilterState::Active {
                matched: 3,
                total: 40,
            },
        },
        CanvasWhereAmI {
            kind_label: "text".into(),
            title: "Loose".into(),
            group_path: Vec::new(),
            ordinal_n: 1,
            total_m: 1,
            connection_count: 1,
            in_count: 1,
            out_count: 0,
            color_name: None,
            marked: false,
            mode: None,
            filter: CanvasFilterState::Inactive,
        },
        // --- Cardinality boundary witnesses (contract 0a-14) ---
        // Every arm above that interpolates a count or a collection
        // length is sampled at its PLURAL value; these sample the
        // singular and the empty collection, so an arm that hardcodes
        // "cards" fails the golden instead of shipping "1 cards". They
        // are appended rather than filed beside their siblings so no
        // pre-existing corpus index moves (contract 0a-2), and grouped
        // so the reason they exist is legible in one block.
        CanvasTracePathEnd {
            titles: vec!["Research".into()],
        },
        CanvasTracePathEnd { titles: Vec::new() },
        CanvasBulkMoved {
            count: 1,
            relative: RelativeDesc::Below("Research".into()),
        },
        CanvasBulkDuplicated { count: 1 },
        CanvasModeEntered {
            mode: CanvasMode::Move,
            object: CanvasModeObject::Cards { count: 1 },
        },
        CanvasModeCommitted {
            verb: CanvasTransientVerb::Move,
            object: CanvasModeObject::Cards { count: 1 },
        },
        // These two already rendered correctly (they route through
        // `counted`); the witnesses exist so the claim "every
        // count-speaking arm has a count-one witness" is TRUE rather
        // than nearly true, and so a later edit cannot regress them
        // unseen.
        CanvasGrouped {
            count: 1,
            label: "Q3".into(),
        },
        CanvasMarksCleared { count: 1 },
        // Zero witnesses, for the arms whose zero the HOST can reach
        // (the reachability claim, with its reason per arm, is in
        // `canvas_count_speaking_arms_have_boundary_witnesses_and_agreement`'s
        // `ZERO_REACHABLE`). The bulk verbs are absent because their
        // call sites announce a precondition instead of counting to
        // zero.
        CanvasMovedTo {
            verbosity: CanvasVerbosity::Verbose,
            kind_label: "text".into(),
            title: "Loose".into(),
            ordinal_n: 1,
            total_m: 1,
            container: None,
            connection_count: 0,
            color_name: None,
            marked: false,
        },
        CanvasMarkToggled {
            marked: false,
            title: "Research".into(),
            count: 0,
        },
        CanvasBulkDuplicated { count: 0 },
        CanvasFilterCount { matched: 0 },
        CanvasFilterCleared { total: 0 },
        CanvasWhereAmI {
            kind_label: "text".into(),
            title: "Loose".into(),
            group_path: Vec::new(),
            ordinal_n: 1,
            total_m: 1,
            connection_count: 0,
            in_count: 0,
            out_count: 0,
            color_name: None,
            marked: false,
            mode: None,
            filter: CanvasFilterState::Inactive,
        },
        // --- Read-verb refusal during the reopening window ---
        // Appended, not filed beside its `CanvasStatus` siblings, so no
        // pre-existing corpus index moves (contract 0a-2) — the same
        // discipline the boundary witnesses above follow.
        CanvasStatus {
            note: CanvasStatusNote::Reopening,
        },
        CanvasStatus {
            note: CanvasStatusNote::Loading,
        },
    ]
}

/// The graph half of the corpus (W6-2 0a, #746): the ORDERED witness
/// matrix of contracts doc 0a-17, seventy-three entries — one per variant,
/// one per closed-set arm, one per reachable zero/one/many cell of every
/// count slot the family speaks (0a-15), an above-999 witness for each
/// grouped count (0a-16), and every Where-am-I witness host-reachable
/// (0a-6). Appended after the canvas block so no pre-existing index
/// moves; `the_graph_witnesses_are_exactly_the_matrix_in_order` is its
/// executable, lossless form.
fn graph_corpus() -> Vec<GraphA11yEvent> {
    use crate::graph::NodeKind::{Attachment, Ghost, Note};
    use GraphA11yEvent::*;
    use GraphVerbosity::{Standard, Terse, Verbose};
    fn row(
        label: &str,
        kind: crate::graph::NodeKind,
        in_links: u32,
        out_links: u32,
        references: u32,
        embed: bool,
    ) -> GraphRowCopy {
        GraphRowCopy {
            label: label.into(),
            kind,
            in_links,
            out_links,
            references,
            embed,
        }
    }
    fn snapshot(
        notes: u64,
        links: u64,
        orphans: u64,
        unresolved: u64,
        filtered: bool,
    ) -> GraphA11yEvent {
        GraphSnapshotSummary {
            counts: crate::graph::GraphSnapshotCounts {
                notes,
                links,
                orphans,
                unresolved,
                filtered,
            },
        }
    }
    fn neighborhood(
        label: &str,
        in_links: u32,
        out_links: u32,
        note_count: u64,
        depth: u32,
    ) -> GraphA11yEvent {
        GraphNeighborhoodSummary {
            counts: crate::graph::GraphNeighborhoodCounts {
                center_label: label.into(),
                in_links,
                out_links,
                note_count,
                depth,
            },
        }
    }
    vec![
        GraphRow {
            verbosity: Standard,
            row: row("Alpha", Note, 3, 1, 3, false),
        },
        GraphRow {
            verbosity: Standard,
            row: row("Missing Note", Ghost, 2, 0, 2, false),
        },
        GraphRow {
            verbosity: Standard,
            row: row("Pic", Note, 1, 0, 1, true),
        },
        GraphRow {
            verbosity: Terse,
            row: row("Alpha", Note, 3, 1, 3, false),
        },
        GraphRow {
            verbosity: Verbose,
            row: row("Hub", Note, 1024, 3, 1024, false),
        },
        GraphRow {
            verbosity: Standard,
            row: row("diagram.png", Attachment, 2, 0, 2, false),
        },
        GraphRow {
            verbosity: Standard,
            row: row("Draft", Ghost, 0, 0, 0, false),
        },
        GraphRow {
            verbosity: Standard,
            row: row("Todo", Ghost, 1, 0, 1, false),
        },
        GraphRow {
            verbosity: Standard,
            row: row("Alone", Note, 0, 0, 0, false),
        },
        GraphRow {
            verbosity: Standard,
            row: row("Missing", Ghost, 0, 0, 1, true),
        },
        GraphReRooted {
            label: "Alpha".into(),
        },
        snapshot(247, 1032, 12, 3, false),
        snapshot(1, 1, 0, 0, false),
        snapshot(0, 0, 0, 0, false),
        snapshot(40, 60, 1, 1, true),
        snapshot(5, 9, 0, 2, false),
        snapshot(3, 4, 2, 0, false),
        snapshot(1200, 3400, 1000, 1001, false),
        neighborhood("Alpha", 3, 1, 7, 1),
        neighborhood("Hub", 1032, 4, 1206, 3),
        neighborhood("diagram.png", 0, 0, 0, 2),
        neighborhood("Solo", 1, 1, 1, 1),
        neighborhood("Hub2", 4, 1032, 12, 2),
        GraphPreset {
            outcome: GraphPresetOutcome::Orphans { count: 12 },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::Orphans { count: 1 },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::Orphans { count: 0 },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::Unresolved { count: 1 },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::Unresolved { count: 12 },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::Unresolved { count: 0 },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::MostLinked {
                label: "Hub".into(),
                in_links: 1032,
            },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::MostLinked {
                label: "Only".into(),
                in_links: 0,
            },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::MostLinked {
                label: "Solo".into(),
                in_links: 1,
            },
        },
        GraphPreset {
            outcome: GraphPresetOutcome::NoNotesToRank,
        },
        GraphFilterCount {
            shown: 3,
            total: 247,
        },
        GraphFilterCount { shown: 1, total: 1 },
        GraphFilterCount { shown: 0, total: 0 },
        GraphForceValue {
            control: GraphForceControl::Center,
            percent: 50,
        },
        GraphForceValue {
            control: GraphForceControl::Repel,
            percent: 70,
        },
        GraphForceValue {
            control: GraphForceControl::Link,
            percent: 100,
        },
        GraphForceValue {
            control: GraphForceControl::LinkDistance,
            percent: 0,
        },
        GraphLayoutSettled,
        GraphPinned { pinned: true },
        GraphPinned { pinned: false },
        GraphZoom {
            fit: false,
            percent: 125,
        },
        GraphZoom {
            fit: true,
            percent: 63,
        },
        GraphMode {
            mode: GraphSurfaceMode::Table,
        },
        GraphMode {
            mode: GraphSurfaceMode::Diagram,
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::Node {
                row: row("Alone", Note, 0, 0, 0, false),
                component: 2,
            },
            zoom_percent: Some(100),
            filter: GraphWhereAmIFilter::Normal {
                orphans_only: true,
                attachments_shown: true,
                ghosts_shown: true,
            },
            name_filter: Some("alo".into()),
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::Node {
                row: row("Missing Note", Ghost, 2, 0, 2, false),
                component: 0,
            },
            zoom_percent: Some(250),
            filter: GraphWhereAmIFilter::UnresolvedOnly,
            name_filter: None,
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::NoSelection,
            zoom_percent: Some(100),
            filter: GraphWhereAmIFilter::Normal {
                orphans_only: false,
                attachments_shown: false,
                ghosts_shown: true,
            },
            name_filter: Some("\u{a0}\u{2003}".into()),
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::Node {
                row: row("diagram.png", Attachment, 1, 0, 1, false),
                component: 7,
            },
            zoom_percent: Some(50),
            filter: GraphWhereAmIFilter::Normal {
                orphans_only: false,
                attachments_shown: true,
                ghosts_shown: false,
            },
            name_filter: None,
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::Node {
                row: row("Alpha", Note, 3, 1, 3, false),
                component: 2,
            },
            zoom_percent: Some(100),
            filter: GraphWhereAmIFilter::Normal {
                orphans_only: false,
                attachments_shown: false,
                ghosts_shown: true,
            },
            name_filter: Some("\u{2003}alpha\u{a0}".into()),
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::Node {
                row: row("Draft", Ghost, 0, 0, 0, false),
                component: 1,
            },
            zoom_percent: Some(100),
            filter: GraphWhereAmIFilter::UnresolvedOnly,
            name_filter: None,
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::Node {
                row: row("Todo", Ghost, 1, 0, 1, false),
                component: 3,
            },
            zoom_percent: Some(80),
            filter: GraphWhereAmIFilter::UnresolvedOnly,
            name_filter: None,
        },
        GraphWhereAmI {
            selection: GraphWhereAmISelection::Node {
                row: row("Café", Note, 2, 4, 2, false),
                component: 5,
            },
            zoom_percent: Some(200),
            filter: GraphWhereAmIFilter::Normal {
                orphans_only: false,
                attachments_shown: false,
                ghosts_shown: true,
            },
            name_filter: Some("cafe".into()),
        },
        // The ninth witness (W6-2 PR C, 0a-6 as amended — CD-24): the
        // TABLE's readback — no selection, no zoom clause, the default
        // toggles, no needle.
        GraphWhereAmI {
            selection: GraphWhereAmISelection::NoSelection,
            zoom_percent: None,
            filter: GraphWhereAmIFilter::Normal {
                orphans_only: false,
                attachments_shown: false,
                ghosts_shown: true,
            },
            name_filter: None,
        },
        GraphTierEntered,
        GraphTierSummary { count: 2000 },
        GraphTierSummary { count: 1501 },
        GraphNeighborsContent {
            labels: vec![
                "N1".into(),
                "N2".into(),
                "N3".into(),
                "N4".into(),
                "N5".into(),
                "N6".into(),
                "N7".into(),
                "N8".into(),
                "N9".into(),
                "N10".into(),
            ],
        },
        GraphNeighborsContent {
            labels: vec![
                "N1".into(),
                "N2".into(),
                "N3".into(),
                "N4".into(),
                "N5".into(),
                "N6".into(),
                "N7".into(),
                "N8".into(),
                "N9".into(),
                "N10".into(),
                "N11".into(),
            ],
        },
        GraphNeighborsContent {
            labels: (1..=52).map(|n| format!("N{n}")).collect(),
        },
        GraphNeighborsContent {
            labels: vec!["Only".into()],
        },
        GraphNeighborsContent { labels: Vec::new() },
        GraphNeighborsContent {
            labels: vec!["Foo".into(), "Foo".into()],
        },
        GraphStatus {
            note: GraphStatusNote::Opened,
        },
        GraphStatus {
            note: GraphStatusNote::AlreadyOpen,
        },
        GraphStatus {
            note: GraphStatusNote::ConnectionsPanel,
        },
        GraphStatus {
            note: GraphStatusNote::NoteCreated {
                name: "Draft.md".into(),
            },
        },
        GraphStatus {
            note: GraphStatusNote::NoConnections,
        },
        GraphStatus {
            note: GraphStatusNote::LoadingConnections,
        },
        GraphBlocked {
            reason: GraphBlockedReason::LoadFailed {
                message: "io error".into(),
            },
        },
        GraphBlocked {
            reason: GraphBlockedReason::ConnectionsLoadFailed {
                message: "io error".into(),
            },
        },
        GraphBlocked {
            reason: GraphBlockedReason::NoteCreateFailed {
                message: "exists".into(),
            },
        },
    ]
}

#[cfg(test)]
mod tests {
    use super::*;
    use A11yPriority::{High, Medium};

    #[test]
    fn scan_counts_preserve_u64_and_singular_copy_at_medium_priority() {
        for (count, noun) in [(0, "files"), (1, "file"), (2, "files"), (u64::MAX, "files")] {
            for (event, expected) in [
                (
                    A11yEvent::VaultScanStarted { total_files: count },
                    format!("Scanning vault. {count} {noun} to index."),
                ),
                (
                    A11yEvent::VaultScanProgress {
                        indexed: count,
                        total: count,
                    },
                    format!("Indexed {count} of {count} {noun}."),
                ),
                (
                    A11yEvent::VaultScanFinished {
                        files_seen: count,
                        files_changed: count,
                    },
                    format!("Scan complete. {count} {noun}, {count} new or changed."),
                ),
            ] {
                assert_eq!(event.priority(), Medium);
                assert_eq!(event.render(), expected);
            }
        }
    }

    /// W7-7 (#1251): the popover sentence names the citation exactly
    /// once, whatever case core's speech opens with. The host passes the
    /// speech untouched, so a missing prefix and a doubled one are both
    /// core's to prevent.
    #[test]
    fn citation_popover_names_the_citation_exactly_once() {
        for (speech, expected) in [
            ("Citation: Knuth 1984", "Citation: Knuth 1984"),
            ("citation: knuth 1984", "citation: knuth 1984"),
            ("CITATION", "CITATION"),
            (
                "Unresolved citation: smith2020",
                "Citation. Unresolved citation: smith2020",
            ),
            ("Cite me", "Citation. Cite me"),
            ("\u{c7}itation 2020", "Citation. \u{c7}itation 2020"),
        ] {
            let event = A11yEvent::CitationPopoverShown {
                speech: speech.into(),
            };
            assert_eq!(event.render(), expected, "{speech:?}");
            assert_eq!(event.priority(), High, "{speech:?}");
        }
    }

    /// #1278: every kind an embed preview can resolve to has an
    /// EmbedPreviewShown corpus witness, so core's title for it is pinned
    /// by the golden, the artifact and both host censuses.
    #[test]
    fn every_resolved_embed_kind_has_a_shown_witness() {
        let declared = declared_variants("ResolvedEmbed");
        assert!(
            declared.len() >= 4,
            "parsed only {declared:?} — the parser broke, not the vocabulary"
        );
        let witnessed: std::collections::BTreeSet<String> = corpus()
            .iter()
            .filter_map(|event| match event {
                A11yEvent::EmbedPreviewShown { resolved, .. } => Some(
                    format!("{resolved:?}")
                        .chars()
                        .take_while(char::is_ascii_alphanumeric)
                        .collect(),
                ),
                _ => None,
            })
            .collect();
        assert_eq!(
            witnessed, declared,
            "ResolvedEmbed kinds without an EmbedPreviewShown witness"
        );
    }

    /// #1278: core words every card title — the kind decides the shape,
    /// authored text (a heading, an alt) is display-bounded, and an image
    /// without a usable alt is named by its file name on either separator.
    #[test]
    fn resolved_embed_titles_are_cores_words() {
        let long = "h".repeat(5000);
        for (resolved, expected) in [
            (
                ResolvedEmbed::Note {
                    target_path: "a/b.md".into(),
                },
                "Embedded note: a/b.md".to_owned(),
            ),
            (
                ResolvedEmbed::Section {
                    target_path: "a/b.md".into(),
                    heading: "Plan".into(),
                },
                "Embedded section: Plan from a/b.md".to_owned(),
            ),
            (
                ResolvedEmbed::Section {
                    target_path: "a/b.md".into(),
                    heading: long.clone(),
                },
                format!("Embedded section: {}\u{2026} from a/b.md", "h".repeat(4096)),
            ),
            (
                ResolvedEmbed::Block {
                    target_path: "a/b.md".into(),
                },
                "Embedded block from a/b.md".to_owned(),
            ),
            (
                ResolvedEmbed::Image {
                    target_path: "img/cover.png".into(),
                    alt: Some(" Cover ".into()),
                },
                "Embedded image: Cover".to_owned(),
            ),
            (
                ResolvedEmbed::Image {
                    target_path: "img/cover.png".into(),
                    alt: Some(long),
                },
                format!("Embedded image: {}\u{2026}", "h".repeat(4096)),
            ),
            (
                ResolvedEmbed::Image {
                    target_path: "img/cover.png".into(),
                    alt: None,
                },
                "Embedded image: cover.png".to_owned(),
            ),
            (
                ResolvedEmbed::Image {
                    target_path: "img\\cover.png".into(),
                    alt: Some(String::new()),
                },
                "Embedded image: cover.png".to_owned(),
            ),
            (
                ResolvedEmbed::Image {
                    target_path: "cover.png".into(),
                    alt: None,
                },
                "Embedded image: cover.png".to_owned(),
            ),
            (
                ResolvedEmbed::Base {
                    target_path: "lists/Reading.base".into(),
                },
                "Embedded base: Reading".to_owned(),
            ),
            (
                ResolvedEmbed::Base {
                    target_path: "lists\\v1.2 archive.base".into(),
                },
                "Embedded base: v1.2 archive".to_owned(),
            ),
            (
                ResolvedEmbed::Base {
                    target_path: "lists/.base".into(),
                },
                "Embedded base: .base".to_owned(),
            ),
        ] {
            assert_eq!(resolved_embed_title(&resolved), expected, "{resolved:?}");
        }
    }

    /// #1288: a `.base` file is a base in any case of its extension; a note
    /// whose name only contains "base" stays a note.
    #[test]
    fn embed_target_kind_is_base_only_for_the_base_extension() {
        for path in ["Projects.base", "PROJECTS.BASE", "a/b.base"] {
            assert_eq!(embed_target_kind(path), EmbedTargetKind::Base, "{path}");
        }
        // A dotfile named `.base` has no extension by the scanner's rule.
        for path in [
            "note.md",
            "base.md",
            "x.base.md",
            "base",
            "folder.base/note.md",
            ".base",
        ] {
            assert_eq!(embed_target_kind(path), EmbedTargetKind::Note, "{path}");
        }
    }

    /// W7-7 (#1251): every reason the embed resolver can give has an
    /// EmbedPreviewUnavailable corpus witness, so its sentence is pinned
    /// by the golden, the artifact and both host censuses. The render
    /// match is exhaustive already — this makes the corpus keep up.
    #[test]
    fn every_embed_unresolved_reason_has_an_unavailable_witness() {
        let declared = declared_variants_in("src/embeds.rs", "EmbedUnresolvedReason");
        assert!(
            declared.len() >= 5,
            "parsed only {declared:?} — the parser broke, not the vocabulary"
        );
        let witnessed: std::collections::BTreeSet<String> = corpus()
            .iter()
            .filter_map(|event| match event {
                A11yEvent::EmbedPreviewUnavailable { reason, .. } => Some(
                    format!("{reason:?}")
                        .chars()
                        .take_while(char::is_ascii_alphanumeric)
                        .collect(),
                ),
                _ => None,
            })
            .collect();
        assert_eq!(
            witnessed, declared,
            "EmbedUnresolvedReason arms without an EmbedPreviewUnavailable witness"
        );
    }

    /// One witness per `VaultError` variant, freshly built (the error is
    /// not `Clone`: `Io` holds an `io::Error`), with the detail core
    /// speaks for it.
    fn vault_error_detail_witnesses() -> Vec<(VaultError, &'static str)> {
        vec![
            (
                VaultError::Io(std::io::Error::other("Access is denied. (os error 5)")),
                "Access is denied. (os error 5)",
            ),
            (
                VaultError::Db(crate::db::DbError::UnsupportedVersion {
                    db_version: 9,
                    runner_max: 8,
                }),
                "database is at schema version 9, newer than this build's max version 8; \
                 upgrade Slate or restore the vault from a backup",
            ),
            (
                VaultError::InvalidPath {
                    path: "../out.md".into(),
                    reason: "escapes the vault".into(),
                },
                "Invalid path ../out.md: escapes the vault",
            ),
            (
                VaultError::Trash {
                    message: "the Recycle Bin refused the move".into(),
                },
                "the Recycle Bin refused the move",
            ),
            (VaultError::Cancelled, "Operation cancelled."),
            (
                VaultError::InvalidUtf8 {
                    path: "notes.md".into(),
                },
                "File at notes.md is not valid UTF-8.",
            ),
            (
                VaultError::FileTooLarge {
                    path: "notes.md".into(),
                    size: 104_857_600,
                },
                "File at notes.md is 104857600 bytes \u{2014} larger than this build's refuse threshold.",
            ),
            (
                VaultError::InvalidQuery {
                    message: SEARCH_QUERY_UNREADABLE.into(),
                },
                SEARCH_QUERY_UNREADABLE,
            ),
            (
                VaultError::Unsupported {
                    feature: "Tag scope".into(),
                },
                "Tag scope is not implemented yet.",
            ),
            (
                VaultError::InvalidArgument {
                    message: "ordinal 9 is out of range".into(),
                },
                "ordinal 9 is out of range",
            ),
            (
                VaultError::TrashConfirmationChanged {
                    message: "The selection changed.".into(),
                },
                "The selection changed.",
            ),
            (
                VaultError::StructuralMutationIncomplete {
                    path: "a.md".into(),
                    message: "The move could not be undone.".into(),
                },
                "The move could not be undone.",
            ),
            (
                VaultError::DestinationExists {
                    path: "notes.md".into(),
                },
                "Something named notes.md already exists there.",
            ),
            (
                VaultError::WriteConflict {
                    current_content_hash: "a".repeat(64),
                    expected_content_hash: "b".repeat(64),
                    current_mtime_ms: 1_790_116_253_121,
                },
                "File changed externally.",
            ),
            (
                VaultError::SavedButUnindexed {
                    new_content_hash: "c".repeat(64),
                    detail: "the index is locked.".into(),
                },
                "Saved, but not indexed yet: the index is locked. It will appear after the next scan.",
            ),
            (
                VaultError::HistoryUnavailable {
                    path: "notes.md".into(),
                    reason: "hash mismatch".into(),
                },
                "History for notes.md is unavailable: it failed an integrity check.",
            ),
            (
                VaultError::MalformedFrontmatter {
                    path: "notes.md".into(),
                    reason: "unterminated string".into(),
                },
                "Frontmatter at notes.md is malformed: unterminated string.",
            ),
            (
                VaultError::BibSourceUnreadable {
                    path: "library.bib".into(),
                    reason: "no such file".into(),
                },
                "Bibliography source library.bib couldn't be opened: no such file.",
            ),
            (
                VaultError::CslStyleUnreadable {
                    path: "ieee.csl".into(),
                    reason: "not XML".into(),
                },
                "Citation style ieee.csl couldn't be loaded: not XML.",
            ),
            (
                VaultError::PrefsUnreadable {
                    path: ".slate/prefs.json".into(),
                    reason: "not JSON".into(),
                },
                "Preferences file .slate/prefs.json couldn't be loaded: not JSON.",
            ),
        ]
    }

    /// W7-7 (#1249): core speaks every vault error as a sentence — the
    /// golden for each variant's detail — and the witnesses cover every
    /// variant `VaultError` declares, so one added without a witness fails
    /// here. None of the text is a binding's field dump, a hash or an
    /// mtime.
    #[test]
    fn vault_error_detail_speaks_every_variant() {
        let declared = declared_variants_in("src/lib.rs", "VaultError");
        assert!(
            declared.len() >= 20,
            "parsed only {declared:?} — the parser broke, not the vocabulary"
        );
        let mut witnessed = std::collections::BTreeSet::new();
        for (error, expected) in vault_error_detail_witnesses() {
            let detail = vault_error_detail(&error);
            assert_eq!(detail, expected, "{error:?}");
            assert!(!detail.contains('@'), "{detail:?}");
            assert!(!detail.contains(&"a".repeat(64)), "{detail:?}");
            assert!(!detail.contains("1790116253121"), "{detail:?}");
            witnessed.insert(
                format!("{error:?}")
                    .chars()
                    .take_while(char::is_ascii_alphanumeric)
                    .collect::<String>(),
            );
        }
        assert_eq!(
            witnessed, declared,
            "VaultError variants without a detail witness"
        );
    }

    /// The owner's "Plain words" call (2026-11-20): a search the full-text
    /// index refuses reaches the host as core's sentence through
    /// `vault_error_detail`, and completes each lead it lands after, the
    /// search's and the Bases preview's, without restating the failure.
    #[test]
    fn the_unreadable_search_is_cores_sentence() {
        assert_eq!(
            SEARCH_QUERY_UNREADABLE,
            "Check the quotes, symbols and operators in your search."
        );
        let refusal = VaultError::InvalidQuery {
            message: SEARCH_QUERY_UNREADABLE.to_owned(),
        };
        assert_eq!(vault_error_detail(&refusal), SEARCH_QUERY_UNREADABLE);
        assert_eq!(
            A11yEvent::SearchFailed {
                message: vault_error_detail(&refusal),
            }
            .render(),
            "Search error: Check the quotes, symbols and operators in your search."
        );
        assert_eq!(
            A11yEvent::BaseQueryPreviewFailed {
                detail: format!("file.matches: {SEARCH_QUERY_UNREADABLE}"),
            }
            .render(),
            "Preview failed: file.matches: Check the quotes, symbols and operators in your search."
        );
    }

    /// Plan 47 CB-13 (#1727, CD7): the refusal of a case-only rename the
    /// volume did not make is the owner's sentence, for a file and for a
    /// folder, and reaches the host unchanged through `vault_error_detail`.
    #[test]
    fn the_case_only_rename_refusal_is_cores_sentence() {
        assert_eq!(
            case_only_rename_refused("Note.md", "note.md"),
            "This drive keeps the capitalization a file was created with, so Note.md was not renamed to note.md."
        );
        assert!(
            case_only_rename_refused("Docs", "docs").ends_with("so Docs was not renamed to docs.")
        );
        let refusal = VaultError::InvalidArgument {
            message: case_only_rename_refused("Note.md", "note.md"),
        };
        assert_eq!(
            vault_error_detail(&refusal),
            case_only_rename_refused("Note.md", "note.md")
        );
    }

    /// W7-7 (#1249): a save the host refused because its editor produced
    /// no verified snapshot reads in core's sentence, not the host's
    /// exception text, inside the same NoteSaveBlocked template as every
    /// other failed save.
    #[test]
    fn editor_integrity_detail_is_cores_sentence() {
        assert_eq!(
            editor_integrity_detail(),
            "The editor's text failed its integrity check."
        );
        assert_eq!(
            A11yEvent::NoteSaveBlocked {
                filename: "notes.md".into(),
                detail: editor_integrity_detail(),
            }
            .render(),
            "Save blocked. Could not save notes.md: The editor's text failed its \
             integrity check. Your edits remain in the editor."
        );
    }

    /// #1140 (owner decision D9, plan 43 PR 9) and plan 47 CB-14 (#1395):
    /// the landed-but-unindexed create caveat is core's, so both hosts speak
    /// one sentence, and it closes a reason that has no terminal punctuation
    /// of its own before "It will appear …" (the save twin's rule,
    /// `an_unindexed_save_detail_closes_its_reason`). Medium: it follows the
    /// create's own sentence and never replaces it, so the template flow's
    /// High created sentence still wins the tab-switch race.
    #[test]
    fn the_unindexed_create_caveat_closes_its_reason() {
        let event = A11yEvent::CreatePublishedUnindexed {
            name: "landed-outcome.md".into(),
            reason: "invalid argument: test fault: injected failure after write, \
                     before index commit"
                .into(),
        };
        assert_eq!(
            event.render(),
            "landed-outcome.md was written but not indexed: invalid argument: test fault: \
             injected failure after write, before index commit. It will appear in listings \
             after the next scan; do not recreate it."
        );
        assert_eq!(event.priority(), A11yPriority::Medium);
        // A reason that already closes its sentence is not closed twice.
        assert_eq!(
            A11yEvent::CreatePublishedUnindexed {
                name: "notes.md".into(),
                reason: "the index is locked.".into(),
            }
            .render(),
            "notes.md was written but not indexed: the index is locked. It will appear in \
             listings after the next scan; do not recreate it."
        );
    }

    /// #1140 review (codoki on #1396): an empty or blank reason leaves no
    /// dangling separator. The colon goes and the clause closes, which is
    /// `NoteSaveBlocked`'s rule for a missing detail
    /// (`an_empty_detail_leaves_no_dangling_separator`), rather than
    /// "indexed:  It will …". A non-empty reason is closed once (#1395).
    #[test]
    fn an_empty_create_reason_leaves_no_dangling_separator() {
        for reason in ["", " ", "   ", "\n", "\t \n"] {
            let event = A11yEvent::CreatePublishedUnindexed {
                name: "notes.md".into(),
                reason: reason.into(),
            };
            assert_eq!(
                event.render(),
                "notes.md was written but not indexed. It will appear in listings after \
                 the next scan; do not recreate it.",
                "{reason:?}"
            );
            assert_eq!(event.priority(), A11yPriority::Medium, "{reason:?}");
        }
        assert_eq!(
            A11yEvent::CreatePublishedUnindexed {
                name: "notes.md".into(),
                reason: "database error: disk I/O error".into(),
            }
            .render(),
            "notes.md was written but not indexed: database error: disk I/O error. It will \
             appear in listings after the next scan; do not recreate it.",
            "a non-empty reason is closed once"
        );
    }

    /// Plan 47 CB-14 (#1660, owner decision CD8): a task toggle whose bytes
    /// landed but whose index commit failed says it landed, with the index
    /// caveat, in one sentence: the toggle's own words, then the save twin's
    /// clause, its reason closed once. Medium, as `TaskToggled` is: the
    /// write happened.
    #[test]
    fn a_landed_unindexed_toggle_says_it_landed() {
        let seam = "test fault: injected failure after write, before index commit";
        for (completed, detail, expected) in [
            (
                true,
                seam,
                "Task completed. Saved, but not indexed yet: test fault: injected failure \
                 after write, before index commit. It will appear after the next scan.",
            ),
            (
                false,
                seam,
                "Task reopened. Saved, but not indexed yet: test fault: injected failure \
                 after write, before index commit. It will appear after the next scan.",
            ),
            (
                true,
                "database is locked",
                "Task completed. Saved, but not indexed yet: database is locked. It will \
                 appear after the next scan.",
            ),
            (
                true,
                "the index is locked.",
                "Task completed. Saved, but not indexed yet: the index is locked. It will \
                 appear after the next scan.",
            ),
            (
                true,
                "The system cannot find the file specified. (os error 2)",
                "Task completed. Saved, but not indexed yet: The system cannot find the file \
                 specified. (os error 2). It will appear after the next scan.",
            ),
            (
                true,
                "",
                "Task completed. Saved, but not indexed yet. It will appear after the next scan.",
            ),
            (
                false,
                "  \n",
                "Task reopened. Saved, but not indexed yet. It will appear after the next scan.",
            ),
        ] {
            let event = A11yEvent::TaskToggledUnindexed {
                completed,
                detail: detail.into(),
            };
            assert_eq!(event.render(), expected, "{completed} {detail:?}");
            assert_eq!(event.priority(), A11yPriority::Medium, "{detail:?}");
        }
    }

    /// Plan 47 CB-14 (lead's ruling on CD8's sentence): the landed toggle
    /// speaks the innermost error's own message. Core flattens the failed
    /// step's error with `to_string()` where it creates `SavedButUnindexed`,
    /// so an index failure's detail reads "database error: sqlite error:
    /// database is locked"; the sentence drops exactly the Display wrappers
    /// core puts in front of an inner error, so it reads as CD8 shows. Only
    /// the event's composition does this: the save detail keeps the
    /// wrappers, and a wrapper's words later in the text are not cut.
    #[test]
    fn the_landed_toggle_speaks_the_innermost_error_message() {
        let locked = rusqlite::Error::SqliteFailure(
            rusqlite::ffi::Error::new(rusqlite::ffi::SQLITE_BUSY),
            Some("database is locked".into()),
        );
        let db = VaultError::Db(crate::db::DbError::Sqlite(locked));
        let io = VaultError::Io(std::io::Error::other("Access is denied. (os error 5)"));
        for (error, inner) in [
            (&db, "database is locked"),
            (&io, "Access is denied. (os error 5)"),
        ] {
            let flattened = error.to_string();
            assert_ne!(
                flattened, inner,
                "premise: core's Display wraps the inner error"
            );
            let event = A11yEvent::TaskToggledUnindexed {
                completed: true,
                detail: flattened.clone(),
            };
            assert_eq!(
                event.render(),
                format!(
                    "Task completed. {}",
                    vault_error_detail(&VaultError::SavedButUnindexed {
                        new_content_hash: "c".repeat(64),
                        detail: inner.into(),
                    })
                ),
                "{flattened:?}"
            );
            // The save detail, every other caller's, keeps the wrappers.
            assert!(
                vault_error_detail(&VaultError::SavedButUnindexed {
                    new_content_hash: "c".repeat(64),
                    detail: flattened.clone(),
                })
                .contains(&flattened),
                "{flattened:?}"
            );
        }
        assert_eq!(
            A11yEvent::TaskToggledUnindexed {
                completed: true,
                detail: "invalid argument: the database error: field".into(),
            }
            .render(),
            "Task completed. Saved, but not indexed yet: invalid argument: the database \
             error: field. It will appear after the next scan.",
            "only a leading wrapper is dropped"
        );
    }

    /// Plan 47 CB-14 (#1660, #1395): the save twin's detail closes a reason
    /// that has none of its own, so it no longer runs into "It will appear
    /// …", and a blank reason drops the colon. Verbatim otherwise: the
    /// wrappers stay (`the_landed_toggle_speaks_the_innermost_error_message`).
    #[test]
    fn an_unindexed_save_detail_closes_its_reason() {
        let detail = |text: &str| {
            vault_error_detail(&VaultError::SavedButUnindexed {
                new_content_hash: "c".repeat(64),
                detail: text.into(),
            })
        };
        assert_eq!(
            detail("database error: sqlite error: database is locked"),
            "Saved, but not indexed yet: database error: sqlite error: database is locked. \
             It will appear after the next scan."
        );
        assert_eq!(
            detail("the index is locked."),
            "Saved, but not indexed yet: the index is locked. It will appear after the next scan."
        );
        assert_eq!(
            detail("io error: The system cannot find the file specified. (os error 2)"),
            "Saved, but not indexed yet: io error: The system cannot find the file specified. \
             (os error 2). It will appear after the next scan."
        );
        for blank in ["", " ", "\t\n"] {
            assert_eq!(
                detail(blank),
                "Saved, but not indexed yet. It will appear after the next scan.",
                "{blank:?}"
            );
        }
    }

    /// Plan 47 CB-14: the landed toggle's caveat and the save detail are one
    /// clause, so the two can never read differently for the same reason.
    #[test]
    fn the_landed_toggle_and_the_save_detail_share_one_clause() {
        for text in [
            "test fault: injected failure after write, before index commit",
            "database is locked",
            "the index is locked.",
            "(os error 2)",
            "Why?",
            "",
            "   ",
        ] {
            for completed in [true, false] {
                let toggled = A11yEvent::TaskToggledUnindexed {
                    completed,
                    detail: text.into(),
                }
                .render();
                let lead = if completed {
                    "Task completed. "
                } else {
                    "Task reopened. "
                };
                let clause = toggled
                    .strip_prefix(lead)
                    .expect("the toggle's own sentence leads");
                assert_eq!(
                    clause,
                    vault_error_detail(&VaultError::SavedButUnindexed {
                        new_content_hash: "c".repeat(64),
                        detail: text.into(),
                    }),
                    "{text:?}"
                );
            }
        }
    }

    /// W7-7 (#1249, #1251): an empty or blank carried detail never leaves
    /// a dangling separator. A read error with no message (an exception
    /// whose message is empty) is core's own sentence, and a save failure
    /// with no detail drops the colon; a padded one is trimmed.
    #[test]
    fn an_empty_detail_leaves_no_dangling_separator() {
        for (message, expected) in [
            ("", "Embed preview for X. Could not read embed."),
            ("   ", "Embed preview for X. Could not read embed."),
            ("\n", "Embed preview for X. Could not read embed."),
            (
                "  disk on fire  ",
                "Embed preview for X. Could not read embed: disk on fire.",
            ),
        ] {
            let event = A11yEvent::EmbedPreviewUnavailable {
                target: "X".into(),
                reason: EmbedUnresolvedReason::ReadError {
                    message: message.into(),
                },
            };
            assert_eq!(event.render(), expected, "{message:?}");
        }
        for (detail, expected) in [
            (
                "",
                "Save blocked. Could not save notes.md. Your edits remain in the editor.",
            ),
            (
                "  ",
                "Save blocked. Could not save notes.md. Your edits remain in the editor.",
            ),
            (
                " Access is denied. (os error 5) ",
                "Save blocked. Could not save notes.md: Access is denied. (os error 5). \
                 Your edits remain in the editor.",
            ),
        ] {
            let event = A11yEvent::NoteSaveBlocked {
                filename: "notes.md".into(),
                detail: detail.into(),
            };
            assert_eq!(event.render(), expected, "{detail:?}");
        }
    }

    /// W7-7 (#1251): carried titles and reasons close their sentence
    /// exactly once, and an empty one leaves the lead alone.
    #[test]
    fn carried_text_closes_its_sentence_exactly_once() {
        let lead = "Embed preview for X.";
        for (text, expected) in [
            (
                "Target not found: X",
                "Embed preview for X. Target not found: X.",
            ),
            (
                "Nested embed depth limit reached.",
                "Embed preview for X. Nested embed depth limit reached.",
            ),
            ("Why?", "Embed preview for X. Why?"),
            ("Stop!", "Embed preview for X. Stop!"),
            (
                "A long title\u{2026}",
                "Embed preview for X. A long title\u{2026}",
            ),
            ("  padded  ", "Embed preview for X. padded."),
            ("", "Embed preview for X."),
            ("   ", "Embed preview for X."),
        ] {
            assert_eq!(lead_then_sentence(lead, text), expected, "{text:?}");
        }
    }

    /// Contract 38 D-3 as amended by W7-7 PR 7 (OD-6, R-9): the open
    /// scan speaks BOTH counts — distinct ones, so a host forwarding one
    /// count twice is caught — and a touched-but-unchanged vault says
    /// "0 new or changed".
    #[test]
    fn the_scan_finished_copy_speaks_seen_and_changed_as_two_counts() {
        let render = |files_seen, files_changed| {
            A11yEvent::VaultScanFinished {
                files_seen,
                files_changed,
            }
            .render()
        };
        assert_eq!(render(9, 2), "Scan complete. 9 files, 2 new or changed.");
        assert_eq!(render(1, 0), "Scan complete. 1 file, 0 new or changed.");
        assert_eq!(
            render(120, 0),
            "Scan complete. 120 files, 0 new or changed."
        );
        assert_eq!(render(0, 0), "Scan complete. 0 files, 0 new or changed.");
    }

    /// R-9: one completion sentence per rescan, the same for every reason
    /// (hosts own the foreground and watcher gates; plan 43 PR 20's Q4:
    /// the watcher speaks the shared sentence); "No changes" only for a
    /// complete scan with nothing new, changed or removed — a partial one
    /// speaks its honest error count instead.
    #[test]
    fn a_rescan_speaks_one_sentence_and_a_partial_one_never_says_no_changes() {
        for reason in [
            RescanReason::Explicit,
            RescanReason::Foreground,
            RescanReason::Watcher,
        ] {
            let finished = |changed, removed| A11yEvent::VaultRescanFinished {
                reason,
                changed,
                removed,
            };
            for (event, expected) in [
                (finished(0, 0), "Files refreshed. No changes."),
                (
                    finished(1, 0),
                    "Files refreshed. 1 new or changed, 0 removed.",
                ),
                (
                    finished(0, 1),
                    "Files refreshed. 0 new or changed, 1 removed.",
                ),
                (
                    finished(5, 2),
                    "Files refreshed. 5 new or changed, 2 removed.",
                ),
            ] {
                assert_eq!(event.priority(), Medium, "{event:?}");
                assert_eq!(event.render(), expected, "{event:?}");
            }
        }
        for (errors, expected) in [
            (
                1,
                "Files refreshed with errors. 1 error; results may be incomplete.",
            ),
            (
                4,
                "Files refreshed with errors. 4 errors; results may be incomplete.",
            ),
        ] {
            let event = A11yEvent::VaultRescanIncomplete { errors };
            assert_eq!(event.priority(), Medium);
            assert_eq!(event.render(), expected);
            assert!(!event.render().contains("No changes"));
        }
    }

    /// Plan 43 PR 21a (#1293; design 21 §4.7, owner decision Q1): a rescan
    /// whose change-feed window was a gap, too large or uncounted speaks its
    /// own scan's counts and says other sessions' changes were not counted —
    /// the same for every reason, at its siblings' tier, and never "No
    /// changes." alone.
    #[test]
    fn an_uncounted_rescan_says_other_sessions_were_not_counted() {
        for reason in [
            RescanReason::Explicit,
            RescanReason::Foreground,
            RescanReason::Watcher,
        ] {
            let uncounted = |changed, removed| A11yEvent::VaultRescanFinishedUncounted {
                reason,
                changed,
                removed,
            };
            for (event, expected) in [
                (
                    uncounted(0, 0),
                    "Files refreshed. No changes found; changes from other Slate sessions \
                     were not counted.",
                ),
                (
                    uncounted(1, 0),
                    "Files refreshed. 1 new or changed, 0 removed; changes from other Slate \
                     sessions were not counted.",
                ),
                (
                    uncounted(0, 3),
                    "Files refreshed. 0 new or changed, 3 removed; changes from other Slate \
                     sessions were not counted.",
                ),
            ] {
                assert_eq!(event.priority(), Medium, "{event:?}");
                assert_eq!(event.render(), expected, "{event:?}");
                assert_ne!(event.render(), "Files refreshed. No changes.");
            }
        }
    }

    /// Plan 44 WB-29 §7: every hot-exit reason completes
    /// `UnsavedNotesNotKept` as one sentence — lower-case, no full stop of
    /// its own — and the discard-pending prompt's choices are core's.
    #[test]
    fn every_hot_exit_reason_completes_the_not_kept_sentence() {
        for (reason, expected) in [
            (
                HOT_EXIT_REASON_TAKEN_OVER,
                "Your unsaved notes cannot be kept for next time: Slate no longer holds the kept \
                 copy of one of these notes.",
            ),
            (
                HOT_EXIT_REASON_DISCARD_PENDING,
                "Your unsaved notes cannot be kept for next time: an earlier discard of the kept \
                 copies has not finished.",
            ),
            (
                HOT_EXIT_REASON_DISCARDED,
                "Your unsaved notes cannot be kept for next time: you chose to discard them.",
            ),
            (
                HOT_EXIT_REASON_HELD_ELSEWHERE,
                "Your unsaved notes cannot be kept for next time: another Slate window is still \
                 using this vault's kept copies.",
            ),
            (
                HOT_EXIT_REASON_EARLIER_WORK_PENDING,
                "Your unsaved notes cannot be kept for next time: Slate is still finishing \
                 earlier work on this vault's kept copies.",
            ),
            (
                HOT_EXIT_REASON_TIMED_OUT,
                "Your unsaved notes cannot be kept for next time: saving them took longer than \
                 4 seconds.",
            ),
            (
                HOT_EXIT_REASON_DRAFTS_NOT_KEPT,
                "Your unsaved notes cannot be kept for next time: unsaved property changes and \
                 notes recovered from the Trash are not kept.",
            ),
        ] {
            let event = A11yEvent::UnsavedNotesNotKept {
                reason: reason.into(),
            };
            assert_eq!(event.render(), expected);
            assert_eq!(event.priority(), A11yPriority::High);
        }
        assert_eq!(
            [
                HOT_EXIT_CHOICE_TRY_AGAIN,
                HOT_EXIT_CHOICE_CLOSE_KEEPING_COPIES,
                HOT_EXIT_CHOICE_CANCEL,
                HOT_EXIT_CHOICES_YES_NO_CANCEL,
            ],
            [
                "Try again",
                "Close and keep the copies",
                "Cancel",
                "Choose Yes to try again, No to close and keep the copies, or Cancel to keep \
                 the vault open.",
            ]
        );
    }

    /// The full corpus golden: every representative event's exact
    /// (priority, text). THIS TABLE IS THE CONTRACT — a wording change
    /// here is a product decision (and a §W-D parity change), never a
    /// drive-by.
    #[test]
    fn corpus_renders_the_shipped_strings() {
        let expected: Vec<(A11yPriority, &str)> = vec![
            (Medium, "Files."),
            (Medium, "Outline panel."),
            (Medium, "Menu bar."),
            (Medium, "Editor pane. Empty."),
            (Medium, "Right pane panels."),
            (Medium, "Status bar. Scan finished: 90 files indexed."),
            (Medium, "Status bar."),
            (Medium, "Status bar. Scanning 120 files."),
            (Medium, "Editor pane 2 of 3, notes.md."),
            (Medium, "Now notes.md, tab 1 of 4."),
            (Medium, "notes.md, tab 1 of 1."),
            (Medium, "Tab bar. notes.md, tab 2 of 3."),
            (Medium, "Closed draft.md. notes.md is active."),
            (Medium, "Closed draft.md."),
            (Medium, "No split panes to resize."),
            (Medium, "Pane resized, 60 percent."),
            (Medium, "Files sidebar resized, 310 pixels."),
            (Medium, "Right pane at its narrowest, 200 pixels."),
            (Medium, "Files sidebar at its widest, 600 pixels."),
            (
                Medium,
                "The graph opens in a single pane. Split from a note instead.",
            ),
            (Medium, "Right pane shown."),
            (Medium, "Right pane hidden."),
            (Medium, "Files sidebar shown."),
            (Medium, "Files sidebar hidden."),
            (Medium, "History panel."),
            (Medium, "gone.md no longer exists."),
            (High, "Could not reopen notes.md: invalid UTF-8"),
            (Medium, "Reopened notes.md."),
            (Medium, "Reopened Open tasks."),
            (Medium, "Reopened Graph."),
            (
                Medium,
                "Vault Garden opened. Scanning files for the sidebar.",
            ),
            (Medium, "Removed Garden from recent vaults."),
            (
                Medium,
                "Welcome to Slate. Open Vault button focused. Press Return or Command-O to choose a folder of Markdown files.",
            ),
            (
                Medium,
                "Welcome to Slate. Open Vault button focused. Press Return or Command-O to choose a folder of Markdown files. 1 recent vault listed below.",
            ),
            (
                Medium,
                "Welcome to Slate. Open Vault button focused. Press Return or Command-O to choose a folder of Markdown files. 2 recent vaults listed below.",
            ),
            (High, "Open a vault to use the command palette."),
            (Medium, "Open a vault first. Search works inside a vault."),
            (Medium, "Scanning vault. 1 file to index."),
            (Medium, "Scanning vault. 2 files to index."),
            (Medium, "Indexed 1 of 1 file."),
            (Medium, "Indexed 1 of 2 files."),
            (Medium, "Scan complete. 1 file, 1 new or changed."),
            (Medium, "Scan complete. 9 files, 2 new or changed."),
            (Medium, "Scan complete. 2 files, 0 new or changed."),
            (Medium, "Files refreshed. 1 new or changed, 0 removed."),
            (Medium, "Files refreshed. No changes."),
            (Medium, "Files refreshed. 2 new or changed, 1 removed."),
            (Medium, "Files refreshed. 1 new or changed, 0 removed."),
            (Medium, "Files refreshed. 0 new or changed, 2 removed."),
            (
                Medium,
                "Files refreshed. 1 new or changed, 0 removed; changes from other Slate sessions were not counted.",
            ),
            (
                Medium,
                "Files refreshed. No changes found; changes from other Slate sessions were not counted.",
            ),
            (
                Medium,
                "Files refreshed. 2 new or changed, 1 removed; changes from other Slate sessions were not counted.",
            ),
            (
                Medium,
                "Files refreshed. 0 new or changed, 2 removed; changes from other Slate sessions were not counted.",
            ),
            (
                Medium,
                "Files refreshed with errors. 1 error; results may be incomplete.",
            ),
            (
                Medium,
                "Files refreshed with errors. 3 errors; results may be incomplete.",
            ),
            (Medium, "Search returned no results."),
            (Medium, "Search returned 1 result."),
            (Medium, "Search returned 7 results."),
            (Medium, "Search error: the index is unavailable"),
            (Medium, "Opened notes.md, line 12: the quick brown fox"),
            (
                Medium,
                "Cannot open external link ftp://example.com. Only web and mail links are supported.",
            ),
            (Medium, "Opened external link in default browser."),
            (Medium, "Could not open external link https://example.com."),
            (Medium, "Missing Note is unresolved. Cannot open."),
            (Medium, "Opened Help in your default browser."),
            (Medium, "Could not open Help."),
            (High, "Opened notes.md."),
            (Medium, "Citation is not loaded yet."),
            (Medium, "No resolved embed at cursor."),
            (Medium, "No embed at cursor."),
            (Medium, "Nothing to activate at cursor."),
            (Medium, "Could not find that heading."),
            (Medium, "Could not scroll to Roadmap."),
            (Medium, "Scrolled to Roadmap."),
            (Medium, "Scrolled to notes.md, line 40."),
            (Medium, "Opened notes.md, line 40."),
            (Medium, "Opened notes.md."),
            (Medium, "Showing notes."),
            (High, "Citation: Mack et al. 2021, page 42"),
            (High, "Citation. Unresolved citation: smith2020"),
            (
                High,
                "Embed preview for Whipped cream. Embedded note: recipes/Whipped cream.md.",
            ),
            (
                High,
                "Embed preview for recipes#Glaze. Embedded section: Glaze from recipes.md.",
            ),
            (
                High,
                "Embed preview for recipes. Embedded block from recipes.md.",
            ),
            (
                High,
                "Embed preview for pie.png. Embedded image: A slice of pie.",
            ),
            (High, "Embed preview for pie.png. Embedded image: pie.png."),
            (
                High,
                "Embed preview for Reading list.base. Embedded base: Reading list.",
            ),
            (High, "Embed preview for Target. Target not found: Target."),
            (
                High,
                "Embed preview for recipes#Glaze. Heading not found: Glaze in recipes.md.",
            ),
            (
                High,
                "Embed preview for recipes^step-3. Block not found: step-3 in recipes.md.",
            ),
            (
                High,
                "Embed preview for Deep. Nested embed depth limit reached.",
            ),
            (
                High,
                "Embed preview for Locked. Could not read embed: Access is denied. (os error 5).",
            ),
            (
                High,
                "Embed preview for Target. Could not read embed: sqlite error: database disk image is malformed.",
            ),
            (
                High,
                "Citation summary. 0 citations referencing 0 unique sources.",
            ),
            (
                High,
                "Citation summary. 1 citation referencing 2 unique sources.",
            ),
            (
                High,
                "Citation summary. 2 citations referencing 1 unique source.",
            ),
            (
                High,
                "Citation expanded. VizWiz: Nearly Real-Time Answers to Visual Questions.",
            ),
            (High, "Citation expanded."),
            (
                High,
                "Unresolved citation: smith2020. This key isn't in any bibliography source.",
            ),
            (
                High,
                "Cannot toggle task. The editor has unsaved changes in notes.md. Save the note first.",
            ),
            (
                Medium,
                "Toggle blocked. notes.md was modified externally. Resolve in the dialog.",
            ),
            (Medium, "Task completed."),
            (Medium, "Task reopened."),
            (High, "Task could not be toggled: The disk is full."),
            (High, "Task could not be toggled."),
            (
                Medium,
                "Task completed. Saved, but not indexed yet: database is locked. It will appear \
                 after the next scan.",
            ),
            (
                Medium,
                "Task reopened. Saved, but not indexed yet: database is locked. It will appear \
                 after the next scan.",
            ),
            (
                Medium,
                "Task completed. Saved, but not indexed yet: the index is locked. It will appear \
                 after the next scan.",
            ),
            (
                Medium,
                "Task completed. Saved, but not indexed yet. It will appear after the next scan.",
            ),
            (Medium, "Tasks review. Open tasks."),
            (Medium, "Filter set to All tasks."),
            (Medium, "Saved notes.md."),
            (
                Medium,
                "Save blocked. notes.md was modified externally. Resolve in the dialog.",
            ),
            (
                High,
                "Save blocked. Could not save notes.md: modified externally. Your edits remain in the editor.",
            ),
            (
                High,
                "Save blocked. Could not save notes.md: Something named notes.md already exists there. Your edits remain in the editor.",
            ),
            (
                High,
                "Save blocked. notes.md was modified externally. Your edits remain in the editor.",
            ),
            (
                Medium,
                "notes.md was written but not indexed: the index is locked. It will appear \
                 in listings after the next scan; do not recreate it.",
            ),
            (
                Medium,
                "notes.md was written but not indexed: database error: disk I/O error. It will \
                 appear in listings after the next scan; do not recreate it.",
            ),
            (High, "Restored version from July 19, 2026 at 9:41 AM."),
            (High, "Restored notes.md."),
            (High, "Restored notes.md as notes-restored.md."),
            (Medium, "Open a note to print."),
            (Medium, "Print dialog opened for notes.md."),
            (Medium, "Checking 1,024 selected items before Move."),
            (Medium, "Copied."),
            (
                Medium,
                "Sidebar settings still use defaults. the file is malformed.",
            ),
            (
                Medium,
                "Sidebar settings reloaded. Some pinned notes or sort overrides may still reference old locations.",
            ),
            (Medium, "Sidebar settings reloaded."),
            (Medium, "Copied 2 files to the vault root."),
            (
                Medium,
                "Copied 3 files and 1 folder to Inbox. Import cancelled; completed copies remain.",
            ),
            (
                Medium,
                "No items were imported to the vault root. Import cancelled; completed copies \
                 remain.",
            ),
            (
                Medium,
                "Copied 4 files to Notes. 2 items were not imported.",
            ),
            (
                Medium,
                "Copied 120 files and 3 folders to Inbox. Import stopped at the 10,000-item \
                 safety limit; remaining entries were not enumerated.",
            ),
            (Medium, "Moved 2 items to Notes."),
            (
                Medium,
                "Found 1 destination item during reconciliation to Notes.",
            ),
            (
                Medium,
                "Copied 1 file and moved 2 items to Notes. 1 import warning needs attention.",
            ),
            (
                Medium,
                "Copied 2 files and 1 folder and moved 3 items and found 2 destination items \
                 during reconciliation to Notes. 2 import warnings need attention.",
            ),
            (
                Medium,
                "Copied 1,032 files and 1,000 folders to Archive. 1,500 items were not \
                 imported. Import stopped at the 10,000-item safety limit; remaining entries \
                 were not enumerated.",
            ),
            (
                Medium,
                "Copied 1,032 files and moved 1,200 items and found 1,001 destination items \
                 during reconciliation to Notes. 2,000 import warnings need attention.",
            ),
            (
                Medium,
                "Copied 1 file and 1 folder and moved 1 item to Notes. 1 item was not \
                 imported. 1 import warning needs attention.",
            ),
            (High, "Cancelling import…"),
            (Medium, "Vault closed. Returned to the welcome screen."),
            (
                Medium,
                "All changes saved. Vault closed. Returned to the welcome screen.",
            ),
            (
                Medium,
                "Changes discarded. Vault closed. Returned to the welcome screen.",
            ),
            (Medium, "Properties updated."),
            (Medium, "Property tags updated."),
            (Medium, "Property tags deleted."),
            (
                Medium,
                "Property edit blocked. notes.md was modified externally. Resolve in the dialog.",
            ),
            (
                High,
                "Properties source not applied: the YAML does not parse",
            ),
            (High, "Property edit failed: io error"),
            (Medium, "Properties reloaded."),
            (
                High,
                "Properties reloaded. The note body also changed externally; saving it will require conflict resolution.",
            ),
            (High, "The note changed again."),
            (High, "The note changed while saving."),
            (High, "Properties could not be reloaded: io error"),
            (Medium, "Retained property update copied."),
            (
                High,
                "The saved property update in notes could not be verified. Reopen the note to copy or resolve the retained update.",
            ),
            (
                Medium,
                "Using the current saved properties. The retained update was discarded.",
            ),
            (High, "The retained property update could not be reapplied."),
            (
                High,
                "Slate still could not reload the saved property update. io error",
            ),
            (
                High,
                "Slate couldn\u{2019}t load the current properties. The retained update is still available. io error",
            ),
            (High, "Add property"),
            (Medium, "Source changes discarded."),
            (High, "Bulk rename property"),
            (High, "Some open notes could not be reloaded."),
            (High, "Rename failed: io error"),
            (Medium, "3 renamed, 1 skipped, 0 failed."),
            (Medium, "1 file will be renamed, 0 skipped, 0 errors."),
            (Medium, "3 files will be renamed, 2 skipped, 0 errors."),
            (Medium, "Duplicate applies to files only."),
            (Medium, "Math speech style: ClearSpeak."),
            (Medium, "Math verbosity: Verbose."),
            (Medium, "Math braille code: Nemeth."),
            (Medium, "Code preamble verbosity: Concise."),
            (Medium, "Editor text size 110 percent."),
            (Medium, "Check spelling while typing on."),
            (Medium, "Check spelling while typing off."),
            (Medium, "Citation style: APA."),
            (Medium, "Citations, 1 citation."),
            (Medium, "Citations, 3 citations."),
            (Medium, "Outline, 1 heading."),
            (Medium, "Outline, 5 headings."),
            (Medium, "File list, 1 item"),
            (Medium, "File list, 12 items"),
            (Medium, "File list, 1 item. Filtered by tag two words."),
            (Medium, "File list, 0 items. Filtered by tag project alpha."),
            (Medium, "Filter cleared."),
            (Medium, "4 items selected"),
            (Medium, "1 item selected"),
            (Medium, "No items selected"),
            (Medium, "Selected: Archive, folder"),
            (Medium, "Selected: notes"),
            (Medium, "2 recent files"),
            (Medium, "1 recent file"),
            (Medium, "0 recent files"),
            (Medium, "No files matching \"zzz\""),
            (Medium, "2 files matching \"foo\""),
            (Medium, "1 file matching \"foo\""),
            (Medium, "Selected: Save"),
            (
                Medium,
                "Selected: Save. Unavailable: A structural operation is in progress.",
            ),
            (Medium, "No commands match \"zzz\""),
            (Medium, "1 command matching \"save\""),
            (Medium, "4 commands matching \"e\""),
            (High, "Save failed: disk full"),
            (High, "Save failed."),
            (High, "Command not found: slate.nope"),
            (High, "A structural operation is in progress."),
            (High, "The preview is still running."),
            (High, "The rename is still running."),
            (High, "Folders are still expanding."),
            (Medium, "Select a theme. Selected: Dark, current."),
            (Medium, "Selected: Dark, current"),
            (Medium, "Selected: Light"),
            (Medium, "No choices match \"zzz\""),
            (Medium, "1 choice matching \"li\""),
            (Medium, "2 choices matching \"t\""),
            (Medium, "Theme: Light."),
            (Medium, "Accent color: Slate gold."),
            (Medium, "Settings"),
            (Medium, "Recent search: fox"),
            (Medium, "2 recent files"),
            (Medium, "1 recent file"),
            (Medium, "2 files matching \"foo\""),
            (Medium, "1 file matching \"foo\""),
            (Medium, "No files matching \"zzz\""),
            (Medium, "Base view as cards."),
            (Medium, "Base view switcher. 1 view."),
            (Medium, "Base view switcher. 2 views."),
            (Medium, "New Bases query builder."),
            (Medium, "Editing filters for Table."),
            (
                Medium,
                "Base filters could not be opened in the builder: io error",
            ),
            (Medium, "Base preview failed: bad expression"),
            (Medium, "Saved builder changes to view."),
            (Medium, "Base view could not be saved: io error"),
            (Medium, "Enter a saved query name before saving."),
            (Medium, "Saved query Open tasks."),
            (Medium, "Saved query could not be created: io error"),
            (Medium, "Updated saved query Open tasks."),
            (Medium, "Saved query could not be updated: io error"),
            (Medium, "Base view: Cards."),
            (Medium, "Base sort could not be saved: io error"),
            (Medium, "Base refreshed."),
            (Medium, "Base: Reading"),
            (Medium, "Base: Reading, view: Table"),
            (Medium, "Base: Reading, view: Table, quick filter: CAFE"),
            (Medium, "12 results."),
            (Medium, "12 results. Base: Reading, quick filter: CAFE."),
            (Medium, "0 of 0 results"),
            (Medium, "1 of 1 result"),
            (Medium, "1 of 2 results"),
            (Medium, "Sort 1 cannot be moved."),
            (Medium, "Sort 1 is already first."),
            (Medium, "Sort 2 is already last."),
            (Medium, "Sort 1 moved down to position 2 of 3."),
            (Medium, "Status column moved up to position 1 of 3."),
            (Medium, "Preview not loaded."),
            (Medium, "Preview loading."),
            (Medium, "12 results."),
            (Medium, "12 results. First result: Alpha"),
            (Medium, "12 results. First result: Alpha"),
            (Medium, "Preview failed: invalid expression"),
            (Medium, "Sorted by Status, ascending"),
            (Medium, "Sorted by Status, descending"),
            (Medium, "Saved sort by Status, ascending."),
            (Medium, "Saved sort by Status, descending."),
            (Medium, "Saved query Open tasks is no longer available."),
            (Medium, "Saved query is no longer available."),
            (Medium, "Queries could not be refreshed: io error"),
            (Medium, "Editing Open tasks in builder."),
            (Medium, "Saved query could not be edited: io error"),
            (Medium, "Enter a saved query name before renaming."),
            (Medium, "Renamed saved query to Open tasks."),
            (Medium, "Saved query could not be renamed: io error"),
            (Medium, "Deleted saved query."),
            (Medium, "Saved query could not be deleted: io error"),
            (Medium, "Choose a .base path before exporting."),
            (Medium, "Exported saved query as Open tasks.base."),
            (Medium, "Saved query could not be exported: io error"),
            (Medium, "Choose a path inside the vault."),
            (Medium, "Enter a dashboard name before saving."),
            (Medium, "Saved dashboard Reading."),
            (Medium, "Dashboard could not be saved: io error"),
            (Medium, "Updated dashboard Reading."),
            (Medium, "Dashboard could not be updated: io error"),
            (Medium, "Dashboard section changed; reload and try again."),
            (Medium, "Dashboard section could not be removed: io error"),
            (Medium, "Dashboard section could not be replaced: io error"),
            (Medium, "Deleted dashboard."),
            (Medium, "Dashboard could not be deleted: io error"),
            (Medium, "Dashboard could not be edited: io error"),
            (Medium, "Dashboard is no longer available."),
            (
                High,
                "Dashboard Reading could not be loaded: unknown dashboard",
            ),
            (Medium, "Base dock updated for active note."),
            (Medium, "Copied link to Reading."),
            (Medium, "Backlinks for Reading."),
            (Medium, "Base view could not be copied: No active base."),
            (Medium, "Copied base view as Markdown."),
            (Medium, "Base view could not be copied: io error"),
            (Medium, "Select a base row first."),
            (
                Medium,
                "No editable property is available for the selected row.",
            ),
            (Medium, "read-only: file metadata"),
            (Medium, "read-only: computed"),
            (Medium, "Saved. Status: Done"),
            (Medium, "Saved. Status: empty"),
            (Medium, "Saved. Row no longer matches this view"),
            (Medium, "Base edit failed: io error"),
            (Medium, "Edit canceled."),
            (Medium, "Exported base view."),
            (Medium, "Base view could not be exported: io error"),
            (Medium, "Converted Dataview block to .base."),
            (Medium, "Dataview conversion could not be saved: io error"),
            (Medium, "Export canceled."),
            (Medium, "Must be a finite number."),
            (Medium, "Must be a whole number."),
            (Medium, "Must be a finite decimal number."),
            (Medium, "Must be true or false."),
            (Medium, "Date must be YYYY-MM-DD."),
            (Medium, "Updated: 1 note."),
            (Medium, "Dataview conversion failed: unsupported query"),
            (Medium, "Insert citation lands in V1.x. See Milestone L."),
            (
                Medium,
                "Walk through citations. Switch to the Citations sidebar tab and arrow through the list.",
            ),
            (Medium, "Code copied."),
            (Medium, "No next heading."),
            (Medium, "No previous level 2 heading."),
            (Medium, "No next link."),
            (Medium, "No previous list."),
            (Medium, "No next table."),
            (Medium, "No previous embed."),
            (Medium, "No next code block."),
            (Medium, "Lists and tasks, level 2 heading."),
            (Medium, "Target Note, link."),
            (Medium, "first bullet, list."),
            (Medium, "column a, table."),
            (Medium, "Embedded note Target Note."),
            (Medium, "fn spoken_interior() -> usize { 42 }, code block."),
            (Medium, "No next math."),
            (
                Medium,
                "x equals negative b plus or minus the square root of b squared \
                 minus 4 a c, over 2 a, math.",
            ),
            (Medium, "No next diagram."),
            (Medium, "Flowchart with 3 steps, diagram."),
            (Medium, "Embed."),
            (Medium, "Source: \\nabla^2 f."),
            (Medium, "Source not available."),
            (Medium, "Source: flowchart LR\nA --> B\nB --> C."),
            (Medium, "Source not available."),
            (Medium, "Source not available."),
            (Medium, "No next callout."),
            (Medium, "No previous callout."),
            (Medium, "Careful, warning callout, collapsed."),
            (Medium, "Collapsed."),
            (Medium, "Expanded."),
            (Medium, "Sorted by Status, ascending"),
            (Medium, "Sorted by Due, descending"),
            (Medium, "Ship the plan. Status: Open. Due: Friday"),
            (Medium, "Ship the plan. Status: Open"),
            (Medium, "Done reviewing. Status: Open"),
            (Medium, "Substatus: Opening. Status: Open"),
            (Medium, "Status: Open Questions remain. Status: Open"),
            (Medium, "Status: Open"),
            (Medium, "Group: Open, 1 row"),
            (Medium, "Group: Done, 12 rows. Summary: Count: 12"),
            (
                Medium,
                "Template picker opened. No templates found. \
                 Add a Markdown file to the configured template folder.",
            ),
            (Medium, "Template picker opened. 1 template available."),
            (Medium, "Template picker opened. 7 templates available."),
            (High, "Created Meeting 2026-08-20.md from Meeting."),
            (High, "Composed by a host engine."),
            (Medium, "Restored 1 unsaved note."),
            (Medium, "Restored 3 unsaved notes."),
            (
                Medium,
                "Ideas.md changed on disk after its unsaved edits were kept. The edits are restored; saving will stop and say so before anything is overwritten.",
            ),
            (
                Medium,
                "Ideas.md is no longer on disk. Its unsaved edits are restored as a new note.",
            ),
            (
                Medium,
                "Another file is now at Ideas.md. Its unsaved edits are restored as a new note, and saving will not overwrite that file.",
            ),
            (
                Medium,
                "An unsaved note whose place is no longer in the vault is restored as Recovered note.md.",
            ),
            (
                High,
                "Your unsaved notes cannot be kept for next time: this folder's file system cannot keep a lasting identity for the vault.",
            ),
            (
                High,
                "Slate could not yet discard the kept copies of your unsaved notes. If you close anyway, any copies not yet discarded are kept, and they come back as unsaved notes the next time you open this vault.",
            ),
            // --- Canvas (W6-1 0a, #745) ---
            (Medium, "Research"),
            (Medium, "Text card \"Research\", 2 of 5 in Q3"),
            (
                Medium,
                "Text card \"Research\", 2 of 5 in Q3, 3 connections, red, marked",
            ),
            (Medium, "Group \"Q3\", 1 of 3 in canvas"),
            (
                Medium,
                "File card \"Notes.md\", 1 of 1 in canvas, 1 connection",
            ),
            (Medium, "Entering group \"Q3\", 4 cards"),
            (Medium, "Entering group \"Solo\", 1 card"),
            (Medium, "Leaving group \"Q3\""),
            (Medium, "No canvas view to act on."),
            (
                Medium,
                "Connects to Text card \"Ideas\", labelled \"supports\"",
            ),
            (Medium, "Connected from Text card \"Research\""),
            (Medium, "Linked with Group \"Q3\""),
            (Medium, "Linked with Link card \"example.com\""),
            (
                Medium,
                "Path: Research, then Ideas, then Draft. End of path — 3 cards visited.",
            ),
            (Medium, "Alone on the canvas"),
            (Medium, "Below \"Research\""),
            (
                Medium,
                "Below \"Research\", right of \"Ideas\". Overlapping another card",
            ),
            (Medium, "Above \"Ideas\". Clear of overlaps"),
            (Medium, "320 by 200"),
            (Medium, "Resized to default size: 260 by 140"),
            (
                Medium,
                "Resized to fit to content: 260 by 88. Overlapping another card",
            ),
            (Medium, "Minimum size."),
            (
                Medium,
                "Move mode — \"Research\". Arrows to move, Shift for big steps, Return to place, Escape to cancel.",
            ),
            (
                Medium,
                "Move mode — 3 cards. Arrows to move, Shift for big steps, Return to place, Escape to cancel.",
            ),
            (
                Medium,
                "Resize mode — \"Research\". Left and Right arrows change width, Up and Down change height, Return to apply, Escape to cancel.",
            ),
            (
                Medium,
                "Connect mode — \"Research\". Navigate to the target with the usual movements, Return to connect, Escape to cancel.",
            ),
            (
                High,
                "Move mode is active. Return to commit or Escape to cancel first.",
            ),
            (Medium, "Placed \"Research\"."),
            (Medium, "Placed 3 cards."),
            (Medium, "Resized \"Research\"."),
            (Medium, "Move ended — nothing changed."),
            (Medium, "Resize ended — nothing changed."),
            (Medium, "Connect ended — no target chosen."),
            (Medium, "Move cancelled."),
            (Medium, "Move cancelled — card returned."),
            (Medium, "Move cancelled — cards returned."),
            (Medium, "Resize cancelled."),
            (Medium, "Resize cancelled — size restored."),
            (Medium, "Connect cancelled."),
            (Medium, "Connect cancelled — back at \"Research\"."),
            (Medium, "Created text card \"New idea\" below \"Research\""),
            (Medium, "Created group \"Q3\" right of \"Research\""),
            (Medium, "Created file card \"Notes.md\" above \"Research\""),
            (
                Medium,
                "Created link card \"example.com\" left of \"Research\"",
            ),
            (
                Medium,
                "Created text card \"Untitled\" at the canvas origin",
            ),
            (Medium, "Created canvas \"Roadmap\"."),
            (
                Medium,
                "Created connected card below \"Research\" — connected from \"Research\".",
            ),
            (
                Medium,
                "Connected \"Research\" to \"Ideas\", labelled \"supports\".",
            ),
            (Medium, "Connected \"Research\" to \"Ideas\"."),
            (Medium, "Connection updated, labelled \"supports\"."),
            (Medium, "Connection updated."),
            (Medium, "Moved into group \"Q3\"."),
            (Medium, "Removed from group \"Q3\"."),
            (Medium, "Set \"Research\" to red."),
            (Medium, "Set \"Research\" to no color."),
            (Medium, "Renamed group to \"Q3\"."),
            (Medium, "Updated \"Research\"."),
            (Medium, "\"Research\" now points at notes/research.md."),
            (Medium, "Moved \"Research\" below \"Ideas\"."),
            (Medium, "Duplicated \"Research\" right of \"Research\"."),
            (Medium, "Aligned \"Research\" with \"Ideas\"."),
            (
                Medium,
                "Converted to note notes/research.md. The card now points at it.",
            ),
            (Medium, "Deleted Text card \"Research\" — ⌘Z to undo"),
            (Medium, "Deleted Text card \"Research\""),
            (Medium, "Ungrouped Group \"Q3\" — cards kept — ⌘Z to undo"),
            (Medium, "Deleted 3 cards — Ctrl+Z to undo"),
            (Medium, "Deleted 1 card — ⌘Z to undo"),
            (
                Medium,
                "Deleted connection to \"Ideas\", labelled \"supports\" — ⌘Z to undo",
            ),
            (Medium, "Deleted connection from \"Research\""),
            (Medium, "Deleted connection with \"Q3\" — ⌘Z to undo"),
            (Medium, "Moved 3 cards below \"Research\"."),
            (Medium, "Set 3 cards to cyan."),
            (Medium, "Set 1 card to no color."),
            (Medium, "Grouped 3 cards into \"Q3\"."),
            (Medium, "Duplicated 2 cards — one undo restores."),
            (Medium, "Marked \"Research\". 2 marked."),
            (Medium, "Unmarked \"Research\". 1 marked."),
            (Medium, "No marks."),
            (Medium, "Cleared 3 marks."),
            (Medium, "3 cards match."),
            (Medium, "1 card match."),
            (Medium, "Filter cleared — 40 cards."),
            (Medium, "Filter cleared — 1 card."),
            (Medium, "Zoom 100 percent."),
            (Medium, "Fit canvas. Zoom 80 percent."),
            (Medium, "Zoomed to selection. Zoom 150 percent."),
            (Medium, "Viewport follows selection."),
            (Medium, "Viewport stays put."),
            (Medium, "Canvas outline view."),
            (Medium, "Canvas table view."),
            (Medium, "Canvas visual view."),
            (Medium, "Undid: move \"Research\""),
            (Medium, "Redid: move \"Research\""),
            (Medium, "Undo Delete \"My Card\""),
            (Medium, "Redo"),
            (Medium, "Nothing selected."),
            (Medium, "No marks."),
            (Medium, "Not a group."),
            (Medium, "Not a text card."),
            (Medium, "Not a file card."),
            (Medium, "This canvas has no groups."),
            (Medium, "This vault has no notes yet."),
            (Medium, "This vault has no media files."),
            (Medium, "This vault has no files to point at."),
            (Medium, "Only text cards convert to notes."),
            (Medium, "The selected card has no connections."),
            (Medium, "Pick a card outside the moving set."),
            (Medium, "Pick a different card to connect to."),
            (Medium, "No changes."),
            (Medium, "Canvas is not readable."),
            (Medium, "Canvas is empty."),
            (Medium, "End of canvas."),
            (Medium, "Start of canvas."),
            (Medium, "At canvas level."),
            (Medium, "No cards match the filter."),
            (Medium, "Nothing to undo."),
            (Medium, "Nothing to redo."),
            (Medium, "Group \"Q3\" is empty."),
            (Medium, "No outgoing path from \"Research\"."),
            (Medium, "\"Research\" is not in a group."),
            (Medium, "No outgoing connection."),
            (Medium, "No outgoing connection 2."),
            (Medium, "No incoming connection."),
            (
                High,
                "A move or resize is in progress. Return to place it or Escape to cancel first.",
            ),
            (
                High,
                "Undo blocked: the canvas changed on disk. Reload it and try again.",
            ),
            (
                High,
                "Redo blocked: the canvas changed on disk. Reload it and try again.",
            ),
            (
                High,
                "Undo unavailable: the canvas changed on disk, and this entry applies to an earlier revision.",
            ),
            (
                High,
                "Redo unavailable: the canvas changed on disk, and this entry applies to an earlier revision.",
            ),
            (Medium, "Undo unavailable — canvas changed on disk"),
            (Medium, "Redo unavailable — canvas changed on disk"),
            (High, "The link could not be opened."),
            (High, "Aligning would overlap another card — not moved."),
            (High, "That doesn't look like a URL."),
            (High, "The card's text could not be read."),
            (High, "The note path must end in .md."),
            (High, "No free space inside \"Q3\"."),
            (High, "notes/research.md already exists. Pick another name."),
            (
                High,
                "notes/research.md already exists on disk. Pick another name.",
            ),
            (
                High,
                "Could not read the card text: The card text is unavailable.",
            ),
            (High, "Could not create notes/research.md: io error"),
            (
                High,
                "Created notes/research.md, but could not retarget the card: io error",
            ),
            (High, "Heading Roadmap was not found in notes.md."),
            (
                High,
                "Canvas could not be reopened. The previous snapshot is read-only. The file moved.",
            ),
            (
                High,
                "setup.exe is not a note or media file, so it was not opened from the canvas.",
            ),
            (
                High,
                "tools/setup.exe is not a note or media file, so it was not opened from the canvas.",
            ),
            (High, "New card failed: the file is read-only"),
            (High, "New group failed: the file is read-only"),
            (High, "New canvas failed: the file is read-only"),
            (High, "Move failed: the file is read-only"),
            (High, "Placement failed: the file is read-only"),
            (High, "Align failed: the file is read-only"),
            (High, "Create failed: the file is read-only"),
            (High, "Remove failed: the file is read-only"),
            (High, "Duplicate failed: the file is read-only"),
            (High, "Create connected card failed: the file is read-only"),
            (High, "Canvas action failed: the file is read-only"),
            (High, "Where am I failed: the file is read-only"),
            (
                High,
                "The canvas changed on disk. Reload it to continue — your action was not applied.",
            ),
            (
                High,
                "media/diagram.png is missing from the vault. Use Locate File to repoint this card.",
            ),
            (Medium, "Opened Notes.md in its default app."),
            (Medium, "Opened example.com in your browser."),
            (
                Medium,
                "This canvas is still opening. Wait for it to finish before making changes.",
            ),
            (
                Medium,
                "This canvas is reopening. Wait for it to finish before making changes.",
            ),
            (
                Medium,
                "This canvas could not be reopened. Choose Retry before making changes.",
            ),
            (
                Medium,
                "This canvas is no longer available. Copy any draft before closing.",
            ),
            (
                Medium,
                "This canvas is read-only because it could not be opened safely.",
            ),
            (
                Medium,
                "This canvas is no longer available. Copy your draft before closing the editor.",
            ),
            (
                Medium,
                "Your last change is saved but not shown yet. Refresh to see it before making more changes.",
            ),
            (
                Medium,
                "Canvas loaded. 3 unsupported items are preserved in the file but not shown.",
            ),
            (
                Medium,
                "Canvas loaded. 1 unsupported item are preserved in the file but not shown.",
            ),
            (
                Medium,
                "Canvas is empty. Press Option Command N to create your first card. Every other canvas action is in the Command Palette, Command Shift P.",
            ),
            (
                Medium,
                "Text card \"Research\", in Quarter › Q3, 2 of 5, 3 connections (1 in, 2 out), red, marked, Move mode, 3 of 40 shown",
            ),
            (
                Medium,
                "Text card \"Loose\", at canvas level, 1 of 1, 1 connection (1 in, 0 out)",
            ),
            // --- Cardinality boundary witnesses (contract 0a-14) ---
            (Medium, "Path: Research. End of path — 1 card visited."),
            (Medium, "End of path — 0 cards visited."),
            (Medium, "Moved 1 card below \"Research\"."),
            (Medium, "Duplicated 1 card — one undo restores."),
            (
                Medium,
                "Move mode — 1 card. Arrows to move, Shift for big steps, Return to place, Escape to cancel.",
            ),
            (Medium, "Placed 1 card."),
            (Medium, "Grouped 1 card into \"Q3\"."),
            (Medium, "Cleared 1 mark."),
            // Zero witnesses (host-reachable zeros only).
            (
                Medium,
                "Text card \"Loose\", 1 of 1 in canvas, 0 connections",
            ),
            (Medium, "Unmarked \"Research\". 0 marked."),
            (Medium, "Duplicated 0 cards — one undo restores."),
            (Medium, "0 cards match."),
            (Medium, "Filter cleared — 0 cards."),
            (
                Medium,
                "Text card \"Loose\", at canvas level, 1 of 1, 0 connections (0 in, 0 out)",
            ),
            // Read-verb refusal during the reopening window.
            (Medium, "This canvas is reopening. Try again in a moment."),
            // …and during a first load or a prepared replacement.
            (Medium, "This canvas is loading. Try again in a moment."),
            // --- The graph family (W6-2 0a, #746): contracts doc 0a-17's matrix ---
            (Medium, "Alpha, 3 links in, 1 links out"),
            (Medium, "Missing Note, unresolved, 2 references"),
            (Medium, "Pic, 1 links in, 0 links out, embed"),
            (Medium, "Alpha"),
            (Medium, "Hub, 1024 links in, 3 links out"),
            (Medium, "diagram.png, 2 links in, 0 links out"),
            (Medium, "Draft, unresolved, 0 references"),
            (Medium, "Todo, unresolved, 1 references"),
            (Medium, "Alone, 0 links in, 0 links out"),
            (Medium, "Missing, unresolved, 1 references, embed"),
            (Medium, "Connections: Alpha"),
            (
                Medium,
                "247 notes, 1,032 links. 12 orphans, 3 unresolved targets.",
            ),
            (Medium, "1 notes, 1 links."),
            (Medium, "0 notes, 0 links."),
            (
                Medium,
                "40 notes, 60 links. 1 orphans, 1 unresolved targets. Filtered.",
            ),
            (Medium, "5 notes, 9 links. 0 orphans, 2 unresolved targets."),
            (Medium, "3 notes, 4 links. 2 orphans, 0 unresolved targets."),
            (
                Medium,
                "1,200 notes, 3,400 links. 1,000 orphans, 1,001 unresolved targets.",
            ),
            (
                Medium,
                "Alpha: 3 links in, 1 links out. Showing 7 notes within 1 links.",
            ),
            (
                Medium,
                "Hub: 1,032 links in, 4 links out. Showing 1,206 notes within 3 links.",
            ),
            (
                Medium,
                "diagram.png: 0 links in, 0 links out. Showing 0 notes within 2 links.",
            ),
            (
                Medium,
                "Solo: 1 links in, 1 links out. Showing 1 notes within 1 links.",
            ),
            (
                Medium,
                "Hub2: 4 links in, 1,032 links out. Showing 12 notes within 2 links.",
            ),
            (Medium, "12 orphaned notes."),
            (Medium, "1 orphaned notes."),
            (Medium, "0 orphaned notes."),
            (Medium, "1 unresolved targets."),
            (Medium, "12 unresolved targets."),
            (Medium, "0 unresolved targets."),
            (Medium, "Most linked: Hub, 1032 links in."),
            (Medium, "Most linked: Only, 0 links in."),
            (Medium, "Most linked: Solo, 1 links in."),
            (Medium, "No notes to rank."),
            (Medium, "3 of 247 shown"),
            (Medium, "1 of 1 shown"),
            (Medium, "0 of 0 shown"),
            (Medium, "Center force 50 percent"),
            (Medium, "Repel force 70 percent"),
            (Medium, "Link force 100 percent"),
            (Medium, "Link distance 0 percent"),
            (Medium, "Graph layout settled."),
            (Medium, "Pinned."),
            (Medium, "Unpinned."),
            (Medium, "Zoom 125 percent."),
            (Medium, "Fit graph. Zoom 63 percent."),
            (Medium, "Table mode."),
            (Medium, "Diagram mode."),
            (
                Medium,
                "Alone, 0 links in, 0 links out, component 2, zoom 100 percent, filters: orphans only, attachments shown, unresolved shown, name filter “alo”.",
            ),
            (
                Medium,
                "Missing Note, unresolved, 2 references, component 0, zoom 250 percent, filters: unresolved shown, unresolved only.",
            ),
            (
                Medium,
                "No node selected, zoom 100 percent, filters: unresolved shown.",
            ),
            (
                Medium,
                "diagram.png, 1 links in, 0 links out, component 7, zoom 50 percent, filters: attachments shown, unresolved hidden.",
            ),
            (
                Medium,
                "Alpha, 3 links in, 1 links out, component 2, zoom 100 percent, filters: unresolved shown, name filter “alpha”.",
            ),
            (
                Medium,
                "Draft, unresolved, 0 references, component 1, zoom 100 percent, filters: unresolved shown, unresolved only.",
            ),
            (
                Medium,
                "Todo, unresolved, 1 references, component 3, zoom 80 percent, filters: unresolved shown, unresolved only.",
            ),
            (
                Medium,
                "Café, 2 links in, 4 links out, component 5, zoom 200 percent, filters: unresolved shown, name filter “cafe”.",
            ),
            // The table's readback (W6-2 PR C, 0a-6 as amended): no zoom clause.
            (Medium, "No node selected, filters: unresolved shown."),
            (
                Medium,
                "Large graph: summary accessibility mode. Table mode has every node.",
            ),
            (
                Medium,
                "2000 nodes — too many for per-node navigation. Switch to Table mode for the full, navigable list.",
            ),
            (
                Medium,
                "1501 nodes — too many for per-node navigation. Switch to Table mode for the full, navigable list.",
            ),
            (Medium, "N1, N2, N3, N4, N5, N6, N7, N8, N9, N10"),
            (Medium, "N1, N2, N3, N4, N5, N6, N7, N8, N9, N10 and 1 more"),
            (
                Medium,
                "N1, N2, N3, N4, N5, N6, N7, N8, N9, N10 and 42 more",
            ),
            (Medium, "Only"),
            (Medium, ""),
            (Medium, "Foo, Foo"),
            (Medium, "Graph."),
            (Medium, "The graph is already open."),
            (Medium, "Connections panel."),
            (Medium, "Created note Draft.md."),
            (Medium, "This note has no connections."),
            (Medium, "Loading connections."),
            (High, "Couldn't load the graph: io error"),
            (High, "Couldn't load connections: io error"),
            (High, "Couldn't create note: exists"),
            (
                Medium,
                "Canvas opened read-only. 3 cards available to inspect. Repair the file and retry to edit.",
            ),
            (
                Medium,
                "Canvas opened read-only. 1 card available to inspect. Repair the file and retry to edit.",
            ),
            (
                Medium,
                "Canvas opened read-only. 0 cards available to inspect. Repair the file and retry to edit.",
            ),
        ];

        let corpus = corpus();
        assert_eq!(
            corpus.len(),
            expected.len(),
            "corpus and golden table must stay in lockstep",
        );
        for (event, (priority, text)) in corpus.iter().zip(&expected) {
            assert_eq!(event.priority(), *priority, "priority for {event:?}");
            assert_eq!(event.render(), *text, "render for {event:?}");
        }
    }

    /// DS-7: the Files sidebar's show and hide speak as the right pane's do,
    /// at the same priority: a reader who hid it wants to hear it went.
    #[test]
    fn files_sidebar_shown_and_hidden_speak() {
        assert_eq!(
            A11yEvent::FilesSidebarShown.render(),
            "Files sidebar shown."
        );
        assert_eq!(
            A11yEvent::FilesSidebarHidden.render(),
            "Files sidebar hidden."
        );
        assert_eq!(
            A11yEvent::FilesSidebarShown.priority(),
            A11yEvent::RightPaneShown.priority()
        );
        assert_eq!(
            A11yEvent::FilesSidebarHidden.priority(),
            A11yEvent::RightPaneHidden.priority()
        );
    }

    /// Plan 47 CB-17b (#1866, CD11): a press on a button whose work is still
    /// running says which work, in one sentence, at the tier of a command
    /// that is unavailable. Every member of `RunningWork` has its sentence
    /// and a corpus witness.
    #[test]
    fn a_press_on_work_still_running_says_which_work() {
        let sentences = [
            (
                RunningWork::BulkRenamePreview,
                "The preview is still running.",
            ),
            (RunningWork::BulkRenameApply, "The rename is still running."),
            (
                RunningWork::ExpandLoadedFolders,
                "Folders are still expanding.",
            ),
        ];
        for (work, sentence) in sentences {
            let event = A11yEvent::WorkStillRunning { work };
            assert_eq!(event.render(), sentence, "{work:?}");
            assert_eq!(
                event.priority(),
                A11yEvent::PaletteCommandUnavailable {
                    reason: "A structural operation is in progress.".into(),
                }
                .priority(),
                "{work:?}"
            );
            assert_eq!(event.priority(), High, "{work:?}");
            assert!(
                corpus().contains(&event),
                "{work:?} has no witness in the corpus"
            );
        }
        let declared = declared_variants("RunningWork");
        assert_eq!(
            declared,
            sentences
                .iter()
                .map(|(work, _)| format!("{work:?}"))
                .collect::<std::collections::BTreeSet<String>>(),
            "RunningWork gained or lost a member this fact does not hold"
        );
    }

    /// The counts an import reports, by the names both hosts give them;
    /// `import_finished` builds core's event from them.
    #[derive(Default, Clone, Copy)]
    struct ImportCounts {
        files: u32,
        folders: u32,
        moved: u32,
        found: u32,
        cancelled: bool,
        not_imported: u32,
        warnings: u32,
        limit: Option<u32>,
    }

    fn import_finished(destination: &str, counts: ImportCounts) -> A11yEvent {
        A11yEvent::ImportFinished {
            copied_files: counts.files,
            copied_folders: counts.folders,
            moved_items: counts.moved,
            reconciled_items: counts.found,
            destination: destination.into(),
            cancelled: counts.cancelled,
            not_imported: counts.not_imported,
            warnings: counts.warnings,
            stopped_at_entry_limit: counts.limit,
        }
    }

    /// Plan 47 CB-16 (#1830, CD10): one event speaks both hosts' import
    /// summaries. Each expected string below 1,000 is the sentence that
    /// host's own code produces for the same counts today, derived by
    /// reading it (no host ran here): Windows' `ImportSummary`
    /// (`apps/slate-windows/src/SlateWindows/FilesSidebarViewModel.Import.cs:535-571`;
    /// `ImportedFiles`, `ImportedFolders`, `Failed`, `Cancelled`, and
    /// `LimitReached` as the 10,000 limit) and the Mac's
    /// `importBatchAnnouncement`
    /// (`apps/slate-mac/Sources/SlateMac/AppState.swift:17652-17699`;
    /// `moveCount`, `reconciledCandidateCount`, `failureCount`,
    /// `warningCount`, and `wasCancelled || report.wasCancelled`). At 1,000
    /// and up every count takes core's comma: Windows' `N0` gives the same
    /// text under en-US, and the Mac's `CountCopy.counted` gives none today
    /// (the owner's Call 6).
    #[test]
    fn an_import_summary_is_each_hosts_sentence() {
        let limit = Some(10_000);
        let windows: Vec<(&str, ImportCounts, &str)> = vec![
            (
                "",
                ImportCounts {
                    files: 2,
                    ..Default::default()
                },
                "Copied 2 files to the vault root.",
            ),
            (
                "Inbox",
                ImportCounts {
                    files: 3,
                    folders: 1,
                    cancelled: true,
                    ..Default::default()
                },
                "Copied 3 files and 1 folder to Inbox. Import cancelled; completed copies remain.",
            ),
            (
                "",
                ImportCounts {
                    cancelled: true,
                    ..Default::default()
                },
                "No items were imported to the vault root. Import cancelled; completed copies \
                 remain.",
            ),
            (
                "Projects/Notes",
                ImportCounts {
                    files: 4,
                    not_imported: 2,
                    ..Default::default()
                },
                "Copied 4 files to Notes. 2 items were not imported.",
            ),
            (
                "",
                ImportCounts {
                    folders: 1,
                    not_imported: 1,
                    ..Default::default()
                },
                "Copied 1 folder to the vault root. 1 item was not imported.",
            ),
            (
                "",
                ImportCounts {
                    not_imported: 3,
                    ..Default::default()
                },
                "No items were imported to the vault root. 3 items were not imported.",
            ),
            (
                "Inbox",
                ImportCounts {
                    files: 120,
                    folders: 3,
                    limit,
                    ..Default::default()
                },
                "Copied 120 files and 3 folders to Inbox. Import stopped at the 10,000-item \
                 safety limit; remaining entries were not enumerated.",
            ),
            // A cancel says nothing of the items not imported.
            (
                "",
                ImportCounts {
                    files: 2,
                    cancelled: true,
                    not_imported: 5,
                    ..Default::default()
                },
                "Copied 2 files to the vault root. Import cancelled; completed copies remain.",
            ),
            (
                "Inbox/",
                ImportCounts {
                    files: 5,
                    cancelled: true,
                    limit,
                    ..Default::default()
                },
                "Copied 5 files to Inbox. Import cancelled; completed copies remain. Import \
                 stopped at the 10,000-item safety limit; remaining entries were not enumerated.",
            ),
        ];
        let mac: Vec<(&str, ImportCounts, &str)> = vec![
            (
                "Notes",
                ImportCounts {
                    moved: 2,
                    ..Default::default()
                },
                "Moved 2 items to Notes.",
            ),
            (
                "Notes",
                ImportCounts {
                    found: 1,
                    ..Default::default()
                },
                "Found 1 destination item during reconciliation to Notes.",
            ),
            (
                "",
                ImportCounts {
                    moved: 1,
                    found: 4,
                    ..Default::default()
                },
                "Moved 1 item and found 4 destination items during reconciliation to the vault \
                 root.",
            ),
            (
                "Notes",
                ImportCounts {
                    files: 1,
                    moved: 2,
                    warnings: 1,
                    ..Default::default()
                },
                "Copied 1 file and moved 2 items to Notes. 1 import warning needs attention.",
            ),
            (
                "Projects/Notes",
                ImportCounts {
                    files: 2,
                    folders: 1,
                    moved: 3,
                    found: 2,
                    warnings: 2,
                    ..Default::default()
                },
                "Copied 2 files and 1 folder and moved 3 items and found 2 destination items \
                 during reconciliation to Notes. 2 import warnings need attention.",
            ),
            // The cancelled early return (AppState.swift:16800-16805): an
            // empty report, no moves, and the cancelled items as failures.
            (
                "Inbox",
                ImportCounts {
                    cancelled: true,
                    not_imported: 3,
                    ..Default::default()
                },
                "No items were imported to Inbox. Import cancelled; completed copies remain.",
            ),
            (
                "Notes",
                ImportCounts {
                    files: 2,
                    cancelled: true,
                    warnings: 1,
                    ..Default::default()
                },
                "Copied 2 files to Notes. Import cancelled; completed copies remain. 1 import \
                 warning needs attention.",
            ),
            (
                "Notes",
                ImportCounts {
                    folders: 2,
                    not_imported: 1,
                    warnings: 3,
                    ..Default::default()
                },
                "Copied 2 folders to Notes. 1 item was not imported. 3 import warnings need \
                 attention.",
            ),
        ];
        // Core's grouped forms. Windows' text under en-US is the same; the
        // Mac's today is the same words without the commas.
        let grouped: Vec<(&str, ImportCounts, &str)> = vec![
            (
                "Archive",
                ImportCounts {
                    files: 1032,
                    folders: 1000,
                    not_imported: 1500,
                    limit,
                    ..Default::default()
                },
                "Copied 1,032 files and 1,000 folders to Archive. 1,500 items were not \
                 imported. Import stopped at the 10,000-item safety limit; remaining entries \
                 were not enumerated.",
            ),
            (
                "Notes",
                ImportCounts {
                    files: 1032,
                    moved: 1200,
                    found: 1001,
                    warnings: 2000,
                    ..Default::default()
                },
                "Copied 1,032 files and moved 1,200 items and found 1,001 destination items \
                 during reconciliation to Notes. 2,000 import warnings need attention.",
            ),
            (
                "",
                ImportCounts {
                    folders: 1,
                    limit: Some(2500),
                    ..Default::default()
                },
                "Copied 1 folder to the vault root. Import stopped at the 2,500-item safety \
                 limit; remaining entries were not enumerated.",
            ),
        ];
        // No host says warnings and the limit together today; core's order
        // puts the warnings first.
        let superset: Vec<(&str, ImportCounts, &str)> = vec![(
            "",
            ImportCounts {
                files: 1,
                warnings: 1,
                limit,
                ..Default::default()
            },
            "Copied 1 file to the vault root. 1 import warning needs attention. Import stopped \
             at the 10,000-item safety limit; remaining entries were not enumerated.",
        )];
        for (host, rows) in [
            ("Windows", windows),
            ("Mac", mac),
            ("grouped", grouped),
            ("superset", superset),
        ] {
            for (destination, counts, sentence) in rows {
                let event = import_finished(destination, counts);
                assert_eq!(event.render(), sentence, "{host}: {event:?}");
                assert_eq!(event.priority(), Medium, "{host}: {event:?}");
            }
        }
    }

    /// Plan 47 CB-16 (#1830, CD10): the import's status texts are the Mac
    /// strip's four titles (`SidebarImportProgressStrip.title`), each ending
    /// in the one-character ellipsis; the cancel sentence is the
    /// `Cancelling` line, at High (it answers a press at once, as
    /// `WorkStillRunning` does: the lead's ruling of 2026-11-25, after the
    /// NVDA spot heard it 11 s late behind a focus line), and has a corpus
    /// witness.
    #[test]
    fn the_import_status_lines_and_the_cancel_sentence() {
        let lines = [
            (ImportPhase::Importing, "Importing…"),
            (ImportPhase::Finishing, "Finishing import…"),
            (ImportPhase::Moving, "Moving items…"),
            (ImportPhase::Cancelling, "Cancelling import…"),
        ];
        for (phase, line) in lines {
            let rendered = import_status_line(phase);
            assert_eq!(rendered, line, "{phase:?}");
            assert!(
                rendered.ends_with('\u{2026}') && !rendered.ends_with("..."),
                "{phase:?} must end in U+2026, as the Mac's strip does"
            );
        }
        assert_eq!(
            declared_variants("ImportPhase"),
            lines
                .iter()
                .map(|(phase, _)| format!("{phase:?}"))
                .collect::<std::collections::BTreeSet<String>>(),
            "ImportPhase gained or lost a member this fact does not hold"
        );

        let cancelling = A11yEvent::ImportCancelling;
        assert_eq!(
            cancelling.render(),
            import_status_line(ImportPhase::Cancelling)
        );
        assert_eq!(cancelling.render(), "Cancelling import…");
        assert_eq!(cancelling.priority(), High);
        assert!(
            corpus().contains(&cancelling),
            "ImportCancelling has no witness in the corpus"
        );
    }

    /// Plan 47 CB-16: the summary names the folder an import went into by
    /// its last segment, trailing slashes ignored, and the vault root by
    /// name, as both hosts do.
    #[test]
    fn an_import_destination_names_its_last_folder() {
        for (destination, location) in [
            ("", "the vault root"),
            ("Inbox", "Inbox"),
            ("a/b", "b"),
            ("a/b/", "b"),
        ] {
            let event = import_finished(
                destination,
                ImportCounts {
                    files: 1,
                    ..Default::default()
                },
            );
            assert_eq!(
                event.render(),
                format!("Copied 1 file to {location}."),
                "{destination:?}"
            );
        }
    }

    /// Plan 47 CB-16 (step 0's find): a tab focus joins its prefix to the
    /// filename with one space. Windows sends an empty prefix on a tab
    /// activation and "Tab bar. " (its own trailing space) on the F6
    /// landing, which rendered a leading space and a double space; the
    /// Mac's prefixes ("Opened new tab.") render as before.
    #[test]
    fn a_tab_focus_joins_its_prefix_with_one_space() {
        let tab = |prefix: &str| {
            A11yEvent::TabFocused {
                prefix: prefix.into(),
                filename: "notes.md".into(),
                index: 1,
                count: 4,
            }
            .render()
        };
        assert_eq!(tab(""), "notes.md, tab 1 of 4.");
        assert_eq!(tab("   "), "notes.md, tab 1 of 4.");
        assert_eq!(tab("Now"), "Now notes.md, tab 1 of 4.");
        assert_eq!(tab("Tab bar. "), "Tab bar. notes.md, tab 1 of 4.");
        assert_eq!(
            tab("Opened new tab."),
            "Opened new tab. notes.md, tab 1 of 4."
        );
    }

    /// DS-10: a reader can't see the check mark, so the current choice says
    /// so; and a list of themes isn't a list of commands.
    #[test]
    fn palette_choices_say_which_is_current_and_count_choices() {
        assert_eq!(
            A11yEvent::PaletteChoicesOpened {
                prompt: "Select a theme".into(),
                current: "Use Windows setting".into(),
            }
            .render(),
            "Select a theme. Selected: Use Windows setting, current."
        );
        assert_eq!(
            A11yEvent::PaletteChoiceSelected {
                label: "Light".into(),
                is_current: true,
            }
            .render(),
            "Selected: Light, current"
        );
        assert_eq!(
            A11yEvent::PaletteChoiceSelected {
                label: "Light".into(),
                is_current: false,
            }
            .render(),
            "Selected: Light"
        );
        assert_eq!(
            A11yEvent::PaletteChoiceFilterCount {
                count: 1,
                query: "da".into(),
            }
            .render(),
            "1 choice matching \"da\""
        );
        assert_eq!(
            A11yEvent::PaletteChoiceFilterCount {
                count: 0,
                query: "da".into(),
            }
            .render(),
            "No choices match \"da\""
        );
        assert_eq!(
            A11yEvent::ThemeChosen {
                label: "Dark".into(),
            }
            .render(),
            "Theme: Dark."
        );
        assert_eq!(
            A11yEvent::AccentChosen {
                label: "Windows accent".into(),
            }
            .render(),
            "Accent color: Windows accent."
        );
        assert_eq!(A11yEvent::SettingsSheetShown.render(), "Settings");
    }

    /// The committed §W-D corpus artifact (`tests/fixtures/a11y/corpus.json`)
    /// is generated FROM [`corpus()`] and pinned here: every entry is
    /// `{ "event": <Debug>, "priority": "medium"|"high", "text": <render> }`
    /// in corpus order. Regenerate deliberately with
    /// `SLATE_REGENERATE_FIXTURES=1 cargo test -p slate-core a11y` after a
    /// vocabulary change — the regenerating run FAILS by design (so the
    /// variable can never mask drift, even exported in CI); review the diff
    /// as the §W-D delta, then re-run without the variable to prove the pin.
    /// Both hosts consume this same file for their parity censuses —
    /// mac's `A11yCorpusCensusTests` and Windows' `A11yCorpusCensus`
    /// (#1114) — each constructing the mirrored events in corpus order
    /// and rendering them through the FFI; with all three green, both
    /// hosts speak identical announcements for identical events.
    #[test]
    fn committed_corpus_artifact_matches_the_vocabulary() {
        let rendered: Vec<serde_json::Value> = corpus()
            .iter()
            .map(|event| {
                serde_json::json!({
                    "event": format!("{event:?}"),
                    "priority": match event.priority() {
                        A11yPriority::Medium => "medium",
                        A11yPriority::High => "high",
                    },
                    "text": event.render(),
                })
            })
            .collect();
        let mut expected = serde_json::to_string_pretty(&rendered).expect("corpus serializes");
        expected.push('\n');

        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
            .join("../../tests/fixtures/a11y/corpus.json");
        if std::env::var("SLATE_REGENERATE_FIXTURES").as_deref() == Ok("1") {
            std::fs::create_dir_all(path.parent().unwrap()).expect("fixture dir");
            std::fs::write(&path, &expected).expect("write corpus fixture");
            // A regenerating run must never double as a passing pin: the
            // comparison below would trivially succeed against the file just
            // written, so exporting the variable (say, in CI) would silence
            // this test forever. Fail loudly instead.
            panic!(
                "regenerated {path:?} — review the diff as a §W-D change, \
                 then re-run without SLATE_REGENERATE_FIXTURES"
            );
        }
        let committed = std::fs::read_to_string(&path).unwrap_or_else(|_| {
            panic!(
                "missing {path:?} — run SLATE_REGENERATE_FIXTURES=1 \
                 cargo test -p slate-core a11y"
            )
        });
        assert_eq!(
            committed.replace("\r\n", "\n"),
            expected,
            "corpus artifact drifted from the vocabulary — regenerate \
             deliberately and review the diff as a §W-D change",
        );
    }

    /// The Debug head of an event — its variant name.
    fn variant_of(event: &A11yEvent) -> String {
        format!("{event:?}")
            .chars()
            .take_while(char::is_ascii_alphanumeric)
            .collect()
    }

    /// The INNER variant name of a canvas event, or `None` for
    /// everything else. The family nests under one top-level variant
    /// (`Canvas { event: … }`), so the head alone says "canvas" and
    /// nothing more.
    fn canvas_variant_of(event: &A11yEvent) -> Option<String> {
        let debug = format!("{event:?}");
        let at = debug.strip_prefix("Canvas { event: ")?;
        Some(at.chars().take_while(char::is_ascii_alphanumeric).collect())
    }

    /// The variant names declared by an enum in this file. The corpus
    /// is positional and hand-maintained, so "I added the variant and
    /// forgot the corpus entry" is the mistake that actually happens —
    /// and it is invisible until a host names the case. Same parser
    /// shape as slate-uniffi's mirror tripwire.
    fn declared_variants(enum_name: &str) -> std::collections::BTreeSet<String> {
        declared_variants_in("src/a11y.rs", enum_name)
    }

    /// The same parse over any crate source: the graph family reuses
    /// `graph::NodeKind` as a row's kind (W6-2 0a, 0aD-4), so its
    /// inventory names the file each closed set is declared in.
    fn declared_variants_in(
        relative_path: &str,
        enum_name: &str,
    ) -> std::collections::BTreeSet<String> {
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join(relative_path);
        let source =
            std::fs::read_to_string(&path).unwrap_or_else(|_| panic!("source at {relative_path}"));
        let needle = format!("pub enum {enum_name} {{");
        let decl = source
            .find(&needle)
            .unwrap_or_else(|| panic!("{enum_name} declaration"));
        let open = decl + source[decl..].find('{').expect("opening brace");
        let mut depth = 0usize;
        let mut end = source.len();
        for (offset, ch) in source[open..].char_indices() {
            match ch {
                '{' => depth += 1,
                '}' => {
                    depth -= 1;
                    if depth == 0 {
                        end = open + offset;
                        break;
                    }
                }
                _ => {}
            }
        }
        let mut names = std::collections::BTreeSet::new();
        let mut depth = 0usize;
        for line in source[open + 1..end].lines() {
            let trimmed = line.trim();
            if depth == 0 && !trimmed.starts_with("//") && !trimmed.starts_with('#') {
                // The leading identifier of a variant line. Taking the
                // HEAD rather than the whole trimmed line is what makes
                // the single-line payload form (`Card { title: String },`
                // — how the small parameter enums are written) parse the
                // same as the multi-line one.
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

    /// The nested-enum arm a corpus entry selected, read out of its
    /// Debug string (`… CanvasStatus { note: NotAGroup }` → `NotAGroup`).
    /// `Option`-carried parameters unwrap through `Some(`; a `None`
    /// contributes nothing, because "absent" is not an arm.
    ///
    /// Scoped by (variant, field) rather than by field alone: three
    /// different enums ride a field called `verb`, two ride `reason`,
    /// and two ride `target`, so field-only scoping would let one
    /// enum's coverage vouch for another's.
    fn nested_arms(sites: &[(&str, &str)]) -> std::collections::BTreeSet<String> {
        let mut arms = std::collections::BTreeSet::new();
        for (variant, field) in sites {
            let prefix = format!("{field}: ");
            for event in corpus()
                .iter()
                .filter(|event| canvas_variant_of(event).as_deref() == Some(*variant))
            {
                let debug = format!("{event:?}");
                let Some(at) = debug.find(&prefix) else {
                    continue;
                };
                let rest = &debug[at + prefix.len()..];
                let rest = rest.strip_prefix("Some(").unwrap_or(rest);
                let arm: String = rest
                    .chars()
                    .take_while(char::is_ascii_alphanumeric)
                    .collect();
                if !arm.is_empty() && arm != "None" {
                    arms.insert(arm);
                }
            }
        }
        arms
    }

    /// Every closed nested enum the canvas family carries as a
    /// parameter, with the (variant, field) sites it is reached
    /// through. Eighteen of them — the whole set, not a sample: an arm
    /// added to ANY of these without a corpus entry ships a string no
    /// golden, no artifact entry and no host census covers.
    const CANVAS_NESTED_ENUMS: &[(&str, &[(&str, &str)])] = &[
        (
            "CanvasVerbosity",
            &[
                ("CanvasMovedTo", "verbosity"),
                ("CanvasDeleted", "verbosity"),
            ],
        ),
        (
            "CanvasOverlapTransition",
            &[
                ("CanvasMoveRelative", "overlap"),
                ("CanvasResizeGeometry", "overlap"),
            ],
        ),
        (
            "CanvasMode",
            &[
                ("CanvasModeEntered", "mode"),
                ("CanvasModeRejected", "active_mode"),
                ("CanvasModeEndedWithoutEffect", "mode"),
                ("CanvasModeCancelled", "mode"),
                ("CanvasWhereAmI", "mode"),
            ],
        ),
        (
            "CanvasModeObject",
            &[
                ("CanvasModeEntered", "object"),
                ("CanvasModeCommitted", "object"),
            ],
        ),
        ("CanvasTransientVerb", &[("CanvasModeCommitted", "verb")]),
        (
            "CanvasModeRestoration",
            &[("CanvasModeCancelled", "restoration")],
        ),
        ("CanvasPlaceVerb", &[("CanvasCardPlaced", "verb")]),
        ("CanvasOpenTarget", &[("CanvasOpened", "target")]),
        ("CanvasResizePreset", &[("CanvasResizeGeometry", "preset")]),
        ("CanvasSurfaceKind", &[("CanvasSurfaceShown", "surface")]),
        ("CanvasZoomContext", &[("CanvasZoom", "context")]),
        ("CanvasDeleteTarget", &[("CanvasDeleted", "target")]),
        ("CanvasFailedAction", &[("CanvasActionFailed", "action")]),
        (
            "CanvasMutationRefusal",
            &[("CanvasMutationRefused", "reason")],
        ),
        (
            "CanvasHistoryVerb",
            &[
                ("CanvasHistoryApplied", "verb"),
                ("CanvasUndoMenuTitle", "verb"),
                ("CanvasHistoryQuarantinedTitle", "verb"),
            ],
        ),
        ("CanvasStatusNote", &[("CanvasStatus", "note")]),
        ("CanvasBlockedReason", &[("CanvasBlocked", "reason")]),
        ("CanvasFilterState", &[("CanvasWhereAmI", "filter")]),
    ];

    /// Five-place rule, first place: a canvas variant — or a closed-set
    /// ARM of one — that never reaches [`corpus()`] is pinned by
    /// nothing: not the golden above, not the committed artifact, and
    /// not either host census.
    #[test]
    fn every_canvas_variant_and_arm_is_represented_in_the_corpus() {
        let declared = declared_variants("CanvasA11yEvent");
        assert!(
            declared.len() > 40,
            "parsed only {} canvas variants — the parser broke, not the vocabulary",
            declared.len()
        );
        let represented: std::collections::BTreeSet<String> =
            corpus().iter().filter_map(canvas_variant_of).collect();
        let missing: Vec<&String> = declared.difference(&represented).collect();
        assert!(
            missing.is_empty(),
            "these canvas variants never appear in corpus(), so no golden, no \
             artifact entry, and neither host census covers them: {missing:?}"
        );

        for (enum_name, sites) in CANVAS_NESTED_ENUMS {
            let declared = declared_variants(enum_name);
            assert!(
                !declared.is_empty(),
                "parsed no arms of {enum_name} — the parser broke, not the vocabulary"
            );
            let covered = nested_arms(sites);
            let missing: Vec<&String> = declared.difference(&covered).collect();
            assert!(
                missing.is_empty(),
                "{enum_name} arms with no corpus entry, so their shipped string is \
                 pinned nowhere: {missing:?}"
            );
        }
    }

    /// W6-1 PR E13 (E13-1, IE13-12): the arm's witnesses are EXACTLY the
    /// two ordered payloads — a bare target and a nested one — so a
    /// deleted witness fails here on its own, not only through the stale
    /// golden row or artifact entry it leaves behind.
    #[test]
    fn file_type_not_openable_has_exactly_its_two_ordered_witnesses() {
        let targets: Vec<String> = corpus()
            .iter()
            .filter_map(|event| match event {
                A11yEvent::Canvas {
                    event:
                        CanvasA11yEvent::CanvasBlocked {
                            reason: CanvasBlockedReason::FileTypeNotOpenable { target },
                        },
                } => Some(target.clone()),
                _ => None,
            })
            .collect();
        assert_eq!(
            targets,
            vec!["setup.exe".to_owned(), "tools/setup.exe".to_owned()],
            "FileTypeNotOpenable's witnesses must be the bare and the nested target, in that order"
        );
    }

    /// The nested-enum table above must not silently fall behind the
    /// module: every closed `Canvas*` parameter enum declared here is
    /// listed, so adding one without a coverage site fails HERE rather
    /// than leaving its arms unpinned forever.
    #[test]
    fn every_canvas_parameter_enum_is_listed_for_coverage() {
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("src/a11y.rs");
        let source = std::fs::read_to_string(&path).expect("a11y source");
        let declared: std::collections::BTreeSet<String> = source
            .lines()
            .filter_map(|line| line.strip_prefix("pub enum "))
            .filter_map(|rest| rest.split_whitespace().next())
            .filter(|name| name.starts_with("Canvas"))
            // The family enum itself is not a parameter of the family.
            .filter(|name| *name != "CanvasA11yEvent")
            .map(str::to_owned)
            .collect();
        let listed: std::collections::BTreeSet<String> = CANVAS_NESTED_ENUMS
            .iter()
            .map(|(name, _)| (*name).to_owned())
            .collect();
        assert_eq!(
            declared, listed,
            "CANVAS_NESTED_ENUMS is out of step with the declared canvas \
             parameter enums"
        );
        assert_eq!(listed.len(), 18, "the canvas family carries 18 closed sets");
    }

    // =====================================================================
    // The graph family (W6-2 PR 0a, #746; contracts doc 35_graph_contracts.md)
    // =====================================================================

    /// The INNER variant name of a graph event, or `None` for everything
    /// else — the twin of `canvas_variant_of`.
    fn graph_variant_of(event: &A11yEvent) -> Option<String> {
        let debug = format!("{event:?}");
        let at = debug.strip_prefix("Graph { event: ")?;
        Some(at.chars().take_while(char::is_ascii_alphanumeric).collect())
    }

    /// `nested_arms` for the graph family: the arm a corpus entry selected
    /// at each (variant, field) site, read from its Debug string.
    fn graph_nested_arms(sites: &[(&str, &str)]) -> std::collections::BTreeSet<String> {
        let mut arms = std::collections::BTreeSet::new();
        for (variant, field) in sites {
            let prefix = format!("{field}: ");
            for event in corpus()
                .iter()
                .filter(|event| graph_variant_of(event).as_deref() == Some(*variant))
            {
                let debug = format!("{event:?}");
                let Some(at) = debug.find(&prefix) else {
                    continue;
                };
                let rest = &debug[at + prefix.len()..];
                let rest = rest.strip_prefix("Some(").unwrap_or(rest);
                let arm: String = rest
                    .chars()
                    .take_while(char::is_ascii_alphanumeric)
                    .collect();
                if !arm.is_empty() && arm != "None" {
                    arms.insert(arm);
                }
            }
        }
        arms
    }

    /// One closed set the graph family carries as a parameter — the
    /// self-describing inventory row of the round-3 design pass
    /// (contracts doc 0a-3, Subsystem A). Four consumers read it BY KEY:
    /// core's coverage test (`path`, `sites`), uniffi's mirror tripwire
    /// (`core`, `mirror`, `path`), and, through the corpus it pins, the
    /// two host census mirrors. Nothing is positional.
    struct NestedEnum {
        /// The Rust enum, as declared.
        core: &'static str,
        /// The FFI enum that mirrors it (`GraphNodeKind` for `NodeKind`;
        /// the same name otherwise).
        mirror: &'static str,
        /// The crate-relative source file that declares `core`.
        path: &'static str,
        /// The (variant, field) sites the set is reached through.
        sites: &'static [(&'static str, &'static str)],
    }

    /// Every closed set the graph family carries as a parameter — nine
    /// rows: the eight `Graph*` sets of this module and the one external
    /// set, `graph::NodeKind`, whose mirror is the graph surface's own
    /// `GraphNodeKind` (0aD-4). slate-uniffi's tripwire reads this table
    /// by the keys `core:`, `mirror:` and `path:`.
    const GRAPH_NESTED_ENUMS: &[NestedEnum] = &[
        NestedEnum {
            core: "GraphVerbosity",
            mirror: "GraphVerbosity",
            path: "src/a11y.rs",
            sites: &[("GraphRow", "verbosity")],
        },
        NestedEnum {
            core: "GraphPresetOutcome",
            mirror: "GraphPresetOutcome",
            path: "src/a11y.rs",
            sites: &[("GraphPreset", "outcome")],
        },
        NestedEnum {
            core: "GraphForceControl",
            mirror: "GraphForceControl",
            path: "src/a11y.rs",
            sites: &[("GraphForceValue", "control")],
        },
        NestedEnum {
            core: "GraphSurfaceMode",
            mirror: "GraphSurfaceMode",
            path: "src/a11y.rs",
            sites: &[("GraphMode", "mode")],
        },
        NestedEnum {
            core: "GraphWhereAmISelection",
            mirror: "GraphWhereAmISelection",
            path: "src/a11y.rs",
            sites: &[("GraphWhereAmI", "selection")],
        },
        NestedEnum {
            core: "GraphWhereAmIFilter",
            mirror: "GraphWhereAmIFilter",
            path: "src/a11y.rs",
            sites: &[("GraphWhereAmI", "filter")],
        },
        NestedEnum {
            core: "GraphStatusNote",
            mirror: "GraphStatusNote",
            path: "src/a11y.rs",
            sites: &[("GraphStatus", "note")],
        },
        NestedEnum {
            core: "GraphBlockedReason",
            mirror: "GraphBlockedReason",
            path: "src/a11y.rs",
            sites: &[("GraphBlocked", "reason")],
        },
        NestedEnum {
            core: "NodeKind",
            mirror: "GraphNodeKind",
            path: "src/graph.rs",
            sites: &[("GraphRow", "kind"), ("GraphWhereAmI", "kind")],
        },
    ];

    /// Five-place rule, first place, for the graph (0a-4): a graph variant
    /// — or an arm of any inventory row, the reused `NodeKind` at its
    /// row-copy sites included — that never reaches `corpus()` is pinned
    /// by nothing.
    #[test]
    fn every_graph_variant_and_arm_is_represented_in_the_corpus() {
        let declared = declared_variants("GraphA11yEvent");
        assert_eq!(
            declared.len(),
            17,
            "the graph family declares seventeen variants (0a-1); parsed {:?}",
            declared
        );
        let represented: std::collections::BTreeSet<String> =
            corpus().iter().filter_map(graph_variant_of).collect();
        let missing: Vec<&String> = declared.difference(&represented).collect();
        assert!(
            missing.is_empty(),
            "these graph variants never appear in corpus(), so no golden, no \
             artifact entry, and neither host census covers them: {missing:?}"
        );
        for row in GRAPH_NESTED_ENUMS {
            let declared = declared_variants_in(row.path, row.core);
            assert!(
                !declared.is_empty(),
                "parsed no arms of {} in {} — the parser broke, not the vocabulary",
                row.core,
                row.path
            );
            let covered = graph_nested_arms(row.sites);
            let missing: Vec<&String> = declared.difference(&covered).collect();
            assert!(
                missing.is_empty(),
                "{} arms with no corpus entry, so their shipped string is pinned nowhere: {missing:?}",
                row.core
            );
        }
    }

    /// The inventory lists exactly the `Graph*` parameter enums this
    /// module declares (mirror = core) plus the one external set, by name.
    #[test]
    fn every_graph_parameter_enum_is_listed_for_coverage() {
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("src/a11y.rs");
        let source = std::fs::read_to_string(&path).expect("a11y source");
        let declared: std::collections::BTreeSet<String> = source
            .lines()
            .filter_map(|line| line.strip_prefix("pub enum "))
            .filter_map(|rest| rest.split_whitespace().next())
            .filter(|name| name.starts_with("Graph"))
            .filter(|name| *name != "GraphA11yEvent")
            .map(str::to_owned)
            .collect();
        let local: std::collections::BTreeSet<String> = GRAPH_NESTED_ENUMS
            .iter()
            .filter(|row| row.path == "src/a11y.rs")
            .map(|row| {
                assert_eq!(
                    row.core, row.mirror,
                    "a local set mirrors under its own name"
                );
                row.core.to_owned()
            })
            .collect();
        assert_eq!(
            declared, local,
            "GRAPH_NESTED_ENUMS is out of step with the declared graph parameter enums"
        );
        let external: Vec<(&str, &str, &str)> = GRAPH_NESTED_ENUMS
            .iter()
            .filter(|row| row.path != "src/a11y.rs")
            .map(|row| (row.core, row.mirror, row.path))
            .collect();
        assert_eq!(
            external,
            vec![("NodeKind", "GraphNodeKind", "src/graph.rs")],
            "the one external set the graph family reuses is graph::NodeKind (0aD-4)"
        );
        assert_eq!(
            GRAPH_NESTED_ENUMS.len(),
            9,
            "eight local sets plus one external"
        );
    }

    /// The family is reached through exactly one top-level variant. The
    /// two workspace-level graph events that predate it
    /// (`GraphOpensSinglePane`, `ReopenedGraph`) are tab-management copy,
    /// not announcer vocabulary, and stay where they are.
    #[test]
    fn the_graph_family_occupies_one_top_level_variant() {
        let top_level: std::collections::BTreeSet<String> = declared_variants("A11yEvent")
            .into_iter()
            .filter(|name| name.starts_with("Graph"))
            .collect();
        assert_eq!(
            top_level,
            ["Graph".to_owned(), "GraphOpensSinglePane".to_owned()]
                .into_iter()
                .collect::<std::collections::BTreeSet<String>>(),
            "the graph announcer family must nest under A11yEvent::Graph"
        );
        assert_eq!(
            corpus()
                .iter()
                .filter(|event| variant_of(event) == "Graph")
                .count(),
            graph_corpus().len(),
            "every graph witness reaches the corpus through the one wrapper"
        );
    }

    /// 0a-1b: the uniffi budget. A later family bumps this on purpose.
    #[test]
    fn a11y_event_top_level_count_is_pinned() {
        assert_eq!(
            declared_variants("A11yEvent").len(),
            // W7-7 (#1249, #1251): NoteSaveConflict and the six
            // popover/sheet outcome events, 206 → 213; W7-7 #1250
            // added SidebarFilterCleared, 214; W7-7 PR 7 (#1252):
            // VaultRescanFinished and VaultRescanIncomplete, 214 → 216;
            // W7-7 PR 4b (#1247) the keyboard sidebar resize,
            // SidebarResized, 217; plan 43 PR 9 (#1140, D9) the
            // landed-but-unindexed create caveat,
            // CreatePublishedUnindexed, 218; plan 43 #1431 the editor's
            // activate-at-cursor refusal, NothingToActivateAtCursor, and its
            // task outcomes, TaskToggled and TaskToggleFailed, 221; plan 43
            // PR 21a (#1293) the change feed's uncounted rescan sentence,
            // VaultRescanFinishedUncounted, 222; plan 45 XB-9 (#1591) the
            // reading view's on-request math source, MathSourceSpoken, 223;
            // plan 44 WB-29a (#1525) the seven hot-exit events, 230;
            // plan 46 DS-7 the Files sidebar's show and hide, 232;
            // plan 46 DS-10 the palette's choices, the chosen theme and the
            // Settings sheet, 237; DS-11's accent, 238; plan 47 CB-14
            // (#1660) the landed-unindexed toggle, TaskToggledUnindexed, 239;
            // plan 47 CB-17b (#1866, CD11) the press on a button whose work
            // is still running, WorkStillRunning, 240; plan 47 CB-16 (#1830,
            // CD10) the import's summary and its cancel, ImportFinished and
            // ImportCancelling, 242; plan 47 CB-20b (CD12(d)) the reading
            // view's on-request diagram source, DiagramSourceSpoken, 243;
            // plan 47 CB-26 (#1775, CD17) a callout's fold,
            // ReadingCalloutToggled, 244.
            244,
            "A11yEvent's top-level variant count moved; uniffi caps an enum at 256"
        );
    }

    /// 0a-5: the verbosity matrix on the ONE family whose template varies,
    /// full rendered strings; and no other variant carries the parameter.
    #[test]
    fn graph_verbosity_matrix_pins_every_level() {
        use crate::graph::NodeKind::{Ghost, Note};
        let row = |label: &str, kind, in_links, out_links, references, embed| GraphRowCopy {
            label: label.into(),
            kind,
            in_links,
            out_links,
            references,
            embed,
        };
        let render = |verbosity, row| GraphA11yEvent::GraphRow { verbosity, row }.render();
        let cases: [(&str, GraphRowCopy, &str); 3] = [
            (
                "Alpha",
                row("Alpha", Note, 3, 1, 0, false),
                "Alpha, 3 links in, 1 links out",
            ),
            (
                "Missing Note",
                row("Missing Note", Ghost, 0, 0, 2, false),
                "Missing Note, unresolved, 2 references",
            ),
            (
                "Pic",
                row("Pic", Note, 1, 0, 0, true),
                "Pic, 1 links in, 0 links out, embed",
            ),
        ];
        for (terse, row, full) in cases {
            assert_eq!(render(GraphVerbosity::Terse, row.clone()), terse);
            assert_eq!(render(GraphVerbosity::Standard, row.clone()), full);
            assert_eq!(render(GraphVerbosity::Verbose, row), full);
        }
        // Structural: the parameter rides on GraphRow and nothing else.
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("src/a11y.rs");
        let source = std::fs::read_to_string(&path).expect("a11y source");
        let decl = source
            .find("pub enum GraphA11yEvent {")
            .expect("family declaration");
        let body = &source[decl..source[decl..].find("\n}\n").expect("terminator") + decl];
        assert_eq!(
            body.matches("verbosity: GraphVerbosity").count(),
            1,
            "GraphVerbosity is a parameter of exactly one graph variant (0a-5)"
        );
    }

    /// 0a-6 / 0a-D1: Where-am-I always speaks the full row copy, and every
    /// clause renders exactly — the matrix's five states, in order.
    #[test]
    fn graph_where_am_i_renders_every_state_exactly() {
        let where_am_i: Vec<String> = graph_corpus()
            .iter()
            .filter(|event| matches!(event, GraphA11yEvent::GraphWhereAmI { .. }))
            .map(GraphA11yEvent::render)
            .collect();
        assert_eq!(
            where_am_i,
            vec![
                "Alone, 0 links in, 0 links out, component 2, zoom 100 percent, filters: orphans only, attachments shown, unresolved shown, name filter \u{201C}alo\u{201D}.".to_owned(),
                "Missing Note, unresolved, 2 references, component 0, zoom 250 percent, filters: unresolved shown, unresolved only.".to_owned(),
                "No node selected, zoom 100 percent, filters: unresolved shown.".to_owned(),
                "diagram.png, 1 links in, 0 links out, component 7, zoom 50 percent, filters: attachments shown, unresolved hidden.".to_owned(),
                "Alpha, 3 links in, 1 links out, component 2, zoom 100 percent, filters: unresolved shown, name filter \u{201C}alpha\u{201D}.".to_owned(),
                "Draft, unresolved, 0 references, component 1, zoom 100 percent, filters: unresolved shown, unresolved only.".to_owned(),
                "Todo, unresolved, 1 references, component 3, zoom 80 percent, filters: unresolved shown, unresolved only.".to_owned(),
                "Café, 2 links in, 4 links out, component 5, zoom 200 percent, filters: unresolved shown, name filter \u{201C}cafe\u{201D}.".to_owned(),
                "No node selected, filters: unresolved shown.".to_owned(),
            ]
        );
    }

    /// Mac's name-filter predicate, `graphNameMatches`: case- AND
    /// diacritic-insensitive containment — folded here as NFD with the
    /// combining marks dropped, then lower-cased.
    fn name_filter_fold(text: &str) -> String {
        // ONE definition (W6-2 PR 0b, contracts doc 0b-6): the production
        // fold in `graph_queries`, which the visibility query itself uses.
        crate::graph_queries::name_filter_fold(text)
    }

    /// A row copy comes from exactly two constructors (contracts doc
    /// 0a-2b's invariants): the Connections row (`references = in_links +
    /// in_embeds`) and the diagram row (`references = in_links`); an
    /// Attachment or a Ghost has no file to link from.
    fn row_copy_is_constructible(row: &GraphRowCopy, diagram_only: bool, event: &GraphA11yEvent) {
        use crate::graph::NodeKind;
        if diagram_only {
            assert_eq!(row.references, row.in_links, "a diagram row: {event:?}");
            assert!(!row.embed, "a diagram row never carries embed: {event:?}");
        } else {
            assert!(
                row.references >= row.in_links,
                "references count links and embeds: {event:?}"
            );
        }
        if matches!(row.kind, NodeKind::Attachment | NodeKind::Ghost) {
            assert_eq!(row.out_links, 0, "no file to link from: {event:?}");
            // An embed-only relationship into a node that cannot be a
            // source is an INCOMING embed, so the row's references exceed
            // its link degree (ledger IG0a-58).
            if row.embed {
                assert!(
                    row.references > row.in_links,
                    "an embed-only ghost or attachment has an incoming embed: {event:?}"
                );
            }
        }
        // References above the link degree are embeds; a node with embeds
        // but no links is still connected to something.
        if !row.embed && row.references > row.in_links {
            assert!(
                row.in_links > 0 || row.out_links > 0,
                "a row with references and no embed flag: {event:?}"
            );
        }
    }

    /// Design B(i), audited over the WHOLE schema (contracts doc 0a-2b's
    /// "Payload invariants" table): every witness obeys the invariants
    /// the shipped host guarantees, so no witness pins a state a user can
    /// never be in. Exhaustive over the variants: a new variant must say
    /// what it guarantees.
    #[test]
    fn graph_witnesses_obey_the_payload_invariants() {
        use crate::graph::NodeKind;
        use GraphA11yEvent::*;
        const TIER_B_THRESHOLD: u32 = 1500;
        // The shared viewport clamps its scale to 0.1..=4.0.
        const ZOOM_PERCENT: std::ops::RangeInclusive<u32> = 10..=400;
        for event in graph_corpus() {
            match &event {
                GraphRow { row, .. } => row_copy_is_constructible(row, false, &event),
                GraphSnapshotSummary { counts } => {
                    assert!(
                        counts.orphans <= counts.notes,
                        "an orphan is a note: {event:?}"
                    );
                    // Every edge originates from a Note, and every retained
                    // ghost was created by a retained reference (ledger
                    // IG0a-59).
                    assert!(
                        counts.links == 0 || counts.notes > 0,
                        "links need a note to come from: {event:?}"
                    );
                    assert!(
                        counts.unresolved <= counts.links,
                        "a ghost is a referenced target: {event:?}"
                    );
                }
                GraphNeighborhoodSummary { counts } => {
                    assert!(
                        (1..=3).contains(&counts.depth),
                        "depth is clamped: {event:?}"
                    );
                    // A centre with a link degree has a depth-one Note
                    // neighbour (or is one) in the payload (ledger IG0a-59).
                    assert!(
                        (counts.in_links == 0 && counts.out_links == 0) || counts.note_count > 0,
                        "a linked centre has a note in its neighbourhood: {event:?}"
                    );
                }
                GraphFilterCount { shown, total } => {
                    assert!(
                        shown <= total,
                        "the needle narrows, never widens: {event:?}"
                    );
                }
                GraphForceValue { percent, .. } => {
                    assert!(*percent <= 100, "a slider's percent: {event:?}");
                }
                GraphZoom { percent, .. } => {
                    assert!(
                        ZOOM_PERCENT.contains(percent),
                        "the viewport's clamp: {event:?}"
                    );
                }
                GraphTierSummary { count } => {
                    assert!(
                        *count > TIER_B_THRESHOLD,
                        "tier B begins above the threshold: {event:?}"
                    );
                }
                GraphWhereAmI {
                    selection,
                    zoom_percent,
                    filter,
                    name_filter,
                } => {
                    // The diagram's clause obeys the clamp; the table's
                    // readback carries none (0a-2b as amended, CD-24).
                    if let Some(zoom_percent) = zoom_percent {
                        assert!(
                            ZOOM_PERCENT.contains(zoom_percent),
                            "the viewport's clamp: {event:?}"
                        );
                    }
                    if let GraphWhereAmISelection::Node { row, .. } = selection {
                        // The selection is a DIAGRAM row.
                        row_copy_is_constructible(row, true, &event);
                        if let GraphWhereAmIFilter::Normal {
                            orphans_only: true, ..
                        } = filter
                        {
                            assert!(
                                row.kind == NodeKind::Note
                                    && row.in_links == 0
                                    && row.out_links == 0,
                                "under orphans-only only orphan notes survive the filter: {event:?}"
                            );
                        }
                        if let Some(needle) = name_filter {
                            let needle = name_filter_fold(needle.trim());
                            if !needle.is_empty() {
                                assert!(
                                    name_filter_fold(&row.label).contains(&needle),
                                    "under a name filter only matching labels exist (mac's fold): {event:?}"
                                );
                            }
                        }
                    }
                }
                // One label per unique neighbour ID; the text may repeat.
                GraphNeighborsContent { .. }
                | GraphReRooted { .. }
                | GraphPreset { .. }
                | GraphLayoutSettled
                | GraphPinned { .. }
                | GraphMode { .. }
                | GraphTierEntered
                | GraphStatus { .. }
                | GraphBlocked { .. } => {}
            }
        }
        // The fold is mac's predicate, witnessed: "Café" under `cafe`.
        assert_eq!(name_filter_fold("Café"), "cafe");
    }

    /// Design B(i), 0a-6: every Where-am-I witness is a state the shipped
    /// host can reach — a Ghost is selected only while ghosts are shown, an
    /// Attachment only while attachments are shown, and under the
    /// unresolved preset only Ghost rows exist to select.
    #[test]
    fn graph_where_am_i_witnesses_are_host_reachable() {
        use crate::graph::NodeKind;
        let mut seen = 0;
        for event in graph_corpus() {
            let GraphA11yEvent::GraphWhereAmI {
                selection, filter, ..
            } = &event
            else {
                continue;
            };
            seen += 1;
            let GraphWhereAmISelection::Node { row, .. } = selection else {
                continue;
            };
            let reachable = match (row.kind, filter) {
                (NodeKind::Ghost, GraphWhereAmIFilter::UnresolvedOnly) => true,
                (NodeKind::Ghost, GraphWhereAmIFilter::Normal { ghosts_shown, .. }) => {
                    *ghosts_shown
                }
                (
                    NodeKind::Attachment,
                    GraphWhereAmIFilter::Normal {
                        attachments_shown, ..
                    },
                ) => *attachments_shown,
                (NodeKind::Note, GraphWhereAmIFilter::Normal { .. }) => true,
                (NodeKind::Note | NodeKind::Attachment, GraphWhereAmIFilter::UnresolvedOnly) => {
                    false
                }
            };
            assert!(reachable, "unreachable Where-am-I witness: {event:?}");
        }
        // Eight diagram states and the table's readback (0a-6 as amended).
        assert_eq!(seen, 9, "the matrix carries nine Where-am-I witnesses");
    }

    /// 0a-8: exactly the blocked family is High; every other graph event,
    /// Where-am-I included, is Medium — both directions.
    #[test]
    fn graph_priorities_pin_the_error_tier() {
        for event in graph_corpus() {
            let high = matches!(event, GraphA11yEvent::GraphBlocked { .. });
            assert_eq!(
                event.priority(),
                if high { High } else { Medium },
                "priority for {event:?}"
            );
        }
    }

    /// A count slot the graph speaks: its name, the value this witness
    /// carries, and the fragment its template renders at exactly one when
    /// the slot has a noun (`None` for bare numbers — percents, ordinals,
    /// components).
    struct GraphCountSlot {
        name: &'static str,
        value: u64,
        at_one: Option<&'static str>,
    }

    /// Every count slot of every graph event, EXHAUSTIVE at every level:
    /// the compiler refuses this function the moment a variant or a closed
    /// arm joins the family without declaring what it counts (contracts
    /// doc 0a-15). `..` elides only fields whose types cannot gain
    /// variants.
    fn graph_count_slots(event: &GraphA11yEvent) -> Vec<GraphCountSlot> {
        use crate::graph::NodeKind;
        use GraphA11yEvent::*;
        fn row_slots(prefix: &'static str, row: &GraphRowCopy) -> Vec<GraphCountSlot> {
            let slot = |name, value, at_one| GraphCountSlot {
                name,
                value,
                at_one,
            };
            match row.kind {
                NodeKind::Ghost => vec![slot(
                    match prefix {
                        "GraphRow" => "GraphRow.references",
                        _ => "GraphWhereAmI.row.references",
                    },
                    u64::from(row.references),
                    Some("1 references"),
                )],
                NodeKind::Note | NodeKind::Attachment => vec![
                    slot(
                        match prefix {
                            "GraphRow" => "GraphRow.in_links",
                            _ => "GraphWhereAmI.row.in_links",
                        },
                        u64::from(row.in_links),
                        Some("1 links in"),
                    ),
                    slot(
                        match prefix {
                            "GraphRow" => "GraphRow.out_links",
                            _ => "GraphWhereAmI.row.out_links",
                        },
                        u64::from(row.out_links),
                        Some("1 links out"),
                    ),
                ],
            }
        }
        let slot = |name, value, at_one| GraphCountSlot {
            name,
            value,
            at_one,
        };
        match event {
            GraphRow { verbosity, row } => match verbosity {
                // Terse speaks the bare label: no count reaches the template.
                GraphVerbosity::Terse => Vec::new(),
                GraphVerbosity::Standard | GraphVerbosity::Verbose => row_slots("GraphRow", row),
            },
            GraphReRooted { .. } => Vec::new(),
            GraphSnapshotSummary { counts } => {
                let mut slots = vec![
                    slot("GraphSnapshotSummary.notes", counts.notes, Some("1 notes")),
                    slot("GraphSnapshotSummary.links", counts.links, Some("1 links.")),
                ];
                // The second sentence is omitted when both are zero, so a
                // zero here is spoken only beside a non-zero partner.
                if counts.orphans > 0 || counts.unresolved > 0 {
                    slots.push(slot(
                        "GraphSnapshotSummary.orphans",
                        counts.orphans,
                        Some("1 orphans"),
                    ));
                    slots.push(slot(
                        "GraphSnapshotSummary.unresolved",
                        counts.unresolved,
                        Some("1 unresolved targets"),
                    ));
                }
                slots
            }
            GraphNeighborhoodSummary { counts } => vec![
                slot(
                    "GraphNeighborhoodSummary.in_links",
                    u64::from(counts.in_links),
                    Some("1 links in"),
                ),
                slot(
                    "GraphNeighborhoodSummary.out_links",
                    u64::from(counts.out_links),
                    Some("1 links out"),
                ),
                slot(
                    "GraphNeighborhoodSummary.note_count",
                    counts.note_count,
                    Some("1 notes"),
                ),
                slot(
                    "GraphNeighborhoodSummary.depth",
                    u64::from(counts.depth),
                    Some("within 1 links"),
                ),
            ],
            GraphPreset { outcome } => match outcome {
                GraphPresetOutcome::Orphans { count } => {
                    vec![slot(
                        "GraphPreset.Orphans.count",
                        *count,
                        Some("1 orphaned notes"),
                    )]
                }
                GraphPresetOutcome::Unresolved { count } => vec![slot(
                    "GraphPreset.Unresolved.count",
                    *count,
                    Some("1 unresolved targets"),
                )],
                GraphPresetOutcome::MostLinked { in_links, .. } => vec![slot(
                    "GraphPreset.MostLinked.in_links",
                    u64::from(*in_links),
                    Some("1 links in"),
                )],
                GraphPresetOutcome::NoNotesToRank => Vec::new(),
            },
            GraphFilterCount { shown, total } => vec![
                slot("GraphFilterCount.shown", u64::from(*shown), None),
                slot("GraphFilterCount.total", u64::from(*total), None),
            ],
            GraphForceValue { control, percent } => {
                match control {
                    GraphForceControl::Center
                    | GraphForceControl::Repel
                    | GraphForceControl::Link
                    | GraphForceControl::LinkDistance => {}
                }
                vec![slot("GraphForceValue.percent", u64::from(*percent), None)]
            }
            GraphLayoutSettled | GraphTierEntered => Vec::new(),
            GraphPinned { .. } => Vec::new(),
            GraphZoom { percent, .. } => vec![slot("GraphZoom.percent", u64::from(*percent), None)],
            GraphMode { mode } => {
                match mode {
                    GraphSurfaceMode::Table | GraphSurfaceMode::Diagram => {}
                }
                Vec::new()
            }
            GraphWhereAmI {
                selection,
                zoom_percent,
                filter,
                ..
            } => {
                // The filter arms speak no count, but they are a closed set
                // and so are matched rather than elided.
                match filter {
                    GraphWhereAmIFilter::Normal { .. } | GraphWhereAmIFilter::UnresolvedOnly => {}
                }
                let mut slots = match selection {
                    GraphWhereAmISelection::Node { row, component } => {
                        let mut slots = row_slots("GraphWhereAmI", row);
                        slots.push(slot("GraphWhereAmI.component", u64::from(*component), None));
                        slots
                    }
                    GraphWhereAmISelection::NoSelection => Vec::new(),
                };
                if let Some(zoom_percent) = zoom_percent {
                    slots.push(slot(
                        "GraphWhereAmI.zoom_percent",
                        u64::from(*zoom_percent),
                        None,
                    ));
                }
                slots
            }
            GraphTierSummary { count } => {
                vec![slot(
                    "GraphTierSummary.count",
                    u64::from(*count),
                    Some("1 nodes"),
                )]
            }
            GraphNeighborsContent { labels } => {
                let mut slots = vec![slot(
                    "GraphNeighborsContent.labels",
                    labels.len() as u64,
                    None,
                )];
                // The overflow is DERIVED: core's cap, not a host count.
                if labels.len() > GRAPH_NEIGHBOR_LABEL_CAP {
                    slots.push(slot(
                        "GraphNeighborsContent.more",
                        (labels.len() - GRAPH_NEIGHBOR_LABEL_CAP) as u64,
                        Some("and 1 more"),
                    ));
                }
                slots
            }
            GraphStatus { note } => {
                match note {
                    GraphStatusNote::Opened
                    | GraphStatusNote::AlreadyOpen
                    | GraphStatusNote::ConnectionsPanel
                    | GraphStatusNote::NoteCreated { .. }
                    | GraphStatusNote::NoConnections
                    | GraphStatusNote::LoadingConnections => {}
                }
                Vec::new()
            }
            GraphBlocked { reason } => {
                match reason {
                    GraphBlockedReason::LoadFailed { .. }
                    | GraphBlockedReason::ConnectionsLoadFailed { .. }
                    | GraphBlockedReason::NoteCreateFailed { .. } => {}
                }
                Vec::new()
            }
        }
    }

    #[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
    enum Cardinality {
        Zero,
        One,
        Many,
    }

    fn cardinality(value: u64) -> Cardinality {
        match value {
            0 => Cardinality::Zero,
            1 => Cardinality::One,
            _ => Cardinality::Many,
        }
    }

    /// Contracts doc 0a-15's reachability table: every slot the classifier
    /// can emit, with the cardinalities a host can actually reach. A slot
    /// missing here, or a declared cell without a witness, fails below.
    /// An empty list marks a bare number: witnessed, not boundary-matrixed.
    const GRAPH_SLOT_REACH: &[(&str, &[Cardinality])] = {
        use Cardinality::{Many, One, Zero};
        &[
            ("GraphRow.in_links", &[Zero, One, Many]),
            ("GraphRow.out_links", &[Zero, One, Many]),
            ("GraphRow.references", &[Zero, One, Many]),
            ("GraphSnapshotSummary.notes", &[Zero, One, Many]),
            ("GraphSnapshotSummary.links", &[Zero, One, Many]),
            ("GraphSnapshotSummary.orphans", &[Zero, One, Many]),
            ("GraphSnapshotSummary.unresolved", &[Zero, One, Many]),
            ("GraphNeighborhoodSummary.in_links", &[Zero, One, Many]),
            ("GraphNeighborhoodSummary.out_links", &[Zero, One, Many]),
            ("GraphNeighborhoodSummary.note_count", &[Zero, One, Many]),
            // Depth clamps to 1..=3: zero is unreachable.
            ("GraphNeighborhoodSummary.depth", &[One, Many]),
            ("GraphPreset.Orphans.count", &[Zero, One, Many]),
            ("GraphPreset.Unresolved.count", &[Zero, One, Many]),
            ("GraphPreset.MostLinked.in_links", &[Zero, One, Many]),
            ("GraphFilterCount.shown", &[Zero, One, Many]),
            ("GraphFilterCount.total", &[Zero, One, Many]),
            ("GraphForceValue.percent", &[]),
            ("GraphZoom.percent", &[]),
            ("GraphWhereAmI.row.in_links", &[Zero, One, Many]),
            ("GraphWhereAmI.row.out_links", &[Zero, One, Many]),
            ("GraphWhereAmI.row.references", &[Zero, One, Many]),
            ("GraphWhereAmI.component", &[]),
            ("GraphWhereAmI.zoom_percent", &[]),
            // The tier begins above core's threshold: only many is reachable.
            ("GraphTierSummary.count", &[Many]),
            ("GraphNeighborsContent.labels", &[Zero, One, Many]),
            // The clause is omitted at zero.
            ("GraphNeighborsContent.more", &[One, Many]),
        ]
    };

    /// 0a-15: every reachable zero/one/many cell of every noun-bearing
    /// slot has a witness in the matrix, and the matrix speaks no slot the
    /// table does not know.
    #[test]
    fn graph_count_slots_render_at_every_reachable_cardinality() {
        use std::collections::{BTreeMap, BTreeSet};
        let mut seen: BTreeMap<&str, BTreeSet<Cardinality>> = BTreeMap::new();
        for event in graph_corpus() {
            for slot in graph_count_slots(&event) {
                seen.entry(slot.name)
                    .or_default()
                    .insert(cardinality(slot.value));
            }
        }
        let table: BTreeMap<&str, BTreeSet<Cardinality>> = GRAPH_SLOT_REACH
            .iter()
            .map(|(name, cells)| (*name, cells.iter().copied().collect()))
            .collect();
        let unknown: Vec<&&str> = seen
            .keys()
            .filter(|name| !table.contains_key(*name))
            .collect();
        assert!(
            unknown.is_empty(),
            "slots the reachability table does not know: {unknown:?}"
        );
        for (name, cells) in &table {
            let witnessed = seen.get(name).cloned().unwrap_or_default();
            assert!(
                !witnessed.is_empty(),
                "slot {name} is declared but no witness in the matrix speaks it"
            );
            let missing: Vec<&Cardinality> = cells.difference(&witnessed).collect();
            assert!(
                missing.is_empty(),
                "slot {name} is reachable at {missing:?} but the matrix carries no such witness"
            );
        }
    }

    /// 0a-15: the preserved plural defects are EXACTLY these (variant,
    /// slot) pairs — each renders its fixed-plural fragment at one, from
    /// its own slot — and every other noun slot reachable at one is
    /// grammatical there. The shipped strings keep their plurals
    /// (P1 review round 1 finding 5); this test keeps the list honest.
    #[test]
    fn graph_plural_defects_are_exactly_these_slots() {
        use std::collections::BTreeSet;
        const DEFECTS: &[&str] = &[
            "GraphRow.in_links",
            "GraphRow.out_links",
            "GraphRow.references",
            "GraphSnapshotSummary.notes",
            "GraphSnapshotSummary.links",
            "GraphSnapshotSummary.orphans",
            "GraphSnapshotSummary.unresolved",
            "GraphNeighborhoodSummary.in_links",
            "GraphNeighborhoodSummary.out_links",
            "GraphNeighborhoodSummary.note_count",
            "GraphNeighborhoodSummary.depth",
            "GraphPreset.Orphans.count",
            "GraphPreset.Unresolved.count",
            "GraphPreset.MostLinked.in_links",
            // The same fragments through Where-am-I's row copy: each
            // pair its own, each witnessed at one (0a-15).
            "GraphWhereAmI.row.in_links",
            "GraphWhereAmI.row.out_links",
            "GraphWhereAmI.row.references",
        ];
        const GRAMMATICAL_AT_ONE: &[&str] = &["GraphNeighborsContent.more"];
        let mut noun_slots_at_one: BTreeSet<&str> = BTreeSet::new();
        for event in graph_corpus() {
            let rendered = event.render();
            for slot in graph_count_slots(&event) {
                let Some(fragment) = slot.at_one else {
                    continue;
                };
                if slot.value != 1 {
                    continue;
                }
                noun_slots_at_one.insert(slot.name);
                assert!(
                    rendered.contains(fragment),
                    "slot {} at one renders {rendered:?}, which lacks its pinned fragment {fragment:?}",
                    slot.name
                );
            }
        }
        let expected: BTreeSet<&str> = DEFECTS.iter().chain(GRAMMATICAL_AT_ONE).copied().collect();
        assert_eq!(
            noun_slots_at_one, expected,
            "the noun slots witnessed at one must be exactly the defect list plus the grammatical clause"
        );
        // The tier count would read `1 nodes` — but one is unreachable, and
        // the matrix must not pretend otherwise.
        assert!(!noun_slots_at_one.contains("GraphTierSummary.count"));
    }

    /// 0a-17: the matrix's size, pinned.
    #[test]
    fn the_graph_family_witness_count_is_pinned() {
        assert_eq!(
            graph_corpus().len(),
            74,
            "the graph witness matrix has 74 ordered entries (the ninth Where-am-I witness, W6-2 PR C)"
        );
    }

    /// 0a-19: the matrix is EXECUTABLE and LOSSLESS — the graph entries of
    /// the corpus, as their full Debug identities (the artifact's `event`
    /// strings, every field), are exactly these, in this order. A deleted,
    /// substituted, reordered or edited witness fails here on its own.
    #[test]
    fn the_graph_witnesses_are_exactly_the_matrix_in_order() {
        let identities: Vec<String> = graph_corpus()
            .iter()
            .map(|event| format!("{event:?}"))
            .collect();
        let expected: Vec<&str> = vec![
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"Alpha\", kind: Note, in_links: 3, out_links: 1, references: 3, embed: false } }",
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"Missing Note\", kind: Ghost, in_links: 2, out_links: 0, references: 2, embed: false } }",
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"Pic\", kind: Note, in_links: 1, out_links: 0, references: 1, embed: true } }",
            "GraphRow { verbosity: Terse, row: GraphRowCopy { label: \"Alpha\", kind: Note, in_links: 3, out_links: 1, references: 3, embed: false } }",
            "GraphRow { verbosity: Verbose, row: GraphRowCopy { label: \"Hub\", kind: Note, in_links: 1024, out_links: 3, references: 1024, embed: false } }",
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"diagram.png\", kind: Attachment, in_links: 2, out_links: 0, references: 2, embed: false } }",
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"Draft\", kind: Ghost, in_links: 0, out_links: 0, references: 0, embed: false } }",
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"Todo\", kind: Ghost, in_links: 1, out_links: 0, references: 1, embed: false } }",
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"Alone\", kind: Note, in_links: 0, out_links: 0, references: 0, embed: false } }",
            "GraphRow { verbosity: Standard, row: GraphRowCopy { label: \"Missing\", kind: Ghost, in_links: 0, out_links: 0, references: 1, embed: true } }",
            "GraphReRooted { label: \"Alpha\" }",
            "GraphSnapshotSummary { counts: GraphSnapshotCounts { notes: 247, links: 1032, orphans: 12, unresolved: 3, filtered: false } }",
            "GraphSnapshotSummary { counts: GraphSnapshotCounts { notes: 1, links: 1, orphans: 0, unresolved: 0, filtered: false } }",
            "GraphSnapshotSummary { counts: GraphSnapshotCounts { notes: 0, links: 0, orphans: 0, unresolved: 0, filtered: false } }",
            "GraphSnapshotSummary { counts: GraphSnapshotCounts { notes: 40, links: 60, orphans: 1, unresolved: 1, filtered: true } }",
            "GraphSnapshotSummary { counts: GraphSnapshotCounts { notes: 5, links: 9, orphans: 0, unresolved: 2, filtered: false } }",
            "GraphSnapshotSummary { counts: GraphSnapshotCounts { notes: 3, links: 4, orphans: 2, unresolved: 0, filtered: false } }",
            "GraphSnapshotSummary { counts: GraphSnapshotCounts { notes: 1200, links: 3400, orphans: 1000, unresolved: 1001, filtered: false } }",
            "GraphNeighborhoodSummary { counts: GraphNeighborhoodCounts { center_label: \"Alpha\", in_links: 3, out_links: 1, note_count: 7, depth: 1 } }",
            "GraphNeighborhoodSummary { counts: GraphNeighborhoodCounts { center_label: \"Hub\", in_links: 1032, out_links: 4, note_count: 1206, depth: 3 } }",
            "GraphNeighborhoodSummary { counts: GraphNeighborhoodCounts { center_label: \"diagram.png\", in_links: 0, out_links: 0, note_count: 0, depth: 2 } }",
            "GraphNeighborhoodSummary { counts: GraphNeighborhoodCounts { center_label: \"Solo\", in_links: 1, out_links: 1, note_count: 1, depth: 1 } }",
            "GraphNeighborhoodSummary { counts: GraphNeighborhoodCounts { center_label: \"Hub2\", in_links: 4, out_links: 1032, note_count: 12, depth: 2 } }",
            "GraphPreset { outcome: Orphans { count: 12 } }",
            "GraphPreset { outcome: Orphans { count: 1 } }",
            "GraphPreset { outcome: Orphans { count: 0 } }",
            "GraphPreset { outcome: Unresolved { count: 1 } }",
            "GraphPreset { outcome: Unresolved { count: 12 } }",
            "GraphPreset { outcome: Unresolved { count: 0 } }",
            "GraphPreset { outcome: MostLinked { label: \"Hub\", in_links: 1032 } }",
            "GraphPreset { outcome: MostLinked { label: \"Only\", in_links: 0 } }",
            "GraphPreset { outcome: MostLinked { label: \"Solo\", in_links: 1 } }",
            "GraphPreset { outcome: NoNotesToRank }",
            "GraphFilterCount { shown: 3, total: 247 }",
            "GraphFilterCount { shown: 1, total: 1 }",
            "GraphFilterCount { shown: 0, total: 0 }",
            "GraphForceValue { control: Center, percent: 50 }",
            "GraphForceValue { control: Repel, percent: 70 }",
            "GraphForceValue { control: Link, percent: 100 }",
            "GraphForceValue { control: LinkDistance, percent: 0 }",
            "GraphLayoutSettled",
            "GraphPinned { pinned: true }",
            "GraphPinned { pinned: false }",
            "GraphZoom { fit: false, percent: 125 }",
            "GraphZoom { fit: true, percent: 63 }",
            "GraphMode { mode: Table }",
            "GraphMode { mode: Diagram }",
            "GraphWhereAmI { selection: Node { row: GraphRowCopy { label: \"Alone\", kind: Note, in_links: 0, out_links: 0, references: 0, embed: false }, component: 2 }, zoom_percent: Some(100), filter: Normal { orphans_only: true, attachments_shown: true, ghosts_shown: true }, name_filter: Some(\"alo\") }",
            "GraphWhereAmI { selection: Node { row: GraphRowCopy { label: \"Missing Note\", kind: Ghost, in_links: 2, out_links: 0, references: 2, embed: false }, component: 0 }, zoom_percent: Some(250), filter: UnresolvedOnly, name_filter: None }",
            "GraphWhereAmI { selection: NoSelection, zoom_percent: Some(100), filter: Normal { orphans_only: false, attachments_shown: false, ghosts_shown: true }, name_filter: Some(\"\\u{a0}\\u{2003}\") }",
            "GraphWhereAmI { selection: Node { row: GraphRowCopy { label: \"diagram.png\", kind: Attachment, in_links: 1, out_links: 0, references: 1, embed: false }, component: 7 }, zoom_percent: Some(50), filter: Normal { orphans_only: false, attachments_shown: true, ghosts_shown: false }, name_filter: None }",
            "GraphWhereAmI { selection: Node { row: GraphRowCopy { label: \"Alpha\", kind: Note, in_links: 3, out_links: 1, references: 3, embed: false }, component: 2 }, zoom_percent: Some(100), filter: Normal { orphans_only: false, attachments_shown: false, ghosts_shown: true }, name_filter: Some(\"\\u{2003}alpha\\u{a0}\") }",
            "GraphWhereAmI { selection: Node { row: GraphRowCopy { label: \"Draft\", kind: Ghost, in_links: 0, out_links: 0, references: 0, embed: false }, component: 1 }, zoom_percent: Some(100), filter: UnresolvedOnly, name_filter: None }",
            "GraphWhereAmI { selection: Node { row: GraphRowCopy { label: \"Todo\", kind: Ghost, in_links: 1, out_links: 0, references: 1, embed: false }, component: 3 }, zoom_percent: Some(80), filter: UnresolvedOnly, name_filter: None }",
            "GraphWhereAmI { selection: Node { row: GraphRowCopy { label: \"Café\", kind: Note, in_links: 2, out_links: 4, references: 2, embed: false }, component: 5 }, zoom_percent: Some(200), filter: Normal { orphans_only: false, attachments_shown: false, ghosts_shown: true }, name_filter: Some(\"cafe\") }",
            "GraphWhereAmI { selection: NoSelection, zoom_percent: None, filter: Normal { orphans_only: false, attachments_shown: false, ghosts_shown: true }, name_filter: None }",
            "GraphTierEntered",
            "GraphTierSummary { count: 2000 }",
            "GraphTierSummary { count: 1501 }",
            "GraphNeighborsContent { labels: [\"N1\", \"N2\", \"N3\", \"N4\", \"N5\", \"N6\", \"N7\", \"N8\", \"N9\", \"N10\"] }",
            "GraphNeighborsContent { labels: [\"N1\", \"N2\", \"N3\", \"N4\", \"N5\", \"N6\", \"N7\", \"N8\", \"N9\", \"N10\", \"N11\"] }",
            "GraphNeighborsContent { labels: [\"N1\", \"N2\", \"N3\", \"N4\", \"N5\", \"N6\", \"N7\", \"N8\", \"N9\", \"N10\", \"N11\", \"N12\", \"N13\", \"N14\", \"N15\", \"N16\", \"N17\", \"N18\", \"N19\", \"N20\", \"N21\", \"N22\", \"N23\", \"N24\", \"N25\", \"N26\", \"N27\", \"N28\", \"N29\", \"N30\", \"N31\", \"N32\", \"N33\", \"N34\", \"N35\", \"N36\", \"N37\", \"N38\", \"N39\", \"N40\", \"N41\", \"N42\", \"N43\", \"N44\", \"N45\", \"N46\", \"N47\", \"N48\", \"N49\", \"N50\", \"N51\", \"N52\"] }",
            "GraphNeighborsContent { labels: [\"Only\"] }",
            "GraphNeighborsContent { labels: [] }",
            "GraphNeighborsContent { labels: [\"Foo\", \"Foo\"] }",
            "GraphStatus { note: Opened }",
            "GraphStatus { note: AlreadyOpen }",
            "GraphStatus { note: ConnectionsPanel }",
            "GraphStatus { note: NoteCreated { name: \"Draft.md\" } }",
            "GraphStatus { note: NoConnections }",
            "GraphStatus { note: LoadingConnections }",
            "GraphBlocked { reason: LoadFailed { message: \"io error\" } }",
            "GraphBlocked { reason: ConnectionsLoadFailed { message: \"io error\" } }",
            "GraphBlocked { reason: NoteCreateFailed { message: \"exists\" } }",
        ];
        assert_eq!(
            identities.len(),
            expected.len(),
            "the matrix has {} rows",
            expected.len()
        );
        for (index, (got, want)) in identities.iter().zip(expected.iter()).enumerate() {
            assert_eq!(
                got, want,
                "the graph witness matrix diverges at index {index}"
            );
        }
    }

    /// 0a-18 / W7 D-8: the migrated announcers and scan family are
    /// recorded, and remaining engine sites have an explicit register.
    /// The historic fact name is retained by the graph contract citations.
    #[test]
    fn the_module_doc_names_no_engine_but_the_mutation_builder() {
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("src/a11y.rs");
        let source = std::fs::read_to_string(&path).expect("a11y source");
        let doc: String = source
            .lines()
            .take_while(|line| {
                line.starts_with("//!") || line.starts_with("//") || line.trim().is_empty()
            })
            .filter(|line| line.starts_with("//!"))
            .collect::<Vec<_>>()
            .join("\n");
        assert!(
            doc.contains("postMutationAnnouncement"),
            "the one surviving residue site is named"
        );
        assert!(
            doc.contains("GraphAnnouncer"),
            "the graph migration is recorded"
        );
        assert!(doc.contains("VaultScan"), "the scan migration is recorded");
        assert!(
            doc.contains("38_notification_dispatcher_contracts.md"),
            "remaining engine sites point to the exhaustive register"
        );
        for stale in [
            "remaining named engine",
            "GRAPH announcer's verbosity",
            "W6-2 does for it what 0a did here",
        ] {
            assert!(
                !doc.contains(stale),
                "stale module-doc claim survives: {stale:?}"
            );
        }
    }

    /// What a canvas event says about CARDINALITY, if anything.
    ///
    /// Exhaustive at EVERY level. The outer variant is matched arm by
    /// arm, and so is every one of the eighteen closed parameter sets
    /// the family carries. The compiler therefore refuses this function
    /// the moment a variant, or an arm of any nested set, is added;
    /// nothing joins the family without its author declaring whether it
    /// speaks a count. That is the property three rounds of
    /// hand-maintained, hand-counted prose could not hold (contract
    /// 0a-14; round record, rule 4).
    ///
    /// The precise rule for `..`: it elides only fields whose types
    /// **cannot gain variants** — `String`, `u32`, `bool`,
    /// `Vec<String>`, and `Option` of those, whose two arms are fixed
    /// by the language. **Every parameter type that CAN gain variants
    /// is explicitly matched, with no exception** — this module's
    /// eighteen closed sets, and the three `core::canvas` sets the
    /// vocabulary reuses (`RelativeDesc`, `EdgeDirection`,
    /// `CanvasColor`), which cannot carry a count either but are
    /// matched through the helpers below rather than trusted.
    ///
    /// "Speaks" means THIS value renders the count, not that the
    /// variant sometimes can. `CanvasMovedTo` is the only arm whose
    /// count is conditional on another field — the connection clause
    /// rides at `Verbose` only — so a terse or standard moved-to speaks
    /// no count and cannot serve as its witness. (Swept: every other
    /// count reaches its template unconditionally. `CanvasMarksCleared`
    /// swaps template at zero, but zero is a count it does speak.)
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    enum SpokenCardinality {
        /// A `u32` count reaches the template.
        Count(u32),
        /// A collection LENGTH reaches the template, so the arm has an
        /// empty case as well as a singular one.
        Length(usize),
    }

    /// The three `core::canvas` sets this vocabulary reuses. They name
    /// anchors, directions and colours, so none of them can carry a
    /// count — but each CAN gain a variant, so they are MATCHED rather
    /// than elided, and an arm added to any of them fails to compile
    /// here. That is what lets the record say every variant-bearing
    /// parameter type is matched, with no exception to remember.
    fn relative_speaks_no_count(relative: &RelativeDesc) {
        match relative {
            RelativeDesc::Below(_)
            | RelativeDesc::RightOf(_)
            | RelativeDesc::Above(_)
            | RelativeDesc::LeftOf(_)
            | RelativeDesc::AtOrigin => {}
        }
    }

    fn direction_speaks_no_count(direction: &EdgeDirection) {
        match direction {
            EdgeDirection::Outgoing
            | EdgeDirection::Incoming
            | EdgeDirection::Bidirectional
            | EdgeDirection::Undirected => {}
        }
    }

    fn color_speaks_no_count(color: &Option<CanvasColor>) {
        match color {
            Some(CanvasColor::Preset(_)) | Some(CanvasColor::Hex(_)) | None => {}
        }
    }

    fn spoken_cardinality(event: &CanvasA11yEvent) -> Option<SpokenCardinality> {
        use CanvasA11yEvent::*;
        use SpokenCardinality::{Count, Length};
        match event {
            // --- speaks a count ---------------------------------------
            CanvasMovedTo {
                verbosity,
                connection_count,
                ..
            } => match verbosity {
                CanvasVerbosity::Verbose => Some(Count(*connection_count)),
                // The connection clause is not rendered at all here, so
                // this value speaks no count.
                CanvasVerbosity::Terse | CanvasVerbosity::Standard => None,
            },
            CanvasWhereAmI {
                connection_count,
                mode,
                filter,
                ..
            } => {
                // `mode`/`filter` speak no count, but they are closed
                // sets and so are matched rather than elided.
                match mode {
                    Some(CanvasMode::Move | CanvasMode::Resize | CanvasMode::Connect) | None => {}
                }
                match filter {
                    CanvasFilterState::Inactive | CanvasFilterState::Active { .. } => {}
                }
                Some(Count(*connection_count))
            }
            CanvasGroupEntered { count, .. } => Some(Count(*count)),
            CanvasTracePathEnd { titles } => Some(Length(titles.len())),
            // The mode object is a shared clause, so BOTH arms speak
            // its count and both need their own witness — the corpus is
            // per event, not per clause.
            CanvasModeEntered { mode, object } => {
                match mode {
                    CanvasMode::Move | CanvasMode::Resize | CanvasMode::Connect => {}
                }
                match object {
                    CanvasModeObject::Cards { count } => Some(Count(*count)),
                    CanvasModeObject::Card { .. } => None,
                }
            }
            CanvasModeCommitted { verb, object } => {
                match verb {
                    CanvasTransientVerb::Move | CanvasTransientVerb::Resize => {}
                }
                match object {
                    CanvasModeObject::Cards { count } => Some(Count(*count)),
                    CanvasModeObject::Card { .. } => None,
                }
            }
            CanvasModeCancelled { mode, restoration } => {
                match mode {
                    CanvasMode::Move | CanvasMode::Resize | CanvasMode::Connect => {}
                }
                match restoration {
                    // The count is not interpolated here — only the noun
                    // agrees with it ("card returned" / "cards
                    // returned") — which is exactly the disagreement
                    // this test hunts.
                    CanvasModeRestoration::CardsReturned { count } => Some(Count(*count)),
                    CanvasModeRestoration::Unstated
                    | CanvasModeRestoration::SizeRestored
                    | CanvasModeRestoration::BackAt { .. } => None,
                }
            }
            CanvasDeleted {
                target, verbosity, ..
            } => {
                match verbosity {
                    CanvasVerbosity::Terse
                    | CanvasVerbosity::Standard
                    | CanvasVerbosity::Verbose => {}
                }
                match target {
                    CanvasDeleteTarget::Cards { count } => Some(Count(*count)),
                    CanvasDeleteTarget::Connection { direction, .. } => {
                        direction_speaks_no_count(direction);
                        None
                    }
                    CanvasDeleteTarget::Card { .. } | CanvasDeleteTarget::Group { .. } => None,
                }
            }
            CanvasBulkMoved { count, relative } => {
                relative_speaks_no_count(relative);
                Some(Count(*count))
            }
            CanvasBulkColorSet { count, color } => {
                color_speaks_no_count(color);
                Some(Count(*count))
            }
            CanvasGrouped { count, .. }
            | CanvasBulkDuplicated { count }
            | CanvasMarkToggled { count, .. }
            | CanvasMarksCleared { count } => Some(Count(*count)),
            CanvasFilterCount { matched } => Some(Count(*matched)),
            CanvasFilterCleared { total } => Some(Count(*total)),
            CanvasLoadedDegraded { skipped } => Some(Count(*skipped)),
            CanvasLoadedReadOnly { available } => Some(Count(*available)),

            // --- speaks no count --------------------------------------
            // Each closed parameter set is still matched arm by arm, so
            // a count added to any of them lands here as a compile
            // error rather than as an unpinned string.
            CanvasMoveRelative { descs, overlap } => {
                // Carries a `Vec` but never says how long it is — it
                // joins the descriptions — so this is a Length-free
                // arm. Its elements are still matched.
                descs.iter().for_each(relative_speaks_no_count);
                match overlap {
                    Some(CanvasOverlapTransition::Onset)
                    | Some(CanvasOverlapTransition::Cleared)
                    | None => None,
                }
            }
            CanvasResizeGeometry {
                preset, overlap, ..
            } => {
                match preset {
                    Some(CanvasResizePreset::DefaultSize)
                    | Some(CanvasResizePreset::FitToContent)
                    | None => {}
                }
                match overlap {
                    Some(CanvasOverlapTransition::Onset)
                    | Some(CanvasOverlapTransition::Cleared)
                    | None => None,
                }
            }
            CanvasModeRejected { active_mode } => match active_mode {
                CanvasMode::Move | CanvasMode::Resize | CanvasMode::Connect => None,
            },
            CanvasModeEndedWithoutEffect { mode } => match mode {
                CanvasMode::Move | CanvasMode::Resize | CanvasMode::Connect => None,
            },
            CanvasCardPlaced { verb, relative, .. } => {
                match verb {
                    CanvasPlaceVerb::Moved | CanvasPlaceVerb::Duplicated => {}
                }
                relative_speaks_no_count(relative);
                None
            }
            CanvasCreated { relative, .. } | CanvasConnectedCardCreated { relative, .. } => {
                relative_speaks_no_count(relative);
                None
            }
            CanvasConnectionTraversed { direction, .. } => {
                direction_speaks_no_count(direction);
                None
            }
            CanvasColorSet { color, .. } => {
                color_speaks_no_count(color);
                None
            }
            CanvasOpened { target, .. } => match target {
                CanvasOpenTarget::DefaultApp | CanvasOpenTarget::Browser => None,
            },
            CanvasSurfaceShown { surface } => match surface {
                CanvasSurfaceKind::Outline
                | CanvasSurfaceKind::Table
                | CanvasSurfaceKind::Visual => None,
            },
            CanvasZoom { context, .. } => match context {
                Some(CanvasZoomContext::FitCanvas)
                | Some(CanvasZoomContext::ZoomedToSelection)
                | None => None,
            },
            CanvasHistoryApplied { verb, .. } | CanvasUndoMenuTitle { verb, .. } => match verb {
                CanvasHistoryVerb::Undo | CanvasHistoryVerb::Redo => None,
            },
            CanvasStatus { note } => match note {
                CanvasStatusNote::NothingSelected
                | CanvasStatusNote::NoMarks
                | CanvasStatusNote::NotAGroup
                | CanvasStatusNote::NotATextCard
                | CanvasStatusNote::NotAFileCard
                | CanvasStatusNote::NoGroups
                | CanvasStatusNote::NoNotesInVault
                | CanvasStatusNote::NoMediaInVault
                | CanvasStatusNote::NoFilesToPointAt
                | CanvasStatusNote::OnlyTextCardsConvert
                | CanvasStatusNote::NoConnections
                | CanvasStatusNote::PickOutsideMovingSet
                | CanvasStatusNote::PickDifferentTarget
                | CanvasStatusNote::NoChanges
                | CanvasStatusNote::NotReadable
                | CanvasStatusNote::Empty
                | CanvasStatusNote::EndOfCanvas
                | CanvasStatusNote::StartOfCanvas
                | CanvasStatusNote::AtCanvasLevel
                | CanvasStatusNote::NoCardsMatchFilter
                | CanvasStatusNote::NothingToUndo
                | CanvasStatusNote::NothingToRedo
                | CanvasStatusNote::GroupIsEmpty { .. }
                | CanvasStatusNote::NoOutgoingPath { .. }
                | CanvasStatusNote::NotInAGroup { .. }
                | CanvasStatusNote::NoConnection { .. }
                | CanvasStatusNote::Reopening
                | CanvasStatusNote::Loading => None,
            },
            CanvasBlocked { reason } => match reason {
                CanvasBlockedReason::ModeBusy
                | CanvasBlockedReason::UndoBlocked
                | CanvasBlockedReason::RedoBlocked
                | CanvasBlockedReason::UndoQuarantined
                | CanvasBlockedReason::RedoQuarantined
                | CanvasBlockedReason::LinkOpenFailed
                | CanvasBlockedReason::AlignWouldOverlap
                | CanvasBlockedReason::NotAUrl
                | CanvasBlockedReason::CardTextUnreadable
                | CanvasBlockedReason::NotePathMustEndInMd
                | CanvasBlockedReason::NoFreeSpaceInGroup { .. }
                | CanvasBlockedReason::NotePathExists { .. }
                | CanvasBlockedReason::NoteReadFailed { .. }
                | CanvasBlockedReason::NoteCreateFailed { .. }
                | CanvasBlockedReason::NoteRetargetFailed { .. }
                | CanvasBlockedReason::HeadingNotFound { .. }
                | CanvasBlockedReason::ReopenFailed { .. }
                | CanvasBlockedReason::FileTypeNotOpenable { .. } => None,
            },
            CanvasActionFailed { action, .. } => match action {
                CanvasFailedAction::NewCard
                | CanvasFailedAction::NewGroup
                | CanvasFailedAction::NewCanvas
                | CanvasFailedAction::MoveIntoGroup
                | CanvasFailedAction::Placement
                | CanvasFailedAction::Align
                | CanvasFailedAction::Create
                | CanvasFailedAction::RemoveFromGroup
                | CanvasFailedAction::Duplicate
                | CanvasFailedAction::CreateConnectedCard
                | CanvasFailedAction::CanvasAction
                | CanvasFailedAction::WhereAmI => None,
            },
            CanvasMutationRefused { reason } => match reason {
                CanvasMutationRefusal::Opening
                | CanvasMutationRefusal::Reopening
                | CanvasMutationRefusal::RetargetFailed
                | CanvasMutationRefusal::Unavailable
                | CanvasMutationRefusal::ReadOnly
                | CanvasMutationRefusal::CardEditorUnavailable
                | CanvasMutationRefusal::RefreshPending => None,
            },

            // No closed parameter set at all — plain data only.
            CanvasGroupLeft { .. }
            | CanvasResizeClamped
            | CanvasFileCreated { .. }
            | CanvasConnected { .. }
            | CanvasConnectionUpdated { .. }
            | CanvasMovedIntoGroup { .. }
            | CanvasRemovedFromGroup { .. }
            | CanvasRenamedGroup { .. }
            | CanvasCardUpdated { .. }
            | CanvasCardRetargeted { .. }
            | CanvasCardAligned { .. }
            | CanvasConvertedToNote { .. }
            | CanvasFollowSelectionToggled { .. }
            | CanvasViewportNoPane
            | CanvasSaveConflict
            | CanvasFileNotFound { .. }
            | CanvasHistoryQuarantinedTitle { .. }
            | CanvasEmptyOnboarding { .. } => None,
        }
    }

    /// Contract 0a-14, mechanically.
    ///
    /// Totality used to be pinned by a paragraph that counted arms and
    /// witnesses by hand; three consecutive adversarial rounds found
    /// three different miscounts in it (round record, rule 4), so the
    /// invariant lives here and the paragraph points at this test.
    ///
    /// **(a)** the record — the count-speaking arms, derived from the
    /// exhaustive classifier above and cross-checked against a written
    /// list so the change is legible in a diff.
    /// **(b)** each has a `corpus()` witness at exactly one; an arm
    /// speaking a collection length also has an empty-collection one;
    /// and an arm whose ZERO the host can reach has a zero witness
    /// (that reachability is a claim about mac, so it is declared, not
    /// derived — see `ZERO_REACHABLE`).
    /// **(c)** those boundary renderings carry no plural form, except
    /// the templates CR-3 pins, which are allow-listed as
    /// (arm, string) PAIRS and proved to render from that arm and
    /// nowhere else.
    /// **(d)** a lexical source scan of the canvas render section: no
    /// template may interpolate a count immediately before a hardcoded
    /// plural noun, and no bare plural-noun literal may sit outside a
    /// `plural` / `plural_len` / `counted` call.
    ///
    /// Between them these pin the BOUNDARY, not the whole domain:
    /// agreement is checked at one (and at empty/zero where reachable),
    /// and (d) routes count interpolations through the shared helpers.
    ///
    /// **(d) is a parser now, not a line scan** (contract 0b-16; the
    /// implementation is below in this file). Two powers the 0a-1
    /// version lacked, and this comment used to disclaim: the countable
    /// noun list is DERIVED — it is the set of `one`/`many` arguments
    /// this module's own `plural` / `plural_len` / `counted` call sites
    /// pass, so a noun is guarded by being pluralized somewhere, not by
    /// being typed into the test; and helper provenance is bound to the
    /// LITERAL, not to the line, so a line carrying a real `plural(`
    /// call no longer clears a hardcoded plural sitting beside it.
    /// `\`-continuations are joined the way rustc joins them, with a
    /// committed witness template proving the lexer builds the string
    /// rustc does, and raw strings are refused loudly rather than
    /// mis-lexed.
    ///
    /// It is still a check over THIS crate's source, not a proof:
    /// `ZERO_REACHABLE` stays declared because host reachability is a
    /// property of the mac call sites, and a runtime-assembled string or
    /// a noun pluralized nowhere in the module remain outside its reach.
    /// Those residuals are named in contract 0a-14, narrowed in place
    /// rather than dropped.
    #[test]
    fn canvas_count_speaking_arms_have_boundary_witnesses_and_agreement() {
        // (a) --------------------------------------------------------
        let listed: std::collections::BTreeSet<&str> = [
            "CanvasBulkColorSet",
            "CanvasBulkDuplicated",
            "CanvasBulkMoved",
            "CanvasDeleted",
            "CanvasFilterCleared",
            "CanvasFilterCount",
            "CanvasGroupEntered",
            "CanvasGrouped",
            "CanvasLoadedDegraded",
            "CanvasLoadedReadOnly",
            "CanvasMarkToggled",
            "CanvasMarksCleared",
            "CanvasModeCancelled",
            "CanvasModeCommitted",
            "CanvasModeEntered",
            "CanvasMovedTo",
            "CanvasTracePathEnd",
            "CanvasWhereAmI",
        ]
        .into_iter()
        .collect();

        let mut speaking: std::collections::BTreeMap<String, Vec<(SpokenCardinality, String)>> =
            std::collections::BTreeMap::new();
        for entry in corpus() {
            let A11yEvent::Canvas { ref event } = entry else {
                continue;
            };
            if let Some(cardinality) = spoken_cardinality(event) {
                let name = canvas_variant_of(&entry).expect("canvas variant name");
                speaking
                    .entry(name)
                    .or_default()
                    .push((cardinality, entry.render()));
            }
        }
        let derived: std::collections::BTreeSet<&str> =
            speaking.keys().map(String::as_str).collect();
        assert_eq!(
            derived, listed,
            "the written list of count-speaking canvas arms is out of step with what \
             `spoken_cardinality` classifies over corpus() — add the arm here, then \
             give it the witnesses below"
        );

        // (b) --------------------------------------------------------
        // Arms whose count the MAC HOST can actually reach at zero.
        // Reachability is a property of the host's call sites, not of
        // this crate, so it cannot be derived here — it is declared,
        // with the reason, and re-checked when a host changes.
        const ZERO_REACHABLE: &[(&str, &str)] = &[
            ("CanvasMovedTo", "a card with no connections, at Verbose"),
            ("CanvasWhereAmI", "a card with no connections"),
            (
                "CanvasMarkToggled",
                "unmarking the last mark leaves zero marked",
            ),
            ("CanvasFilterCount", "a filter that matches nothing"),
            (
                "CanvasFilterCleared",
                "clearing the filter on an empty canvas",
            ),
            (
                "CanvasMarksCleared",
                "clearing with nothing marked (its own template)",
            ),
            (
                "CanvasBulkDuplicated",
                "a STALE selection: create selects the new card, undo \
                 removes it without reconciling `selection.selected`, \
                 and Duplicate's seed passes its non-empty guard while \
                 the collection it announces resolves to nothing",
            ),
            // NOT reachable, and so deliberately absent. The audit that
            // matters is not "is the verb guarded" but "is the guarded
            // collection the ANNOUNCED one" — `CanvasBulkDuplicated`
            // above is exactly the case where it is not. Re-checked
            // per verb: `CanvasDeleted`, `CanvasBulkColorSet` and
            // `CanvasGrouped` announce `canvasMarkedInOrder`, which is
            // already outline-filtered when the guard sees it;
            // `CanvasBulkMoved` and the mode arms announce the same
            // `canvasMovingSet` seed they guard (a stale id there
            // reaches ONE, not zero — CD-15). `CanvasGroupEntered`
            // counts a container holding the row just entered;
            // `CanvasTracePathEnd` seeds with the selected card;
            // `CanvasLoadedDegraded` only posts above zero.
        ];
        for (arm, _) in ZERO_REACHABLE {
            assert!(
                listed.contains(arm),
                "{arm} is declared zero-reachable but is not a count-speaking arm"
            );
        }

        for (arm, samples) in &speaking {
            assert!(
                samples.iter().any(|(c, _)| matches!(
                    c,
                    SpokenCardinality::Count(1) | SpokenCardinality::Length(1)
                )),
                "{arm} speaks a count but corpus() has no witness at ONE, so nothing \
                 pins its singular rendering (contract 0a-14). NOTE: a witness only \
                 counts if the event actually RENDERS the count — a non-Verbose \
                 `CanvasMovedTo` does not"
            );
            if samples
                .iter()
                .any(|(c, _)| matches!(c, SpokenCardinality::Length(_)))
            {
                assert!(
                    samples
                        .iter()
                        .any(|(c, _)| matches!(c, SpokenCardinality::Length(0))),
                    "{arm} speaks a collection LENGTH, so it also needs an \
                     empty-collection witness (contract 0a-14)"
                );
            }
            if let Some((_, why)) = ZERO_REACHABLE.iter().find(|(a, _)| a == arm) {
                assert!(
                    samples
                        .iter()
                        .any(|(c, _)| matches!(c, SpokenCardinality::Count(0))),
                    "{arm} can reach zero on the host ({why}) but corpus() has no \
                     witness at zero (contract 0a-14)"
                );
            }
        }

        // (c) --------------------------------------------------------
        // The shipped English defects CR-3 pins as verbatim, as
        // (arm, rendering) PAIRS. The pairing is enforced below: each
        // string must render from THAT arm and from nowhere else in the
        // corpus, so a second defective template cannot hide behind an
        // existing excuse, and a defect that moves arms fails here.
        const CR3_VERBATIM_DEFECTS: &[(&str, &str)] = &[
            // The plural rule is applied to the noun but the verb is
            // fixed.
            ("CanvasFilterCount", "1 card match."),
            // "item" is singular, "are" is not.
            (
                "CanvasLoadedDegraded",
                "Canvas loaded. 1 unsupported item are preserved in the file but not shown.",
            ),
        ];
        // A plural noun, or a verb agreeing with one, has no business
        // in a rendering whose count is one. The verbs are listed
        // because NEITHER CR-3 defect carries a plural noun — both are
        // correctly singular there — so a noun-only check would excuse
        // them silently.
        const PLURAL_AT_ONE: &[&str] =
            &["cards", "marks", "items", "connections", " are ", " match."];

        for (arm, text) in CR3_VERBATIM_DEFECTS {
            let sources: Vec<String> = corpus()
                .iter()
                .filter(|event| event.render() == *text)
                .filter_map(canvas_variant_of)
                .collect();
            assert_eq!(
                sources,
                vec![(*arm).to_owned()],
                "CR3_VERBATIM_DEFECTS pairs {text:?} with {arm}, but the corpus renders \
                 that exact string from {sources:?} — a carve-out excuses ONE template \
                 on ONE arm, so update the pair (or drop it, if CR-3 was fixed)"
            );
        }

        for (arm, samples) in &speaking {
            for (cardinality, text) in samples {
                if !matches!(
                    cardinality,
                    SpokenCardinality::Count(1) | SpokenCardinality::Length(1)
                ) {
                    continue;
                }
                if CR3_VERBATIM_DEFECTS
                    .iter()
                    .any(|(defect_arm, defect)| defect_arm == arm && defect == text)
                {
                    continue;
                }
                for token in PLURAL_AT_ONE {
                    assert!(
                        !text.contains(token),
                        "{arm} renders {text:?} at a count of one, which carries the \
                         plural form {token:?} — route the noun through \
                         plural()/plural_len()/counted() (contract 0a-14), or, if this \
                         is a deliberately preserved shipped defect, add the \
                         (arm, string) pair to CR3_VERBATIM_DEFECTS with a citation"
                    );
                }
            }
        }

        // (d) --------------------------------------------------------
        // The canvas templates and the helpers they call: from the
        // family's own impl block down to `corpus()`.
        //
        // W6-1 contract 0b-16 replaced the line-scoped scan 0a-1
        // shipped. This walks the module's string literals WITH the
        // call and argument position each one belongs to, so both of
        // that scan's declared artefacts are gone: the countable-noun
        // list is whatever the helper call sites actually pass, and a
        // noun literal is excused only when THAT literal is a helper's
        // noun argument — a line carrying a real `plural(` call no
        // longer vouches for a hardcoded plural sitting beside it.
        let path = std::path::Path::new(env!("CARGO_MANIFEST_DIR")).join("src/a11y.rs");
        let source = std::fs::read_to_string(&path).expect("a11y source");
        let begin = source
            .find("impl CanvasA11yEvent {")
            .expect("canvas render impl");
        let end = source[begin..]
            .find("pub fn corpus()")
            .expect("corpus() terminates the render section")
            + begin;

        // Every helper takes `(count, one, many)`, so the noun forms
        // are arguments 1 and 2 of a call by one of these names.
        const PLURAL_HELPERS: &[&str] = &["plural", "plural_len", "counted"];
        const SINGULAR_ARG: usize = 1;
        const PLURAL_ARG: usize = 2;

        // The nouns this vocabulary counts, DERIVED from the calls that
        // count them rather than declared here: a noun enters these
        // sets by being pluralized somewhere in the module.
        let module_literals = string_literals(&source);
        let noun_forms = |position: usize| -> std::collections::BTreeSet<&str> {
            module_literals
                .iter()
                .filter(|lit| PLURAL_HELPERS.contains(&lit.call.as_str()) && lit.arg == position)
                .map(|lit| lit.text.as_str())
                .collect()
        };
        let singulars = noun_forms(SINGULAR_ARG);
        let plurals = noun_forms(PLURAL_ARG);
        assert!(
            !singulars.is_empty() && !plurals.is_empty(),
            "no pluralization call sites were found, so this guard would pass \
             vacuously — the lexer, the helper names or the argument positions are wrong"
        );
        let counted_nouns: std::collections::BTreeSet<&str> =
            singulars.union(&plurals).copied().collect();

        let literals = string_literals(&source[begin..end]);
        assert!(
            !literals.is_empty(),
            "the canvas render section parsed to zero string literals, so this guard \
             would pass vacuously"
        );
        // The lexer's own witness: this template is written across two
        // source lines with a `\`-continuation, and rustc joins it with
        // no indentation. If the lexer ever stops agreeing, the
        // placeholder-then-noun check below is reading strings rustc
        // never builds, and the whole guard is measuring the wrong text.
        assert!(
            literals
                .iter()
                .any(|lit| lit.text.contains("in the file but not shown.")),
            "the lexer did not join a `\\`-continued template the way rustc does"
        );
        // The escape witness, for the same reason: a literal the lexer
        // decodes differently from rustc is a literal this guard cannot
        // see. `card\x73` and `card\u{73}` are both `cards` to rustc,
        // and were `cardx73` / `cardu{73}` here until codex 0b round 1
        // — an evasion any author could reach for by accident. The
        // probes are lexed directly rather than planted in the render
        // section, so proving the decoder does not require shipping an
        // escaped noun in shipped copy.
        //
        // Written with escaped quotes rather than as raw strings
        // BECAUSE the noun derivation above lexes this whole file, and
        // the lexer refuses raw strings by design.
        // The third probe is a continuation across a BLANK line, with
        // the noun split by both escape families — rustc joins it to
        // `{count} cards`, and a decoder that skips only indentation
        // leaves a newline in the middle where the plural should be.
        for probe in [
            "\"{count} card\\x73\"",
            "\"{count} card\\u{73}\"",
            "\"{count} car\\u{64}\\\n\n\\x73\"",
        ] {
            assert_eq!(
                string_literals(probe)
                    .first()
                    .map(|literal| literal.text.as_str()),
                Some("{count} cards"),
                "the lexer must decode {probe} the way rustc does, or an escaped \
                 hardcoded plural is invisible to every check below"
            );
        }
        let line_of = |literal: &SourceLiteral| source[..begin].lines().count() + literal.line - 1;

        let mut offenders: Vec<String> = Vec::new();
        for literal in &literals {
            let routed = PLURAL_HELPERS.contains(&literal.call.as_str())
                && (literal.arg == SINGULAR_ARG || literal.arg == PLURAL_ARG);
            // A literal that IS a counted noun, in either form, is
            // either that call's argument or a hardcoded form smuggled
            // past the template. Provenance is the literal's own call
            // and argument position, never its line.
            if counted_nouns.contains(literal.text.as_str()) && !routed {
                offenders.push(format!(
                    "a11y.rs:{}: the literal {:?} is a counted noun but is argument {} of \
                     `{}`, not a noun argument of plural()/plural_len()/counted()",
                    line_of(literal),
                    literal.text,
                    literal.arg,
                    literal.call
                ));
                continue;
            }
            if routed {
                continue;
            }
            // The defect shape, inside ONE logical format string
            // (`\`-continuations already joined by the lexer): a
            // placeholder, then whitespace, then a hardcoded PLURAL.
            // Only the plural form — a placeholder before a SINGULAR is
            // the shape `⟨Kind⟩ card "title"` legitimately uses, and
            // nothing lexical separates the two (0a-14's residuals).
            for noun in &plurals {
                let mut from = 0usize;
                while let Some(at) = literal.text[from..].find(noun) {
                    let at = from + at;
                    from = at + noun.len();
                    let before = &literal.text[..at];
                    let after = &literal.text[from..];
                    // Whole word only — never `placards`, `Cards`.
                    if before.ends_with(|c: char| c.is_alphanumeric())
                        || after.starts_with(|c: char| c.is_alphanumeric())
                    {
                        continue;
                    }
                    if before.trim_end().ends_with('}') {
                        offenders.push(format!(
                            "a11y.rs:{}: {:?} interpolates a value immediately before the \
                             hardcoded plural {noun:?}",
                            line_of(literal),
                            literal.text
                        ));
                    }
                }
            }
        }
        assert!(
            offenders.is_empty(),
            "a canvas template speaks a noun whose count cannot agree with it — route it \
             through plural()/plural_len()/counted() (contracts 0a-14, 0b-16): {offenders:#?}"
        );
    }

    /// One string literal from Rust source, with the call it is an
    /// argument of — the provenance contract 0b-16 binds to the
    /// literal instead of to its line.
    struct SourceLiteral {
        /// 1-based line within the slice that was lexed.
        line: usize,
        /// The literal's CONTENT: escapes resolved, and Rust's
        /// `\`-before-newline continuation applied, so a template split
        /// across source lines reads as the one logical string it is.
        text: String,
        /// The identifier opening the innermost enclosing bracket
        /// (`format!`, `plural`, …); empty when nothing names it.
        call: String,
        /// 0-based argument position within that call, so the SINGULAR
        /// and PLURAL forms a helper is passed can be told apart.
        arg: usize,
    }

    /// Lex `source` into its string literals. Deliberately small: it
    /// knows strings, escapes, line comments, char literals and bracket
    /// nesting, which is exactly what binding a plural noun to its call
    /// needs — and nothing else, so it cannot quietly grow into a
    /// second Rust front end.
    ///
    /// A raw string literal (the `r`-prefixed form) is REFUSED rather
    /// than mis-lexed: it would read as an ordinary literal and its
    /// escapes would be resolved wrongly. The refusal happens inside
    /// the lexer, where prose in a comment cannot trip it.
    ///
    /// Two shapes it does NOT handle, named rather than implied away:
    ///
    /// - **block comments** (`/* … */`) are not skipped, so a quote
    ///   inside one would open a phantom literal and desynchronise
    ///   everything after it. This module has none;
    /// - **closure pipes** (`|x|`) are not bracket-like, so a comma
    ///   inside a closure's parameter list increments the enclosing
    ///   call's argument counter. That only mis-numbers arguments, and
    ///   only for a call that takes a multi-parameter closure — no
    ///   pluralization helper does.
    ///
    /// Neither can make the guard pass VACUOUSLY: both would corrupt
    /// the derived noun set or the literal list, and the caller asserts
    /// both are non-empty before using them. The failure mode is a loud
    /// wrong answer, not a silent green — which is the property that
    /// makes a hand-rolled lexer acceptable here at all.
    fn string_literals(source: &str) -> Vec<SourceLiteral> {
        let bytes = source.as_bytes();
        let mut out: Vec<SourceLiteral> = Vec::new();
        // One frame per open bracket: the identifier that opened it and
        // the argument position within it. Braces and square brackets
        // get a frame too, so a comma inside a closure or an array
        // cannot be mistaken for the next argument of a call.
        let mut stack: Vec<(String, usize)> = Vec::new();
        let mut ident = String::new();
        let mut line = 1usize;
        let mut index = 0usize;
        while index < bytes.len() {
            match bytes[index] {
                b'\n' => {
                    line += 1;
                    ident.clear();
                    index += 1;
                }
                b'/' if bytes.get(index + 1) == Some(&b'/') => {
                    while index < bytes.len() && bytes[index] != b'\n' {
                        index += 1;
                    }
                    ident.clear();
                }
                b'(' | b'[' | b'{' => {
                    stack.push((std::mem::take(&mut ident), 0));
                    index += 1;
                }
                b')' | b']' | b'}' => {
                    stack.pop();
                    ident.clear();
                    index += 1;
                }
                b',' => {
                    if let Some(frame) = stack.last_mut() {
                        frame.1 += 1;
                    }
                    ident.clear();
                    index += 1;
                }
                b'\'' => {
                    // A char literal (`'x'`, `'\n'`) or a lifetime.
                    // Only the former can hide a quote from the scanner.
                    if bytes.get(index + 1) == Some(&b'\\') {
                        index += 2;
                        while index < bytes.len() && bytes[index] != b'\'' {
                            index += 1;
                        }
                        index += 1;
                    } else if bytes.get(index + 2) == Some(&b'\'') {
                        index += 3;
                    } else {
                        index += 1;
                    }
                    ident.clear();
                }
                b'"' => {
                    assert_ne!(
                        ident, "r",
                        "the literal lexer does not handle raw strings; teach it before \
                         using one in this module"
                    );
                    let start = line;
                    let mut text: Vec<u8> = Vec::new();
                    index += 1;
                    while index < bytes.len() && bytes[index] != b'"' {
                        if bytes[index] == b'\\' {
                            index += 1;
                            match bytes.get(index) {
                                Some(b'n') => text.push(b'\n'),
                                Some(b't') => text.push(b'\t'),
                                Some(b'r') => text.push(b'\r'),
                                Some(b'0') => text.push(0),
                                // String-continuation escape: `\` before
                                // a newline swallows that newline AND
                                // every whitespace character after it —
                                // which is how a template split across
                                // source lines reads as one logical
                                // string.
                                //
                                // The set is rustc's, not "spaces and
                                // tabs": BLANK LINES and carriage
                                // returns are whitespace too, so a
                                // continuation followed by an empty line
                                // joins straight through it. Skipping
                                // only indentation left a stray newline
                                // in the decoded text, which is enough
                                // to hide a hardcoded plural from the
                                // scan below (codex 0b round 2).
                                Some(b'\n' | b'\r') => {
                                    while matches!(
                                        bytes.get(index),
                                        Some(b' ' | b'\t' | b'\n' | b'\r')
                                    ) {
                                        if bytes[index] == b'\n' {
                                            line += 1;
                                        }
                                        index += 1;
                                    }
                                    continue;
                                }
                                // `\xNN` and `\u{…}` are DECODED, not
                                // copied through. Pushing the escape's
                                // letters made `"{count} card\x73"` lex
                                // as `card` + `x73`, so a hardcoded
                                // plural spelled with escapes was
                                // invisible to every downstream check —
                                // a guard-evasion hole, and the one
                                // shape a hand-rolled lexer is most
                                // likely to get wrong.
                                Some(b'x') => {
                                    let hex = std::str::from_utf8(
                                        &bytes[index + 1..(index + 3).min(bytes.len())],
                                    )
                                    .expect("source is UTF-8");
                                    text.push(
                                        u8::from_str_radix(hex, 16)
                                            .expect("`\\x` takes two hex digits"),
                                    );
                                    index += 3;
                                    continue;
                                }
                                Some(b'u') => {
                                    assert_eq!(
                                        bytes.get(index + 1),
                                        Some(&b'{'),
                                        "`\\u` takes a braced scalar"
                                    );
                                    let close = index
                                        + bytes[index..]
                                            .iter()
                                            .position(|byte| *byte == b'}')
                                            .expect("unterminated `\\u{`");
                                    let hex = std::str::from_utf8(&bytes[index + 2..close])
                                        .expect("source is UTF-8");
                                    let scalar = u32::from_str_radix(hex, 16)
                                        .expect("`\\u{}` takes hex digits");
                                    let character = char::from_u32(scalar)
                                        .expect("`\\u{}` takes a scalar value");
                                    let mut buffer = [0u8; 4];
                                    text.extend_from_slice(
                                        character.encode_utf8(&mut buffer).as_bytes(),
                                    );
                                    index = close + 1;
                                    continue;
                                }
                                Some(other) => text.push(*other),
                                None => break,
                            }
                            index += 1;
                            continue;
                        }
                        if bytes[index] == b'\n' {
                            line += 1;
                        }
                        text.push(bytes[index]);
                        index += 1;
                    }
                    index += 1;
                    let (call, arg) = stack.last().cloned().unwrap_or_default();
                    out.push(SourceLiteral {
                        line: start,
                        text: String::from_utf8(text).expect("source is UTF-8"),
                        call,
                        arg,
                    });
                    ident.clear();
                }
                c if c.is_ascii_alphanumeric() || c == b'_' => {
                    ident.push(c as char);
                    index += 1;
                }
                b'!' => {
                    // `format!` / `matches!`: the bang belongs to the
                    // name the following `(` opens.
                    if !ident.is_empty() {
                        ident.push('!');
                    }
                    index += 1;
                }
                // `r#"…"#`: the hash keeps the `r` alive so the quote
                // arm above still sees the raw-string prefix.
                b'#' if ident == "r" => index += 1,
                _ => {
                    ident.clear();
                    index += 1;
                }
            }
        }
        out
    }

    /// The family is reached through exactly one top-level variant, and
    /// no canvas variant leaked back out to the top level (the whole
    /// point of the nesting — uniffi's 256-variant ceiling).
    #[test]
    fn the_canvas_family_occupies_one_top_level_variant() {
        let top_level: std::collections::BTreeSet<String> = declared_variants("A11yEvent")
            .into_iter()
            .filter(|name| name.starts_with("Canvas"))
            .collect();
        assert_eq!(
            top_level,
            ["Canvas".to_owned()]
                .into_iter()
                .collect::<std::collections::BTreeSet<String>>(),
            "the canvas family must nest under A11yEvent::Canvas"
        );
        assert!(
            corpus()
                .iter()
                .filter(|event| variant_of(event) == "Canvas")
                .count()
                > 100,
            "the canvas corpus went missing"
        );
    }

    /// t0 §1.2 and §1.3: the verbosity matrix, level by level, on the
    /// two families whose TEMPLATE varies — moved-to (the navigation
    /// matrix) and the destructive family (the undo hint at
    /// standard+). Full rendered strings, never substrings.
    #[test]
    fn canvas_verbosity_matrix_pins_every_level() {
        let moved_to = |verbosity| CanvasA11yEvent::CanvasMovedTo {
            verbosity,
            kind_label: "text".into(),
            title: "Research".into(),
            ordinal_n: 2,
            total_m: 5,
            container: Some("Q3".into()),
            connection_count: 3,
            color_name: Some("red".into()),
            marked: true,
        };
        let deleted = |verbosity, target| CanvasA11yEvent::CanvasDeleted {
            target,
            verbosity,
            undo_chord: "⌘Z".into(),
        };
        let card = || CanvasDeleteTarget::Card {
            kind_label: "text".into(),
            title: "Research".into(),
        };
        let group = || CanvasDeleteTarget::Group { label: "Q3".into() };
        let cards = || CanvasDeleteTarget::Cards { count: 3 };
        let connection = || CanvasDeleteTarget::Connection {
            direction: EdgeDirection::Outgoing,
            other_title: "Ideas".into(),
            label: Some("supports".into()),
        };

        let expected: Vec<(CanvasA11yEvent, &str)> = vec![
            (moved_to(CanvasVerbosity::Terse), "Research"),
            (
                moved_to(CanvasVerbosity::Standard),
                "Text card \"Research\", 2 of 5 in Q3",
            ),
            (
                moved_to(CanvasVerbosity::Verbose),
                "Text card \"Research\", 2 of 5 in Q3, 3 connections, red, marked",
            ),
            (
                deleted(CanvasVerbosity::Terse, card()),
                "Deleted Text card \"Research\"",
            ),
            (
                deleted(CanvasVerbosity::Standard, card()),
                "Deleted Text card \"Research\" — ⌘Z to undo",
            ),
            (
                deleted(CanvasVerbosity::Verbose, card()),
                "Deleted Text card \"Research\" — ⌘Z to undo",
            ),
            (
                deleted(CanvasVerbosity::Terse, group()),
                "Ungrouped Group \"Q3\" — cards kept",
            ),
            (
                deleted(CanvasVerbosity::Standard, group()),
                "Ungrouped Group \"Q3\" — cards kept — ⌘Z to undo",
            ),
            (
                deleted(CanvasVerbosity::Verbose, group()),
                "Ungrouped Group \"Q3\" — cards kept — ⌘Z to undo",
            ),
            (deleted(CanvasVerbosity::Terse, cards()), "Deleted 3 cards"),
            (
                deleted(CanvasVerbosity::Standard, cards()),
                "Deleted 3 cards — ⌘Z to undo",
            ),
            (
                deleted(CanvasVerbosity::Verbose, cards()),
                "Deleted 3 cards — ⌘Z to undo",
            ),
            (
                deleted(CanvasVerbosity::Terse, connection()),
                "Deleted connection to \"Ideas\", labelled \"supports\"",
            ),
            (
                deleted(CanvasVerbosity::Standard, connection()),
                "Deleted connection to \"Ideas\", labelled \"supports\" — ⌘Z to undo",
            ),
            (
                deleted(CanvasVerbosity::Verbose, connection()),
                "Deleted connection to \"Ideas\", labelled \"supports\" — ⌘Z to undo",
            ),
        ];
        for (event, text) in &expected {
            assert_eq!(event.render(), *text, "verbosity render for {event:?}");
            // The wrapper is a pure relay: the same string comes back
            // through the top-level event a host actually posts.
            assert_eq!(
                A11yEvent::Canvas {
                    event: event.clone()
                }
                .render(),
                *text
            );
        }

        // Everything else is verbosity-INVARIANT, and structurally so:
        // no other variant carries the parameter at all, which is why
        // a host cannot accidentally make one vary.
        let carriers: std::collections::BTreeSet<String> = corpus()
            .iter()
            .filter(|event| format!("{event:?}").contains("verbosity: "))
            .filter_map(canvas_variant_of)
            .collect();
        assert_eq!(
            carriers,
            ["CanvasDeleted".to_owned(), "CanvasMovedTo".to_owned()]
                .into_iter()
                .collect::<std::collections::BTreeSet<String>>(),
            "only the moved-to and destructive families take a verbosity"
        );
    }

    /// t0 §1.4: the ⌃⌘I readback is ALWAYS verbose-grade — it takes no
    /// verbosity parameter, so a terse user still gets the full fix.
    #[test]
    fn canvas_where_am_i_is_always_verbose_grade() {
        assert_eq!(
            CanvasA11yEvent::CanvasWhereAmI {
                kind_label: "text".into(),
                title: "Research".into(),
                group_path: vec!["Quarter".into(), "Q3".into()],
                ordinal_n: 2,
                total_m: 5,
                connection_count: 3,
                in_count: 1,
                out_count: 2,
                color_name: Some("red".into()),
                marked: true,
                mode: Some(CanvasMode::Move),
                filter: CanvasFilterState::Active {
                    matched: 3,
                    total: 40,
                },
            }
            .render(),
            "Text card \"Research\", in Quarter › Q3, 2 of 5, 3 connections (1 in, 2 out), \
             red, marked, Move mode, 3 of 40 shown"
        );
        assert!(
            !corpus()
                .iter()
                .any(
                    |event| canvas_variant_of(event).as_deref() == Some("CanvasWhereAmI")
                        && format!("{event:?}").contains("verbosity")
                ),
            "Where-am-I must not take a verbosity"
        );
    }

    /// t0 §1.5: "navigation = polite; errors/conflicts = assertive."
    /// `CanvasA11yEvent::priority` ends in a catch-all `_ => Medium`,
    /// so a canvas error that is not listed is silently polite. This
    /// pins the High membership BY NAME, both ways: the five families
    /// that carry mac's `.error` case and nothing else. The assertions
    /// run through the TOP-LEVEL event, so the wrapper's delegation is
    /// covered too.
    #[test]
    fn canvas_priorities_pin_the_error_tier() {
        const HIGH: &[&str] = &[
            "CanvasActionFailed",
            "CanvasBlocked",
            "CanvasFileNotFound",
            "CanvasModeRejected",
            "CanvasSaveConflict",
        ];
        let mut high_seen = std::collections::BTreeSet::new();
        for event in corpus() {
            let Some(variant) = canvas_variant_of(&event) else {
                continue;
            };
            let listed = HIGH.contains(&variant.as_str());
            match event.priority() {
                A11yPriority::High => {
                    assert!(
                        listed,
                        "{variant} renders High but is not in the error tier"
                    );
                    high_seen.insert(variant);
                }
                A11yPriority::Medium => assert!(
                    !listed,
                    "{variant} is in the error tier but renders Medium — the \
                     explicit priority() arm is missing it"
                ),
            }
        }
        let expected: std::collections::BTreeSet<String> =
            HIGH.iter().map(|name| (*name).to_owned()).collect();
        assert_eq!(
            high_seen, expected,
            "every error-tier canvas variant must be exercised by the corpus"
        );
    }

    #[test]
    fn multiline_templates_carry_no_stray_whitespace() {
        // The templates written with line-continuation backslashes must
        // render as single-space prose. A source spoken on request is the
        // one payload that is the author's text, line breaks and indents
        // kept as the note has them (plan 47 CB-20b; a formula's source can
        // span lines too), so the template around it is what is checked.
        for event in corpus() {
            let text = event.render();
            let template = match &event {
                A11yEvent::MathSourceSpoken {
                    source: Some(source),
                }
                | A11yEvent::DiagramSourceSpoken {
                    source: Some(source),
                } => text.replacen(source.trim(), "", 1),
                _ => text,
            };
            assert!(!template.contains('\n'), "newline leaked into {event:?}");
            assert!(
                !template.contains("  "),
                "double space leaked into {event:?}"
            );
        }
    }
}
