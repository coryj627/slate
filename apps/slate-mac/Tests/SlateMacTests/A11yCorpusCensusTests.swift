// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

import XCTest

@testable import SlateMac

/// §W-D parity census (W0.5-3, #719): the mac half of the canonical
/// a11y-event corpus check. Constructs every representative event from
/// `slate_core::a11y::corpus()` in the SAME order, renders each through
/// the FFI (`a11yRender` — the exact path `postAccessibilityAnnouncement(
/// _ event:)` posts through), and asserts (priority, text) against the
/// committed artifact `tests/fixtures/a11y/corpus.json`. Each entry's
/// `event` field (core's Debug identity, via `a11yEventIdentity`) is
/// asserted too, so the mirror must construct the SAME semantic event —
/// not merely one that happens to render identical text. The Windows
/// census (`A11yCorpusCensus`, #1114) consumes the same file, which is
/// what makes the corpus the cross-platform anchor: if this test and its
/// Windows twin are green, both hosts speak identical announcements for
/// identical events. The two mirrors are maintained in lockstep.
///
/// Corpus changes are DELIBERATE: regenerate the artifact core-side
/// (`SLATE_REGENERATE_FIXTURES=1 cargo test -p slate-core a11y` — that
/// run fails by design after rewriting; re-run clean to prove the pin),
/// update the mirrored construction below, and review the diff as a
/// §W-D delta.
final class A11yCorpusCensusTests: XCTestCase {

    private struct CorpusEntry: Decodable {
        let event: String
        let priority: String
        let text: String
    }

    /// Repo-root fixture path derived from this file's location — the first
    /// delete strips the filename, then four directory hops
    /// (SlateMacTests → Tests → slate-mac → apps) reach the repo root.
    private static var corpusURL: URL {
        URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent()  // strips the filename → SlateMacTests
            .deletingLastPathComponent()  // Tests
            .deletingLastPathComponent()  // slate-mac
            .deletingLastPathComponent()  // apps
            .deletingLastPathComponent()  // repo root
            .appendingPathComponent("tests/fixtures/a11y/corpus.json")
    }

    /// The Swift mirror of `slate_core::a11y::corpus()` — same events,
    /// same sample values, same order.
    private static var corpus: [A11yEvent] {
        [
            .filesRegionFocused,
            .leafPanelShown(title: "Outline"),
            .shellRegionFocused(region: .menuBar),
            .shellRegionFocused(region: .emptyEditor),
            .shellRegionFocused(region: .rightPaneRail),
            .shellRegionFocused(region: .statusBar(text: "Scan finished: 90 files indexed.")),
            .shellRegionFocused(region: .statusBar(text: "")),
            .shellRegionFocused(region: .statusBar(text: "Scanning 120 files…")),
            .editorPaneFocused(ordinal: 2, total: 3, title: "notes.md", prefix: ""),
            .tabFocused(prefix: "Now", filename: "notes.md", index: 1, count: 4),
            .tabFocused(prefix: "", filename: "notes.md", index: 1, count: 1),
            .tabFocused(prefix: "Tab bar. ", filename: "notes.md", index: 2, count: 3),
            .tabClosed(closedTitle: "draft.md", successor: "notes.md"),
            .tabClosed(closedTitle: "draft.md", successor: nil),
            .noSplitPanesToResize,
            .paneResized(percent: 60),
            .sidebarResized(sidebar: .files, width: 310, limit: nil),
            .sidebarResized(sidebar: .rightPane, width: 200, limit: .narrowest),
            .sidebarResized(sidebar: .files, width: 600, limit: .widest),
            .graphOpensSinglePane,
            .rightPaneShown,
            .rightPaneHidden,
            .filesSidebarShown,
            .filesSidebarHidden,
            .historyPanelShown,
            .reopenTargetMissing(filename: "gone.md"),
            .fileReopenFailed(filename: "notes.md", detail: "invalid UTF-8"),
            .reopenedFile(filename: "notes.md"),
            .reopenedNamed(name: "Open tasks"),
            .reopenedGraph,
            .vaultOpened(vaultTitle: "Garden", sidebarNotice: ""),
            .removedRecentVault(displayName: "Garden"),
            .welcomeShown(recentVaultCount: 0),
            .welcomeShown(recentVaultCount: 1),
            .welcomeShown(recentVaultCount: 2),
            .commandPaletteNeedsVault,
            .searchNeedsVault,
            .vaultScanStarted(totalFiles: 1),
            .vaultScanStarted(totalFiles: 2),
            .vaultScanProgress(indexed: 1, total: 1),
            .vaultScanProgress(indexed: 1, total: 2),
            .vaultScanFinished(filesSeen: 1, filesChanged: 1),
            .vaultScanFinished(filesSeen: 9, filesChanged: 2),
            .vaultScanFinished(filesSeen: 2, filesChanged: 0),
            .vaultRescanFinished(reason: .explicit, changed: 1, removed: 0),
            .vaultRescanFinished(reason: .explicit, changed: 0, removed: 0),
            .vaultRescanFinished(reason: .foreground, changed: 2, removed: 1),
            .vaultRescanFinished(reason: .watcher, changed: 1, removed: 0),
            .vaultRescanFinished(reason: .watcher, changed: 0, removed: 2),
            .vaultRescanFinishedUncounted(reason: .explicit, changed: 1, removed: 0),
            .vaultRescanFinishedUncounted(reason: .explicit, changed: 0, removed: 0),
            .vaultRescanFinishedUncounted(reason: .foreground, changed: 2, removed: 1),
            .vaultRescanFinishedUncounted(reason: .watcher, changed: 0, removed: 2),
            .vaultRescanIncomplete(errors: 1),
            .vaultRescanIncomplete(errors: 3),
            .searchResultsSummary(count: 0),
            .searchResultsSummary(count: 1),
            .searchResultsSummary(count: 7),
            .searchFailed(message: "the index is unavailable"),
            .searchResultOpened(filename: "notes.md", line: 12, snippet: "the quick brown fox"),
            .externalLinkUnsupported(target: "ftp://example.com"),
            .externalLinkOpened,
            .externalLinkFailed(target: "https://example.com"),
            .linkUnresolved(target: "Missing Note"),
            .helpOpened,
            .helpFailed,
            .internalNavigated(kind: "Opened", filename: "notes.md"),
            .citationNotLoaded,
            .noResolvedEmbedAtCursor,
            .noEmbedAtCursor,
            .nothingToActivateAtCursor,
            .headingNotFound,
            .headingScrollFailed(heading: "Roadmap"),
            .scrolledToHeading(heading: "Roadmap"),
            .scrolledToLine(filename: "notes.md", line: 40),
            .openedAtLine(filename: "notes.md", line: 40),
            .openedFile(filename: "notes.md"),
            .showingNote(displayName: "notes"),
            .citationPopoverShown(speech: "Citation: Mack et al. 2021, page 42"),
            .citationPopoverShown(speech: "Unresolved citation: smith2020"),
            .embedPreviewShown(target: "Whipped cream", resolved: .note(targetPath: "recipes/Whipped cream.md")),
            .embedPreviewShown(target: "recipes#Glaze", resolved: .section(targetPath: "recipes.md", heading: "Glaze")),
            .embedPreviewShown(target: "recipes", resolved: .block(targetPath: "recipes.md")),
            .embedPreviewShown(target: "pie.png", resolved: .image(targetPath: "images/pie.png", alt: "  A slice of pie  ")),
            .embedPreviewShown(target: "pie.png", resolved: .image(targetPath: "images/pie.png", alt: "   ")),
            .embedPreviewShown(target: "Reading list.base", resolved: .base(targetPath: "lists/Reading list.base")),
            .embedPreviewUnavailable(target: "Target", reason: .targetNotFound(target: "Target")),
            .embedPreviewUnavailable(target: "recipes#Glaze", reason: .headingNotFound(targetPath: "recipes.md", heading: "Glaze")),
            .embedPreviewUnavailable(target: "recipes^step-3", reason: .blockNotFound(targetPath: "recipes.md", blockId: "step-3")),
            .embedPreviewUnavailable(target: "Deep", reason: .depthLimitReached),
            .embedPreviewUnavailable(target: "Locked", reason: .readError(message: "Access is denied. (os error 5)")),
            .embedPreviewUnavailable(target: "Target", reason: .readError(message: "sqlite error: database disk image is malformed")),
            .citationSummaryShown(citations: 0, sources: 0),
            .citationSummaryShown(citations: 1, sources: 2),
            .citationSummaryShown(citations: 2, sources: 1),
            .citationDetailsShown(title: "VizWiz: Nearly Real-Time Answers to Visual Questions"),
            .citationDetailsShown(title: ""),
            .citationDetailsUnresolved(key: "smith2020"),
            .taskToggleUnsaved(filename: "notes.md"),
            .taskToggleConflict(filename: "notes.md"),
            .taskToggled(completed: true),
            .taskToggled(completed: false),
            .taskToggleFailed(detail: "The disk is full"),
            .taskToggleFailed(detail: ""),
            .taskToggledUnindexed(completed: true, detail: "database error: sqlite error: database is locked"),
            .taskToggledUnindexed(completed: false, detail: "database is locked"),
            .taskToggledUnindexed(completed: true, detail: "the index is locked."),
            .taskToggledUnindexed(completed: true, detail: ""),
            .tasksReviewShown(filterName: "Open tasks"),
            .tasksFilterSet(filterName: "All tasks"),
            .noteSaved(filename: "notes.md"),
            .saveConflict(filename: "notes.md"),
            .noteSaveBlocked(filename: "notes.md", detail: "modified externally"),
            .noteSaveBlocked(filename: "notes.md", detail: "Something named notes.md already exists there."),
            .noteSaveConflict(filename: "notes.md"),
            .createPublishedUnindexed(name: "notes.md", reason: "the index is locked."),
            .createPublishedUnindexed(name: "notes.md", reason: "database error: disk I/O error"),
            .restoredVersionFrom(formattedDate: "July 19, 2026 at 9:41 AM"),
            .restoredFile(filename: "notes.md"),
            .restoredFileAs(sourceName: "notes.md", filename: "notes-restored.md"),
            .printNeedsNote,
            .printDialogOpened(name: "notes.md"),
            .batchCheckStarted(formattedCount: "1,024", actionName: "Move"),
            .selectionCopied,
            .sidebarSettingsStillDefaults(detail: "the file is malformed."),
            .sidebarSettingsReloadedStaleRefs,
            .sidebarSettingsReloaded,
            .importFinished(copiedFiles: 2, copiedFolders: 0, movedItems: 0, reconciledItems: 0, destination: "", cancelled: false, notImported: 0, warnings: 0, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 3, copiedFolders: 1, movedItems: 0, reconciledItems: 0, destination: "Inbox", cancelled: true, notImported: 0, warnings: 0, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 0, copiedFolders: 0, movedItems: 0, reconciledItems: 0, destination: "", cancelled: true, notImported: 0, warnings: 0, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 4, copiedFolders: 0, movedItems: 0, reconciledItems: 0, destination: "Projects/Notes", cancelled: false, notImported: 2, warnings: 0, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 120, copiedFolders: 3, movedItems: 0, reconciledItems: 0, destination: "Inbox", cancelled: false, notImported: 0, warnings: 0, stoppedAtEntryLimit: 10000),
            .importFinished(copiedFiles: 0, copiedFolders: 0, movedItems: 2, reconciledItems: 0, destination: "Notes", cancelled: false, notImported: 0, warnings: 0, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 0, copiedFolders: 0, movedItems: 0, reconciledItems: 1, destination: "Notes", cancelled: false, notImported: 0, warnings: 0, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 1, copiedFolders: 0, movedItems: 2, reconciledItems: 0, destination: "Notes", cancelled: false, notImported: 0, warnings: 1, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 2, copiedFolders: 1, movedItems: 3, reconciledItems: 2, destination: "Projects/Notes", cancelled: false, notImported: 0, warnings: 2, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 1032, copiedFolders: 1000, movedItems: 0, reconciledItems: 0, destination: "Archive", cancelled: false, notImported: 1500, warnings: 0, stoppedAtEntryLimit: 10000),
            .importFinished(copiedFiles: 1032, copiedFolders: 0, movedItems: 1200, reconciledItems: 1001, destination: "Notes", cancelled: false, notImported: 0, warnings: 2000, stoppedAtEntryLimit: nil),
            .importFinished(copiedFiles: 1, copiedFolders: 1, movedItems: 1, reconciledItems: 0, destination: "Notes", cancelled: false, notImported: 1, warnings: 1, stoppedAtEntryLimit: nil),
            .importCancelling,
            .vaultClosed,
            .vaultClosedAllSaved,
            .vaultClosedChangesDiscarded,
            .propertiesUpdated,
            .propertyChanged(key: "tags", deleted: false),
            .propertyChanged(key: "tags", deleted: true),
            .propertyEditConflict(filename: "notes.md"),
            .propertiesSourceRejected(reason: "the YAML does not parse"),
            .propertyEditFailed(detail: "io error"),
            .propertiesReloaded,
            .propertiesReloadedBodyChanged,
            .noteChangedAgain(detail: nil),
            .noteChangedAgain(detail: "The note changed while saving."),
            .propertiesReloadFailed(reason: "io error"),
            .propertyRetainedCopied,
            .propertyRecoveryUnverified(displayName: "notes"),
            .propertyRetainedDiscarded,
            .propertyRetainedReapplyFailed(detail: nil),
            .propertyReloadStillFailed(reason: "io error"),
            .propertyLoadCurrentFailed(reason: "io error"),
            .addPropertySheetShown,
            .sourceChangesDiscarded,
            .bulkRenameSheetShown,
            .renameReloadFailed(detail: nil),
            .renameFailed(detail: "io error"),
            .renameSummary(applied: true, renamed: 3, skipped: 1, failed: 0),
            .renameSummary(applied: false, renamed: 1, skipped: 0, failed: 0),
            .renameSummary(applied: false, renamed: 3, skipped: 2, failed: 0),
            .duplicateFilesOnly,
            .mathSpeechStyle(name: "ClearSpeak"),
            .mathVerbosity(name: "Verbose"),
            .mathBrailleCode(name: "Nemeth"),
            .codePreambleVerbosity(name: "Concise"),
            .editorTextSize(percent: 110),
            .spellCheckToggled(enabled: true),
            .spellCheckToggled(enabled: false),
            .citationStyleChanged(title: "APA"),
            .citationsCount(count: 1),
            .citationsCount(count: 3),
            .outlineCount(count: 1),
            .outlineCount(count: 5),
            .fileListCount(count: 1, scopeTag: nil),
            .fileListCount(count: 12, scopeTag: nil),
            .fileListCount(count: 1, scopeTag: "two words"),
            .fileListCount(count: 0, scopeTag: "project alpha"),
            .sidebarFilterCleared,
            .itemsSelected(count: 4),
            .itemsSelected(count: 1),
            .noItemsSelected,
            .treeFolderSelected(name: "Archive"),
            .rowSelected(name: "notes"),
            .switcherRecentCount(count: 2),
            .switcherRecentCount(count: 1),
            .switcherRecentCount(count: 0),
            .switcherNoMatches(query: "zzz"),
            .switcherMatchCount(count: 2, query: "foo"),
            .switcherMatchCount(count: 1, query: "foo"),
            .paletteCommandSelected(label: "Save", disabledReason: nil),
            .paletteCommandSelected(
                label: "Save",
                disabledReason: "A structural operation is in progress."
            ),
            .paletteFilterCount(count: 0, query: "zzz"),
            .paletteFilterCount(count: 1, query: "save"),
            .paletteFilterCount(count: 4, query: "e"),
            .paletteCommandFailed(label: "Save", detail: "disk full"),
            .paletteCommandFailed(label: "Save", detail: nil),
            .paletteCommandNotFound(id: "slate.nope"),
            .paletteCommandUnavailable(reason: "A structural operation is in progress."),
            .workStillRunning(work: .bulkRenamePreview),
            .workStillRunning(work: .bulkRenameApply),
            .workStillRunning(work: .expandLoadedFolders),
            .paletteChoicesOpened(prompt: "Select a theme", current: "Dark"),
            .paletteChoiceSelected(label: "Dark", isCurrent: true),
            .paletteChoiceSelected(label: "Light", isCurrent: false),
            .paletteChoiceFilterCount(count: 0, query: "zzz"),
            .paletteChoiceFilterCount(count: 1, query: "li"),
            .paletteChoiceFilterCount(count: 2, query: "t"),
            .themeChosen(label: "Light"),
            .accentChosen(label: "Slate gold"),
            .settingsSheetShown,
            .recentSearchFocused(query: "fox"),
            .quickSwitcherCount(count: 2, query: nil),
            .quickSwitcherCount(count: 1, query: nil),
            .quickSwitcherCount(count: 2, query: "foo"),
            .quickSwitcherCount(count: 1, query: "foo"),
            .quickSwitcherCount(count: 0, query: "zzz"),
            .baseViewMode(mode: "cards"),
            .baseViewSwitcher(viewCount: 1),
            .baseViewSwitcher(viewCount: 2),
            .basesNewQueryBuilder,
            .basesEditingFilters(viewName: "Table"),
            .basesFiltersOpenFailed(detail: "io error"),
            .basesPreviewFailed(detail: "bad expression"),
            .basesBuilderSaved,
            .basesViewSaveFailed(detail: "io error"),
            .basesSavedQueryNameNeeded,
            .basesSavedQueryCreated(name: "Open tasks"),
            .basesSavedQueryCreateFailed(detail: "io error"),
            .basesSavedQueryUpdated(name: "Open tasks"),
            .basesSavedQueryUpdateFailed(detail: "io error"),
            .basesViewSelected(name: "Cards"),
            .basesSortSaveFailed(detail: "io error"),
            .baseRefreshed,
            .baseWhereAmI(base: "Reading", view: nil, quickFilter: nil),
            .baseWhereAmI(base: "Reading", view: "Table", quickFilter: nil),
            .baseWhereAmI(base: "Reading", view: "Table", quickFilter: "CAFE"),
            .baseResultsPopover(audioSummary: "12 results.", whereAmI: nil),
            .baseResultsPopover(
                audioSummary: "12 results.",
                whereAmI: "Base: Reading, quick filter: CAFE"),
            .baseQuickFilterResult(shown: 0, total: 0),
            .baseQuickFilterResult(shown: 1, total: 1),
            .baseQuickFilterResult(shown: 1, total: 2),
            .baseRowReorderRefused(label: "Sort 1"),
            .baseRowReorderAtBoundary(label: "Sort 1", atFirst: true),
            .baseRowReorderAtBoundary(label: "Sort 2", atFirst: false),
            .baseRowReorderMoved(label: "Sort 1", movedUp: false, position: 2, count: 3),
            .baseRowReorderMoved(label: "Status column", movedUp: true, position: 1, count: 3),
            .baseQueryPreviewIdle,
            .baseQueryPreviewLoading,
            .baseQueryPreviewReady(audioSummary: "12 results.", firstResult: nil),
            .baseQueryPreviewReady(audioSummary: "12 results", firstResult: "Alpha"),
            .baseQueryPreviewReady(audioSummary: "12 results.", firstResult: "Alpha"),
            .baseQueryPreviewFailed(detail: "invalid expression"),
            .baseSortedByColumn(column: "Status", ascending: true),
            .baseSortedByColumn(column: "Status", ascending: false),
            .baseSortSavedToView(column: "Status", ascending: true),
            .baseSortSavedToView(column: "Status", ascending: false),
            .basesSavedQueryReferenceMissing(reference: "Open tasks"),
            .basesSavedQueryMissing,
            .basesQueriesRefreshFailed(detail: "io error"),
            .basesSavedQueryEditing(name: "Open tasks"),
            .basesSavedQueryEditFailed(detail: "io error"),
            .basesSavedQueryRenameNameNeeded,
            .basesSavedQueryRenamed(name: "Open tasks"),
            .basesSavedQueryRenameFailed(detail: "io error"),
            .basesSavedQueryDeleted,
            .basesSavedQueryDeleteFailed(detail: "io error"),
            .basesSavedQueryExportPathNeeded,
            .basesSavedQueryExported(name: "Open tasks.base"),
            .basesSavedQueryExportFailed(detail: "io error"),
            .basesPathOutsideVault,
            .basesDashboardNameNeeded,
            .basesDashboardSaved(name: "Reading"),
            .basesDashboardSaveFailed(detail: "io error"),
            .basesDashboardUpdated(name: "Reading"),
            .basesDashboardUpdateFailed(detail: "io error"),
            .basesDashboardSectionStale,
            .basesDashboardSectionRemoveFailed(detail: "io error"),
            .basesDashboardSectionReplaceFailed(detail: "io error"),
            .basesDashboardDeleted,
            .basesDashboardDeleteFailed(detail: "io error"),
            .basesDashboardEditFailed(detail: "io error"),
            .basesDashboardMissing,
            .basesDashboardLoadFailed(name: "Reading", detail: "unknown dashboard"),
            .basesDockUpdatedForNote,
            .basesLinkCopied(name: "Reading"),
            .basesBacklinksFor(name: "Reading"),
            .basesViewCopyNoActiveBase,
            .basesViewCopiedAsMarkdown,
            .basesViewCopyFailed(detail: "io error"),
            .basesRowSelectionNeeded,
            .basesNoEditableProperty,
            .basesCellReadOnly(fileMetadata: true),
            .basesCellReadOnly(fileMetadata: false),
            .basesCellSaved(column: "Status", value: "Done"),
            .basesCellCleared(column: "Status"),
            .basesCellRowNoLongerMatches,
            .basesCellEditFailed(detail: "io error"),
            .basesCellEditCanceled,
            .basesViewExported,
            .basesViewExportFailed(detail: "io error"),
            .basesDataviewConverted,
            .basesDataviewConversionSaveFailed(detail: "io error"),
            .basesQuickFilterChoiceCanceled(verb: "Export"),
            .basesCellMustBeFiniteNumber,
            .basesCellMustBeWholeNumber,
            .basesCellMustBeFiniteDecimal,
            .basesCellMustBeBoolean,
            .basesCellMustBeDate,
            .basesRefreshUpdated(audioSummary: "1 note."),
            .dataviewConversionFailed(detail: "unsupported query"),
            .citationInsertUnavailable,
            .citationWalkThrough,
            .codeCopied,
            .readingNavNoTarget(target: .heading, forward: true),
            .readingNavNoTarget(target: .headingLevel(level: 2), forward: false),
            .readingNavNoTarget(target: .link, forward: true),
            .readingNavNoTarget(target: .list, forward: false),
            .readingNavNoTarget(target: .table, forward: true),
            .readingNavNoTarget(target: .embed, forward: false),
            .readingNavNoTarget(target: .codeBlock, forward: true),
            .readingNavLanded(target: .headingLevel(level: 2), text: "Lists and tasks"),
            .readingNavLanded(target: .link, text: "Target Note"),
            .readingNavLanded(target: .list, text: "first bullet"),
            .readingNavLanded(target: .table, text: "column a"),
            .readingNavLanded(target: .embed, text: "Embedded note Target Note"),
            .readingNavLanded(target: .codeBlock, text: "fn spoken_interior() -> usize { 42 }"),
            .readingNavNoTarget(target: .math, forward: true),
            .readingNavLanded(
                target: .math,
                text: "x equals negative b plus or minus the square root of b squared minus 4 a c, over 2 a"),
            .readingNavNoTarget(target: .diagram, forward: true),
            .readingNavLanded(target: .diagram, text: "Flowchart with 3 steps"),
            .readingNavLanded(target: .embed, text: ""),
            .mathSourceSpoken(source: "\\nabla^2 f"),
            .mathSourceSpoken(source: nil),
            .diagramSourceSpoken(source: "  flowchart LR\nA --> B\nB --> C\n"),
            .diagramSourceSpoken(source: "  "),
            .diagramSourceSpoken(source: nil),
            .readingNavNoTarget(target: .callout, forward: true),
            .readingNavNoTarget(target: .callout, forward: false),
            .readingNavLanded(target: .callout, text: "Careful, warning callout, collapsed"),
            .readingCalloutToggled(collapsed: true),
            .readingCalloutToggled(collapsed: false),
            .gridSorted(column: "Status", ascending: true),
            .gridSorted(column: "Due", ascending: false),
            .gridRowMoved(
                description: "Ship the plan. Status: Open. Due: Friday",
                focusedCell: "Status: Open"),
            .gridRowMoved(description: "Ship the plan", focusedCell: "Status: Open"),
            .gridRowMoved(description: "Done reviewing.", focusedCell: "Status: Open"),
            .gridRowMoved(description: "Substatus: Opening", focusedCell: "Status: Open"),
            .gridRowMoved(
                description: "Status: Open Questions remain",
                focusedCell: "Status: Open"),
            .gridCellMoved(column: "Status", value: "Open"),
            .gridGroup(label: "Open", rowCount: 1, summary: nil),
            .gridGroup(label: "Done", rowCount: 12, summary: "Count: 12"),
            .templatePickerOpened(count: 0),
            .templatePickerOpened(count: 1),
            .templatePickerOpened(count: 7),
            .templateNoteCreated(name: "Meeting 2026-08-20.md", template: "Meeting"),
            .hostComposed(text: "Composed by a host engine.", priority: .high),
            .unsavedNotesRestored(count: 1),
            .unsavedNotesRestored(count: 3),
            .restoredNoteChangedOnDisk(name: "Ideas.md"),
            .restoredNoteMissingOnDisk(name: "Ideas.md"),
            .restoredNoteExistsOnDisk(name: "Ideas.md"),
            .restoredNoteRecovered(name: "Recovered note.md"),
            .unsavedNotesNotKept(
                reason: "this folder's file system cannot keep a lasting identity for the vault"),
            .unsavedNotesNotDiscarded,
            // --- Canvas (W6-1 0a, #745) ---
            .canvas(event: .canvasMovedTo(verbosity: .terse, kindLabel: "text", title: "Research", ordinalN: 2, totalM: 5, container: "Q3", connectionCount: 3, colorName: "red", marked: true)),
            .canvas(event: .canvasMovedTo(verbosity: .standard, kindLabel: "text", title: "Research", ordinalN: 2, totalM: 5, container: "Q3", connectionCount: 3, colorName: "red", marked: true)),
            .canvas(event: .canvasMovedTo(verbosity: .verbose, kindLabel: "text", title: "Research", ordinalN: 2, totalM: 5, container: "Q3", connectionCount: 3, colorName: "red", marked: true)),
            .canvas(event: .canvasMovedTo(verbosity: .standard, kindLabel: "group", title: "Q3", ordinalN: 1, totalM: 3, container: nil, connectionCount: 0, colorName: nil, marked: false)),
            .canvas(event: .canvasMovedTo(verbosity: .verbose, kindLabel: "file", title: "Notes.md", ordinalN: 1, totalM: 1, container: nil, connectionCount: 1, colorName: nil, marked: false)),
            .canvas(event: .canvasGroupEntered(label: "Q3", count: 4)),
            .canvas(event: .canvasGroupEntered(label: "Solo", count: 1)),
            .canvas(event: .canvasGroupLeft(label: "Q3")),
            .canvas(event: .canvasViewportNoPane),
            .canvas(event: .canvasConnectionTraversed(direction: .outgoing, kindLabel: "text", title: "Ideas", label: "supports")),
            .canvas(event: .canvasConnectionTraversed(direction: .incoming, kindLabel: "text", title: "Research", label: nil)),
            .canvas(event: .canvasConnectionTraversed(direction: .undirected, kindLabel: "group", title: "Q3", label: nil)),
            .canvas(event: .canvasConnectionTraversed(direction: .bidirectional, kindLabel: "link", title: "example.com", label: nil)),
            .canvas(event: .canvasTracePathEnd(titles: ["Research", "Ideas", "Draft"])),
            .canvas(event: .canvasMoveRelative(descs: [], overlap: nil)),
            .canvas(event: .canvasMoveRelative(descs: [.below(anchorTitle: "Research")], overlap: nil)),
            .canvas(event: .canvasMoveRelative(descs: [.below(anchorTitle: "Research"), .rightOf(anchorTitle: "Ideas")], overlap: .onset)),
            .canvas(event: .canvasMoveRelative(descs: [.above(anchorTitle: "Ideas")], overlap: .cleared)),
            .canvas(event: .canvasResizeGeometry(preset: nil, width: 320, height: 200, overlap: nil)),
            .canvas(event: .canvasResizeGeometry(preset: .defaultSize, width: 260, height: 140, overlap: nil)),
            .canvas(event: .canvasResizeGeometry(preset: .fitToContent, width: 260, height: 88, overlap: .onset)),
            .canvas(event: .canvasResizeClamped),
            .canvas(event: .canvasModeEntered(mode: .move, object: .card(title: "Research"))),
            .canvas(event: .canvasModeEntered(mode: .move, object: .cards(count: 3))),
            .canvas(event: .canvasModeEntered(mode: .resize, object: .card(title: "Research"))),
            .canvas(event: .canvasModeEntered(mode: .connect, object: .card(title: "Research"))),
            .canvas(event: .canvasModeRejected(activeMode: .move)),
            .canvas(event: .canvasModeCommitted(verb: .move, object: .card(title: "Research"))),
            .canvas(event: .canvasModeCommitted(verb: .move, object: .cards(count: 3))),
            .canvas(event: .canvasModeCommitted(verb: .resize, object: .card(title: "Research"))),
            .canvas(event: .canvasModeEndedWithoutEffect(mode: .move)),
            .canvas(event: .canvasModeEndedWithoutEffect(mode: .resize)),
            .canvas(event: .canvasModeEndedWithoutEffect(mode: .connect)),
            .canvas(event: .canvasModeCancelled(mode: .move, restoration: .unstated)),
            .canvas(event: .canvasModeCancelled(mode: .move, restoration: .cardsReturned(count: 1))),
            .canvas(event: .canvasModeCancelled(mode: .move, restoration: .cardsReturned(count: 3))),
            .canvas(event: .canvasModeCancelled(mode: .resize, restoration: .unstated)),
            .canvas(event: .canvasModeCancelled(mode: .resize, restoration: .sizeRestored)),
            .canvas(event: .canvasModeCancelled(mode: .connect, restoration: .unstated)),
            .canvas(event: .canvasModeCancelled(mode: .connect, restoration: .backAt(title: "Research"))),
            .canvas(event: .canvasCreated(kindLabel: "text", title: "New idea", relative: .below(anchorTitle: "Research"))),
            .canvas(event: .canvasCreated(kindLabel: "group", title: "Q3", relative: .rightOf(anchorTitle: "Research"))),
            .canvas(event: .canvasCreated(kindLabel: "file", title: "Notes.md", relative: .above(anchorTitle: "Research"))),
            .canvas(event: .canvasCreated(kindLabel: "link", title: "example.com", relative: .leftOf(anchorTitle: "Research"))),
            .canvas(event: .canvasCreated(kindLabel: "text", title: "Untitled", relative: .atOrigin)),
            .canvas(event: .canvasFileCreated(name: "Roadmap")),
            .canvas(event: .canvasConnectedCardCreated(relative: .below(anchorTitle: "Research"), originTitle: "Research")),
            .canvas(event: .canvasConnected(fromTitle: "Research", toTitle: "Ideas", label: "supports")),
            .canvas(event: .canvasConnected(fromTitle: "Research", toTitle: "Ideas", label: nil)),
            .canvas(event: .canvasConnectionUpdated(label: "supports")),
            .canvas(event: .canvasConnectionUpdated(label: nil)),
            .canvas(event: .canvasMovedIntoGroup(label: "Q3")),
            .canvas(event: .canvasRemovedFromGroup(label: "Q3")),
            .canvas(event: .canvasColorSet(title: "Research", color: .preset(preset: 1))),
            .canvas(event: .canvasColorSet(title: "Research", color: nil)),
            .canvas(event: .canvasRenamedGroup(label: "Q3")),
            .canvas(event: .canvasCardUpdated(title: "Research")),
            .canvas(event: .canvasCardRetargeted(title: "Research", path: "notes/research.md")),
            .canvas(event: .canvasCardPlaced(verb: .moved, title: "Research", relative: .below(anchorTitle: "Ideas"))),
            .canvas(event: .canvasCardPlaced(verb: .duplicated, title: "Research", relative: .rightOf(anchorTitle: "Research"))),
            .canvas(event: .canvasCardAligned(title: "Research", targetTitle: "Ideas")),
            .canvas(event: .canvasConvertedToNote(path: "notes/research.md")),
            .canvas(event: .canvasDeleted(target: .card(kindLabel: "text", title: "Research"), verbosity: .standard, undoChord: "⌘Z")),
            .canvas(event: .canvasDeleted(target: .card(kindLabel: "text", title: "Research"), verbosity: .terse, undoChord: "⌘Z")),
            .canvas(event: .canvasDeleted(target: .group(label: "Q3"), verbosity: .standard, undoChord: "⌘Z")),
            .canvas(event: .canvasDeleted(target: .cards(count: 3), verbosity: .standard, undoChord: "Ctrl+Z")),
            .canvas(event: .canvasDeleted(target: .cards(count: 1), verbosity: .verbose, undoChord: "⌘Z")),
            .canvas(event: .canvasDeleted(target: .connection(direction: .outgoing, otherTitle: "Ideas", label: "supports"), verbosity: .standard, undoChord: "⌘Z")),
            .canvas(event: .canvasDeleted(target: .connection(direction: .incoming, otherTitle: "Research", label: nil), verbosity: .terse, undoChord: "⌘Z")),
            .canvas(event: .canvasDeleted(target: .connection(direction: .undirected, otherTitle: "Q3", label: nil), verbosity: .standard, undoChord: "⌘Z")),
            .canvas(event: .canvasBulkMoved(count: 3, relative: .below(anchorTitle: "Research"))),
            .canvas(event: .canvasBulkColorSet(count: 3, color: .preset(preset: 5))),
            .canvas(event: .canvasBulkColorSet(count: 1, color: nil)),
            .canvas(event: .canvasGrouped(count: 3, label: "Q3")),
            .canvas(event: .canvasBulkDuplicated(count: 2)),
            .canvas(event: .canvasMarkToggled(marked: true, title: "Research", count: 2)),
            .canvas(event: .canvasMarkToggled(marked: false, title: "Research", count: 1)),
            .canvas(event: .canvasMarksCleared(count: 0)),
            .canvas(event: .canvasMarksCleared(count: 3)),
            .canvas(event: .canvasFilterCount(matched: 3)),
            .canvas(event: .canvasFilterCount(matched: 1)),
            .canvas(event: .canvasFilterCleared(total: 40)),
            .canvas(event: .canvasFilterCleared(total: 1)),
            .canvas(event: .canvasZoom(context: nil, percent: 100)),
            .canvas(event: .canvasZoom(context: .fitCanvas, percent: 80)),
            .canvas(event: .canvasZoom(context: .zoomedToSelection, percent: 150)),
            .canvas(event: .canvasFollowSelectionToggled(following: true)),
            .canvas(event: .canvasFollowSelectionToggled(following: false)),
            .canvas(event: .canvasSurfaceShown(surface: .outline)),
            .canvas(event: .canvasSurfaceShown(surface: .table)),
            .canvas(event: .canvasSurfaceShown(surface: .visual)),
            .canvas(event: .canvasHistoryApplied(verb: .undo, name: "move \"Research\"")),
            .canvas(event: .canvasHistoryApplied(verb: .redo, name: "move \"Research\"")),
            .canvas(event: .canvasUndoMenuTitle(verb: .undo, name: "delete \"My Card\"")),
            .canvas(event: .canvasUndoMenuTitle(verb: .redo, name: "")),
            .canvas(event: .canvasStatus(note: .nothingSelected)),
            .canvas(event: .canvasStatus(note: .noMarks)),
            .canvas(event: .canvasStatus(note: .notAGroup)),
            .canvas(event: .canvasStatus(note: .notATextCard)),
            .canvas(event: .canvasStatus(note: .notAFileCard)),
            .canvas(event: .canvasStatus(note: .noGroups)),
            .canvas(event: .canvasStatus(note: .noNotesInVault)),
            .canvas(event: .canvasStatus(note: .noMediaInVault)),
            .canvas(event: .canvasStatus(note: .noFilesToPointAt)),
            .canvas(event: .canvasStatus(note: .onlyTextCardsConvert)),
            .canvas(event: .canvasStatus(note: .noConnections)),
            .canvas(event: .canvasStatus(note: .pickOutsideMovingSet)),
            .canvas(event: .canvasStatus(note: .pickDifferentTarget)),
            .canvas(event: .canvasStatus(note: .noChanges)),
            .canvas(event: .canvasStatus(note: .notReadable)),
            .canvas(event: .canvasStatus(note: .empty)),
            .canvas(event: .canvasStatus(note: .endOfCanvas)),
            .canvas(event: .canvasStatus(note: .startOfCanvas)),
            .canvas(event: .canvasStatus(note: .atCanvasLevel)),
            .canvas(event: .canvasStatus(note: .noCardsMatchFilter)),
            .canvas(event: .canvasStatus(note: .nothingToUndo)),
            .canvas(event: .canvasStatus(note: .nothingToRedo)),
            .canvas(event: .canvasStatus(note: .groupIsEmpty(label: "Q3"))),
            .canvas(event: .canvasStatus(note: .noOutgoingPath(title: "Research"))),
            .canvas(event: .canvasStatus(note: .notInAGroup(title: "Research"))),
            .canvas(event: .canvasStatus(note: .noConnection(forward: true, ordinal: nil))),
            .canvas(event: .canvasStatus(note: .noConnection(forward: true, ordinal: 2))),
            .canvas(event: .canvasStatus(note: .noConnection(forward: false, ordinal: nil))),
            .canvas(event: .canvasBlocked(reason: .modeBusy)),
            .canvas(event: .canvasBlocked(reason: .undoBlocked)),
            .canvas(event: .canvasBlocked(reason: .redoBlocked)),
            .canvas(event: .canvasBlocked(reason: .undoQuarantined)),
            .canvas(event: .canvasBlocked(reason: .redoQuarantined)),
            .canvas(event: .canvasHistoryQuarantinedTitle(verb: .undo)),
            .canvas(event: .canvasHistoryQuarantinedTitle(verb: .redo)),
            .canvas(event: .canvasBlocked(reason: .linkOpenFailed)),
            .canvas(event: .canvasBlocked(reason: .alignWouldOverlap)),
            .canvas(event: .canvasBlocked(reason: .notAUrl)),
            .canvas(event: .canvasBlocked(reason: .cardTextUnreadable)),
            .canvas(event: .canvasBlocked(reason: .notePathMustEndInMd)),
            .canvas(event: .canvasBlocked(reason: .noFreeSpaceInGroup(label: "Q3"))),
            .canvas(event: .canvasBlocked(reason: .notePathExists(path: "notes/research.md", onDisk: false))),
            .canvas(event: .canvasBlocked(reason: .notePathExists(path: "notes/research.md", onDisk: true))),
            .canvas(event: .canvasBlocked(reason: .noteReadFailed(message: "The card text is unavailable."))),
            .canvas(event: .canvasBlocked(reason: .noteCreateFailed(path: "notes/research.md", message: "io error"))),
            .canvas(event: .canvasBlocked(reason: .noteRetargetFailed(path: "notes/research.md", message: "io error"))),
            .canvas(event: .canvasBlocked(reason: .headingNotFound(heading: "Roadmap", filename: "notes.md"))),
            .canvas(event: .canvasBlocked(reason: .reopenFailed(message: "The file moved."))),
            // Consumed on mac since #1169: the canvas file-card gate's refusal
            // (`testTheFileTypeNotOpenableRowsAreConsumedByAMacSite`).
            .canvas(event: .canvasBlocked(reason: .fileTypeNotOpenable(target: "setup.exe"))),
            .canvas(event: .canvasBlocked(reason: .fileTypeNotOpenable(target: "tools/setup.exe"))),
            .canvas(event: .canvasActionFailed(action: .newCard, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .newGroup, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .newCanvas, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .moveIntoGroup, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .placement, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .align, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .create, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .removeFromGroup, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .duplicate, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .createConnectedCard, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .canvasAction, detail: "the file is read-only")),
            .canvas(event: .canvasActionFailed(action: .whereAmI, detail: "the file is read-only")),
            .canvas(event: .canvasSaveConflict),
            .canvas(event: .canvasFileNotFound(target: "media/diagram.png")),
            .canvas(event: .canvasOpened(title: "Notes.md", target: .defaultApp)),
            .canvas(event: .canvasOpened(title: "example.com", target: .browser)),
            .canvas(event: .canvasMutationRefused(reason: .opening)),
            .canvas(event: .canvasMutationRefused(reason: .reopening)),
            .canvas(event: .canvasMutationRefused(reason: .retargetFailed)),
            .canvas(event: .canvasMutationRefused(reason: .unavailable)),
            .canvas(event: .canvasMutationRefused(reason: .readOnly)),
            .canvas(event: .canvasMutationRefused(reason: .cardEditorUnavailable)),
            .canvas(event: .canvasMutationRefused(reason: .refreshPending)),
            .canvas(event: .canvasLoadedDegraded(skipped: 3)),
            .canvas(event: .canvasLoadedDegraded(skipped: 1)),
            .canvas(event: .canvasEmptyOnboarding(newCardChord: "Option Command N", paletteChord: "Command Shift P")),
            .canvas(event: .canvasWhereAmI(kindLabel: "text", title: "Research", groupPath: ["Quarter", "Q3"], ordinalN: 2, totalM: 5, connectionCount: 3, inCount: 1, outCount: 2, colorName: "red", marked: true, mode: .move, filter: .active(matched: 3, total: 40))),
            .canvas(event: .canvasWhereAmI(kindLabel: "text", title: "Loose", groupPath: [], ordinalN: 1, totalM: 1, connectionCount: 1, inCount: 1, outCount: 0, colorName: nil, marked: false, mode: nil, filter: .inactive)),
            // Cardinality boundary witnesses (contract 0a-14).
            .canvas(event: .canvasTracePathEnd(titles: ["Research"])),
            .canvas(event: .canvasTracePathEnd(titles: [])),
            .canvas(event: .canvasBulkMoved(count: 1, relative: .below(anchorTitle: "Research"))),
            .canvas(event: .canvasBulkDuplicated(count: 1)),
            .canvas(event: .canvasModeEntered(mode: .move, object: .cards(count: 1))),
            .canvas(event: .canvasModeCommitted(verb: .move, object: .cards(count: 1))),
            .canvas(event: .canvasGrouped(count: 1, label: "Q3")),
            .canvas(event: .canvasMarksCleared(count: 1)),
            .canvas(event: .canvasMovedTo(verbosity: .verbose, kindLabel: "text", title: "Loose", ordinalN: 1, totalM: 1, container: nil, connectionCount: 0, colorName: nil, marked: false)),
            .canvas(event: .canvasMarkToggled(marked: false, title: "Research", count: 0)),
            .canvas(event: .canvasBulkDuplicated(count: 0)),
            .canvas(event: .canvasFilterCount(matched: 0)),
            .canvas(event: .canvasFilterCleared(total: 0)),
            .canvas(event: .canvasWhereAmI(kindLabel: "text", title: "Loose", groupPath: [], ordinalN: 1, totalM: 1, connectionCount: 0, inCount: 0, outCount: 0, colorName: nil, marked: false, mode: nil, filter: .inactive)),
            // Read-verb refusal during the reopening window (W6-1 0b-2).
            .canvas(event: .canvasStatus(note: .reopening)),
            // …and during a first load or a prepared replacement.
            .canvas(event: .canvasStatus(note: .loading)),
            // --- The graph family (W6-2 0a, #746): contracts doc 0a-17's matrix, in order ---
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "Alpha", kind: .note, inLinks: 3, outLinks: 1, references: 3, embed: false))),
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "Missing Note", kind: .ghost, inLinks: 2, outLinks: 0, references: 2, embed: false))),
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "Pic", kind: .note, inLinks: 1, outLinks: 0, references: 1, embed: true))),
            .graph(event: .graphRow(verbosity: .terse, row: GraphRowCopy(label: "Alpha", kind: .note, inLinks: 3, outLinks: 1, references: 3, embed: false))),
            .graph(event: .graphRow(verbosity: .verbose, row: GraphRowCopy(label: "Hub", kind: .note, inLinks: 1024, outLinks: 3, references: 1024, embed: false))),
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "diagram.png", kind: .attachment, inLinks: 2, outLinks: 0, references: 2, embed: false))),
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "Draft", kind: .ghost, inLinks: 0, outLinks: 0, references: 0, embed: false))),
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "Todo", kind: .ghost, inLinks: 1, outLinks: 0, references: 1, embed: false))),
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "Alone", kind: .note, inLinks: 0, outLinks: 0, references: 0, embed: false))),
            .graph(event: .graphRow(verbosity: .standard, row: GraphRowCopy(label: "Missing", kind: .ghost, inLinks: 0, outLinks: 0, references: 1, embed: true))),
            .graph(event: .graphReRooted(label: "Alpha")),
            .graph(event: .graphSnapshotSummary(counts: GraphSnapshotCounts(notes: 247, links: 1032, orphans: 12, unresolved: 3, filtered: false))),
            .graph(event: .graphSnapshotSummary(counts: GraphSnapshotCounts(notes: 1, links: 1, orphans: 0, unresolved: 0, filtered: false))),
            .graph(event: .graphSnapshotSummary(counts: GraphSnapshotCounts(notes: 0, links: 0, orphans: 0, unresolved: 0, filtered: false))),
            .graph(event: .graphSnapshotSummary(counts: GraphSnapshotCounts(notes: 40, links: 60, orphans: 1, unresolved: 1, filtered: true))),
            .graph(event: .graphSnapshotSummary(counts: GraphSnapshotCounts(notes: 5, links: 9, orphans: 0, unresolved: 2, filtered: false))),
            .graph(event: .graphSnapshotSummary(counts: GraphSnapshotCounts(notes: 3, links: 4, orphans: 2, unresolved: 0, filtered: false))),
            .graph(event: .graphSnapshotSummary(counts: GraphSnapshotCounts(notes: 1200, links: 3400, orphans: 1000, unresolved: 1001, filtered: false))),
            .graph(event: .graphNeighborhoodSummary(counts: GraphNeighborhoodCounts(centerLabel: "Alpha", inLinks: 3, outLinks: 1, noteCount: 7, depth: 1))),
            .graph(event: .graphNeighborhoodSummary(counts: GraphNeighborhoodCounts(centerLabel: "Hub", inLinks: 1032, outLinks: 4, noteCount: 1206, depth: 3))),
            .graph(event: .graphNeighborhoodSummary(counts: GraphNeighborhoodCounts(centerLabel: "diagram.png", inLinks: 0, outLinks: 0, noteCount: 0, depth: 2))),
            .graph(event: .graphNeighborhoodSummary(counts: GraphNeighborhoodCounts(centerLabel: "Solo", inLinks: 1, outLinks: 1, noteCount: 1, depth: 1))),
            .graph(event: .graphNeighborhoodSummary(counts: GraphNeighborhoodCounts(centerLabel: "Hub2", inLinks: 4, outLinks: 1032, noteCount: 12, depth: 2))),
            .graph(event: .graphPreset(outcome: .orphans(count: 12))),
            .graph(event: .graphPreset(outcome: .orphans(count: 1))),
            .graph(event: .graphPreset(outcome: .orphans(count: 0))),
            .graph(event: .graphPreset(outcome: .unresolved(count: 1))),
            .graph(event: .graphPreset(outcome: .unresolved(count: 12))),
            .graph(event: .graphPreset(outcome: .unresolved(count: 0))),
            .graph(event: .graphPreset(outcome: .mostLinked(label: "Hub", inLinks: 1032))),
            .graph(event: .graphPreset(outcome: .mostLinked(label: "Only", inLinks: 0))),
            .graph(event: .graphPreset(outcome: .mostLinked(label: "Solo", inLinks: 1))),
            .graph(event: .graphPreset(outcome: .noNotesToRank)),
            .graph(event: .graphFilterCount(shown: 3, total: 247)),
            .graph(event: .graphFilterCount(shown: 1, total: 1)),
            .graph(event: .graphFilterCount(shown: 0, total: 0)),
            .graph(event: .graphForceValue(control: .center, percent: 50)),
            .graph(event: .graphForceValue(control: .repel, percent: 70)),
            .graph(event: .graphForceValue(control: .link, percent: 100)),
            .graph(event: .graphForceValue(control: .linkDistance, percent: 0)),
            .graph(event: .graphLayoutSettled),
            .graph(event: .graphPinned(pinned: true)),
            .graph(event: .graphPinned(pinned: false)),
            .graph(event: .graphZoom(fit: false, percent: 125)),
            .graph(event: .graphZoom(fit: true, percent: 63)),
            .graph(event: .graphMode(mode: .table)),
            .graph(event: .graphMode(mode: .diagram)),
            .graph(event: .graphWhereAmI(selection: .node(row: GraphRowCopy(label: "Alone", kind: .note, inLinks: 0, outLinks: 0, references: 0, embed: false), component: 2), zoomPercent: 100, filter: .normal(orphansOnly: true, attachmentsShown: true, ghostsShown: true), nameFilter: "alo")),
            .graph(event: .graphWhereAmI(selection: .node(row: GraphRowCopy(label: "Missing Note", kind: .ghost, inLinks: 2, outLinks: 0, references: 2, embed: false), component: 0), zoomPercent: 250, filter: .unresolvedOnly, nameFilter: nil)),
            .graph(event: .graphWhereAmI(selection: .noSelection, zoomPercent: 100, filter: .normal(orphansOnly: false, attachmentsShown: false, ghostsShown: true), nameFilter: "\u{00A0}\u{2003}")),
            .graph(event: .graphWhereAmI(selection: .node(row: GraphRowCopy(label: "diagram.png", kind: .attachment, inLinks: 1, outLinks: 0, references: 1, embed: false), component: 7), zoomPercent: 50, filter: .normal(orphansOnly: false, attachmentsShown: true, ghostsShown: false), nameFilter: nil)),
            .graph(event: .graphWhereAmI(selection: .node(row: GraphRowCopy(label: "Alpha", kind: .note, inLinks: 3, outLinks: 1, references: 3, embed: false), component: 2), zoomPercent: 100, filter: .normal(orphansOnly: false, attachmentsShown: false, ghostsShown: true), nameFilter: "\u{2003}alpha\u{00A0}")),
            .graph(event: .graphWhereAmI(selection: .node(row: GraphRowCopy(label: "Draft", kind: .ghost, inLinks: 0, outLinks: 0, references: 0, embed: false), component: 1), zoomPercent: 100, filter: .unresolvedOnly, nameFilter: nil)),
            .graph(event: .graphWhereAmI(selection: .node(row: GraphRowCopy(label: "Todo", kind: .ghost, inLinks: 1, outLinks: 0, references: 1, embed: false), component: 3), zoomPercent: 80, filter: .unresolvedOnly, nameFilter: nil)),
            .graph(event: .graphWhereAmI(selection: .node(row: GraphRowCopy(label: "Café", kind: .note, inLinks: 2, outLinks: 4, references: 2, embed: false), component: 5), zoomPercent: 200, filter: .normal(orphansOnly: false, attachmentsShown: false, ghostsShown: true), nameFilter: "cafe")),
            // The table's readback (W6-2 PR C, 0a-6 as amended — CD-24): no zoom clause.
            .graph(event: .graphWhereAmI(selection: .noSelection, zoomPercent: nil, filter: .normal(orphansOnly: false, attachmentsShown: false, ghostsShown: true), nameFilter: nil)),
            .graph(event: .graphTierEntered),
            .graph(event: .graphTierSummary(count: 2000)),
            .graph(event: .graphTierSummary(count: 1501)),
            .graph(event: .graphNeighborsContent(labels: ["N1", "N2", "N3", "N4", "N5", "N6", "N7", "N8", "N9", "N10"])),
            .graph(event: .graphNeighborsContent(labels: ["N1", "N2", "N3", "N4", "N5", "N6", "N7", "N8", "N9", "N10", "N11"])),
            .graph(event: .graphNeighborsContent(labels: ["N1", "N2", "N3", "N4", "N5", "N6", "N7", "N8", "N9", "N10", "N11", "N12", "N13", "N14", "N15", "N16", "N17", "N18", "N19", "N20", "N21", "N22", "N23", "N24", "N25", "N26", "N27", "N28", "N29", "N30", "N31", "N32", "N33", "N34", "N35", "N36", "N37", "N38", "N39", "N40", "N41", "N42", "N43", "N44", "N45", "N46", "N47", "N48", "N49", "N50", "N51", "N52"])),
            .graph(event: .graphNeighborsContent(labels: ["Only"])),
            .graph(event: .graphNeighborsContent(labels: [])),
            .graph(event: .graphNeighborsContent(labels: ["Foo", "Foo"])),
            .graph(event: .graphStatus(note: .opened)),
            .graph(event: .graphStatus(note: .alreadyOpen)),
            .graph(event: .graphStatus(note: .connectionsPanel)),
            .graph(event: .graphStatus(note: .noteCreated(name: "Draft.md"))),
            .graph(event: .graphStatus(note: .noConnections)),
            .graph(event: .graphStatus(note: .loadingConnections)),
            .graph(event: .graphBlocked(reason: .loadFailed(message: "io error"))),
            .graph(event: .graphBlocked(reason: .connectionsLoadFailed(message: "io error"))),
            .graph(event: .graphBlocked(reason: .noteCreateFailed(message: "exists"))),
            .canvas(event: .canvasLoadedReadOnly(available: 3)),
            .canvas(event: .canvasLoadedReadOnly(available: 1)),
            .canvas(event: .canvasLoadedReadOnly(available: 0)),
        ]
    }

    func testEveryCorpusEventRendersTheCommittedTextAndPriority() throws {
        let data = try Data(contentsOf: Self.corpusURL)
        let entries = try JSONDecoder().decode([CorpusEntry].self, from: data)
        let corpus = Self.corpus

        XCTAssertEqual(
            corpus.count, entries.count,
            "Swift corpus mirror and the committed artifact must stay in lockstep"
        )

        for (index, (event, entry)) in zip(corpus, entries).enumerated() {
            XCTAssertEqual(
                a11yEventIdentity(event: event), entry.event,
                "event identity mismatch at corpus[\(index)] — the mirror "
                    + "constructed a different variant or parameters than the artifact pins"
            )
            let rendered = a11yRender(event: event)
            XCTAssertEqual(
                rendered.text, entry.text,
                "text mismatch at corpus[\(index)] (\(entry.event))"
            )
            let priority = rendered.priority == .high ? "high" : "medium"
            XCTAssertEqual(
                priority, entry.priority,
                "priority mismatch at corpus[\(index)] (\(entry.event))"
            )
        }
    }

    /// #1140 (owner decision D9): the landed-but-unindexed create caveat is
    /// a corpus row both hosts CONSUME, not one they merely mirror. The
    /// artifact carries core's row; mac's one production construction is the
    /// create helper every create funnel calls; Windows'
    /// `CreateOutcomes.PublishedUnindexedCaveat` renders the same event; and
    /// neither host spells the sentence itself any more (Windows did, as a
    /// W0.5-3 residue, until this change).
    func testTheUnindexedCreateCaveatRowIsConsumedByMacAndWindows() throws {
        let entries = try JSONDecoder().decode(
            [CorpusEntry].self, from: Data(contentsOf: Self.corpusURL))
        let event = A11yEvent.createPublishedUnindexed(
            name: "notes.md", reason: "the index is locked.")
        let row = try XCTUnwrap(
            entries.first { $0.event == a11yEventIdentity(event: event) },
            "the committed corpus has no CreatePublishedUnindexed row")
        XCTAssertEqual(row.priority, "medium", "spoken after the created sentence")
        XCTAssertEqual(a11yRender(event: event).text, row.text)

        let repoRoot = Self.corpusURL
            .deletingLastPathComponent()  // a11y
            .deletingLastPathComponent()  // fixtures
            .deletingLastPathComponent()  // tests
            .deletingLastPathComponent()  // repo root
        let sentence = "was written but not indexed"

        // Mac: the helper constructs it, nothing else does, nothing spells it.
        let mac = repoRoot.appendingPathComponent("apps/slate-mac/Sources/SlateMac")
        var constructing: [String] = []
        let macFiles = try XCTUnwrap(
            FileManager.default.enumerator(at: mac, includingPropertiesForKeys: nil))
        for case let url as URL in macFiles where url.pathExtension == "swift" {
            // The generated bindings are machinery, not consumers.
            if url.lastPathComponent == "slate_uniffi.swift" { continue }
            let source = try String(contentsOf: url, encoding: .utf8)
            XCTAssertFalse(
                source.contains(sentence), "\(url.lastPathComponent) spells core's caveat")
            if SwiftSourceStripping.strippingCommentsAndStrings(source)
                .contains(".createPublishedUnindexed(")
            {
                constructing.append(url.lastPathComponent)
            }
        }
        XCTAssertEqual(constructing, ["AppState+CreateReporting.swift"])

        // Windows: the caveat is the render of the same event, and no shell
        // source composes it.
        let windows = repoRoot.appendingPathComponent("apps/slate-windows/src/SlateWindows")
        let outcomes = try String(
            contentsOf: windows.appendingPathComponent("CreateOutcomes.cs"), encoding: .utf8)
        XCTAssertTrue(outcomes.contains("new A11yEvent.CreatePublishedUnindexed("))
        XCTAssertTrue(outcomes.contains("SlateUniffiMethods.A11yRender("))
        let windowsFiles = try XCTUnwrap(
            FileManager.default.enumerator(at: windows, includingPropertiesForKeys: nil))
        for case let url as URL in windowsFiles where url.pathExtension == "cs" {
            let source = try String(contentsOf: url, encoding: .utf8)
            XCTAssertFalse(
                source.contains(sentence), "\(url.lastPathComponent) spells core's caveat")
        }
    }

    /// Plan 43 PR 2 (#1169, CD-38): the corpus's two `FileTypeNotOpenable`
    /// rows are CONSUMED on mac. The trigger ledger (contract 34, H4) names
    /// a mac site for the key instead of the Windows-only designation it
    /// carried until mac adopted the gate (E13D-2), and that site spells
    /// the reason inside the member it names — the shape
    /// `CanvasTriggerParityCensus.EveryMacSiteSpellsItsKey` checks on the
    /// Windows lane, held here on the mac lane too.
    func testTheFileTypeNotOpenableRowsAreConsumedByAMacSite() throws {
        let repoRoot = Self.corpusURL
            .deletingLastPathComponent()  // strips corpus.json → a11y
            .deletingLastPathComponent()  // fixtures
            .deletingLastPathComponent()  // tests
            .deletingLastPathComponent()  // repo root
        let ledger = try String(
            contentsOf: repoRoot.appendingPathComponent("docs/plans/34_canvas_contracts.md"),
            encoding: .utf8)
        let row = try XCTUnwrap(
            ledger.split(separator: "\n").first {
                $0.hasPrefix("| `CanvasBlocked/FileTypeNotOpenable` |")
            },
            "the trigger ledger has no row for the key")
        let cells = row.split(separator: "|", omittingEmptySubsequences: false)
            .map { $0.trimmingCharacters(in: .whitespaces) }
        XCTAssertEqual(cells.count, 7, "a ledger row has five cells: \(row)")
        XCTAssertEqual(cells[2], "`AppState+CanvasExtras.swift#canvasActivateFileCard`")
        XCTAssertFalse(cells[5].contains("mac designated"), "the designation outlived the gate")

        let source = try String(
            contentsOf: repoRoot.appendingPathComponent(
                "apps/slate-mac/Sources/SlateMac/Canvas/AppState+CanvasExtras.swift"),
            encoding: .utf8)
        let member = try XCTUnwrap(
            Self.swiftMemberSpan(source, named: "canvasActivateFileCard"),
            "the ledger's mac site names no member")
        XCTAssertTrue(
            member.contains(".fileTypeNotOpenable(target:"),
            "the named member does not construct the refusal")
    }

    /// The census's Swift member span, mirrored: from the declaration —
    /// a type-level `func`/`var`/`let` at four spaces or fewer — to the
    /// next declaration at the same or a shallower indentation.
    private static func swiftMemberSpan(_ source: String, named member: String) -> String? {
        let declaration = try? NSRegularExpression(
            pattern: #"^ {0,4}(?:@\w+\s+)*(?:(?:private|fileprivate|internal|public|open)(?:\(set\))?\s+)?(?:static\s+|final\s+|override\s+|mutating\s+)*(?:func|var|let|init|subscript)\s+(\w+)"#)
        guard let declaration else { return nil }
        let lines = source.components(separatedBy: "\n")
        func declared(_ line: String) -> String? {
            let range = NSRange(line.startIndex..., in: line)
            guard let match = declaration.firstMatch(in: line, range: range),
                let name = Range(match.range(at: 1), in: line)
            else { return nil }
            return String(line[name])
        }
        func indent(_ line: String) -> Int { line.prefix { $0 == " " }.count }
        guard let start = lines.firstIndex(where: { declared($0) == member }) else { return nil }
        var span = [lines[start]]
        for line in lines[(start + 1)...] {
            if declared(line) != nil, indent(line) <= indent(lines[start]) { break }
            span.append(line)
        }
        return span.joined(separator: "\n")
    }

    /// The poster path itself: posting an event routes core's rendered
    /// (text, priority) into the platform primitive verbatim.
    func testEventPosterUsesTheCanonicalRendering() {
        final class RecordingPoster: AnnouncementPosting {
            var posted: [(String, AnnouncementPriority)] = []
            func post(_ message: String, priority: AnnouncementPriority) {
                posted.append((message, priority))
            }
        }
        let poster = RecordingPoster()
        poster.post(A11yEvent.noteSaved(filename: "notes.md"))
        poster.post(A11yEvent.commandPaletteNeedsVault)

        XCTAssertEqual(poster.posted.count, 2)
        XCTAssertEqual(poster.posted[0].0, "Saved notes.md.")
        XCTAssertEqual(poster.posted[0].1, .medium)
        XCTAssertEqual(poster.posted[1].0, "Open a vault to use the command palette.")
        XCTAssertEqual(poster.posted[1].1, .high)
    }
}
