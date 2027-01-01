// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// W4-7 (#739): the history coordinator — the mac AppState+History
/// twin. The HistoryViewModel owns the data; THIS layer owns the
/// flows that touch tabs, dialogs, and announcements: reveal
/// (contract H11), restore (H7), Restore As… (H9), deleted-file
/// recovery (H10), the since-open preference mirror (H8), and the
/// compaction-failure relay (H13). Every write goes through core
/// (HINV-7) and runs off the dispatcher (HINV-6).
/// </summary>
internal sealed partial class WorkspaceViewModel
{
    /// <summary>PUBLIC, not internal: the leaf body's
    /// Model="{Binding History}" resolves through WPF reflection,
    /// which only sees public properties — an internal property
    /// fails SILENTLY and the surface renders nothing (the recorded
    /// W4-4 lesson; caught by the journey's first live run).</summary>
    public HistoryViewModel History { get; }

    /// <summary>Injectable confirmation/refusal dialogs (the W4-4/W4-6
    /// seam pattern): production shows dialogs; facts inject. The
    /// confirmation's buttons are the PINNED "Cancel" / "Restore"
    /// (contract H7 — the mac alert's roles), which MessageBox cannot
    /// label, hence the dedicated dialog.</summary>
    internal Func<string, bool> HistoryRestoreConfirmation { get; set; } =
        message => HistoryConfirmationDialog.Confirm(
            "Restore version?", message, confirmLabel: "Restore");

    /// <summary>(title, message) — the titles are mac's: "Restore
    /// failed" for the restore flow, "Can't restore" for recovery and
    /// Restore As… failures. The shell installs the owned alert
    /// (<see cref="ShowHistoryAlert"/>); outside a shell there is no window
    /// to own a box, so none is shown (#1275, contract 28 I11: an ownerless
    /// box would not disable the shell, and the palette's seal would not see
    /// it).</summary>
    internal Action<string, string> HistoryAlert { get; set; } = (_, _) => { };

    /// <summary>The history alert as a message box owned by
    /// <paramref name="owner"/> — the shell, which installs it (#1275), so
    /// the box disables it.</summary>
    internal static void ShowHistoryAlert(System.Windows.Window owner, string title, string message) =>
        _ = System.Windows.MessageBox.Show(
            owner,
            message,
            title,
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Warning);

    /// <summary>The surface's action seams, installed once (the Bases
    /// InstallBaseDocumentSeams pattern) — called from the workspace
    /// ctor right after History is constructed.</summary>
    internal void InstallHistorySeams()
    {
        History.RestoreFromSurface = RequestRestoreVersion;
        History.RestoreAsFromSurface = CommitRestoreAsVersion;
        History.RecoverFromSurface = RecoverDeletedFile;
        History.RecoverAsFromSurface = CommitRestoreAsDeleted;
    }

    /// <summary>Plan 47 CB-46 (46-22): set while <see cref="ShowHistoryPanel"/>
    /// sets the leaf, so the leaf setter's line stays silent.</summary>
    private bool _showingHistoryPanel;

    /// <summary>slate.history.showPanel (contract H11): un-hide the
    /// pane, activate the leaf, announce the canonical event ONLY on
    /// an actual switch (the mac rule), and move focus to the
    /// right-pane boundary. Plan 47 CB-46 (46-22): the setter's generic
    /// LeafPanelShown renders the same "History panel.", so it stays
    /// silent here; a switch said the line twice.</summary>
    public void ShowHistoryPanel()
    {
        WorkspaceLeafOption leaf = Leaves.First(
            option => string.Equals(option.Id, "history", StringComparison.Ordinal));
        bool switching = !string.Equals(
            ActiveLeaf?.Id, "history", StringComparison.Ordinal);
        if (!IsRightPaneVisible)
        {
            IsRightPaneVisible = true;
        }
        _showingHistoryPanel = true;
        try
        {
            ActiveLeaf = leaf;
        }
        finally
        {
            _showingHistoryPanel = false;
        }
        if (switching)
        {
            _announce(new A11yEvent.HistoryPanelShown());
        }
        else
        {
            // The reveal refresh is idempotent (H11): a switch rode
            // the ActiveLeaf setter's history hook; a re-invoke on the
            // already-active leaf refreshes here.
            RefreshRevealedHistory();
        }
        FocusBoundaryRequested?.Invoke(this, WorkspaceFocusBoundary.RightPane);
        // W6-2 PR B (rule C, Term 3(a)): the reveal route's end — the leaf
        // active NOW is History, so no Connections load.
        ConsumePendingMount();
    }

    /// <summary>Plan 47 CB-46 (#1989): the reveal refresh (H11) of the
    /// history list, from the leaf's reveal, the arrows' settle and Show
    /// history on the shown leaf. It holds while the list shows rows and
    /// its note is missing (<see cref="HistoryHoldsAMissingNotesRows"/>): core keeps
    /// no version list for a path that left the index, so the reload would
    /// publish the list empty. A list with no rows, or one that shows an
    /// error in their place, loads, so the leaf is never left blank or
    /// behind an old error, and once a tab holds the note on disk the next
    /// reveal reloads. The reload a restore runs after its conflict alert
    /// is not a reveal and does not come here.</summary>
    private void RefreshRevealedHistory()
    {
        if (History.Path is string path
            && HistoryHoldsAMissingNotesRows(NormalizeWorkspacePath(path)))
        {
            return;
        }

        History.Reload();
    }

    private System.Windows.Input.ICommand? _showHistoryPanelCommand;

    public System.Windows.Input.ICommand ShowHistoryPanelCommand =>
        _showHistoryPanelCommand ??= new RelayCommand(
            _ => ShowHistoryPanel(), _ => true);

    /// <summary>The since-open host preference mirror (contract H8):
    /// the EditorPreferences VM persists it; the workspace threads the
    /// live value into the history document. Turning it ON takes
    /// effect at the next note activation (the mac rule).</summary>
    internal void SetHistoryShowChangesSinceOpen(bool enabled) =>
        History.ShowChangesSinceOpen = enabled;

    // --- Restore (contract H7) ---

    private sealed record HistoryRestoreRequest(
        string Path,
        string VersionHash,
        string FormattedDate,
        string? ExpectedContentHash);

    /// <summary>Stage + confirm + perform. Captures AT STAGE TIME
    /// (path, hash, date, expected hash — the mac capture-at-staging
    /// rule); a DIRTY open tab refuses with the D-14 sentence family
    /// before any disk touch (divergence HD-1).</summary>
    internal void RequestRestoreVersion(HistoryVersionRow row)
    {
        if (History.Path is not { } path)
        {
            return;
        }
        WorkspaceTabViewModel? tab = FindPathBackedTab(path);
        if (tab is { IsDirty: true })
        {
            AnnounceRestoreNeedsSave(path);
            return;
        }
        // The CAS basis (H7): a markdown tab stages its loaded buffer
        // hash (the mac currentNoteContentHash); every other
        // path-backed kind stages the loaded list's head hash — H12
        // forbids extension special-casing, and core documents a null
        // expected hash as an UNCONDITIONAL save, so no restore may
        // ever go out unguarded (the mac guard refuses instead).
        string? expectedHash = tab is { IsMarkdown: true }
            ? tab.SavedContentHash
            : History.HeadContentHash;
        if (expectedHash is null)
        {
            return;
        }
        var request = new HistoryRestoreRequest(
            path,
            row.ContentHashAfter,
            row.AbsoluteDate,
            expectedHash);
        string filename = System.IO.Path.GetFileName(path);
        if (!HistoryRestoreConfirmation(
            $"Restore the version from {request.FormattedDate}? This replaces "
            + $"the current content of {filename}. The replaced state remains "
            + "available in version history."))
        {
            return;
        }
        PerformRestore(request);
    }

    /// <summary>The D-14 refusal for a restore over unsaved changes —
    /// at staging, and again when an admitted restore starts.</summary>
    private void AnnounceRestoreNeedsSave(string path) =>
        _announce(new A11yEvent.HostComposed(
            // W0.5-3 residue: the D-14 refusal family, restore
            // verb (divergence HD-1).
            "Save the note before restoring a version. The editor has "
            + $"unsaved changes in {System.IO.Path.GetFileName(path)}.",
            A11yPriority.High));

    /// <summary>WB-2 test seam: runs on the history worker before the
    /// restore's core write — a fact parks the restore there.</summary>
    internal Action? HistoryRestoreHookForTests { get; set; }

    /// <summary>Plan 47 CB-9a test seam: runs on the history worker before a
    /// create's core call (a deleted file's recovery, and both Restore As
    /// creates). A fact holds the create there, or throws.</summary>
    internal Action? HistoryCreateHookForTests { get; set; }

    /// <summary>WB-2 (#1322; contract 38 D-10): a restore IS a save of the
    /// note, so it joins the file's chain. It never writes beside a save
    /// admitted before it, and a save requested after it waits for its
    /// publication — its write and the reload of the tab.</summary>
    private void PerformRestore(HistoryRestoreRequest request)
    {
        if (_workspaceDisposed)
        {
            return;
        }
        _ = _saves.Admit(request.Path, ticket => RestoreAdmitted(request, ticket));
    }

    /// <summary>The admitted restore: its write and its continuation, as one
    /// operation. Its Task completes at the end of the continuation, except
    /// when the restore failed: then it completes before the continuation's
    /// alert.</summary>
    private Task RestoreAdmitted(
        HistoryRestoreRequest request, WorkspaceSaveCoordinator.SaveTicket ticket)
    {
        if (_workspaceDisposed)
        {
            return Task.CompletedTask;
        }
        // The stage-time rules again, for a restore that starts later than
        // it was staged. A reader's edit made while the save it waited for
        // wrote stays an unsaved change behind the saved bytes, and the
        // buffer outranks the restore.
        WorkspaceTabViewModel? tab = FindPathBackedTab(request.Path);
        if (tab is { IsDirty: true })
        {
            AnnounceRestoreNeedsSave(request.Path);
            return Task.CompletedTask;
        }
        // The CAS basis by the stage-time rule, re-applied to what is live
        // now: a Markdown tab's saved hash, which the save just published,
        // so a restore admitted behind a save lands on the saved bytes; in
        // every other case the hash staged for this path (a non-Markdown
        // tab has no saved editor hash, and the History panel may show
        // another path by now). Never null, so never core's unconditional
        // save.
        string? expectedHash = tab is { IsMarkdown: true, SavedContentHash: { } saved }
            ? saved
            : request.ExpectedContentHash;
        var restored = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? hook = HistoryRestoreHookForTests;
        _ = RunAdmittedHistoryWork(() =>
        {
            string? failure = null;
            bool conflict = false;
            bool unavailable = false;
            VaultException.SavedButUnindexed? landed = null;
            // Plan 47 CB-46 (#1955): the task-index repair lease brackets the
            // restore's write, as it does a property write's. A restore
            // rewrites the note and re-indexes it, tasks included, so no task
            // query takes a clean ticket across it. The lease ends consistent
            // unless the restore may have written without indexing: core's
            // SavedButUnindexed is the one failure it returns after a durable
            // write, so every other VaultException wrote nothing. A fault of
            // another type (a core panic arrives as the binding's
            // PanicException), or one the catches leave alone, may have come
            // after a write and leaves the note waiting for a repair.
            bool indexConsistent = false;
            _taskIndexRepairs.BeginMutation(request.Path);
            try
            {
                hook?.Invoke();
                _ = _session.RestoreVersion(
                    request.Path, request.VersionHash, expectedHash);
                indexConsistent = true;
            }
            catch (VaultException.SavedButUnindexed unindexed)
            {
                // Plan 47 CB-46 (#1955, A10): the bytes landed and only the
                // index commit failed. Core documents that as a commit.
                landed = unindexed;
            }
            catch (VaultException.WriteConflict)
            {
                conflict = true;
                indexConsistent = true;
            }
            catch (VaultException.HistoryUnavailable)
            {
                unavailable = true;
                indexConsistent = true;
            }
            catch (VaultException exception)
            {
                failure = FailureDetail.Of(exception);
                indexConsistent = true;
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                // An admitted restore always ends: a fault outside
                // VaultException (a core panic) is a failed restore, never
                // a ticket left holding the note's chain.
                failure = FailureDetail.Of(exception);
            }
            finally
            {
                // The lease never leaks, whatever ended the call.
                _taskIndexRepairs.EndMutation(request.Path, indexConsistent);
            }
            RunOnSaveDispatcher(() =>
            {
                try
                {
                    FinishRestore(
                        request, ticket, conflict, unavailable, failure, landed,
                        endOperation: () => _ = restored.TrySetResult());
                    restored.TrySetResult();
                }
                catch (Exception exception)
                {
                    if (!restored.TrySetException(exception))
                    {
                        // The operation ended before its alert, so its
                        // ticket can no longer carry the fault. It is logged
                        // once here, as a failed ticket's would be.
                        HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
                    }
                }
            });
        });
        return restored.Task;
    }

    private void FinishRestore(
        HistoryRestoreRequest request,
        WorkspaceSaveCoordinator.SaveTicket ticket,
        bool conflict,
        bool unavailable,
        string? failure,
        VaultException.SavedButUnindexed? landed,
        Action endOperation)
    {
        if (_workspaceDisposed)
        {
            return;
        }
        // Plan 47 CB-46 (#1955, 6934738955.2): a failed restore publishes
        // nothing but its alert, so its operation ends BEFORE the alert, as a
        // failed recover's does. The alert is a modal box in the shell: a
        // close that arrives inside its loop settles the saves from a frame
        // above the box, and a ticket still open then could end only when the
        // box returns, which waits for that frame. A fault that came after
        // the write (a core panic) leaves its repair pending already, and a
        // later save of the tab is refused by its stale hash.
        if (conflict)
        {
            endOperation();
            HistoryAlert(
                "Restore failed",
                "The file changed after history was loaded. The list "
                + "will reload — try again.");
            History.Reload();
            return;
        }
        if (unavailable)
        {
            endOperation();
            HistoryAlert(
                "Restore failed",
                "This version can't be restored: its history failed an "
                + "integrity check.");
            return;
        }
        if (failure is not null)
        {
            endOperation();
            HistoryAlert("Restore failed", failure);
            return;
        }
        if (landed is { } unindexed)
        {
            // A landed restore is a restore: its line, then core's caveat
            // straight after it, and no alert. The success's tail follows,
            // and every step runs even when one before it throws.
            AdmittedPublication.RunEvery(
                () => _announce(new A11yEvent.RestoredVersionFrom(request.FormattedDate)),
                () => _announce(LandedCaveat(request.Path, unindexed)),
                () => ReloadOpenTabFromDiskAdmitted(request.Path, ticket),
                () => NotePersisted(request.Path),
                () => History.RequestFocusHead());
            return;
        }
        // A restore IS a save (core fires Modified): route the
        // ONE post-save funnel so tasks/links/citations panels
        // never show the pre-restore snapshot (red team round
        // 1); it reloads the history list too. Plan 47 CB-46 (#1955):
        // every step runs even when one before it throws.
        AdmittedPublication.RunEvery(
            () => _announce(new A11yEvent.RestoredVersionFrom(request.FormattedDate)),
            () => ReloadOpenTabFromDiskAdmitted(request.Path, ticket),
            () => NotePersisted(request.Path),
            () => History.RequestFocusHead());
    }

    /// <summary>The admitted restore's worker: tracked by the save
    /// coordinator, so teardown joins it before the session goes, and by
    /// the bounded drain as any history work is. Inline in synchronous test
    /// mode. Returns the worker, already finished when it ran inline.</summary>
    private Task RunAdmittedHistoryWork(Action body)
    {
        if (!_startInteractionBackgroundWork)
        {
            body();
            return Task.CompletedTask;
        }
        Task worker = Task.Run(body);
        _saves.TrackWorker(worker);
        TrackRetiredBasesWork(worker);
        return worker;
    }

    /// <summary>Run on the dispatcher the save chain completes on (the
    /// workspace's own): inline when already there.</summary>
    private void RunOnSaveDispatcher(Action action)
    {
        System.Windows.Threading.Dispatcher dispatcher = _saves.Dispatcher;
        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }
        _ = dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, action);
    }

    /// <summary>The reload site itself, for the fact that pins its
    /// canvas arm (W6-1 B2). The restore CONTINUATION that normally
    /// calls it carries W4-7's own preconditions — the CAS basis for a
    /// non-markdown tab is the history head hash — which a canvas tab
    /// does not currently satisfy end to end; that is W4-7's question,
    /// and this seam is the one PR A owns.</summary>
    internal void ReloadOpenTabFromDiskForTests(string path) =>
        ReloadOpenTabFromDisk(path);

    /// <summary>The restore landed on disk; a CLEAN open tab reloads
    /// its buffer wholesale (the mac loadCurrentNote shape — the
    /// existing in-place replace path; contract H7's verification
    /// flag records that it also resets transient tab state, as mac's
    /// reload does). An open canvas reloads through the registry
    /// (W6-1 B2) — a hit would otherwise return the pre-restore
    /// document untouched.</summary>
    /// <remarks>WB-2 (contract 38 D-10): an UNADMITTED reload — this seam's
    /// callers — never replaces a tab under a save admitted for its file: a
    /// tab with a save pending, or any save admitted under the path, keeps
    /// its buffer and its document, and the save publishes to it.</remarks>
    private void ReloadOpenTabFromDisk(string path)
    {
        WorkspaceTabViewModel? tab = FindPathBackedTab(path);
        if (tab is { IsDirty: false }
            && !tab.HasPendingSaves
            && !_saves.HasAdmittedSaveFor(path))
        {
            tab.ReplaceItem(tab.Item);
            AttachTabDocumentsIfNeeded(tab);
            // Attach is a registry HIT for an already-open canvas, and a
            // hit returns the document exactly as it was — so the site
            // named "reload open tab from disk" left the outline
            // rendering the PRE-restore rows, contradicting the restore
            // this shell had just announced. The reload is explicit.
            ReloadCanvasDocumentAt(path);
        }
    }

    /// <summary>WB-2: the admitted restore's reload, run inside its ticket.
    /// <paramref name="admittedBy"/> is the proof of admission: while the
    /// restore's operation runs, the saves pending on the path are its own
    /// ticket and the saves queued behind it — never an earlier save — so
    /// neither <see cref="WorkspaceSaveCoordinator.HasAdmittedSaveFor"/> nor
    /// a tab's pending save may block this reload (both are always true
    /// here). A dirty tab is not reloaded (the buffer outranks the restore);
    /// a clean one reloads keeping its queued save.</summary>
    private void ReloadOpenTabFromDiskAdmitted(
        string path, WorkspaceSaveCoordinator.SaveTicket admittedBy)
    {
        System.Diagnostics.Debug.Assert(!admittedBy.Task.IsCompleted, "the admitted reload ran outside its ticket");
        WorkspaceTabViewModel? tab = FindPathBackedTab(path);
        if (tab is { IsDirty: false })
        {
            tab.ReloadKeepingQueuedSave();
            AttachTabDocumentsIfNeeded(tab);
            ReloadCanvasDocumentAt(path);
        }
    }

    private WorkspaceTabViewModel? FindPathBackedTab(string path) =>
        Groups.SelectMany(group => group.Tabs).FirstOrDefault(candidate =>
            IsPathBacked(candidate.Item)
            && string.Equals(candidate.Path, path, StringComparison.Ordinal));

    // --- Restore As… (contract H9) ---

    /// <summary>The seeded destination for the inline row: "{stem}
    /// (restored).{ext}" — collisions surface through the
    /// exclusive-create refusal rather than a pre-check (HD-2).</summary>
    internal static string SuggestedRestoreCopyPath(string path)
    {
        string directory = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/')
            ?? string.Empty;
        string stem = System.IO.Path.GetFileNameWithoutExtension(path);
        string extension = System.IO.Path.GetExtension(path);
        if (extension.Length == 0)
        {
            extension = ".md";
        }
        string name = $"{stem} (restored){extension}";
        return directory.Length == 0 ? name : $"{directory}/{name}";
    }

    /// <summary>Restore a LIVE version to a new path: verified
    /// VersionContent + CreateExclusive (no live restore-as FFI — the
    /// mac composition). The identity arrives STAGED (hash + date
    /// captured when the row opened — never the row occupying that
    /// position now). The completion runs on the dispatcher with
    /// (ok, refusalMessage): a refusal keeps the inline row open.</summary>
    internal void CommitRestoreAsVersion(
        string versionHash,
        string formattedDate,
        string destination,
        Action<bool, string?> completed)
    {
        if (History.Path is not { } path || _workspaceDisposed)
        {
            completed(false, null);
            return;
        }
        string trimmed = destination.Trim();
        if (trimmed.Length == 0)
        {
            completed(false, "Enter a destination path.");
            return;
        }
        // Plan 47 CB-46, 46-51b (#2190): refused inline with the busy sentence,
        // as a taken path is, and nothing is written.
        if (StructuralChangeBusyReason?.Invoke() is { } structuralBusy)
        {
            completed(false, structuralBusy);
            return;
        }
        Action? hook = HistoryCreateHookForTests;
        RunHistoryWork(() =>
        {
            string? refusal = null;
            string? failure = null;
            A11yEvent? caveat = null;
            try
            {
                hook?.Invoke();
                string content = _session.VersionContent(path, versionHash);
                // #1123: a post-publish failure is a LANDED restore —
                // the bytes are at the destination and readable; only
                // the index lags until the next scan.
                caveat = CreateOutcomes.CreateReportingEvent(
                    _session, trimmed, content, System.IO.Path.GetFileName(trimmed));
            }
            catch (VaultException.DestinationExists)
            {
                refusal = $"A file already exists at {trimmed}. Choose a "
                    + "different name.";
            }
            catch (VaultException exception)
            {
                failure = FailureDetail.Of(exception);
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                // Plan 47 CB-9a: a fault outside VaultException (a core
                // panic) is a failed create, so the row still gets its
                // answer.
                failure = FailureDetail.Of(exception);
            }
            RunOnDispatcher(() =>
            {
                if (_workspaceDisposed)
                {
                    completed(false, null);
                    return;
                }
                if (refusal is not null)
                {
                    completed(false, refusal);
                    return;
                }
                if (failure is not null)
                {
                    FailRestoreAs(completed, failure);
                    return;
                }
                // Plan 47 CB-46 (#1955, 6934738955.4): every step runs even
                // when one before it throws (a sentence, say).
                AdmittedPublication.RunEvery(
                    () => _announce(new A11yEvent.RestoredFileAs(
                        $"version from {formattedDate}",
                        System.IO.Path.GetFileName(trimmed))),
                    () =>
                    {
                        if (caveat is not null)
                        {
                            // Landed but unindexed (#1123): the restore happened
                            // and the note opens. Plan 47 PR 46-62 (the owner's
                            // call): core's caveat straight after the line, and
                            // no alert, as a version restore that landed says it.
                            _announce(caveat);
                        }
                    },
                    () => completed(true, null),
                    () => OpenPath(trimmed));
            });
        });
    }

    // --- Deleted-file recovery (contract H10) ---

    /// <summary>Recovery to the ORIGINAL path is primary; a
    /// DestinationExists routes into the inline Restore As… row (the
    /// view drives that through the completion).</summary>
    /// <remarks>Plan 47 CB-9a (#1889; CD5(c)): the recovery creates the
    /// note's file, so it joins the file's save chain. It waits for every
    /// save and operation admitted for the path before it (a tab that names
    /// the path and holds no hash saves by create; one that still holds the
    /// deleted file's hash saves on it), and a save asked for after it waits for
    /// its publication. <paramref name="completed"/> answers the row once,
    /// whatever happens: a recover that never ran, because the chain closed
    /// first, answers <c>(false, false)</c>.</remarks>
    internal void RecoverDeletedFile(
        HistoryDeletedRow row, Action<bool, bool> completed)
    {
        if (_workspaceDisposed || !row.Recoverable)
        {
            completed(false, false);
            return;
        }
        string path = row.Path;
        AdmitPropertyWrite(
            path,
            () => RecoverAdmitted(path, completed),
            abandoned: () => completed(false, false));
    }

    /// <summary>The admitted recover: its create and its publication, as one
    /// operation whose Task ends when the publication has run. Nothing is
    /// re-checked on the host at its turn: the target is a path, and core's
    /// exclusive create is the check, so a file a save ahead of it created
    /// answers DestinationExists.</summary>
    private Task RecoverAdmitted(string path, Action<bool, bool> completed)
    {
        if (_workspaceDisposed)
        {
            completed(false, false);
            return Task.CompletedTask;
        }
        var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Publish(bool destinationExists, string? failure, A11yEvent? caveat)
        {
            if (failure is not null && !destinationExists)
            {
                // A failed recover wrote nothing, so its operation ends
                // BEFORE its alert. The alert is a modal box in the shell:
                // a close that arrives inside its loop settles the saves
                // from a frame above the box, and a ticket still open then
                // could end only when the box returns, which waits for
                // that frame. A save queued behind may start once the
                // failure is known.
                _ = recovered.TrySetResult();
                FailRecover(completed, failure);
                return;
            }
            try
            {
                FinishRecover(path, completed, destinationExists, caveat);
            }
            catch (Exception exception)
            {
                // A sentence or a callback that throws still ends the
                // operation; the coordinator logs the fault once.
                _ = recovered.TrySetException(exception);
                return;
            }
            _ = recovered.TrySetResult();
        }
        Action? hook = HistoryCreateHookForTests;
        Task worker = RunAdmittedHistoryWork(() =>
        {
            bool destinationExists = false;
            string? failure = null;
            A11yEvent? caveat = null;
            try
            {
                hook?.Invoke();
                // #2238: a recover whose bytes landed and whose index step
                // failed is a LANDED recover. The note is on disk and off
                // the Deleted list; only the index lags until the next scan.
                caveat = CreateOutcomes.RecoverReportingEvent(
                    _session.RecoverDeletedFile(path),
                    System.IO.Path.GetFileName(path));
            }
            catch (VaultException.DestinationExists)
            {
                destinationExists = true;
            }
            catch (VaultException exception)
            {
                failure = FailureDetail.Of(exception);
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                // An admitted recover always ends: a fault outside
                // VaultException (a core panic) is a failed recover, never a
                // ticket left holding the path's chain.
                failure = FailureDetail.Of(exception);
            }
            RunOnSaveDispatcher(() => Publish(destinationExists, failure, caveat));
        });
        // The backstop, as a tab's task toggle has. The worker faulted
        // outside its catch, on one of the three faults the catch leaves
        // alone, so its publication was never posted. On the save
        // dispatcher, and only while the operation has not ended, the
        // operation ends carrying the fault, and then the recover fails
        // aloud with the existing alert and the row is answered that
        // nothing happened (FailRecover: the operation ends before the
        // alert, and an alert that throws still answers the row).
        _ = worker.ContinueWith(
            faulted =>
            {
                Exception fault = faulted.Exception!.GetBaseException();
                RunOnSaveDispatcher(() =>
                {
                    if (recovered.Task.IsCompleted)
                    {
                        return;
                    }
                    _ = recovered.TrySetException(fault);
                    FailRecover(completed, FailureDetail.Of(fault));
                });
            },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
        return recovered.Task;
    }

    /// <summary>A failed recover's alert and answer, run after its
    /// operation has ended (see <c>Publish</c>). The row is answered once,
    /// in a finally, so an alert that throws still answers it. The ticket
    /// can no longer carry a fault from here, so one is logged once, as a
    /// failed ticket's would be.</summary>
    private void FailRecover(Action<bool, bool> completed, string failure)
    {
        try
        {
            try
            {
                if (!_workspaceDisposed)
                {
                    HistoryAlert("Can't restore", failure);
                }
            }
            finally
            {
                completed(false, false);
            }
        }
        catch (Exception exception)
        {
            HostLog.Write(HostDiagnosticEvent.VaultCommandFailed, exception);
        }
    }

    /// <summary>The recover's publication when it did not fail: inside its
    /// ticket. <paramref name="caveat"/> is core's caveat for a recover that
    /// landed unindexed (#2238), null when it committed.</summary>
    private void FinishRecover(
        string path, Action<bool, bool> completed, bool destinationExists, A11yEvent? caveat)
    {
        if (_workspaceDisposed)
        {
            completed(false, false);
            return;
        }
        if (destinationExists)
        {
            completed(false, true);
            return;
        }
        // Announce + refresh ONLY (the mac shape): recovery
        // deliberately does NOT navigate — selection stays in
        // the Deleted list so recovering several files in a
        // row is not disruptive (red team round 1). Restore
        // As… is the flow that opens the new file (H9).
        //
        // A clean tab on the path is reloaded here, inside the ticket.
        // Core fires Created on the worker, and the listener posts it to
        // the dispatcher before the worker posts this publication, so the
        // event's re-seat runs under this recover's ticket: it sees an
        // operation admitted for the path, keeps the buffer, and only
        // marks the tab back on disk. Left there the tab would keep its
        // old file identity, its document and its undo history over a
        // file that was created anew. A dirty tab is not reloaded: its
        // buffer outranks the recovered bytes, as in the template's
        // sweep, and a save queued on a clean tab is kept.
        //
        // Every step is attempted, the tabs' reload first (codex round
        // 1). A save queued behind the recover starts when the ticket
        // ends, against the tab as this publication left it, so the
        // reload never waits behind a sentence; and a sentence that
        // throws skips neither the Deleted list's reload nor the row's
        // answer.
        WorkspaceTabViewModel[] clean = [.. Groups
            .SelectMany(group => group.Tabs)
            .Where(candidate => candidate.IsMarkdown
                && string.Equals(candidate.Path, path, StringComparison.Ordinal)
                && !candidate.IsDirty)];
        AdmittedPublication.RunEvery(
        [
            .. clean.Select<WorkspaceTabViewModel, Action>(samePath => () => samePath.ReloadKeepingQueuedSave()),
            () => _announce(new A11yEvent.RestoredFile(System.IO.Path.GetFileName(path))),
            () =>
            {
                if (caveat is not null)
                {
                    // Landed but unindexed (#2238): the recover happened.
                    // Core's caveat straight after the line, and no alert,
                    // as a Restore As that landed says it (plan 47 PR 46-62).
                    _announce(caveat);
                }
            },
            () => History.ReloadDeletedFilesIfLoaded(),
            () => completed(true, false),
        ]);
    }

    /// <summary>Recover a deleted file to a caller-chosen destination
    /// (the collision path — reachable only through
    /// DestinationExists).</summary>
    internal void CommitRestoreAsDeleted(
        string sourcePath, string destination, Action<bool, string?> completed)
    {
        if (_workspaceDisposed)
        {
            completed(false, null);
            return;
        }
        string trimmed = destination.Trim();
        if (trimmed.Length == 0)
        {
            completed(false, "Enter a destination path.");
            return;
        }
        // Plan 47 CB-46, 46-51b (#2190): refused inline with the busy sentence,
        // as a taken path is, and nothing is written.
        if (StructuralChangeBusyReason?.Invoke() is { } structuralBusy)
        {
            completed(false, structuralBusy);
            return;
        }
        Action? hook = HistoryCreateHookForTests;
        RunHistoryWork(() =>
        {
            string? refusal = null;
            string? failure = null;
            A11yEvent? caveat = null;
            try
            {
                hook?.Invoke();
                // #2238: as for the recover to the original path, above.
                caveat = CreateOutcomes.RecoverReportingEvent(
                    _session.RecoverDeletedFileAs(sourcePath, trimmed),
                    System.IO.Path.GetFileName(trimmed));
            }
            catch (VaultException.DestinationExists)
            {
                refusal = $"A file already exists at {trimmed}. Choose a "
                    + "different name.";
            }
            catch (VaultException exception)
            {
                failure = FailureDetail.Of(exception);
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                // Plan 47 CB-9a: as for Restore As a version, above.
                failure = FailureDetail.Of(exception);
            }
            RunOnDispatcher(() =>
            {
                if (_workspaceDisposed)
                {
                    completed(false, null);
                    return;
                }
                if (refusal is not null)
                {
                    completed(false, refusal);
                    return;
                }
                if (failure is not null)
                {
                    FailRestoreAs(completed, failure);
                    return;
                }
                // Plan 47 CB-46 (#1955, 6934738955.4): every step runs even
                // when one before it throws (a sentence, say).
                AdmittedPublication.RunEvery(
                    () => _announce(new A11yEvent.RestoredFileAs(
                        System.IO.Path.GetFileName(sourcePath),
                        System.IO.Path.GetFileName(trimmed))),
                    () =>
                    {
                        if (caveat is not null)
                        {
                            // Landed but unindexed (#2238): as for the
                            // recover to the original path, above.
                            _announce(caveat);
                        }
                    },
                    () => History.ReloadDeletedFilesIfLoaded(),
                    () => completed(true, null),
                    () => OpenPath(trimmed));
            });
        });
    }

    /// <summary>Plan 47 CB-46 (#1955, 6934738955.4): a failed Restore As
    /// answers its row that nothing happened, and then raises "Can't
    /// restore". The row is answered before the modal box, so an answer the
    /// surface acts on can never be held behind the box. Today the surface
    /// takes no action on that answer: focus stays in the destination box,
    /// and the modal box gives it back there when it closes. Each step runs
    /// even when the other throws.</summary>
    private void FailRestoreAs(Action<bool, string?> completed, string failure) =>
        AdmittedPublication.RunEvery(
            () => completed(false, null),
            () => HistoryAlert("Can't restore", failure));

    /// <summary>History work runs off the dispatcher in production
    /// (HINV-6: log-length-proportional, uncancellable) and inline in
    /// synchronous test mode; TRACKED into the bounded teardown drain
    /// (the codex-round-5/6 lifecycle rule).</summary>
    private void RunHistoryWork(Action body)
    {
        if (!_startInteractionBackgroundWork)
        {
            body();
            return;
        }
        TrackRetiredBasesWork(Task.Run(body));
    }

    /// <summary>HR-2's vault-event arm: an external (or non-editor)
    /// write to the ACTIVE path appends a version row the NotePersisted
    /// funnel never sees — Bases dock grid edits, sync landings,
    /// out-of-app editors. Same-path guarded and generation-guarded in
    /// the VM; a self-save's Modified echo costs one extra guarded
    /// reload (accepted — the funnel has no echo discriminator).</summary>
    internal void NotifyHistoryOfVaultChange(string path) =>
        History.NoteSaved(path);

    // --- Compaction relay (contract H13, divergence HD-4) ---

    private readonly HashSet<string> _compactionAnnouncedPaths =
        new(StringComparer.Ordinal);

    /// <summary>Core's composed message relayed as a Medium
    /// announcement, once per path per session (the W0.5-3 residue
    /// class: a core string relayed, never host copy).</summary>
    internal void AnnounceHistoryCompactionFailure(string path, string message)
    {
        if (_compactionAnnouncedPaths.Add(path))
        {
            _announce(new A11yEvent.HostComposed(message, A11yPriority.Medium));
        }
    }
}
