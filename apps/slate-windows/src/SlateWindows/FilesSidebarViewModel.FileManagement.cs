// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.RegularExpressions;
using SlateWindows.FileManagement;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// W5-4 (#744): structural-report consumption, the hardened rename,
/// and the structural undo domain — the machinery every file verb
/// shares. Contracts: docs/plans/31_file_management_contracts.md
/// (F3, F9, F10).
/// </summary>
internal sealed partial class FilesSidebarViewModel
{
    private readonly StructuralUndoJournal _structuralUndo = new();

    // W5-4 Phase B/C verbs (assigned with the other commands in the
    // main-file constructor).
    public System.Windows.Input.ICommand DuplicateCommand { get; }

    public System.Windows.Input.ICommand CopyPathCommand { get; }

    public System.Windows.Input.ICommand RevealCommand { get; }

    public System.Windows.Input.ICommand MoveToCommand { get; }

    /// <summary>Lifecycle-supplied retarget seam (F9): the report's
    /// <c>Moved</c> pairs retarget open tabs SYNCHRONOUSLY at the
    /// mutation site; the event-stream retarget stays wired and
    /// no-ops on already-retargeted tabs (idempotent by
    /// construction — it matches on the old path).</summary>
    internal Action<string, string>? RetargetRequested { get; set; }

    /// <summary>Plan 47 CB-9b (#1889; CD5(b); F9): the lifecycle wires this
    /// to the workspace, which brings each clean open tab on a note whose
    /// links a rename or a move rewrote up to the rewritten bytes
    /// (WorkspaceViewModel.RebaselineCleanTabsAfterLinkRewrite). Raised with a
    /// report's rewrites once its moved pairs are retargeted, so a tab on a
    /// rewritten note inside a moved folder already carries its new
    /// path.</summary>
    internal Action<IReadOnlyList<RewriteOutcome>>? LinksRewritten { get; set; }

    /// <summary>The pending failure detail from the last consumed
    /// report — the caller's FINAL status composes it in (codex round
    /// 1: setting Status here and letting the success sentence
    /// overwrite it made the affected paths unreachable the moment
    /// the command finished).</summary>
    private string? _pendingRewriteFailureDetail;

    /// <summary>Consume a structural report (F9): retarget every
    /// moved pair, surface failed rewrites, and hand back the
    /// distinct rewritten count for the announcement suffix.</summary>
    private int ConsumeStructuralReport(StructuralReport report)
    {
        foreach (MovedPath moved in report.Moved)
        {
            RetargetRequested?.Invoke(moved.OldPath, moved.NewPath);
        }

        if (report.Rewritten.Length > 0)
        {
            LinksRewritten?.Invoke(report.Rewritten);
        }

        List<RewriteFailure> failed = FailuresNotLanded(report);
        if (failed.Count > 0)
        {
            // Per-file rewrite failures never abort the operation
            // (core's rule); they surface as a recorded refusal with
            // the affected paths reachable in Status (F9). Kinds, not
            // platform io-text, travel in the sentence.
            string paths = string.Join(
                ", ", failed.Select(failure => failure.Path));
            _pendingRewriteFailureDetail =
                $"Links in {failed.Count} "
                + $"{(failed.Count == 1 ? "note" : "notes")} could not "
                + $"be updated: {paths}";
            // W0.5-3 residue: structural-mutation announcement family
            // (the U2-6 wrappers are residue on mac too — F11).
            _announce(new A11yEvent.HostComposed(
                $"Links in {failed.Count} "
                + $"{(failed.Count == 1 ? "note" : "notes")} could not "
                + "be updated.",
                A11yPriority.Medium));
        }

        return report.Rewritten
            .Select(outcome => outcome.Path)
            .Distinct(StringComparer.Ordinal)
            .Count();
    }

    /// <summary>Plan 47 CB-46 (#1955 comment 6978967335 A13): the start of
    /// the detail core gives a landed rewrite's bookkeeping failure (session.rs,
    /// <c>classify_rewrite_after_save_error</c>).</summary>
    internal const string LandedRewriteBookkeepingFailure = "rewrite reached disk but bookkeeping failed";

    /// <summary>Plan 47 CB-46 (#1955 comment 6978967335 A13): the report's
    /// failures less each landed rewrite's bookkeeping failure. A rewrite that
    /// reached disk and whose bookkeeping then failed is listed twice by core:
    /// once in <c>Rewritten</c> and once in <c>Failed</c>, as an <c>other</c>
    /// failure for the same path whose detail starts with
    /// <see cref="LandedRewriteBookkeepingFailure"/>. Its links were updated,
    /// so it is counted in the suffix and not said to have failed. Each
    /// <c>Rewritten</c> entry takes away at most one failure for its path, and
    /// only one of kind <c>other</c> with core's landed words (the lead's
    /// text match). Every other failure for that path still surfaces: a landed
    /// rewrite whose op-log anchor then failed carries a second <c>other</c>
    /// failure in other words, a compound folder-note rename whose second hop
    /// genuinely failed a note its first hop rewrote carries one too, and a
    /// write conflict, malformed frontmatter or a cancel is never matched.</summary>
    private static List<RewriteFailure> FailuresNotLanded(StructuralReport report)
    {
        var failed = new List<RewriteFailure>(report.Failed);
        foreach (RewriteOutcome landed in report.Rewritten)
        {
            int index = failed.FindIndex(failure =>
                string.Equals(failure.Path, landed.Path, StringComparison.Ordinal)
                && string.Equals(failure.Kind.Kind, "other", StringComparison.Ordinal)
                && failure.Kind.Detail.StartsWith(LandedRewriteBookkeepingFailure, StringComparison.Ordinal));
            if (index >= 0)
            {
                failed.RemoveAt(index);
            }
        }

        return failed;
    }

    /// <summary>Set when TransformStoredPaths could not persist the
    /// rewritten pins/shortcuts (codex round 2) — composed into the
    /// mutation's final status like the rewrite-failure
    /// detail.</summary>
    private bool _pendingStoredPathPersistFailure;

    private void RecordStoredPathPersistFailure() =>
        _pendingStoredPathPersistFailure = true;

    /// <summary>Every structural verb begins here (codex round 3):
    /// the pending result details are PER-OPERATION — a leaked flag
    /// from an aborted op must never be misattributed to the next
    /// mutation's sentence.</summary>
    private void BeginStructuralResult()
    {
        _pendingRewriteFailureDetail = null;
        _pendingStoredPathPersistFailure = false;
    }

    /// <summary>Compose the mutation's FINAL status: the success
    /// sentence plus any consumed report's failure detail and any
    /// stored-path persistence failure, so nothing the user must act
    /// on vanishes under the success sentence (codex rounds
    /// 1-2).</summary>
    private string WithRewriteFailureDetail(string sentence)
    {
        string? detail = _pendingRewriteFailureDetail;
        _pendingRewriteFailureDetail = null;
        string composed = detail is null ? sentence : $"{sentence} {detail}";
        if (_pendingStoredPathPersistFailure)
        {
            _pendingStoredPathPersistFailure = false;
            composed += " Sidebar pins and shortcuts could not be saved.";
        }

        return composed;
    }

    /// <summary>The status to re-assert after the in-flight refresh
    /// publishes (codex round 2): ApplyTreeRefresh's own arms
    /// (root overflow, settings notice, restored-expansion overflow)
    /// write Status AFTER the mutation reported, erasing the only
    /// inspectable failure detail. The mutation result wins the turn;
    /// a persistent condition returns on the next organic
    /// refresh.</summary>
    private string? _statusToReassert;

    /// <summary>Hold the status just written for the tree publication
    /// still to come — or for none. W7-7 (codex PR 2 round 2): a
    /// reassertion belongs to a pending publication, the refresh
    /// generation that has not yet published. A status written after
    /// that publication (the refresh still finishing) has nothing to
    /// guard against, and holding it let a LATER refresh resurrect it
    /// over whatever the status said by then; an older hold is
    /// superseded by this status either way.</summary>
    private void HoldStatusForPendingPublication()
    {
        _statusToReassert = IsTreePublicationPending ? Status : null;
        _statusToReassertWrittenByTree = _statusToReassert is not null && _statusWrittenByTree;
        _statusToReassertWrittenByFilter = _statusToReassert is not null && _statusWrittenByFilter;
    }

    /// <summary>Plan 47 CB-16 (#1791, W9): whether the tree wrote the held line, so its
    /// reassertion keeps the mark (a held tag-tree failure stays the tree's own).</summary>
    private bool _statusToReassertWrittenByTree;

    /// <summary>Plan 47 CB-46 (#1955, the round-2 red team's N2): whether the filter wrote
    /// the held line (a run's failure, held for a pending publication), so its reassertion
    /// keeps the filter's mark.</summary>
    private bool _statusToReassertWrittenByFilter;

    /// <summary>The held line written back, with the marks it was held with.</summary>
    private void WriteReassertedStatus(string reassert) =>
        WriteStatus(reassert, _statusToReassertWrittenByTree, _statusToReassertWrittenByFilter);

    /// <summary>Plan 47 CB-16 (#1791, W9, Call 3): whether the tree wrote the
    /// line now shown: a publication's arm (the count, an overflow line, the
    /// settings notice, a silent tag-tree error), a folder expansion's or the
    /// dual pane's overflow line, a tag tree's failure or a tree failure's
    /// report. Set only through <see cref="WriteStatus"/> by
    /// <see cref="WriteTreeStatus"/>, <see cref="ReportTreeReadFailure"/>
    /// and a held line's reassertion; every other write clears it. A flag
    /// cleared by every other write is used rather than a record of the tree's
    /// last text, which would misfire whenever another writer wrote the same
    /// words.</summary>
    private bool _statusWrittenByTree;

    /// <summary>Plan 47 CB-46 (#1955, 7167250354.3; the lead's call (g)):
    /// whether the filter wrote the line now shown, a run's summary. Set only
    /// through <see cref="WriteStatus"/>, by <see cref="WriteFilterStatus"/>
    /// and by a transient's put-back of such a line; every other write clears
    /// it, as it clears <see cref="_statusWrittenByTree"/>, so a line someone
    /// else wrote since is never taken for the filter's.</summary>
    private bool _statusWrittenByFilter;

    /// <summary>The transient line now shown ("Loading files…", "Filtering
    /// files…"), from <see cref="ShowTransientStatus"/> until a put-back; the
    /// line it replaced; and whether the tree, or the filter, wrote that
    /// line.</summary>
    private string? _transientStatus;

    private string _statusBeforeTransient = string.Empty;
    private bool _treeWroteStatusBeforeTransient;
    private bool _filterWroteStatusBeforeTransient;

    /// <summary>A line the tree writes: see <see cref="_statusWrittenByTree"/>.</summary>
    private void WriteTreeStatus(string text) => WriteStatus(text, writtenByTree: true);

    /// <summary>Plan 47 CB-16 (#1791, W9; Codex rounds 1 and 2): a read of the tree's
    /// content failed (the tree, the tag tree, a folder's children, the dual pane's files,
    /// Expand Loaded): said and shown as <see cref="ReportFailure(string, bool, bool, A11yPriority)"/> says it,
    /// and the tree's own line, marked before it is held for a pending publication, so no
    /// refresh puts it back once a later read succeeds. A mutation's failure is not a
    /// read's, and keeps its line.</summary>
    private void ReportTreeReadFailure(string message) =>
        ReportFailure(message, writtenByTree: true);

    /// <summary>Plan 47 CB-16 (#1791, W9): show a line that says work is
    /// running, remembering the line it replaces and whether the tree wrote
    /// that line. When the line already shows a transient line, the memory
    /// it has stays: a refresh that replaces a running one puts back the line
    /// from before the first, never the first's "Loading files…".</summary>
    private void ShowTransientStatus(string text)
    {
        bool showsTransient = _transientStatus is string shown
            && string.Equals(Status, shown, StringComparison.Ordinal);
        if (!showsTransient)
        {
            _statusBeforeTransient = Status;
            _treeWroteStatusBeforeTransient = _statusWrittenByTree;
            _filterWroteStatusBeforeTransient = _statusWrittenByFilter;
        }

        _transientStatus = text;
        Status = text;
    }

    /// <summary>Plan 47 CB-16 (#1791, W9): the work that showed
    /// <paramref name="text"/> ended with nothing of its own to say. Acts only
    /// while the line still shows that text, so a line written while the work
    /// ran wins (a mutation's result, a failure's detail, a count). It puts
    /// back the remembered line, or leaves the line empty when the tree wrote
    /// that line: an old count, overflow line, notice or failure is stale once
    /// the tree has moved, and putting back a count is the count CD10 forbids
    /// a plain refresh. An end that does not match leaves the memory alone;
    /// only a put-back clears it. Plan 47 CB-46 (#1955, 7167250354.3): a
    /// filter's summary put back keeps the filter's mark, so the filter's
    /// end still finds it the filter's own.</summary>
    private void EndTransientStatus(string text)
    {
        if (!string.Equals(_transientStatus, text, StringComparison.Ordinal)
            || !string.Equals(Status, text, StringComparison.Ordinal))
        {
            return;
        }

        string restored = _treeWroteStatusBeforeTransient ? string.Empty : _statusBeforeTransient;
        bool restoresTheFiltersLine = !_treeWroteStatusBeforeTransient && _filterWroteStatusBeforeTransient;
        _transientStatus = null;
        _statusBeforeTransient = string.Empty;
        _treeWroteStatusBeforeTransient = false;
        _filterWroteStatusBeforeTransient = false;
        WriteStatus(restored, writtenByTree: false, writtenByFilter: restoresTheFiltersLine);
    }

    private void ReassertStatusAfterPublication()
    {
        if (_statusToReassert is string reassert)
        {
            WriteReassertedStatus(reassert);
            // An active filter's AUTOMATIC refilter is still coming
            // (this publication just scheduled it) and would stomp
            // Status after the debounce — leave the value for
            // ApplyFilterOutcome to consume (codex round 5).
            if (!IsFilterActive || !IsFiltering)
            {
                _statusToReassert = null;
            }
        }
    }

    /// <summary>The mutation result channel (codex round 1): Status
    /// carries the sentence PLUS any failure detail (the paths stay
    /// inspectable); speech carries the sentence only, since the
    /// failure announcement already spoke, and reading a path list
    /// aloud twice is noise.</summary>
    private void ReportMutationResult(string sentence)
    {
        Status = WithRewriteFailureDetail(sentence);
        HoldStatusForPendingPublication();

        // W0.5-3 residue: Windows sidebar action-result copy.
        _announce(new A11yEvent.HostComposed(sentence, A11yPriority.Medium));
    }

    /// <summary>Red team (correctness 2): a compound folder+note
    /// rename moves the NOTE'S LEAF beyond prefix math
    /// (<c>docs/docs.md → guide/guide.md</c>), so stored paths —
    /// pins, shortcuts, recents, history — transformed by the folder
    /// prefix still point at <c>guide/docs.md</c>, a path that does
    /// not exist. The report's <c>Moved</c> pairs carry the truth:
    /// correct every pair whose real destination differs from its
    /// prefix image. Plain renames and moves no-op here (image ==
    /// destination).</summary>
    private void CorrectStoredPathsFromReport(
        StructuralReport report, string oldPath, string newPath)
    {
        // #1435: the same fix-ups the journal records as committed.
        foreach (SidebarJournalRename fixUp in StoredPathFixUps(report, oldPath, newPath))
        {
            TransformStoredPaths(
                fixUp.OldPath, fixUp.NewPath, isDirectory: false, deleted: false);
        }
    }

    /// <summary>mac's mutation sentence with the links suffix: the
    /// suffix replaces the period — "Renamed a to b, updated links in
    /// N notes." (distinct-count; singular "note").</summary>
    private static string WithLinksSuffix(string sentenceWithPeriod, int rewritten) =>
        rewritten > 0
            ? $"{sentenceWithPeriod[..^1]}, updated links in {rewritten} "
                + $"{(rewritten == 1 ? "note" : "notes")}."
            : sentenceWithPeriod;

    /// <summary>
    /// The hardened rename (F3): folder renames go through
    /// <c>RenameFolderWithNote</c> UNCONDITIONALLY — core decides
    /// folder-note presence under the structural lock (the host-side
    /// <c>HasFolderNote</c> probe was the raced probe mac's review
    /// removed) — the report is consumed, the inverse lands on the
    /// undo stack, and a failure KEEPS THE FIELD: returns false with
    /// the reason in Status and <c>MutationName</c> untouched, so the
    /// caller leaves focus in the rename box.
    /// </summary>
    internal bool TryRenameSelected() => TryRenameRow(SelectedNode);

    /// <summary>Plan 47 CB-46 (#1955): the hardened rename above, of
    /// <paramref name="target"/>: the selection, or the file the name box
    /// names (<see cref="TryRenameTheNamedFile"/>).</summary>
    internal bool TryRenameRow(FileTreeNodeViewModel? target)
    {
        if (IsTrashing) { return false; }
        // Plan 47 CB-46, 46-51b (#2190): one change at a time; a refused rename
        // keeps the name box's text.
        if (TryReportStructuralChangeBusy()) { return false; }
        if (target is not FileTreeNodeViewModel node)
        {
            return false;
        }

        using IDisposable structuralChange = BeginStructuralChange();
        BeginStructuralResult();
        string oldPath = node.Path;
        string oldName = node.Name;
        string newName = MutationName;
        string newPath = CombineVaultPath(ParentPath(oldPath), newName);
        // Identity captured BEFORE the forward op (codex round 3): the
        // file ID survives the rename, and capturing after it left a
        // window where a replacement's identity got recorded as the
        // mutated object's.
        StructuralIdentity? identity = null;
        // #1435: the renames this implies — the entry and, for a folder,
        // its note under the new name — are journaled durably before core
        // can commit them.
        Guid? journalEntry = null;
        try
        {
            StructuralReport? report = null;
            if (!TryRunSessionWork(() =>
            {
                identity = TryCaptureStructuralIdentity(oldPath, node.IsDirectory);
                journalEntry = JournalBeforeStructuralCommit(
                    PlannedRename(oldPath, newPath, node.IsDirectory));
                report = node.IsDirectory
                    ? _session.RenameFolderWithNote(oldPath, newName)
                    : _session.RenameFile(oldPath, newName);
            }) || report is null)
            {
                return false;
            }

            JournalStructuralCommitted(
                journalEntry, CommittedMove(report, oldPath, newPath, node.IsDirectory));
            int rewritten = ConsumeStructuralReport(report);
            TransformStoredPaths(oldPath, newPath, node.IsDirectory, deleted: false);
            CorrectStoredPathsFromReport(report, oldPath, newPath);
            StoredPathsFollowed(journalEntry);
            PushIdentityCheckedStep(new StructuralUndoStep(
                StructuralUndoKind.Rename,
                Path: newPath,
                Argument: oldName,
                node.IsDirectory,
                Noun: oldName,
                Identity: identity));
            NoteWhereThePaneFolderMoved(oldPath, newPath, node.IsDirectory);
            // Refresh FIRST (codex round 1): Refresh() writes
            // "Loading files…" into Status synchronously, so a
            // sentence reported before it never survived the same
            // dispatcher turn — the result must be the LAST Status
            // writer.
            RequestSelectionAt(newPath);
            Refresh();
            ReportMutationResult(WithLinksSuffix(
                $"Renamed {node.DisplayName} to {newName}.", rewritten));
            return true;
        }
        catch (VaultException exception)
        {
            JournalStructuralFailed(journalEntry, exception);
            // F3: the field stays open with the reason inline — core's
            // message relayed, MutationName untouched.
            ReportFailure($"Rename failed: {SlateUniffiMethods.VaultErrorDetail(exception)}");
            return false;
        }
    }

    /// <summary>Structural undo (F10): pop, preflight, re-run the
    /// forward FFI with the inverse arguments, land the re-inverse on
    /// the redo stack. Empty-stack chords still speak (mac:
    /// "Nothing to undo.").</summary>
    internal void UndoStructural()
    {
        if (IsTrashing) { AnnounceUndoResidue("Trash is in progress. Try again when it finishes."); return; }
        if (SaidWaitForTheCurrentFileOperation()) { return; }
        if (!_structuralUndo.TryPopUndo(out StructuralUndoStep step))
        {
            AnnounceUndoResidue("Nothing to undo.");
            return;
        }

        ExecuteUndoStep(step, redo: false);
    }

    internal void RedoStructural()
    {
        if (IsTrashing) { AnnounceUndoResidue("Trash is in progress. Try again when it finishes."); return; }
        if (SaidWaitForTheCurrentFileOperation()) { return; }
        if (!_structuralUndo.TryPopRedo(out StructuralUndoStep step))
        {
            AnnounceUndoResidue("Nothing to redo.");
            return;
        }

        ExecuteUndoStep(step, redo: true);
    }

    /// <summary>Plan 47 CB-46, 46-51a (#2190): while an import copies, the chords say
    /// the busy sentence and pop nothing. The import takes its folder once and writes
    /// each file on its own, so an undo or a redo between two of them that moved the
    /// folder would split the import across two folders. The step stays on its stack
    /// for the chord pressed after the import. Plan 47 CB-46, 46-51b: the same
    /// while a change runs, so a chord pops nothing then either.</summary>
    private bool SaidWaitForTheCurrentFileOperation()
    {
        if (!TheChordsSayWait)
        {
            return false;
        }

        AnnounceUndoResidue(Commands.SlateCommandRegistrar.StructuralMutationBusyReason);
        return true;
    }

    /// <summary>Creates, duplicates, and trash are history BARRIERS
    /// (mac's table): both stacks clear so a stale inverse can never
    /// target a path a barrier op now owns. Internal so the lifecycle
    /// can barrier for W5-3's template create too (F10 lists it; red
    /// team, contracts 1).</summary>
    internal void StructuralHistoryBarrier() => _structuralUndo.Barrier();

    /// <summary>Plan 47 CB-46, 46-51b (#2190): the chords' own busy check, which
    /// the window's held-key arm reads too, so a held chord says the busy
    /// sentence once a hold: while a change runs or an import copies.</summary>
    internal bool TheChordsSayWait => IsStructuralChangeRunning || IsImportRunning;

    private StructuralIdentity? TryCaptureStructuralIdentity(string path, bool includeFolderNote)
    {
        try { return _session.CaptureStructuralIdentity(path, includeFolderNote); }
        catch (VaultException) { return null; }
    }

    private void PushIdentityCheckedStep(StructuralUndoStep step)
    {
        if (StepIdentitiesStillHold(step)) { _structuralUndo.Push(step); }
        else { StructuralHistoryBarrier(); }
    }

    private bool StepIdentitiesStillHold(StructuralUndoStep step)
    {
        try
        {
            return TryRunSessionWork(() =>
            {
                if (step.Kind == StructuralUndoKind.BatchMove)
                {
                    return step.BatchIdentities is not null
                        && _session.StructuralIdentitiesMatch(step.BatchIdentities);
                }
                if (step.Identity is null) { return false; }
                StructuralIdentity current = _session.CaptureStructuralIdentity(
                    step.Path, step.Kind == StructuralUndoKind.Rename && step.IsDirectory);
                return current.Entry == step.Identity.Entry && current.FolderNote == step.Identity.FolderNote;
            }, out bool holds) && holds;
        }
        catch (VaultException) { return false; }
    }

    private void ExecuteUndoStep(StructuralUndoStep step, bool redo)
    {
        BeginStructuralResult();
        string verb = redo ? "Redid" : "Undid";
        // Core validates and renames one opened object. Missing identities must
        // refuse rather than degrade to an existence-only preflight.
        if ((step.Kind == StructuralUndoKind.BatchMove && step.BatchIdentities is null)
            || (step.Kind != StructuralUndoKind.BatchMove && step.Identity is null))
        {
            _structuralUndo.DropForChangedFiles();
            AnnounceUndoResidue(redo
                ? "Can't redo — the files have changed."
                : "Can't undo — the files have changed.");
            return;
        }

        // Plan 47 CB-46, 46-51b (#2190): the change starts once its step holds
        // the identities it needs.
        using IDisposable structuralChange = BeginStructuralChange();
        // #1435: the inverse's renames are journaled durably before core
        // can commit them, as a fresh rename's or move's are.
        Guid? journalEntry = null;
        try
        {
            StructuralUndoStep? inverse = null;
            var batchReport = default(BatchMoveReport);
            bool sessionRan = TryRunSessionWork(() =>
            {
                switch (step.Kind)
                {
                    case StructuralUndoKind.Rename:
                        string currentName =
                            System.IO.Path.GetFileName(step.Path);
                        string restoredPath = CombineVaultPath(
                            ParentPath(step.Path), step.Argument);
                        journalEntry = JournalBeforeStructuralCommit(
                            PlannedRename(step.Path, restoredPath, step.IsDirectory));
                        StructuralReport renamed = step.IsDirectory
                            ? _session.RenameFolderWithNoteIfIdentity(step.Path, step.Argument, step.Identity!)
                            : _session.RenameFileIfIdentity(step.Path, step.Argument, step.Identity!.Entry);
                        JournalStructuralCommitted(
                            journalEntry, CommittedMove(renamed, step.Path, restoredPath, step.IsDirectory));
                        _ = ConsumeStructuralReport(renamed);
                        TransformStoredPaths(
                            step.Path, restoredPath, step.IsDirectory, deleted: false);
                        CorrectStoredPathsFromReport(renamed, step.Path, restoredPath);
                        inverse = step with
                        {
                            Path = restoredPath,
                            Argument = currentName,
                            Noun = currentName,
                        };
                        break;
                    case StructuralUndoKind.Move:
                        string leaf = System.IO.Path.GetFileName(step.Path);
                        string previousParent = ParentPath(step.Path);
                        string movedPath = CombineVaultPath(step.Argument, leaf);
                        journalEntry = JournalBeforeStructuralCommit(
                            [new SidebarJournalRename(step.Path, movedPath, step.IsDirectory)]);
                        StructuralReport movedReport = step.IsDirectory
                            ? _session.MoveFolderIfIdentity(step.Path, step.Argument, step.Identity!.Entry)
                            : _session.MoveFileIfIdentity(step.Path, step.Argument, step.Identity!.Entry);
                        JournalStructuralCommitted(
                            journalEntry, CommittedMove(movedReport, step.Path, movedPath, step.IsDirectory));
                        _ = ConsumeStructuralReport(movedReport);
                        TransformStoredPaths(
                            step.Path, movedPath, step.IsDirectory, deleted: false);
                        CorrectStoredPathsFromReport(movedReport, step.Path, movedPath);
                        inverse = step with
                        {
                            Path = movedPath,
                            Argument = previousParent,
                        };
                        break;
                    case StructuralUndoKind.BatchMove:
                        // The edge moves every recorded change back from its
                        // new path.
                        journalEntry = JournalBeforeStructuralCommit(BatchInverse(step.BatchChanges));
                        batchReport = _session.UndoBatchMoveIfIdentities(step.BatchOpId, step.BatchIdentities!);
                        JournalStructuralCommitted(journalEntry, BatchStanding(batchReport.Standing));
                        foreach (BatchPathChange change in batchReport.Standing)
                        {
                            RetargetRequested?.Invoke(change.OldPath, change.NewPath);
                            TransformStoredPaths(
                                change.OldPath, change.NewPath,
                                change.IsDirectory, deleted: false);
                            // Plan 47 CB-46 (46-18c): each change carries the
                            // dual pane's folder. The loop runs before the
                            // state check below, so a residue's standing
                            // changes carry it too.
                            NoteWhereThePaneFolderMoved(
                                change.OldPath, change.NewPath, change.IsDirectory);
                        }

                        if (batchReport.Rewritten.Length > 0)
                        {
                            LinksRewritten?.Invoke(batchReport.Rewritten);
                        }

                        // Red team (correctness 1): the endpoint reports
                        // failure as a STATE, not an exception — a
                        // Rejected/RolledBack/Partial undo must never
                        // announce success or push a re-inverse (the
                        // OpId fallback inverted undo and redo). Only a
                        // clean Succeeded round-trip records one.
                        if (batchReport.State == BatchMoveState.Succeeded
                            && batchReport.OpId is long inverseOpId)
                        {
                            inverse = step with
                            {
                                BatchOpId = inverseOpId,
                                BatchIdentities = batchReport.Standing.ToDictionary(
                                    change => change.NewPath,
                                    change => step.BatchIdentities![change.OldPath],
                                    StringComparer.Ordinal),
                                BatchChanges = batchReport.Standing,
                            };
                        }

                        break;
                }
            });
            if (!sessionRan)
            {
                // The shutdown lease refused; the step is consumed but
                // the vault is closing — nothing to restore.
                return;
            }

            StoredPathsFollowed(journalEntry);

            if (inverse is null)
            {
                // The batch endpoint refused as a STATE (Rejected — the
                // recorded destinations changed out from under the op —
                // or a Partial/RolledBack residue, whose Standing pairs
                // were retargeted above): the files DID change; drop
                // the suspect history and say so, never success. The
                // failure leg reconciles focus too (verification 2).
                _structuralUndo.DropForChangedFiles();
                RequestSelectionAt(null);
                Refresh();
                AnnounceUndoResidue(redo
                    ? "Can't redo — the files have changed."
                    : "Can't undo — the files have changed.");
                return;
            }

            // The re-inverse carries the SAME identity — the file ID
            // survives the undo's rename/move, and the validated
            // pre-op capture is the honest token (re-reading at the
            // new path would reopen the push-time window codex round
            // 3 closed).
            if (inverse.Kind is not StructuralUndoKind.BatchMove)
            {
                inverse = inverse with { Identity = step.Identity };
            }

            // Our own atomic link rewrites can replace a renamed entry. Never
            // adopt the ID now found at its pathname; discard invalid history.
            if (!StepIdentitiesStillHold(inverse))
            {
                StructuralHistoryBarrier();
            }
            else if (redo)
            {
                _structuralUndo.PushUndoFromRedo(inverse);
            }
            else
            {
                _structuralUndo.PushRedo(inverse);
            }

            // The undo's consumed report may carry rewrite failures
            // too — same final-status composition (codex round 1),
            // reported AFTER Refresh so it survives the "Loading
            // files…" write. The re-inverse's Path is the entry's
            // CURRENT location; batches have no single successor to
            // name.
            // A batch's step names no path (string.Empty); its changes were
            // noted one by one as they were carried.
            if (step.Kind is not StructuralUndoKind.BatchMove)
            {
                NoteWhereThePaneFolderMoved(step.Path, inverse.Path, step.IsDirectory);
            }

            RequestSelectionAt(
                step.Kind == StructuralUndoKind.BatchMove ? null : inverse.Path);
            Refresh();
            ReportMutationResult(step.Kind switch
            {
                StructuralUndoKind.Rename => $"{verb} rename to {step.Argument}.",
                StructuralUndoKind.Move => $"{verb} move of {step.Noun}.",
                _ => $"{verb} move of {step.Noun}.",
            });
        }
        catch (VaultException.StructuralMutationIncomplete exception)
        {
            JournalStructuralOutcomeUnknown(journalEntry);
            _structuralUndo.DropForChangedFiles();
            RequestSelectionAt(exception.path);
            Refresh();
            ReportMutationResult($"{(redo ? "Redo" : "Undo")} stopped. {exception.message}");
        }
        catch (VaultException exception)
        {
            // #1435: a single inverse that refused committed nothing; a
            // batch edge that threw says nothing of what committed.
            if (step.Kind == StructuralUndoKind.BatchMove)
            {
                JournalStructuralOutcomeUnknown(journalEntry);
            }
            else
            {
                JournalStructuralFailed(journalEntry, exception);
            }

            // The inverse no longer applies (a stale batch handle, an
            // occupied destination, changed files): drop the suspect
            // history wholesale — mac's rule.
            _structuralUndo.DropForChangedFiles();
            AnnounceUndoResidue(redo
                ? "Can't redo — the files have changed."
                : "Can't undo — the files have changed.");
        }
    }

    /// <summary>Test-visible reveal seam (F8): defaults to
    /// <c>explorer.exe /select,</c> on the vault-resolved absolute
    /// path. No announcement (the OS surface change is the feedback),
    /// no chord, no undo.</summary>
    internal Action<string>? RevealRequested { get; set; }

    /// <summary>F1/F2 hand-off: raised after a create's refresh has
    /// published the new node and the sidebar has selected it — the
    /// window arms the rename flow (expander open, focus in the name
    /// field, stem selected: the F2 flow re-armed
    /// programmatically).</summary>
    internal event Action? InlineRenameRequested;

    private string? _pendingRenameArmPath;

    /// <summary>The unique-untitled sequence (F1/F2): "Untitled.md",
    /// "Untitled 2.md", … / "Untitled Folder", "Untitled Folder 2", …
    /// — the exclusive create's typed <c>DestinationExists</c> is the
    /// advance signal, never a pre-check.</summary>
    internal static IEnumerable<string> UntitledCandidates(
        string parent, string baseName, string extension)
    {
        for (int i = 1; i <= 200; i++)
        {
            string stem = i == 1 ? baseName : $"{baseName} {i}";
            yield return CombineVaultPath(parent, stem + extension);
        }
    }

    /// <summary>A create's rename arm: an intent (Plan 47 CB-39) that drops a
    /// waiting Reveal and a pending row (WB-6, Codex round 4: kept, the Reveal
    /// would take the selection from the new row and open its own
    /// note).</summary>
    private void RequestInlineRenameAt(string vaultPath) =>
        InstallIntent(IntentKind.RenameArm, vaultPath, TakeIntent());

    /// <summary>Raised at tree publication after a mutation that asked
    /// for selection/focus reconciliation — the window restores
    /// keyboard focus to the tree unless another surface claimed the
    /// moment (red team, a11y 2: the refresh discards the focused
    /// container and WPF ejects keyboard focus to the window, leaving
    /// every tree-scoped chord dead and silent).</summary>
    internal event Action? TreeSelectionRestored;

    private string? _pendingSelectPath;
    private bool _pendingTreeFocusRestore;

    /// <summary>Plan 47 CB-46 (46-18c): the
    /// folder whose files the dual pane listed when a rename, a move or an
    /// undo noted it, since the last publication, the pane's last listing and
    /// the last time it was turned off; else null.</summary>
    private string? _paneFolderListed;

    /// <summary>Where <see cref="_paneFolderListed"/> is now: every rename,
    /// move and undo since the last publication carried through it, as each
    /// carries a stored path (<see cref="TransformedStoredPath"/>); null with
    /// it.</summary>
    private string? _paneFolderMovedTo;

    /// <summary>Plan 47 CB-46 (46-18c): where each file the
    /// dual pane lists is now, by the path its row names: every rename, move,
    /// undo and delete since the last publication carried through it in
    /// order, the report's own destinations among them
    /// (<see cref="CorrectStoredPathsFromReport"/>), so a folder note renamed
    /// with its folder is found at its new name; null for a file deleted.
    /// Null while no mutation has carried it since the pane's last listing,
    /// the last publication and the last time the pane was turned
    /// off.</summary>
    private Dictionary<string, string?>? _paneRowsNowAt;

    /// <summary>Carries <see cref="_paneRowsNowAt"/> through one stored-path
    /// change (<see cref="TransformStoredPaths"/>), starting it from the rows
    /// the pane lists when nothing has carried it yet. A pane that lists no
    /// file starts nothing.</summary>
    private void CarryThePaneRows(Func<string, string?> transform)
    {
        if (_paneRowsNowAt is null)
        {
            var listed = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (FileTreeNodeViewModel row in DualPaneFiles)
            {
                if (row is { IsPlaceholder: false, IsGroupHeader: false })
                {
                    _ = listed.TryAdd(row.Path, row.Path);
                }
            }

            if (listed.Count == 0)
            {
                return;
            }

            _paneRowsNowAt = listed;
        }

        foreach (string path in _paneRowsNowAt.Keys.ToList())
        {
            if (_paneRowsNowAt[path] is { } now)
            {
                _paneRowsNowAt[path] = transform(now);
            }
        }
    }

    /// <summary>Carries the folder whose files the pane lists through a
    /// mutation that moved <paramref name="oldPath"/> to
    /// <paramref name="newPath"/>: the folder itself or a folder above it
    /// moves it, and anything else leaves it where it was. A folder the pane
    /// did not list at the last note starts the record again, at its own path.
    /// An undo that moves the folder back carries it back to where the pane
    /// lists it, so the publication lists nothing again. A later mutation
    /// carries an earlier one's record on, and a folder above the pane's
    /// moves it too, so the pane never keeps paths that are
    /// gone. A pane turned off holds no rows and no record
    /// (EmptyTheDualPane), so a mutation while it is off notes nothing, and the
    /// pane turned on lists afresh. Plan 47 CB-46 (46-50a, #2110): the folder
    /// is the one the pane recorded at its last listing, not one read from
    /// its first row, so an empty folder's rename is noted too.</summary>
    private void NoteWhereThePaneFolderMoved(string oldPath, string newPath, bool isDirectory)
    {
        if (_paneFolder is not { } listed)
        {
            return;
        }

        if (!string.Equals(_paneFolderListed, listed, StringComparison.Ordinal))
        {
            _paneFolderListed = listed;
            _paneFolderMovedTo = listed;
        }

        _paneFolderMovedTo = TransformedStoredPath(
            _paneFolderMovedTo ?? listed, oldPath, newPath, isDirectory, deleted: false);
    }

    /// <summary>Lists the files of the folder at <paramref name="path"/> in
    /// the dual pane, for a publication: the pane's own folder at its new
    /// path, or a folder the publication seats. A read that fails, or a
    /// session that is closing, leaves the old rows, which name paths that are
    /// gone or another folder's files, so the pane empties instead. A failed
    /// read still reports "Could not load folder files". A pane that is off
    /// holds nothing (EmptyTheDualPane) and lists nothing. Plan 47 CB-46
    /// (46-50a, #2110): the publication's worker read the folder's files
    /// (<paramref name="listings"/>) when it listed the tree, so the window's
    /// thread reads nothing; a folder it did not read is read here. An
    /// emptied pane records the folder, so a later publication's relist fills
    /// it.</summary>
    private void ListThePaneFolderAt(string path, Dictionary<string, PaneListing>? listings)
    {
        if (listings is not null && listings.Remove(path, out PaneListing? listing))
        {
            if (!IsDualPaneEnabled)
            {
                return;
            }

            if (listing.Level is { } level)
            {
                ShowThePaneListing(path, level);
                return;
            }

            EmptyThePaneFor(path);
            ReportTreeReadFailure($"Could not load folder files: {FailureDetail.Of(listing.Failure!)}");
            return;
        }

        int listingsBefore = _paneListings;
        LoadDualPane(path);
        if (IsDualPaneEnabled && _paneListings == listingsBefore)
        {
            EmptyThePaneFor(path);
        }
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the dual pane shows no row for
    /// the folder at <paramref name="path"/>, whose read failed, and records
    /// it as the pane's folder.</summary>
    private void EmptyThePaneFor(string path)
    {
        DualPaneFiles.Clear();
        _paneFolder = path;
        _paneLanding = null;
        _paneListings++;
        // Plan 47 CB-46 (#1955): an emptied pane holds no row the keys
        // came from, so the File actions' states are asked again, as after
        // any dual pane listing.
        KeysRowsChanged();
    }

    /// <summary>Ask the NEXT publication to re-seat selection at
    /// <paramref name="vaultPath"/> (null = no selection — just the
    /// focus restore; deletes have no successor to name).</summary>
    /// <remarks>Plan 47 CB-39: an intent, a named row or (null) one that names
    /// no row, which drops a waiting Reveal and an older pending row.</remarks>
    /// <param name="intentAtGesture">For a mutation that awaited between its
    /// gesture and its request (a trash, whose work runs on a worker behind its
    /// progress bar): the number it took at its gesture. If a newer intent was
    /// taken since (a Reveal asked during its work), it installs nothing and
    /// arms no focus restore (Codex round 7). Null for a mutation that requests
    /// in its gesture.</param>
    private void RequestSelectionAt(string? vaultPath, long? intentAtGesture = null)
    {
        long number = intentAtGesture ?? TakeIntent();
        if (number != _intentsTaken)
        {
            return;
        }

        InstallIntent(vaultPath is null ? IntentKind.NoRow : IntentKind.NamedRow, vaultPath, number);
        _pendingTreeFocusRestore = true;
    }

    /// <summary>Publication half of <see cref="RequestSelectionAt"/>:
    /// re-seat the view-model selection on the FRESH node (silently —
    /// the mutation already spoke; the setter's open-on-select must
    /// not fire for a restoration) and raise the focus-restore
    /// event.</summary>
    /// <param name="listings">Plan 47 CB-46 (46-50a, #2110): the folders'
    /// files the publication's worker read for the dual pane; null for an
    /// open's answer (<see cref="OpenAnsweredInTheWorkspace"/>), which takes
    /// the ones the publication that held its seat kept, unless a refresh was
    /// asked since.</param>
    /// <param name="followOnly">Plan 47 CB-46 (46-18c): only the pane's
    /// follow runs, for an open's answer after a newer intent dropped the
    /// seat that publication held (<see cref="OpenAnsweredInTheWorkspace"/>).
    /// A pending row is then that newer intent's, and its own publication
    /// seats it.</param>
    private void ConsumePendingSelection(Dictionary<string, PaneListing>? listings = null, bool followOnly = false)
    {
        // A refresh asked since the held seat's publication may follow a
        // rename the held listings were read before, and its own publication
        // relists nothing while the pane's folder is still to be followed, so
        // the answer then reads the folder as it is.
        if (_paneListingsHeldAt == _treeGeneration)
        {
            listings ??= _paneListingsHeld;
        }

        _paneListingsHeld = null;
        // Plan 47 CB-46 (46-18c): the pane's record is taken
        // whatever the selection's intent. A reader's pick between the
        // mutation and its publication ends the seat, and it ended the pane's
        // follow with it. It is taken before the seat or the follow below
        // lists the pane, so their listings, which drop the record
        // (LoadDualPane), leave the follow and its re-seat what is read here.
        string? paneFolderListed = _paneFolderListed;
        string? paneFolderMovedTo = _paneFolderMovedTo;
        Dictionary<string, string?>? paneRowsNowAt = _paneRowsNowAt;
        _paneFolderListed = null;
        _paneFolderMovedTo = null;
        _paneRowsNowAt = null;
        _paneFollowHeldForAnOpen = false;
        string? movedTo = paneFolderListed is not null
            && !string.Equals(paneFolderMovedTo, paneFolderListed, StringComparison.Ordinal)
                ? paneFolderMovedTo
                : null;
        FileTreeNodeViewModel? pickedListRow =
            _selectedNode is { } selected && DualPaneFiles.Contains(selected) ? selected : null;
        if (!_pendingTreeFocusRestore || followOnly)
        {
            FollowThePaneFolder(paneFolderListed, movedTo, paneRowsNowAt, pickedListRow, listings);
            return;
        }

        // Plan 47 CB-46 PR 46-21b (#2094): a named row waits for the answer of
        // an open from elsewhere that is asked (OpenAnsweredInTheWorkspace); a
        // focus restore that names no row runs now, as before.
        if (_pendingSelectPath is not null && HoldsRowsForAnOpen)
        {
            _rowHeldForAnOpen = true;
            // Plan 47 CB-46 (46-18c): the held seat keeps the pane's record,
            // so the open's answer follows the pane's folder as this
            // publication would have, whether the answer runs the seat or
            // drops it (OpenAnsweredInTheWorkspace). A listing in between
            // drops the record, as any listing does (LoadDualPane).
            _paneFolderListed = paneFolderListed;
            _paneFolderMovedTo = paneFolderMovedTo;
            _paneRowsNowAt = paneRowsNowAt;
            _paneFollowHeldForAnOpen = paneFolderListed is not null;
            _paneListingsHeld = listings;
            _paneListingsHeldAt = _treeGeneration;
            return;
        }

        _pendingTreeFocusRestore = false;
        string? pending = _pendingSelectPath;
        _pendingSelectPath = null;
        // The follow below lists the pane's folder at its new path only while
        // the pane still lists the folder. A pane turned off since holds no
        // record, and one turned on again lists afresh, so the follow lists
        // nothing.
        bool paneFollows = paneFolderListed is not null && movedTo is not null
            && DualPaneListsTheFilesOf(paneFolderListed);
        if (pending is not null
            && Flatten(RootNodes).FirstOrDefault(node => node.Path == pending)
                is { } fresh)
        {
            string? seatedBefore = _selectedNode?.Path;
            SelectSilently(fresh);
            // Plan 47 CB-46 (#1955): the seated
            // row is the row the keys go back to in the tree, so it is chosen
            // unless the reader chose a row after the gesture.
            KeysGoBackToTheSeatedRow(fresh);
            if (fresh.IsDirectory
                && !string.Equals(seatedBefore, fresh.Path, StringComparison.Ordinal)
                && !(paneFollows && string.Equals(fresh.Path, movedTo, StringComparison.Ordinal)))
            {
                // Plan 47 CB-46 (found on the way in 46-18c): the dual pane
                // follows the selection, as a reader's pick of the folder
                // loads it (SaySelectionAndOpen), so a folder a rename, a move
                // or an undo seats at a new path lists its files at their new
                // paths. It kept the old ones, and Enter on one opened a note
                // that was gone. The load says no selection line. A read that
                // fails empties the pane, as the follow's does, so the other
                // folder's files never show under the seated folder.
                // A folder seated where the pane's own folder moved is listed
                // once: by the follow below while the pane still lists that
                // folder, else here.
                ListThePaneFolderAt(fresh.Path, listings);
            }

            // WB-6 (Codex round 1): the named successor takes the keys too,
            // when they are in the tree. The publication keeps the row they
            // were on now (a duplicate's original), so they no longer fall to
            // the selection on their own; a successor the tree hides hands
            // them to the collapsed row holding it.
            _vanishedSelection = new VanishedSelection(ShownRowHolding(fresh, RootNodes), Successor: true);
        }

        FollowThePaneFolder(paneFolderListed, movedTo, paneRowsNowAt, pickedListRow, listings);
        TreeSelectionRestored?.Invoke();
    }

    /// <summary>Plan 47 CB-46 (46-18c): the
    /// publication's step for the pane's own folder. While the pane still
    /// lists <paramref name="listed"/>, it lists that folder's files at
    /// <paramref name="movedTo"/>, whether or not the tree shows the folder's
    /// row: a destination or a parent the reader collapsed holds no row to
    /// seat. A folder picked or seated since lists its own files, and the
    /// moved path never lists over them. A row of the old listing that held
    /// the selection (<paramref name="pickedListRow"/>, read before the
    /// listing) follows its file to where <paramref name="paneRows"/> says it
    /// is now, through every mutation in order, so a folder note its folder's
    /// rename renamed is found at its new name, not under its old name in
    /// the moved folder:
    /// the new listing's row there is seated silently, the tree keeping its
    /// own selected row (<see cref="SelectSilently"/>), and the
    /// keys' record and the name box follow it as Slate's own rename carries
    /// them (<see cref="KeysRowFollows"/>), so a name typed in the box stays.
    /// With no such row the selection lets go, silently. It stayed on a path
    /// that was gone, or that another file had taken since, for Rename,
    /// Delete, Move To and Copy path to act on. The record reaches here only
    /// from the listing it was noted for: any listing since drops it
    /// (LoadDualPane), and so does turning the pane off (EmptyTheDualPane),
    /// so a row of a fresh listing, even of
    /// another folder now at the old path, keeps its file.</summary>
    private void FollowThePaneFolder(
        string? listed,
        string? movedTo,
        Dictionary<string, string?>? paneRows,
        FileTreeNodeViewModel? pickedListRow,
        Dictionary<string, PaneListing>? listings)
    {
        if (listed is null || movedTo is null || !DualPaneListsTheFilesOf(listed))
        {
            return;
        }

        ListThePaneFolderAt(movedTo, listings);
        if (pickedListRow is null
            || !ReferenceEquals(_selectedNode, pickedListRow)
            || DualPaneFiles.Contains(pickedListRow)
            || !string.Equals(ParentPath(pickedListRow.Path), listed, StringComparison.Ordinal))
        {
            return;
        }

        string picked = pickedListRow.Path;
        if (paneRows is not null
            && paneRows.TryGetValue(picked, out string? followed)
            && followed is not null
            && DualPaneFiles.FirstOrDefault(row =>
                !row.IsPlaceholder && string.Equals(row.Path, followed, StringComparison.Ordinal)) is { } follow)
        {
            KeysRowFollows(path => string.Equals(path, picked, StringComparison.Ordinal) ? followed : path);
            SelectSilently(follow);
        }
        else if (SetField(ref _selectedNode, null, nameof(SelectedNode)))
        {
            RaiseCommandStates();
        }
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): how many times the dual pane
    /// was given its rows (<see cref="ShowThePaneListing"/>,
    /// <see cref="EmptyThePaneFor"/>, <see cref="ReconcileThePane"/>), so a
    /// publication's relist read before a later listing never replaces
    /// it.</summary>
    private int _paneListings;

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the listings a publication
    /// that held its seat for an open's answer kept for that answer, which
    /// runs the seat or the follow alone
    /// (<see cref="ConsumePendingSelection"/>); else null.</summary>
    private Dictionary<string, PaneListing>? _paneListingsHeld;

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the tree's generation
    /// (<see cref="_treeGeneration"/>) at the publication that kept
    /// <see cref="_paneListingsHeld"/>. A refresh asked since moves the
    /// generation on, and the open's answer then reads the pane's folder
    /// again instead of showing them.</summary>
    private int _paneListingsHeldAt;

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the folders whose files a
    /// refresh's worker reads for the dual pane: the folder it lists, to
    /// relist, unless a rename, a move or an undo moved it; where it moved;
    /// and the folder the publication is to seat. Null with the pane off, so
    /// a refresh then reads nothing for it.</summary>
    private PaneFolders? PaneFoldersToList()
    {
        if (!IsDualPaneEnabled)
        {
            return null;
        }

        string? movedTo = _paneFolderListed is not null
            && !string.Equals(_paneFolderMovedTo, _paneFolderListed, StringComparison.Ordinal)
                ? _paneFolderMovedTo
                : null;
        return new PaneFolders(movedTo is null ? _paneFolder : null, movedTo, _pendingSelectPath, _paneListings);
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): every publication relists the
    /// dual pane's folder from the files its worker read, so a note deleted,
    /// added or renamed outside Slate leaves or joins the pane without another
    /// pick of the folder. Nothing is relisted when the pane was turned off,
    /// lists another folder, or was listed again since the refresh was asked
    /// for, or when a rename, a move or an undo moved its folder, which the
    /// publication's follow lists at its new path: the refresh then names no
    /// folder to relist (<see cref="PaneFoldersToList"/>). A rename, a move or
    /// an undo that leaves the folder where it is, a file's rename in it among
    /// them, is relisted here, also when the publication holds its seat for an
    /// open's answer, which has nothing to follow for it. A read that fails
    /// keeps the rows and says nothing; the diagnostic log records it. A
    /// listing not relisted stays with the others, for the seat the open's
    /// answer may run.</summary>
    private void RelistThePane(PaneFolders? pane, Dictionary<string, PaneListing>? listings)
    {
        // A rename, a move or an undo made after the refresh asked, which its
        // worker may have read the folder before, never reaches here: each
        // asks a refresh of its own, which moves the tree's generation
        // (_treeGeneration) on, and a publication lands only at its own
        // generation (RefreshTreeAsync; the refresh with no UI context lists
        // and publishes in one call). So the pane's record (_paneFolderListed),
        // which a held seat keeps for the open's answer, was noted before this
        // refresh asked, and PaneFoldersToList already read it.
        if (pane is not { Relist: { } folder }
            || listings is null
            || !listings.TryGetValue(folder, out PaneListing? listing)
            || !IsDualPaneEnabled
            || !string.Equals(_paneFolder, folder, StringComparison.Ordinal)
            || _paneListings != pane.Listing)
        {
            // Plan 47 CB-46 (46-50b, #2110): a listing made since the refresh
            // was asked took the order the tree showed then.
            FollowTheTreesOrder();
            return;
        }

        _ = listings.Remove(folder);
        if (listing.Level is { } level)
        {
            ReconcileThePane(folder, level);
        }
        else
        {
            HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, listing.Failure!);
            // Plan 47 CB-46 (46-50b, #2110): the rows it keeps take the order
            // the tree now shows, so a sort, a grouping or a pin that asked
            // this publication reorders the pane even when its read fails.
            ReorderThePane();
        }
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the dual pane becomes
    /// <paramref name="level"/>, the files of <paramref name="folder"/>, as
    /// the filter's results become a run's (PublishFilterResults): a row of the
    /// same path and name stays, with its container, and takes the listing's
    /// state; a row whose file is gone leaves; a new file's row is inserted in
    /// its place. A row Slate's own change left at an old path is never kept.
    /// The selected row, the pane's own mark and the row the keys are on
    /// anchor the order. When the row the keys were on leaves, the pane's own
    /// landing puts them on the row their record followed to, else on the
    /// nearest row that stayed: the next one, else the one before.</summary>
    private void ReconcileThePane(string folder, DirectoryLevel level)
    {
        var current = new Dictionary<string, FileTreeNodeViewModel>(StringComparer.Ordinal);
        foreach (FileTreeNodeViewModel row in DualPaneFiles)
        {
            if (!_goneRows.Contains(row))
            {
                _ = current.TryAdd(RowKey(row, folder), row);
            }
        }

        var kept = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        var desired = new List<FileTreeNodeViewModel>();
        // Plan 47 CB-46 (46-50b, #2110): in the tree's order, the pins first.
        _paneListedOn = level.ListedOn;
        foreach (FileTreeNodeViewModel fresh in InThePanesOrder(folder, level.FileNodes))
        {
            if (current.Remove(RowKey(fresh, folder), out FileTreeNodeViewModel? row)
                && !row.IsPlaceholder
                && string.Equals(row.Name, fresh.Name, StringComparison.Ordinal))
            {
                row.TakeRowStateOf(fresh);
                _ = kept.Add(row);
                desired.Add(row);
            }
            else
            {
                desired.Add(fresh);
            }
        }

        if (level.Truncated)
        {
            FileTreeNodeViewModel overflow = FileTreeNodeViewModel.Overflow(
                $"More than {MaxMaterializedDirectoryItems:N0} items; refine the folder.");
            if (current.Remove(RowKey(overflow, folder), out FileTreeNodeViewModel? shown))
            {
                _ = kept.Add(shown);
                overflow = shown;
            }

            desired.Add(overflow);
        }

        FileTreeNodeViewModel? keysRow = KeysRowProbe?.Invoke() is { } focused && DualPaneFiles.Contains(focused)
            ? focused
            : null;
        if (keysRow is not null && !kept.Contains(keysRow))
        {
            // Plan 47 CB-46 (46-50b, #2110): the nearest row that stayed is
            // read in the new order, where the gone row would sit in it, so a
            // publication that also reorders the rows never lands the keys
            // at the far end of the list.
            List<FileTreeNodeViewModel> placed = keysRow.IsPlaceholder
                ? [.. DualPaneFiles]
                : [.. InThePanesOrder(folder, desired.Where(row => !row.IsPlaceholder).Append(keysRow))];
            int at = placed.IndexOf(keysRow);
            _paneLanding =
                (_keysOnList == KeysRowList.DualPane && _keysOnKey is { } key
                    ? desired.FirstOrDefault(row => !row.IsPlaceholder && string.Equals(row.Path, key, StringComparison.Ordinal))
                    : null)
                ?? placed.Skip(at + 1).FirstOrDefault(kept.Contains)
                ?? placed.Take(at).LastOrDefault(kept.Contains);
        }

        for (int index = DualPaneFiles.Count - 1; index >= 0; index--)
        {
            if (!kept.Contains(DualPaneFiles[index]))
            {
                DualPaneFiles.RemoveAt(index);
            }
        }

        OrderPaneRows(
            desired,
            SelectedNode is { } selection && kept.Contains(selection) ? selection : null,
            keysRow is not null && kept.Contains(keysRow) ? keysRow : null,
            PaneMarkProbe?.Invoke() is { } marked && kept.Contains(marked) ? marked : null);
        // A row left at an old path is gone from the pane now, so it leaves
        // the record; the filter's results keep theirs.
        _goneRows.IntersectWith(DualPaneFiles.Concat(FilterResults));
        // A relist is a listing (ShowThePaneListing), so the record of where
        // the folder and the rows it replaced went goes with them: a held seat
        // kept it for a folder that had not moved, and a later move that read
        // it would take a renamed file's old name for the file there now.
        _paneFolderListed = null;
        _paneFolderMovedTo = null;
        _paneRowsNowAt = null;
        _paneListings++;
        KeysRowsChanged();
    }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): the day the dual pane's rows
    /// were last listed, which puts them in their date groups
    /// (<see cref="InThePanesOrder"/>) while the tree has not listed the
    /// pane's folder.</summary>
    private DateTime _paneListedOn = DateTime.Today;

    /// <summary>Plan 47 CB-46 (46-50b, #2110): <paramref name="files"/>, the
    /// files of <paramref name="folder"/>, which the dual pane lists, in the
    /// order the tree shows that folder's notes
    /// (<see cref="PlacesInTheTree"/>), so the two agree on a day and on
    /// modified times that changed since either was listed. A folder the tree
    /// has not listed takes the order the tree would list it in
    /// (<see cref="FilesInTheTreesOrder"/>) with the sidebar's sort, grouping
    /// and pins as they are now: the pins first, or with Group by date on, the
    /// date groups Today first, the pins first in each, with no group rows. A
    /// file the tree does not show in a folder it listed follows the file that
    /// order puts before it.</summary>
    private IEnumerable<FileTreeNodeViewModel> InThePanesOrder(string folder, IEnumerable<FileTreeNodeViewModel> files)
    {
        IEnumerable<FileTreeNodeViewModel> ordered = FilesInTheTreesOrder(files, CaptureDirectoryOrdering(), _paneListedOn);
        Dictionary<string, int> places = PlacesInTheTree(folder);
        if (places.Count == 0)
        {
            return ordered;
        }

        var placed = new List<(FileTreeNodeViewModel Row, int Place, bool Follows)>();
        int last = -1;
        foreach (FileTreeNodeViewModel row in ordered)
        {
            bool shown = places.TryGetValue(row.Path, out int place);
            last = shown ? place : last;
            placed.Add((row, last, !shown));
        }

        return placed.OrderBy(item => item.Place).ThenBy(item => item.Follows).Select(item => item.Row);
    }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): the place of each note the tree
    /// shows in <paramref name="folder"/>, by its path, through its date groups
    /// when it has them; empty while the tree has not listed the
    /// folder.</summary>
    private Dictionary<string, int> PlacesInTheTree(string folder)
    {
        var places = new Dictionary<string, int>(StringComparer.Ordinal);
        IEnumerable<FileTreeNodeViewModel>? level = RootNodes;
        for (string at = string.Empty; level is not null && !string.Equals(at, folder, StringComparison.Ordinal);)
        {
            FileTreeNodeViewModel? next = level.FirstOrDefault(row => row.IsDirectory
                && (string.Equals(row.Path, folder, StringComparison.Ordinal)
                    || folder.StartsWith(row.Path + "/", StringComparison.Ordinal)));
            at = next?.Path ?? at;
            level = next?.Children;
        }

        foreach (FileTreeNodeViewModel row in (level ?? []).SelectMany(row => row.IsGroupHeader ? row.Children : Enumerable.Repeat(row, 1)))
        {
            if (row is { IsDirectory: false, IsPlaceholder: false })
            {
                _ = places.TryAdd(row.Path, places.Count);
            }
        }

        return places;
    }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): the dual pane's rows become
    /// <paramref name="desired"/> by the tree's move rule
    /// (<see cref="OrderLevel"/>). The selected row anchors first, then the
    /// row the keys are on, then the list's mark, so they keep their
    /// containers and the keys stay where they are; a mark that cannot keep
    /// its place moves, and the list lets it go without a word. A row the keys
    /// are on that the new order takes past the selected row, in either
    /// direction, does not anchor, since the list would let go of a selected
    /// row that moved: the keys' row is put back in a new container, and
    /// the pane's own landing puts the keys back on it once, as it puts them
    /// on a survivor when a relist takes their row away. The landing is named
    /// before any row leaves, as a relist names it
    /// (<see cref="ReconcileThePane"/>).</summary>
    private void OrderPaneRows(
        IReadOnlyList<FileTreeNodeViewModel> desired,
        FileTreeNodeViewModel? selection,
        FileTreeNodeViewModel? keysRow,
        FileTreeNodeViewModel? mark)
    {
        var first = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        var then = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        if (selection is not null && DualPaneFiles.Contains(selection))
        {
            _ = first.Add(selection);
        }

        if (keysRow is not null && DualPaneFiles.Contains(keysRow) && !PassesTheSelection(keysRow))
        {
            _ = first.Add(keysRow);
        }

        if (mark is not null && DualPaneFiles.Contains(mark))
        {
            _ = then.Add(mark);
        }

        HashSet<FileTreeNodeViewModel> staying = RowsThatStay(DualPaneFiles, desired, first, then);
        if (keysRow is not null && DualPaneFiles.Contains(keysRow) && !staying.Contains(keysRow))
        {
            _paneLanding = keysRow;
        }

        OrderLevel(DualPaneFiles, desired, first, then, moved: null, attachNew: null);

        bool PassesTheSelection(FileTreeNodeViewModel row)
        {
            if (selection is null || ReferenceEquals(row, selection) || !first.Contains(selection))
            {
                return false;
            }

            List<FileTreeNodeViewModel> next = [.. desired];
            return (DualPaneFiles.IndexOf(row) < DualPaneFiles.IndexOf(selection))
                != (next.IndexOf(row) < next.IndexOf(selection));
        }
    }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): a pin or an unpin of the note
    /// at <paramref name="path"/>, once the tree shows it, puts the dual pane's
    /// rows in the order the pins now give, in memory, when the pane lists the
    /// note (<see cref="ReorderThePane"/>). A pin that asks a refresh instead
    /// leaves the pane to that publication's relist
    /// (<see cref="RelistThePane"/>), which lists the pane in the same
    /// order.</summary>
    private void ReorderThePaneForPin(string path)
    {
        if (DualPaneFiles.Any(row => row is { IsPlaceholder: false, IsGroupHeader: false }
            && string.Equals(row.Path, path, StringComparison.Ordinal)))
        {
            ReorderThePane();
        }
    }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): the dual pane's rows take the
    /// order the tree now shows their folder in, if the tree has listed it,
    /// after a publication that did not relist the pane or a load that listed
    /// the folder. A folder the tree has not listed keeps the order it was
    /// listed in.</summary>
    private void FollowTheTreesOrder()
    {
        if (IsDualPaneEnabled && _paneFolder is { } folder && PlacesInTheTree(folder).Count > 0)
        {
            ReorderThePane();
        }
    }

    /// <summary>Plan 47 CB-46 (46-50b, #2110): the dual pane's rows, in
    /// memory, in the order the tree's sort, grouping and pins now give
    /// (<see cref="InThePanesOrder"/>), by the tree's move rule
    /// (<see cref="OrderPaneRows"/>); every row stays the same row, and the
    /// overflow row stays last.</summary>
    private void ReorderThePane()
    {
        List<FileTreeNodeViewModel> desired =
        [
            .. InThePanesOrder(_paneFolder ?? string.Empty, DualPaneFiles.Where(row => !row.IsPlaceholder)),
            .. DualPaneFiles.Where(row => row.IsPlaceholder),
        ];
        OrderPaneRows(
            desired,
            SelectedNode,
            KeysRowProbe?.Invoke(),
            PaneMarkProbe?.Invoke());
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): what a refresh asks its worker
    /// to read for the dual pane (<see cref="PaneFoldersToList"/>), with the
    /// pane's listing count when it asked.</summary>
    private sealed record PaneFolders(string? Relist, string? MovedTo, string? Seat, int Listing);

    /// <summary>Plan 47 CB-46 (46-50a, #2110): one folder's files as a
    /// refresh's worker read them, or the vault error the read ended
    /// in.</summary>
    private sealed record PaneListing(DirectoryLevel? Level, VaultException? Failure);

    /// <summary>Every publication reconciles the selection (codex
    /// round 3): a selection left pointing at a node the tree no longer
    /// holds made destructive verbs target whatever now lives at that path.
    /// WB-6 (#1515): the one resolver, on both publication paths, and the
    /// last selection step — after a mutation's named successor is seated,
    /// so the keys move once. With nothing selected before the publication,
    /// or the selection still in the tree, there is nothing to do. A row of
    /// the same key the publication rebuilt — its date group changed, the
    /// grouping changed, its folder was rebuilt — is re-selected silently,
    /// and the keys land on it, or on the collapsed row now holding it
    /// (<see cref="ShownRowHolding"/>). Only a row that is gone is
    /// disarmed.</summary>
    /// <remarks>W7-7 PR 7 (#1252, R-9 over R-5), codex's merge-delta check
    /// (finding 1): a selected row that VANISHED — deleted or moved outside
    /// Slate, published by a rescan — took the keys with it, and WPF strands
    /// them on the window when the focused row unloads. The disarm raises the
    /// guarded tree restore (<see cref="TreeSelectionRestored"/>) with the row
    /// to land on: the nearest one that survived
    /// (<see cref="NearestSurvivor"/>), focused without selecting it — R-5's
    /// focus-without-select, since a selection would open the note.</remarks>
    /// <param name="place">The sidebar's selection's place, read before the
    /// publication.</param>
    /// <param name="treeRow">The tree's own selected row's place when it is
    /// not the sidebar's selection (Codex round 1): a delete let go of the
    /// selection before its refresh, or the dual pane holds it. Gone, that
    /// row hands the keys to its nearest survivor, and the selection is left
    /// as it is.</param>
    /// <param name="keysRow">Plan 47 CB-40 (#1669, D4): the place of the tree
    /// row the keys were on, selected or not; null when they were not on one.
    /// When it is neither the selection nor the tree's own row, and it moved,
    /// was rebuilt or is gone, the keys land on it, its rebuilt row (or the
    /// collapsed row holding it) or its nearest survivor, in place of the
    /// selection's landing. A rebuilt selection's re-seat is still the
    /// publication's one landing (the owner's B, 2026-11-29: "Follow the
    /// selected note").</param>
    /// <param name="listRowFile">Plan 47 CB-40 (D2 (c)): whether the index
    /// holds the file of the list's row that held the selection when the
    /// refresh was asked for.</param>
    /// <param name="moved">Plan 47 CB-40: the kept rows the publication
    /// moved.</param>
    private void ReconcileSelectionAfterPublication(
        SelectionPlace? place,
        SelectionPlace? treeRow,
        SelectionPlace? keysRow,
        ListRowFile? listRowFile,
        IReadOnlySet<FileTreeNodeViewModel> moved)
    {
        (bool Lands, FileTreeNodeViewModel? Row) keysLanding =
            keysRow is not null
            && !ReferenceEquals(keysRow.Row, place?.Row)
            && !ReferenceEquals(keysRow.Row, treeRow?.Row)
                ? LandingForTheKeysRow(keysRow, moved)
                : default;
        if (place is not null && !(SelectedNode is { } current && InTree(current)))
        {
            if (!place.InTree)
            {
                // Plan 47 CB-40 (#1669, D2): a selection that was not a tree
                // row when the publication began (a list's row: a dual-pane
                // row, a filter result; or a placeholder a folder's own load
                // has since replaced) keeps its provenance: the publication
                // never moves it onto the tree, on either half, so neither the
                // tree's selection, the keys nor what the File actions act on
                // moves with it. WB-6's S2 re-bound it by path, and the next
                // publication read it as a tree row (Codex round 3). A list's
                // row lets go, silently, only when its file is gone. Plan 47
                // CB-46 (#1955, 7287169201.1): a placeholder that neither list
                // holds has no file to look up, so it lets go here too,
                // silently, or it would be kept indefinitely. It is a
                // "Loading…" row its folder's own load replaced while the
                // recycling panel held no container for the folder: with the
                // folder's row shown, WPF itself moves the selection to the
                // folder (TreeViewItem.OnItemsChanged). Only the sidebar's
                // half lets go here. WPF's TreeView.SelectedItem still names
                // the row, through a container no tree level shows, and a
                // root row leaving, in this publication or a later one, makes
                // WPF select the tree's first row when that row has a
                // container (TreeView.OnItemsChanged), and the sidebar takes
                // it as the reader's selection, before this step runs or after
                // it let go.
                if (ReferenceEquals(SelectedNode, place.Row)
                    && ((listRowFile is { Indexed: false } file
                            && string.Equals(file.Path, place.SelectedPath, StringComparison.Ordinal))
                        || (place.Row.IsPlaceholder && !IsListRow(place.Row)))
                    && SetField(ref _selectedNode, null, nameof(SelectedNode)))
                {
                    RaiseCommandStates();
                }
            }
            else if (RowWithKey(RootNodes, place.SelectedKey, string.Empty) is { } replacement)
            {
                // A row of the same key the publication rebuilt is re-seated
                // silently. When the tree shows it, it is the publication's one
                // landing (CB-40, D4 (d) 1): WPF focuses the container it
                // selects while the keys are in the tree, from whichever row
                // they were on. Hidden in a collapsed group or folder, it takes
                // no keys, so a keys' row that moved, was rebuilt or is gone
                // lands them instead (the diff red team's Minor 1). Plan 47
                // CB-46 (#1955, 7287169201.2; the round-2 red team's N1): a row
                // a filter run's hand-off seated stays the hand-off's seat on
                // its rebuilt row, so the note still comes back to the list.
                if (ReferenceEquals(_handedOffSeat, place.Row))
                {
                    _handedOffSeat = replacement;
                }

                SelectSilently(replacement, reseatOf: place.SelectedPath);
                FileTreeNodeViewModel holder = ShownRowHolding(replacement, RootNodes);
                RecordSelectionLanding(ReferenceEquals(holder, replacement) || !keysLanding.Lands ? holder : keysLanding.Row);
                return;
            }
            else
            {
                if (SetField(ref _selectedNode, null, nameof(SelectedNode)))
                {
                    RaiseCommandStates();
                }

                if (!keysLanding.Lands)
                {
                    FileTreeNodeViewModel? survivor = NearestSurvivor(place);
                    if (survivor is not null || treeRow is null)
                    {
                        RecordSelectionLanding(survivor);
                        return;
                    }
                }
            }
        }

        if (keysLanding.Lands)
        {
            RecordSelectionLanding(keysLanding.Row);
            return;
        }

        // The tree's own row, when it was not the selection: a row of the
        // same key the publication rebuilt takes the keys (unselected — the
        // selection is the list's; the owner's A, 2026-11-29: "Leave it
        // unselected"), else its nearest survivor does.
        if (treeRow is not null && !InTree(treeRow.Row))
        {
            RecordSelectionLanding(
                RowWithKey(RootNodes, treeRow.SelectedKey, string.Empty) is { } rebuilt
                    ? ShownRowHolding(rebuilt, RootNodes)
                    : NearestSurvivor(treeRow));
        }
    }

    /// <summary>Plan 47 CB-40 (#1669, D4 (d)): where the keys land when the
    /// row they were on is neither selection. A row the publication kept in
    /// place lands nothing (<c>Lands</c> false): its container, and the keys
    /// on it, stayed. One it kept but moved, or that sits in a folder it moved,
    /// lands them on itself; one it rebuilt, on its rebuilt row or the
    /// collapsed row holding it; one that is gone, on its nearest survivor,
    /// else (null) the tree's own landing. The window lands them only while
    /// they are on a row the publication removed, so a named successor or a
    /// Reveal's seat that took them earlier in the publication wins.</summary>
    private (bool Lands, FileTreeNodeViewModel? Row) LandingForTheKeysRow(
        SelectionPlace keysRow,
        IReadOnlySet<FileTreeNodeViewModel> moved)
    {
        if (InTree(keysRow.Row))
        {
            return RowAndFoldersOf(keysRow.Row).Overlaps(moved)
                ? (true, ShownRowHolding(keysRow.Row, RootNodes))
                : default;
        }

        return RowWithKey(RootNodes, keysRow.SelectedKey, string.Empty) is { } rebuilt
            ? (true, ShownRowHolding(rebuilt, RootNodes))
            : (true, NearestSurvivor(keysRow));
    }

    private bool InTree(FileTreeNodeViewModel row) =>
        Flatten(RootNodes).Any(node => ReferenceEquals(node, row));

    /// <summary>Records where the keys go after a publication moved the
    /// selected row — <paramref name="landing"/>, or the tree's own landing
    /// for null — and raises the tree's restore once. The window lands them
    /// there only when they were on a row the publication removed.</summary>
    private void RecordSelectionLanding(FileTreeNodeViewModel? landing)
    {
        _vanishedSelection = new VanishedSelection(landing);
        TreeSelectionRestored?.Invoke();
    }

    /// <summary>WB-6: the selected row's place, read before a publication
    /// moves anything — its key and path, and the keys of the rows its keys
    /// would land on if it is gone, nearest first: its next siblings in
    /// order, then its previous ones nearest first, then its parent, and the
    /// same around the parent, up to the root.</summary>
    /// <param name="InTree">Whether the published tree held the row: a
    /// list's row (the filter results, the dual pane) has no place in
    /// it.</param>
    private sealed record SelectionPlace(
        FileTreeNodeViewModel Row,
        string SelectedKey,
        string SelectedPath,
        IReadOnlyList<string> CandidateKeys,
        bool InTree);

    /// <summary><paramref name="selected"/>'s <see cref="SelectionPlace"/> in
    /// the published tree; null with nothing selected.</summary>
    private SelectionPlace? SnapshotSelectionPlace(FileTreeNodeViewModel? selected)
    {
        if (selected is null)
        {
            return null;
        }

        var ancestry = new List<(IList<FileTreeNodeViewModel> Level, FileTreeNodeViewModel Row, string FolderPath)>();
        if (!Find(RootNodes, string.Empty))
        {
            return new SelectionPlace(selected, RowKey(selected, string.Empty), selected.Path, [], InTree: false);
        }

        var candidates = new List<string>();
        for (int depth = ancestry.Count - 1; depth >= 0; depth--)
        {
            (IList<FileTreeNodeViewModel> level, FileTreeNodeViewModel row, string folderPath) = ancestry[depth];
            int index = level.IndexOf(row);
            foreach (FileTreeNodeViewModel sibling in level.Skip(index + 1).Concat(level.Take(index).Reverse()))
            {
                if (!sibling.IsPlaceholder)
                {
                    candidates.Add(RowKey(sibling, folderPath));
                }
            }

            if (depth > 0)
            {
                candidates.Add(RowKey(ancestry[depth - 1].Row, ancestry[depth - 1].FolderPath));
            }
        }

        (_, FileTreeNodeViewModel self, string selfFolder) = ancestry[^1];
        return new SelectionPlace(selected, RowKey(self, selfFolder), selected.Path, candidates, InTree: true);

        bool Find(IList<FileTreeNodeViewModel> level, string folderPath)
        {
            foreach (FileTreeNodeViewModel row in level)
            {
                ancestry.Add((level, row, folderPath));
                if (ReferenceEquals(row, selected) || Find(row.Children, row.IsDirectory ? row.Path : folderPath))
                {
                    return true;
                }

                ancestry.RemoveAt(ancestry.Count - 1);
            }

            return false;
        }
    }

    /// <summary>WB-6: a row's key across the whole tree — a file's or a
    /// folder's path; a date group's header, whose path is empty, by the
    /// folder it is in (<paramref name="folderPath"/>, empty at the root) and
    /// its label, as the reconcile keys it within its level; a placeholder
    /// (the loading, error and overflow rows) by its folder and its text, so
    /// a selected one is re-seated on its fresh row (the red team's L3). A
    /// placeholder is never a candidate for the keys.</summary>
    private static string RowKey(FileTreeNodeViewModel row, string folderPath) => row switch
    {
        { IsPlaceholder: true } => folderPath + "\u0000placeholder:" + row.Name,
        { IsGroupHeader: true } => folderPath + LevelKey(row),
        _ => row.Path,
    };

    /// <summary>The row anywhere in the tree, shown or not, whose
    /// <see cref="RowKey"/> is <paramref name="key"/>.</summary>
    private static FileTreeNodeViewModel? RowWithKey(
        IEnumerable<FileTreeNodeViewModel> level,
        string key,
        string folderPath)
    {
        foreach (FileTreeNodeViewModel row in level)
        {
            if (RowKey(row, folderPath) == key)
            {
                return row;
            }

            if (RowWithKey(row.Children, key, row.IsDirectory ? row.Path : folderPath) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>The row the reader sees holding <paramref name="row"/>: the
    /// outermost collapsed row above it, or the row itself when every
    /// ancestor is open. A note that moved into a date group the reader
    /// collapsed lands the keys on that group's header, and the group stays
    /// collapsed.</summary>
    private static FileTreeNodeViewModel ShownRowHolding(
        FileTreeNodeViewModel row,
        IEnumerable<FileTreeNodeViewModel> roots)
    {
        var path = new List<FileTreeNodeViewModel>();
        if (!PathTo(roots, row, path))
        {
            return row;
        }

        return path.Take(path.Count - 1).FirstOrDefault(ancestor => !ancestor.IsExpanded) ?? row;

        static bool PathTo(
            IEnumerable<FileTreeNodeViewModel> level,
            FileTreeNodeViewModel target,
            List<FileTreeNodeViewModel> path)
        {
            foreach (FileTreeNodeViewModel node in level)
            {
                path.Add(node);
                if (ReferenceEquals(node, target) || PathTo(node.Children, target, path))
                {
                    return true;
                }

                path.RemoveAt(path.Count - 1);
            }

            return false;
        }
    }

    /// <summary>A selected row a publication removed or rebuilt, and the row
    /// its keys land on — null for the tree's own landing (its first row, or
    /// the empty tree, the region's stop). A mutation's named successor
    /// (<paramref name="Successor"/>) takes the keys wherever they are in the
    /// tree; any other landing only when they were on a row the publication
    /// removed.</summary>
    /// <param name="Reveal">Plan 47 CB-39: a Reveal's row, landed before it is
    /// selected; it takes the keys from wherever they are outside a modal
    /// surface.</param>
    /// <param name="RevealAsked">Plan 47 CB-39: not a landing but a Reveal's
    /// gesture asking where the keys are. The window lands nothing and answers
    /// in <see cref="Place"/>.</param>
    /// <param name="LateReveal">Plan 47 CB-39: not a landing but a question
    /// from a Reveal that seats after its gesture's own turn. The window lands
    /// nothing and answers in <see cref="Answer"/>.</param>
    /// <param name="GesturePlace">The place the window recorded at that
    /// Reveal's gesture.</param>
    internal sealed record VanishedSelection(
        FileTreeNodeViewModel? Survivor,
        bool Successor = false,
        bool Reveal = false,
        bool RevealAsked = false,
        bool LateReveal = false,
        object? GesturePlace = null)
    {
        /// <summary>Plan 47 CB-39: the window's answer to a Reveal's gesture:
        /// where the keys are, as a place it can compare later.</summary>
        public object? Place { get; set; }

        /// <summary>Plan 47 CB-39: the window's answer to a late
        /// Reveal.</summary>
        public LateRevealAnswer Answer { get; set; }
    }

    /// <summary>Plan 47 CB-39: where a Reveal seating after its gesture's own
    /// turn may put the keys.</summary>
    internal enum LateRevealAnswer
    {
        /// <summary>The keys are where the gesture left them, stranded, or in
        /// the Files tree: the seat lands them, opens and speaks.</summary>
        Land,

        /// <summary>The keys are the reader's elsewhere, or Files is hidden:
        /// the row is selected silently.</summary>
        SelectSilently,

        /// <summary>The keys are in the Files pane's fields, lists or buttons:
        /// the wait ends, and nothing changes.</summary>
        End,
    }

    private VanishedSelection? _vanishedSelection;

    /// <summary>The last publication's vanished selection, taken once — by
    /// the window's restore, which lands the keys there only when they were
    /// on a row that publication removed. The next publication drops one
    /// nobody took.</summary>
    internal VanishedSelection? TakeVanishedSelection()
    {
        VanishedSelection? taken = _vanishedSelection;
        _vanishedSelection = null;
        return taken;
    }

    /// <summary>The published row nearest the selected row's place, read
    /// before the publication (<paramref name="place"/>): its next siblings
    /// in order, then its previous ones nearest first, then its parent — and,
    /// when none of those survived either, the parent's own nearest survivor.
    /// Matched by <see cref="RowKey"/>, and only a row the published tree
    /// SHOWS (every ancestor expanded) — one under a collapsed folder or
    /// group cannot take the keys. A surviving date group's header can
    /// (WB-6): under Group by date a row's parent is its group. Null when
    /// nothing survived.</summary>
    private FileTreeNodeViewModel? NearestSurvivor(SelectionPlace place)
    {
        var shown = new Dictionary<string, FileTreeNodeViewModel>(StringComparer.Ordinal);
        Collect(RootNodes, string.Empty);
        foreach (string key in place.CandidateKeys)
        {
            if (shown.TryGetValue(key, out FileTreeNodeViewModel? survivor))
            {
                return survivor;
            }
        }

        return null;

        void Collect(IEnumerable<FileTreeNodeViewModel> level, string folderPath)
        {
            foreach (FileTreeNodeViewModel row in level)
            {
                if (!row.IsPlaceholder)
                {
                    _ = shown.TryAdd(RowKey(row, folderPath), row);
                }

                if (row.IsExpanded)
                {
                    Collect(row.Children, row.IsDirectory ? row.Path : folderPath);
                }
            }
        }
    }

    /// <summary>Consumed at tree publication: select the created node
    /// and raise the hand-off. A node the refresh did not materialize
    /// (a collapsed deep parent) drops the arm — the create already
    /// spoke and opened; only the rename hand-off degrades.</summary>
    private void ConsumePendingRenameArm()
    {
        if (_pendingRenameArmPath is not string pending)
        {
            return;
        }

        // Plan 47 CB-46 PR 46-21b (#2094): an open from elsewhere is asked and
        // not answered (its gate's dialog runs a modal loop): the arm waits for
        // its answer, which drops it or runs it (OpenAnsweredInTheWorkspace).
        if (HoldsRowsForAnOpen)
        {
            _rowHeldForAnOpen = true;
            return;
        }

        _pendingRenameArmPath = null;
        FileTreeNodeViewModel? created = Flatten(RootNodes)
            .FirstOrDefault(node => node.Path == pending);
        if (created is null)
        {
            // The node did not materialize (a collapsed deep parent):
            // the rename hand-off degrades, but the keyboard user must
            // not stay stranded on a discarded container
            // (verification 3).
            TreeSelectionRestored?.Invoke();
            return;
        }

        SelectOnBothHalves(created);
        // Plan 47 CB-46 (#1955): as a seat, the
        // new row is chosen unless the reader chose a row after the create.
        KeysGoBackToTheSeatedRow(created);
        InlineRenameRequested?.Invoke();
    }

    /// <summary>WB-6 (Codex round 1): a mutation's or a surface's named row
    /// takes the selection through the setter — it opens and announces as a
    /// selection does, and every other selected tree row lets go of it (S1)
    /// — and on both halves.</summary>
    private void SelectOnBothHalves(FileTreeNodeViewModel node)
    {
        // Plan 47 CB-39: the sidebar's own seat, not the reader's selection.
        bool outer = _seatingOwnSelection;
        _seatingOwnSelection = true;
        try
        {
            SelectedNode = node;
            node.IsSelected = true;
        }
        finally
        {
            _seatingOwnSelection = outer;
        }
    }

    // ---- The Move-To picker (F4) ---------------------------------

    private MoveToPickerViewModel? _moveToSheet;

    /// <summary>The Move-To picker sheet, or null when closed. The
    /// window observes this for present/dismiss (the template-sheet
    /// shape) and the modal-surface state reads it.</summary>
    public MoveToPickerViewModel? MoveToSheet
    {
        get => _moveToSheet;
        private set
        {
            if (ReferenceEquals(_moveToSheet, value)) { return; }
            CancelMoveToLoading();
            // Plan 47 CB-17b (#1866, D5): the sheet closes before its picker is retired, so
            // its Cancel has left the screen, and its command binding with it, before the
            // retired picker turns that command off; it never goes off under the keys.
            MoveToPickerViewModel? retiring = _moveToSheet;
            SetField(ref _moveToSheet, value);
            retiring?.Retire();
        }
    }

    /// <summary>The window's modal admission seam (T9's shape):
    /// consulted BEFORE presenting, so the sheet never opens beneath a
    /// higher surface. Null (headless tests) admits.</summary>
    internal Func<bool>? MoveToOpenAdmission { get; set; }

    /// <summary>F4: open the picker for the batch-checked items, or
    /// the tree selection when no checks are active (the CanExecute
    /// defect this retires: the verb was dead without both checks and
    /// a typed destination).</summary>
    internal void OpenMoveTo()
    {
        StructuralBatchItem[] items = MoveTargets();
        if (items.Length == 0)
        {
            return;
        }

        if (SessionShutdownStarted || MoveToSheet is not null
            || MoveToOpenAdmission?.Invoke() == false)
        {
            return;
        }

        // Plan 47 CB-39: opening Move To is the reader's gesture on the
        // selected (or checked) rows, a newer intent that names no row, as F2
        // and an open are: a Reveal still waiting ends, so it never seats
        // under the sheet or after it. The selection stays: it is the move's
        // own subject, and a confirm's request names the moved row with a
        // newer number.
        _ = StateIntentNamingNoRow();

        var illegalParents = new HashSet<string>(
            items.Select(item => ParentPath(item.Path)), StringComparer.Ordinal);
        string[] movingFolders = [.. items
            .Where(item => item.IsDirectory)
            .Select(item => item.Path)];
        var knownFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var illegalParentsTyped = new HashSet<string>(
            illegalParents, StringComparer.OrdinalIgnoreCase);
        bool IsLegal(string folder) => !illegalParents.Contains(folder)
            && !movingFolders.Any(moving => folder == moving
                || folder.StartsWith(moving + "/", StringComparison.Ordinal));

        // Red team (correctness 4): the typed New Folder path obeys
        // the SAME legality the folder list does — an item's current
        // parent, a moving folder's own subtree, and any KNOWN folder
        // (the legal ones are picked as rows; the filtered-illegal
        // ones must not resurface as a "create" that refuses typed).
        // Every arm is case-INSENSITIVE against user-typed text
        // (verification 5): "Docs/archive" under moving folder "docs"
        // is the same subtree on this filesystem.
        bool NewFolderPathAllowed(string typed) =>
            !knownFolders.Contains(typed)
            && !illegalParentsTyped.Contains(typed)
            && !movingFolders.Any(moving =>
                string.Equals(typed, moving, StringComparison.OrdinalIgnoreCase)
                || typed.StartsWith(
                    moving + "/", StringComparison.OrdinalIgnoreCase));

        string noun = items.Length == 1
            ? System.IO.Path.GetFileName(items[0].Path)
            : $"{items.Length:N0} items";
        MoveToPickerViewModel? picker = null;
        picker = new MoveToPickerViewModel(
            [],
            rootIsLegal: !illegalParents.Contains(string.Empty),
            itemNoun: noun,
            confirmed: destination => ExecuteMoveTo(items, destination),
            createAndMove: path => CreateFolderThenMove(items, path),
            cancelled: () => { if (ReferenceEquals(MoveToSheet, picker)) { MoveToSheet = null; } },
            newFolderPathAllowed: NewFolderPathAllowed,
            announce: _announce,
            loading: true,
            retry: () => StartMoveToLoading(picker!, knownFolders, IsLegal),
            ownsPresentation: () => OwnsMoveToPresentation(picker!));
        MoveToSheet = picker;
        StartMoveToLoading(picker, knownFolders, IsLegal);
        // W0.5-3 residue: Move-To presentation copy.
        _announce(new A11yEvent.HostComposed(
            $"Move {noun}: loading destination folders. Escape to cancel.", A11yPriority.Medium));
    }

    /// <summary>Batch checks win; otherwise the tree selection (F4's
    /// unified targeting).</summary>
    private StructuralBatchItem[] MoveTargets()
    {
        StructuralBatchItem[] batch = SelectedBatchItems();
        if (batch.Length > 0)
        {
            return batch;
        }

        return SelectedNode is { IsPlaceholder: false, IsGroupHeader: false } node
            ? [new StructuralBatchItem(node.Path, node.IsDirectory)]
            : [];
    }

    /// <summary>F4 execution: one item rides the single-entry FFIs
    /// with report consumption; multiple ride <c>BatchMove</c> with
    /// its one summary. Destination "" speaks "vault root".</summary>
    private void ExecuteMoveTo(StructuralBatchItem[] items, string destination)
    {
        // Plan 47 CB-46, 46-51b (#2190): before the sheet closes, so a refusal
        // during a change keeps it open on its row.
        if (TryReportStructuralChangeBusy())
        {
            return;
        }

        BeginStructuralResult();
        // Plan 47 CB-39: the confirm is the move's gesture, and it takes the
        // move's own number before the sheet closes. The window's focus return,
        // queued at the close, holds this number, so the move's request, which
        // names its row with it, leaves the return running; an intent taken
        // after the close is newer, and the return gives way to it.
        long moveIntent = StateIntentNamingNoRow();
        MoveToSheet = null;
        if (items.Length == 1)
        {
            StructuralBatchItem single = items[0];
            using IDisposable structuralChange = BeginStructuralChange();
            string leaf = System.IO.Path.GetFileName(single.Path);
            string movedPath = CombineVaultPath(destination, leaf);
            // Identity captured BEFORE the forward op (codex round 3).
            StructuralIdentity? identity = null;
            // #1435: journaled durably before core can commit the move.
            Guid? journalEntry = null;
            try
            {
                StructuralReport? report = null;
                if (!TryRunSessionWork(() =>
                {
                    identity = TryCaptureStructuralIdentity(single.Path, includeFolderNote: false);
                    journalEntry = JournalBeforeStructuralCommit(
                        [new SidebarJournalRename(single.Path, movedPath, single.IsDirectory)]);
                    report = single.IsDirectory
                        ? _session.MoveFolder(single.Path, destination)
                        : _session.MoveFile(single.Path, destination);
                }) || report is null)
                {
                    return;
                }

                JournalStructuralCommitted(
                    journalEntry, CommittedMove(report, single.Path, movedPath, single.IsDirectory));
                int rewritten = ConsumeStructuralReport(report);
                TransformStoredPaths(single.Path, movedPath, single.IsDirectory, deleted: false);
                CorrectStoredPathsFromReport(report, single.Path, movedPath);
                StoredPathsFollowed(journalEntry);
                PushIdentityCheckedStep(new StructuralUndoStep(
                    StructuralUndoKind.Move,
                    Path: movedPath,
                    Argument: ParentPath(single.Path),
                    single.IsDirectory,
                    Noun: leaf,
                    Identity: identity));
                string destLeaf = destination.Length == 0
                    ? "vault root"
                    : System.IO.Path.GetFileName(destination.TrimEnd('/'));
                NoteWhereThePaneFolderMoved(single.Path, movedPath, single.IsDirectory);
                RequestSelectionAt(movedPath, moveIntent);
                Refresh();
                ReportMutationResult(WithLinksSuffix(
                    $"Moved {leaf} to {destLeaf}.", rewritten));
            }
            catch (VaultException exception)
            {
                JournalStructuralFailed(journalEntry, exception);
                // A create-then-move whose move half refused must not
                // leave the created folder invisible until the next
                // organic refresh (red team, correctness 4) — and the
                // failure leg reconciles focus too (verification 2).
                // The failure reports AFTER Refresh so its reason
                // survives the "Loading files…" write.
                RequestSelectionAt(null, moveIntent);
                Refresh();
                ReportFailure($"Move failed: {FailureDetail.Of(exception)}");
            }

            return;
        }

        BatchMove(items, destination, moveIntent);
    }

    /// <summary>The "New Folder…" row (F4): create the typed folder,
    /// then move — one user gesture, two core ops. A create failure
    /// keeps the sheet open with the reason, so the gesture can be
    /// corrected in place.</summary>
    private void CreateFolderThenMove(StructuralBatchItem[] items, string folderPath)
    {
        // Plan 47 CB-46, 46-51b (#2190): before the folder is made, so a refusal
        // during a change makes nothing and keeps the sheet open.
        if (TryReportStructuralChangeBusy())
        {
            return;
        }

        try
        {
            StructuralReport? report = null;
            if (!TryRunSessionWork(() => report = _session.CreateFolder(folderPath)))
            {
                return;
            }

            if (report is not null)
            {
                _ = ConsumeStructuralReport(report);
            }
        }
        catch (VaultException exception)
        {
            ReportFailure($"Could not create folder {folderPath}: {FailureDetail.Of(exception)}");
            return;
        }

        // F10: a create is a history barrier here exactly as the
        // standalone verb is (red team, correctness 5).
        StructuralHistoryBarrier();
        ExecuteMoveTo(items, folderPath);
    }

    /// <summary>The F6 confirmation seam — the History seam pattern:
    /// callers stage only the title and message; the destructive
    /// button label is PINNED here ("Move to the Recycle Bin" /
    /// "Cancel"), and the dialog focuses Cancel with no default
    /// button, so bare Enter never confirms. Supersedes the bare
    /// message-only <c>_confirmDestructive</c> for the trash
    /// verbs.</summary>
    internal Func<(string Title, string Message), bool> ConfirmRecycle { get; set; } =
        request => HistoryConfirmationDialog.Confirm(
            request.Title, request.Message,
            confirmLabel: RecycleBinCopy.ActionLabel);

    /// <summary>F5: mac's Finder-parity duplicate — no new FFI, a
    /// <c>ReadText</c> + <c>CreateExclusive</c> loop advancing on
    /// typed <c>DestinationExists</c> (bounded at 200 candidates).
    /// Files only: a folder selection announces the canonical
    /// <c>DuplicateFilesOnly</c> — consumed here for the first time
    /// on Windows. A duplicate is a history BARRIER (mac's rule for
    /// creates).</summary>
    internal void DuplicateSelected()
    {
        if (SelectedNode is not FileTreeNodeViewModel node)
        {
            return;
        }

        if (node.IsDirectory)
        {
            Status = "Duplicate applies to files only.";
            _announce(new A11yEvent.DuplicateFilesOnly());
            return;
        }

        try
        {
            if (!TryRunSessionWork(() => _session.ReadText(node.Path), out string? text)
                || text is null)
            {
                return;
            }

            string? created = null;
            string? caveat = null;
            foreach (string candidate in DuplicateCandidates(node.Path))
            {
                try
                {
                    // #1123: a post-publish failure is a LANDED copy —
                    // never the namer's advance signal.
                    if (!TryRunSessionWork(
                        () => CreateOutcomes.CreateReporting(
                            _session, candidate, text, LeafName(candidate)),
                        out caveat))
                    {
                        return;
                    }

                    created = candidate;
                    break;
                }
                catch (VaultException.DestinationExists)
                {
                    // The namer's advance signal — typed, never a
                    // pre-check (F1's CreateExclusive rule).
                }
            }

            if (created is null)
            {
                ReportFailure(
                    $"Could not duplicate {node.DisplayName}: no free name.");
                return;
            }

            StructuralHistoryBarrier();
            // Selection lands on the copy (Finder's shape), and focus
            // reconciles (verification 3); the sentence reports AFTER
            // Refresh so it survives the "Loading files…" write. A
            // landed-but-unindexed copy has no node to land on yet.
            if (caveat is null)
            {
                RequestSelectionAt(created);
            }
            else
            {
                // Plan 47 CB-39: a duplicate that names no row is still a
                // gesture, newer than a waiting Reveal.
                _ = StateIntentNamingNoRow();
            }

            Refresh();
            ReportResult(
                $"Duplicated {node.DisplayName} as {LeafName(created)}.");
            if (caveat is not null)
            {
                // Queued after the created sentence, never over it (#2005).
                ReportResult(caveat);
            }
        }
        catch (VaultException exception)
        {
            ReportFailure(
                $"Could not duplicate {node.DisplayName}: {FailureDetail.Of(exception)}");
        }
    }

    /// <summary>mac's Finder-parity namer (AppState.duplicateName,
    /// verbatim semantics): strip an existing <c>" copy"</c>/<c>"
    /// copy N"</c> suffix from the stem, then walk <c>{base} copy</c>,
    /// <c>{base} copy 2</c>, <c>{base} copy 3</c>, … — the LOWEST
    /// free name wins (the source itself occupies its own slot and
    /// advances the walk via typed <c>DestinationExists</c>, which is
    /// mac's taken-names set translated to core's exclusive
    /// create).</summary>
    internal static IEnumerable<string> DuplicateCandidates(string sourcePath)
    {
        string parent = ParentPath(sourcePath);
        string leaf = LeafName(sourcePath);
        int dot = leaf.LastIndexOf('.');
        string stem = dot > 0 ? leaf[..dot] : leaf;
        string extension = dot > 0 ? leaf[dot..] : string.Empty;

        if (stem.EndsWith(" copy", StringComparison.Ordinal))
        {
            stem = stem[..^" copy".Length];
        }
        else
        {
            Match numbered = Regex.Match(stem, @" copy \d+$");
            if (numbered.Success)
            {
                stem = stem[..numbered.Index];
            }
        }

        for (int i = 0; i < 200; i++)
        {
            string candidateStem = i == 0 ? $"{stem} copy" : $"{stem} copy {i + 1}";
            yield return CombineVaultPath(parent, candidateStem + extension);
        }
    }

    /// <summary>F7: copy the VAULT-RELATIVE path (mac's semantics —
    /// the tree path string) through the copy seam; the CopyWikilink
    /// pattern with the canonical <c>SelectionCopied</c>.</summary>
    internal void CopyPathSelected()
    {
        if (SelectedNode is not FileTreeNodeViewModel node)
        {
            return;
        }

        _copyText(node.Path);
        ReportResult($"Copied path for {node.DisplayName}.");
        _announce(new A11yEvent.SelectionCopied());
    }

    /// <summary>F8: "Reveal in File Explorer" (FD-5 records the label
    /// divergence from mac's "Reveal in Finder").</summary>
    internal void RevealSelected()
    {
        if (SelectedNode is not FileTreeNodeViewModel node)
        {
            return;
        }

        if (_vaultRoot is not string vaultRoot)
        {
            return;
        }

        string absolute = AbsoluteVaultPath(vaultRoot, node.Path);
        if (RevealRequested is { } reveal)
        {
            reveal(absolute);
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            "explorer.exe", $"/select,\"{absolute}\"")
        {
            UseShellExecute = false,
        });
    }

    private static string LeafName(string vaultPath)
    {
        int slash = vaultPath.LastIndexOf('/');
        return slash >= 0 ? vaultPath[(slash + 1)..] : vaultPath;
    }

    private static string AbsoluteVaultPath(string vaultRoot, string vaultRelative) =>
        System.IO.Path.Combine(
            vaultRoot, vaultRelative.Replace('/', System.IO.Path.DirectorySeparatorChar));

    private void AnnounceUndoResidue(string message)
    {
        Status = message;
        // W0.5-3 residue: structural undo announcements (mac's #871
        // strings are host-composed there too — F11).
        _announce(new A11yEvent.HostComposed(message, A11yPriority.Medium));
    }
}
