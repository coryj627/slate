// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows.Bases;

/// <summary>The dock target (the mac BasesDockTarget twin), compared
/// byte-exact on kind+key.</summary>
internal enum BasesDockTargetKind
{
    File,
    SavedQuery,
    Dashboard,
}

internal sealed record BasesDockTargetState(
    BasesDockTargetKind Kind,
    string Key,
    string Name);

/// <summary>The document's load posture (the mac LoadState twin).
/// Degraded is READY WITH A BANNER: content renders under the message
/// (contract C4); Failed is terminal until Retry.</summary>
internal enum BaseLoadState
{
    Loading,
    Ready,
    Degraded,
    Failed,
}

/// <summary>
/// W4-6 (#738): the per-source Bases document — the mac BaseDocument
/// twin. Owns the native handle, the view list, the executed result,
/// and the transient sort; every execution, ordering, and spoken
/// string is core's (contract C1). One instance per source key,
/// shared by every tab on that source (contract C3); the workspace
/// registry owns creation and shutdown.
///
/// Threading: every FFI touch runs inside <see cref="StartWork"/>
/// bodies under one lock, so handle replacement can never race an
/// in-flight execute; publications marshal through Post and re-check
/// generation + shutdown (INV-5). The handle is closed exactly once —
/// on replacement inside Load, on detach, or on Shutdown (INV-2).
/// </summary>
internal sealed class BaseDocumentViewModel : PanelWorkScheduler
{
    private readonly VaultSession _session;
    private readonly Action<A11yEvent> _announce;
    private readonly object _ffiLock = new();
    private ulong? _handle;

    /// <summary>Plan 47 CB-46 (#1955), Codex round 1: the views of the definition
    /// <see cref="_handle"/> holds, guarded by <c>_ffiLock</c>: written wherever a body reads
    /// them from the handle, emptied when the handle closes. A run executes these, never the
    /// published <see cref="Views"/>, which a publication superseded by a newer generation
    /// leaves stale: a Refresh over a first view's save would otherwise report no executable
    /// view over a definition that has one, and the builder's next save would add that first
    /// view again.</summary>
    private IReadOnlyList<BaseViewSummary> _handleViews = [];

    /// <summary>Plan 47 CB-46 (#1955), Codex round 1: changed under <c>_ffiLock</c> wherever
    /// <see cref="_handle"/> is set or closed. A save captures it with the views it read, and
    /// publishes them even when a newer generation superseded it, provided no other handle has
    /// replaced the one it wrote through: a run that went ahead of the write found the views
    /// the write replaced (<see cref="ApplyBuilderEdits"/>).</summary>
    private int _handleEpoch;

    /// <summary>Plan 47 CB-46 (#1955), Codex round 5: the generation of the last run to start
    /// on the handle, guarded by <c>_ffiLock</c>. A save reads it after its write: a newer
    /// command that is already there ran ahead of the write, on the definition the write
    /// replaced (<see cref="ApplyBuilderEdits"/>).</summary>
    private int _lastRunGeneration;

    /// <summary>Plan 47 CB-46 (#1955): a transient sort: the generation of the command that
    /// applied it, the view it sorts, and the <see cref="_definitionEpoch"/> it ran on.</summary>
    private sealed record TransientSort(
        int Generation, uint View, string ColumnId, bool Ascending, int Definition);

    /// <summary>Plan 47 CB-46 (#1955): the sort the engine holds, guarded by <c>_ffiLock</c>;
    /// null when it holds none.</summary>
    private TransientSort? _engineSort;

    /// <summary>Plan 47 CB-46 (#1955): the sort the indicator shows, null when it shows none.
    /// Written on the UI thread and read by workers.</summary>
    private volatile TransientSort? _shownSort;

    /// <summary>Plan 47 CB-46 (#1955): the generation of the last sort ever shown. Written on the
    /// UI thread. A sort on the engine that is newer than it, and is not the newest command's,
    /// was superseded before it was shown (<see cref="DropASortNeverShownLocked"/>).</summary>
    private int _lastShownSortGeneration;

    /// <summary>Plan 47 CB-46 (#1955), Codex round 14: changed under <c>_ffiLock</c> when the base
    /// is opened on a definition this document neither held nor wrote, so another program
    /// changed it: view indices taken before then name nothing.</summary>
    private int _definitionEpoch;

    /// <summary>Plan 47 CB-46 (#1955), Codex round 16: the <see cref="_definitionEpoch"/> of the
    /// definition the document last published, the one the reader's edits are made over. UI
    /// thread.</summary>
    private int _publishedDefinition;

    /// <summary>Plan 47 CB-46 (#1955), Codex round 10: a sort save as the reader asked for it.
    /// Every one is written or said to have failed, so they are written in the order asked:
    /// each save's worker takes the oldest from <see cref="_sortSaves"/> under
    /// <c>_ffiLock</c>.</summary>
    private sealed record SortSave(
        int Generation, uint View, int Definition, BasesColumn Column, bool Ascending);

    private readonly System.Collections.Concurrent.ConcurrentQueue<SortSave> _sortSaves = new();
    private int _generation;
    private BaseLoadState _state = BaseLoadState.Loading;
    private string? _stateMessage;
    private IReadOnlyList<BaseViewSummary> _views = [];
    private int _activeViewIndex;
    private BasesResultSet? _result;
    private (int ColumnIndex, bool Ascending)? _sortState;
    private CancelToken? _executeCancel;
    private string? _loadedDefinitionHash;

    public BaseDocumentViewModel(
        VaultSession session,
        string path,
        Action<A11yEvent> announce,
        bool synchronousForTests = false)
        : base(synchronousForTests)
    {
        _session = session;
        Path = path;
        _announce = announce;
    }

    private BaseDocumentViewModel(
        VaultSession session,
        string savedQueryId,
        string savedQueryName,
        Action<A11yEvent> announce,
        bool synchronousForTests)
        : base(synchronousForTests)
    {
        _session = session;
        Path = string.Empty;
        _savedQueryId = savedQueryId;
        _savedQueryName = savedQueryName;
        _announce = announce;
    }

    /// <summary>A saved-query document (the mac BaseDocumentSource
    /// .savedQuery arm): an EPHEMERAL query handle — one view, never
    /// editable as a file, so SaveSortToView refuses silently and the
    /// transient sort stays transient.</summary>
    public static BaseDocumentViewModel ForSavedQuery(
        VaultSession session,
        string id,
        string name,
        Action<A11yEvent> announce,
        bool synchronousForTests = false) =>
        new(session, id, name, announce, synchronousForTests);

    private readonly string? _savedQueryId;
    private string? _savedQueryName;

    public bool IsSavedQuery => _savedQueryId is not null;

    /// <summary>Registry rename propagation: the display name follows
    /// the registry while identity (the id) never changes.</summary>
    internal void UpdateSavedQueryName(string name)
    {
        if (_savedQueryId is null)
        {
            return;
        }
        _savedQueryName = name;
        OnPropertyChanged(nameof(DisplayName));
    }

    internal string? SavedQueryId => _savedQueryId;

    /// <summary>W7-7 PR 7 (#1252, R-9; codex AR-18 review round 2, finding
    /// 2): the content hash of the <c>.base</c> definition this document
    /// shows — the hash core returns for the exact bytes its open parsed,
    /// or the handle's definition hash after one of its own edits; never a
    /// separate index read, which could see other bytes. A rescan's re-sync
    /// reopens the document only when the index now differs; otherwise it
    /// re-runs the view, keeping the quick filter and the transient sort.
    /// Null for a saved query.</summary>
    internal string? LoadedDefinitionHash => Volatile.Read(ref _loadedDefinitionHash);

    /// <summary>Test seam (W7-7 PR 7 round 3): runs on the load's worker
    /// immediately before the definition is opened.</summary>
    internal Action? BeforeOpenForTests { get; set; }

    /// <summary>Test seam (WB-10, #1293): runs on the load's worker right
    /// after the definition opened and its hash was recorded, before its
    /// views are read — a failure there leaves the hash current.</summary>
    internal Action? AfterOpenForTests { get; set; }

    private int _opensForTests;

    /// <summary>Test seam (W7-7 PR 7 round 3): the definitions this document
    /// has opened.</summary>
    internal int OpensForTests => Volatile.Read(ref _opensForTests);

    /// <summary>Test seam (WB-14, #1397): an execute fault, thrown where
    /// <c>BaseExecute</c> runs — the view's own execute and the sort's.</summary>
    internal Func<VaultException>? ExecuteFaultForTests { get; set; }

    /// <summary>Test seam (plan 47 CB-46, #1955): runs on the worker as a run starts, before
    /// it takes the FFI lock.</summary>
    internal Action? BeforeExecuteForTests { get; set; }

    /// <summary>Test seam (WB-14): a fault thrown where a failed sort rolls
    /// the engine back — the C6 rollback detach.</summary>
    internal Func<VaultException>? RollbackFaultForTests { get; set; }

    /// <summary>Test seam (WB-14): sees the builder's edit batch just before
    /// <c>BaseApplyEdits</c> applies it.</summary>
    internal Action<IReadOnlyList<BaseEdit>>? ApplyEditsHookForTests { get; set; }

    /// <summary>Test seam (plan 47 CB-46, #1955): a fault thrown where a
    /// definition save that landed unindexed reopens its handle from the file
    /// (<see cref="ReopenAfterALandedWriteLocked"/>).</summary>
    internal Func<VaultException>? ReopenFaultForTests { get; set; }

    /// <summary>Test seam (plan 47 CB-46, #1955): runs inside a sort save's
    /// body, under the lock, just before the save's edit is applied.</summary>
    internal Action? SaveSortHookForTests { get; set; }

    /// <summary>Test seam (WB-14): runs inside <see cref="Refresh()"/>'s
    /// availability probe, just before the core read of the definition; a
    /// throw is that read's failure.</summary>
    internal Action? DefinitionReadFaultForTests { get; set; }

    /// <summary>Test seam (plan 47 CB-46, #2056): runs on the export's worker
    /// as its compose starts, before it takes the FFI lock.</summary>
    internal Action? BeforeExportForTests { get; set; }

    /// <summary>Test seam (plan 47 CB-46, #2056): a fault thrown where
    /// <c>BaseExport</c> runs, as core's compose failure.</summary>
    internal Func<VaultException>? ExportFaultForTests { get; set; }

    /// <summary>Test seam (WB-14): whether a native handle is open.</summary>
    internal bool HasHandleForTests
    {
        get
        {
            lock (_ffiLock)
            {
                return _handle is not null;
            }
        }
    }

    /// <summary>WB-14 (#1397): whether this file-backed document's definition
    /// can be reached, as the last terminal outcome left it — published on
    /// the UI thread at every open, failed open, apply and availability
    /// probe. Never derived from the handle alone: a retained handle outlives
    /// its file (a refresh executes it; a failed execute keeps it), and a
    /// handle detached by the C6 rollback leaves a definition that is
    /// still there.</summary>
    private bool _definitionUnavailable;

    private void PublishDefinitionAvailability(bool unavailable)
    {
        if (_definitionUnavailable != unavailable)
        {
            _definitionUnavailable = unavailable;
            OnPropertyChanged(nameof(DefinitionEditingDisabledReason));
        }
    }

    /// <summary>
    /// WB-14 (#1397; mac's <c>baseDefinitionEditingDisabledReason</c>): why
    /// the definition cannot be edited now, or null. Editing the definition
    /// needs only the definition — not a view that executes, nor an attached
    /// handle — so a base with no executable view, one whose view fails, and
    /// one the C6 rollback detached all stay editable, and the last reopens
    /// for the edit. A saved query has no definition file: null, its Edit
    /// View Filters keeps its own admission.
    /// </summary>
    public string? DefinitionEditingDisabledReason =>
        IsSavedQuery ? null
        : State == BaseLoadState.Loading ? BasePhrase.DefinitionOpening
        : _definitionUnavailable ? BasePhrase.DefinitionUnavailable
        : null;

    /// <summary>WB-14: the failed state's Edit — the invoking surface's tab
    /// — installed by the workspace beside
    /// <see cref="ShowConnectionsFromSurface"/>; a dock document gets
    /// none.</summary>
    internal Action<WorkspaceTabViewModel>? EditDefinitionFromSurface { get; set; }

    /// <summary>Vault-relative path — the source identity for
    /// file-backed documents (empty for saved queries). Compared
    /// byte-exact (Ordinal) everywhere, never culture-aware.</summary>
    public string Path { get; }

    public string DisplayName => _savedQueryName
        ?? System.IO.Path.GetFileNameWithoutExtension(Path);

    public BaseLoadState State
    {
        get => _state;
        private set
        {
            if (SetField(ref _state, value))
            {
                NotifyStateChanged();
                OnPropertyChanged(nameof(DefinitionEditingDisabledReason));
            }
        }
    }

    /// <summary>The degraded/failed banner sentence — mac wording
    /// verbatim (contract C4). Null when Ready/Loading.</summary>
    public string? StateMessage
    {
        get => _stateMessage;
        private set => SetField(ref _stateMessage, value);
    }

    public IReadOnlyList<BaseViewSummary> Views
    {
        get => _views;
        private set => SetField(ref _views, value);
    }

    public int ActiveViewIndex
    {
        get => _activeViewIndex;
        private set => SetField(ref _activeViewIndex, value);
    }

    public string? ActiveViewName =>
        _views.Count > _activeViewIndex ? _views[_activeViewIndex].Name : null;

    /// <summary>The active view as the view picker names it, among the
    /// views (W7-7 PR 3, #1246, R-4; codex PR 3 round 7, OD-9): a base may
    /// repeat a view definition, and the switch announcement spoke the bare
    /// "Open tasks" for either of two — the picker reads "Open tasks, view
    /// 2". Every announcement of the active view — the switch and Where
    /// Am I — speaks this name.</summary>
    public string? ActiveViewSpokenName =>
        _views.Count > _activeViewIndex && _activeViewIndex >= 0
            ? SiblingNames.Compose([.. _views.Select(view => (string?)view.Name)], [], "view")[_activeViewIndex]
            : null;

    /// <summary>Core's result, untransformed (INV-1). Null until the
    /// first successful execute; retained across failed refreshes so
    /// a failure never blanks the pane (contract C9).</summary>
    public BasesResultSet? Result
    {
        get => _result;
        private set
        {
            if (SetField(ref _result, value))
            {
                NotifyStateChanged();
            }
        }
    }

    /// <summary>The published transient sort — set ONLY after the
    /// re-execute lands, so the indicator can never contradict the
    /// rows (contract C6).</summary>
    public (int ColumnIndex, bool Ascending)? SortState
    {
        get => _sortState;
        private set
        {
            if (value is null)
            {
                _shownSort = null;
            }
            SetField(ref _sortState, value);
        }
    }

    /// <summary>Rows + columns republished — the view rebinds the grid
    /// on this, never on property-change granularity.</summary>
    public event EventHandler? ResultPublished;

    private string _quickFilterText = string.Empty;
    private bool _quickFilterActive;

    /// <summary>The draft text — bound by the header field. Setting it
    /// does NOT execute; the view debounces into
    /// <see cref="ApplyQuickFilter"/> (150 ms, the mac cadence).</summary>
    public string QuickFilterText
    {
        get => _quickFilterText;
        set => SetField(ref _quickFilterText, value);
    }

    /// <summary>True when the EXECUTED result was filtered — drives
    /// the count readout denominator and the summary prefix. Distinct
    /// from a non-empty draft the user has not applied yet.</summary>
    public bool QuickFilterActive
    {
        get => _quickFilterActive;
        private set => SetField(ref _quickFilterActive, value);
    }

    /// <summary>Transiency (contract C5): the filter lives HERE and in
    /// the execute argument only — never in the file; cleared on load,
    /// view switch, and tab switch-away.</summary>
    public void ClearQuickFilterState()
    {
        QuickFilterText = string.Empty;
        QuickFilterActive = false;
    }

    /// <summary>Execute the active view with the current draft filter
    /// and announce core's count (BaseQuickFilterResult). An empty
    /// draft clears: it re-executes unfiltered and announces the
    /// unfiltered count the same way — the mac shape.</summary>
    public void ApplyQuickFilter()
    {
        if (IsShutDown || State is BaseLoadState.Failed or BaseLoadState.Loading)
        {
            return;
        }
        int generation = Interlocked.Increment(ref _generation);
        StartWork(() => ExecuteBody(
            generation, (uint)_activeViewIndex, announceQuickFilterCount: true));
    }

    /// <summary>W4-6 phase C (contract C8): the cell-write route,
    /// installed by the workspace registry — the document VM never
    /// writes; it hands (row, column, value-or-null-for-delete) to the
    /// workspace coordinator, which owns the tab/tabless route split
    /// and the post-write funnel.</summary>
    internal Action<BasesRow, BasesColumn, PropertyValue?>? ApplyPropertyEdit { get; set; }

    /// <summary>Raised (with the file path) right after THIS document
    /// wrote its own .base definition (save-sort, builder edits) — the
    /// workspace registers the watcher-echo suppression here, at the
    /// WRITE, never at command dispatch (red team round 3: an echo
    /// registered before validation left a 5 s window where a real
    /// external change was consumed as self).</summary>
    internal Action<string>? DefinitionSelfSaved { get; set; }

    /// <summary>Row-action routes, installed by the workspace beside
    /// ApplyPropertyEdit: the surface's context menu and the palette
    /// commands share ONE implementation per action.</summary>
    internal Action<BasesRow>? OpenRowFromSurface { get; set; }

    internal Action<BasesRow>? CopyLinkFromSurface { get; set; }

    internal Action<BasesRow>? ShowBacklinksFromSurface { get; set; }

    /// <summary>W6-2 PR B2 (B2-5): the row's Show connections — the
    /// workspace's re-root funnel on the row's note, addressed by this
    /// document being the active hosted one; the docked surface is bound to
    /// the active base document, so the invoking tab is that document's.</summary>
    /// <summary>W6-2 PR B2 (B2-5, IGJ-9): the seam carries the SOURCE — the
    /// invoking surface's tab — beside the row, because one document can be
    /// hosted by base tabs in two groups, one surface per tab, and the
    /// document alone cannot say which invoked it (codex post-implementation
    /// pass 2, IPC-9: a cached action from the inactive group's surface
    /// re-rooted from the active one).</summary>
    internal Action<WorkspaceTabViewModel, BasesRow>? ShowConnectionsFromSurface { get; set; }

    /// <summary>The action's name is core's title for
    /// <c>GraphRowAction.ShowConnections</c> (0b-9), from the Note vector
    /// the Connections leaf fetched once — never a Bases literal (IGI-21).
    /// Null until the workspace installs it; the surface lists the action
    /// only then.</summary>
    internal string? ShowConnectionsTitle { get; set; }

    /// <summary>Surface-originated canonical announcements (edit
    /// canceled, read-only refusals, validation refusals) — one
    /// announce seam for the whole surface.</summary>
    internal void AnnounceForSurface(A11yEvent @event) => _announce(@event);

    private string? _membershipSignature;
    private bool _membershipBaselinePublished;

    /// <summary>Funnel outcomes awaiting the next publish — a QUEUE,
    /// not a slot (red team round 1: a second write before the first
    /// publish overwrote the slot and the first write's terminal
    /// outcome was never spoken; a generation-bailed execute orphaned
    /// it). Every publish path — result, degraded, failed — drains the
    /// whole queue, so a superseding execute carries its predecessors'
    /// outcomes. UI-thread only.</summary>
    private readonly List<(int FunnelId, Action? Continuation)> _pendingFunnelOutcomes = [];

    /// <summary>Raised (funnelId, audioSummary) when a funnel-tagged
    /// refresh changed the row-membership multiset — the workspace
    /// dedupes across surfaces and announces BasesRefreshUpdated
    /// (contract C9). Baseline publishes are silent.</summary>
    internal event Action<int, string>? MembershipChanged;

    /// <summary>The post-write refresh (contract C9): re-execute with
    /// the CURRENT filter retained, report membership change under the
    /// funnel id, then run the continuation (the cell-outcome
    /// announcement) after the rows landed.</summary>
    internal void RefreshForFunnel(int funnelId, Action? onPublished = null)
    {
        if (IsShutDown || State is BaseLoadState.Failed or BaseLoadState.Loading)
        {
            onPublished?.Invoke();
            return;
        }
        int generation = Interlocked.Increment(ref _generation);
        _pendingFunnelOutcomes.Add((funnelId, onPublished));
        StartWork(() => ExecuteBody(generation, (uint)_activeViewIndex));
    }

    /// <summary>Drain every pending funnel outcome at a publish: the
    /// LATEST funnel id tags the membership comparison (one deduped
    /// BasesRefreshUpdated per pass), and every queued continuation
    /// runs in write order against the rows that just landed.</summary>
    private (int FunnelId, Action?[] Continuations) DrainFunnelOutcomes()
    {
        if (_pendingFunnelOutcomes.Count == 0)
        {
            return (0, []);
        }
        int funnelId = _pendingFunnelOutcomes[^1].FunnelId;
        Action?[] continuations =
            _pendingFunnelOutcomes.Select(outcome => outcome.Continuation).ToArray();
        _pendingFunnelOutcomes.Clear();
        return (funnelId, continuations);
    }

    /// <summary>The ONE settlement for every publish path — result,
    /// sort, degraded, failed (red team round 2: SortBody's posts
    /// bypassed PublishResult, so a queued write outcome went
    /// unspoken). With a result: compare membership under the latest
    /// funnel id, update the baseline. Always: run every queued
    /// continuation in write order.</summary>
    private void SettleFunnelOutcomes(BasesResultSet? result)
    {
        (int funnelId, Action?[] continuations) = DrainFunnelOutcomes();
        if (result is not null)
        {
            string signature = MembershipSignatureOf(result);
            if (funnelId != 0
                && _membershipBaselinePublished
                && !string.Equals(
                    _membershipSignature, signature, StringComparison.Ordinal))
            {
                MembershipChanged?.Invoke(funnelId, result.AudioSummary);
            }
            _membershipSignature = signature;
            _membershipBaselinePublished = true;
        }
        foreach (Action? continuation in continuations)
        {
            continuation?.Invoke();
        }
    }

    private static string MembershipSignatureOf(BasesResultSet result)
    {
        var keys = new List<string>(result.Rows.Length);
        foreach (BasesRow row in result.Rows)
        {
            keys.Add(row.FilePath + "|" + (row.TaskOrdinal?.ToString() ?? "-"));
        }
        keys.Sort(StringComparer.Ordinal);
        return string.Join(";", keys);
    }

    /// <summary>The picker/command announcement — "Base view: {name}."
    /// Callers announce AFTER a successful SelectView so the sentence
    /// follows the state it describes.</summary>
    public void AnnounceViewSelected(string name) =>
        _announce(new A11yEvent.BasesViewSelected(name));

    /// <summary>"Base refreshed." — the explicit-refresh sentence
    /// (command + header button), never spoken by Load itself (INV-4).</summary>
    public void AnnounceRefreshed() =>
        _announce(new A11yEvent.BaseRefreshed());

    /// <summary>#1692: the explicit refresh, from the palette's Bases:
    /// Refresh and the surface header's button. A full reload, and "Base
    /// refreshed." only once that reload has published a result (its
    /// <see cref="PublicationAsync"/> task, the one <see cref="LoadAsync"/>
    /// returns, completes without an operation failure): a reload whose open
    /// or execute fails says nothing of its own, since its failed state
    /// speaks for itself, as Retry's does. From the Failed posture (a Retry)
    /// it is never said, and a document shut down meanwhile says nothing. The
    /// sentence is always posted to the dispatcher (<see cref="PanelWorkScheduler"/>'s
    /// Post, inline in synchronous test mode), so it follows the result's own
    /// publication there, whichever thread the reload finished on. The
    /// returned task completes once it has been spoken or declined; the
    /// shell discards it.</summary>
    /// <remarks>Codex round 1: the publication task reports the document's
    /// latest outcome, not this reload's, so a refresh superseded (by an
    /// overlapping refresh, or a rescan's load cancelled before it published)
    /// could have spoken for a result it never published. The sentence is
    /// tied to this reload's own generation: on the dispatcher, after the
    /// drain, that generation must still be the document's and the base must
    /// show a result (Ready or Degraded). A later operation that supersedes
    /// it (a quick filter, a view switch) leaves the sentence unsaid; the
    /// later operation speaks for itself.</remarks>
    internal Task RefreshByUserAsync()
    {
        bool wasFailed = State == BaseLoadState.Failed;
        int generation = 0;
        Task reloaded = PublicationAsync(() => generation = Load(CancellationToken.None), CancellationToken.None);
        // One path whether or not the reload has already finished (Codoki):
        // the continuation runs inline on a finished task, and Post queues to
        // the dispatcher (or runs inline in synchronous test mode).
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = reloaded.ContinueWith(
            outcome => Post(() =>
            {
                try
                {
                    SpeakRefreshed(outcome, wasFailed, generation);
                }
                finally
                {
                    _ = settled.TrySetResult();
                }
            }),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return settled.Task;
    }

    private void SpeakRefreshed(Task reloaded, bool wasFailed, int generation)
    {
        // Observed whatever it holds: a failed reload speaks through the
        // state it published, never through an unobserved task.
        _ = reloaded.Exception;
        if (!wasFailed
            && reloaded.IsCompletedSuccessfully
            && !IsShutDown
            && Volatile.Read(ref _generation) == generation
            && State is BaseLoadState.Ready or BaseLoadState.Degraded)
        {
            AnnounceRefreshed();
        }
    }

    /// <summary>slate.bases.saveSortToView (the mac twin verbatim):
    /// persist the published transient sort into the view's slate
    /// state, clear the engine sort, reload views, re-execute. The
    /// YAML fragment is mac's host-composed shape byte-for-byte.
    /// Announces BaseSortSavedToView on success, BasesSortSaveFailed
    /// on failure, each even when a newer command superseded the save's
    /// publication or ran ahead of its write; silent when no sort is applied
    /// (mac returns nil) and once the document has shut down.
    /// Plan 47 CB-46 (#1955), A8: a write that landed while the index
    /// commit failed is a save, said as one with core's caveat after it
    /// (<see cref="ReopenAfterALandedWriteLocked"/>).</summary>
    public void SaveSortToView()
    {
        if (IsSavedQuery)
        {
            // Ephemeral query handles cannot be edited as .base files
            // (core's own refusal); mac's save-sort is silent here.
            return;
        }
        if (IsShutDown
            || State is BaseLoadState.Failed or BaseLoadState.Loading
            || Result is not { } result
            || SortState is not { } sort
            || sort.ColumnIndex >= result.Columns.Length)
        {
            return;
        }
        BasesColumn column = result.Columns[sort.ColumnIndex];
        // The TARGET VIEW is a dispatch-time capture (codex round 6): a
        // view switch can land on the UI thread before the worker writes,
        // and a field read there would persist this view's sort into the
        // OTHER view — silent .base corruption no publication guard can
        // undo. The definition its sort ran on goes with it, for an open of
        // the base on another before the write.
        _sortSaves.Enqueue(new SortSave(
            Interlocked.Increment(ref _generation),
            (uint)_activeViewIndex,
            _shownSort?.Definition ?? 0,
            column,
            sort.Ascending));
        StartWork(() =>
        {
            SortSave? save;
            BaseViewSummary[] views = [];
            int ranBefore = 0;
            bool reload = false;
            lock (_ffiLock)
            {
                // The oldest save asked for, not this worker's own: workers take
                // the lock in any order, and a later save of the view must be the
                // one that stands (Codex round 10). Its outcome is posted under
                // the lock too, so the saves are said in that order.
                if (!_sortSaves.TryDequeue(out save))
                {
                    return;
                }
                VaultException.SavedButUnindexed? landed = null;
                string? refusal = null;
                try
                {
                    // Plan 47 CB-46 (#1955), the owner's call: the sort is saved
                    // whatever the generation, as a builder save is, so a
                    // refresh after a change elsewhere in the vault no longer
                    // drops it unsaid. A load may have opened the base again
                    // meanwhile: with no open base, or a definition another
                    // program changed, whose view at this index may be another,
                    // nothing is written, and the save says so.
                    if (_handle is not { } handle)
                    {
                        refusal = "the base is not open";
                    }
                    else if (_definitionEpoch != save.Definition || _handleViews.Count <= save.View)
                    {
                        refusal = "the base is not ready to accept edits";
                    }
                    else
                    {
                        DrainPendingSortClearsLocked(handle);
                        SaveSortHookForTests?.Invoke();
                        // A sort applied after this save was asked for, whose
                        // run went ahead of it, outlasts the write, which
                        // clears the engine's one sort: when the reader was
                        // shown it, or is about to be, as the newest command's
                        // sort. One superseded before it was shown does not; one
                        // superseded from here on is dropped by the next run
                        // (DropASortNeverShownLocked).
                        int definition = _definitionEpoch;
                        TransientSort? newerSort =
                            _engineSort is { } applied
                                && applied.Generation > save.Generation
                                && (applied.Generation == _shownSort?.Generation
                                    || applied.Generation == Volatile.Read(ref _generation))
                                ? applied
                                : null;
                        try
                        {
                            _session.BaseApplyEdit(
                                handle,
                                new BaseEdit.SetSlateSort(
                                    save.View,
                                    SlateSortYaml(save.Column.Id, save.Ascending)));
                        }
                        catch (VaultException.SavedButUnindexed unindexed)
                        {
                            landed = unindexed;
                            if (ReopenAfterALandedWriteLocked(unindexed.newContentHash) is { } reopened)
                            {
                                handle = reopened;
                            }
                            else
                            {
                                reload = true;
                            }
                        }
                        // The reopen found another program's definition: a load
                        // settles the view, the rows and the indicator on it,
                        // whatever the reader did since this save was asked for
                        // (Codex rounds 4 and 15).
                        bool changed = _definitionEpoch != definition;
                        reload |= changed;
                        if (!changed && (landed is null || reload))
                        {
                            // A reopened handle holds no transient sort.
                            _session.BaseSetTransientSort(
                                handle, save.View, columnId: null, ascending: true);
                        }
                        _engineSort = null;
                        if (newerSort is null || changed || !TrySetTheEngineSortLocked(handle, newerSort))
                        {
                            PostTheSortIndicatorClearLocked();
                        }
                        Volatile.Write(ref _loadedDefinitionHash, _session.BaseDefinitionHash(handle));
                        views = _session.BaseViews(handle);
                        _handleViews = views;
                        ranBefore = _lastRunGeneration;
                    }
                }
                catch (VaultException failure)
                {
                    refusal = SlateUniffiMethods.VaultErrorDetail(failure);
                }
                if (refusal is not null)
                {
                    Post(() =>
                    {
                        // Said whatever the generation, as below.
                        if (!IsShutDown)
                        {
                            _announce(new A11yEvent.BasesSortSaveFailed(refusal));
                        }
                        if (Volatile.Read(ref _generation) == save.Generation)
                        {
                            // No publish follows a failed save — queued
                            // funnel outcomes settle here (round 2).
                            SettleFunnelOutcomes(null);
                        }
                    });
                    return;
                }
                // The write LANDED (even if a newer generation supersedes
                // the publish below) — the watcher echo is coming. Plan 47
                // CB-46 (#1955, the lead's ruling (a)): not for a write that
                // landed unindexed, which raises no vault event, so an echo
                // registered for it would swallow the next change at the path.
                if (landed is null)
                {
                    Post(() => DefinitionSelfSaved?.Invoke(Path));
                }
                int epoch = _handleEpoch;
                Post(() =>
                {
                    if (Volatile.Read(ref _generation) == save.Generation)
                    {
                        Views = views;
                        SortState = null;
                    }
                    else
                    {
                        PublishTheSavedViews(views, epoch);
                    }
                    // Plan 47 CB-46 (#1955), Codex round 3 and the owner's call: the
                    // file changed, so the save is said even when a newer command
                    // superseded its publication, as a builder save is. A write that
                    // landed unindexed raises no vault event, so nothing else would
                    // say core's caveat. A document that shut down says nothing.
                    if (!IsShutDown)
                    {
                        _announce(new A11yEvent.BaseSortSavedToView(save.Column.Label, save.Ascending));
                        if (landed is not null)
                        {
                            _announce(WorkspaceViewModel.LandedCaveat(Path, landed));
                        }
                    }
                });
            }
            if (reload)
            {
                ReloadAfterTheSavesPublication();
                return;
            }
            // As the builder save's run: the newest command's own again when
            // it ran ahead of this write.
            ExecuteBody(
                Volatile.Read(ref _generation) == ranBefore ? ranBefore : save.Generation,
                (uint)ClampedViewIndex(views.Length));
        });
    }

    /// <summary>The active view's EDITABLE query JSON (as-authored,
    /// no inherited folding) — the builder's edit-context seed. Runs
    /// on the scheduler: the call shares the FFI lock with executes,
    /// so a dispatcher caller would freeze behind a slow query
    /// (INV-6). Continues on the UI context with (json, null) or
    /// (null, failureMessage).</summary>
    public void ViewEditQueryJson(int viewIndex, Action<string?, string?> continuation)
    {
        if (IsShutDown)
        {
            continuation(null, "The base is not open.");
            return;
        }
        if (State == BaseLoadState.Failed)
        {
            // The reopen below is a load: like Load, it starts without the
            // transient filter a Failed base cannot apply (red team).
            ClearQuickFilterState();
        }
        // The view identity is the CALLER'S dispatch-time capture
        // (codex round 5): reading the mutable active index on the
        // worker could seed the builder from a view the user had
        // already switched away from — and its save would then write
        // the wrong view's filters.
        StartWork(() =>
        {
            // WB-14 (#1397; mac's baseDefinitionBuilder): a definition the
            // C6 rollback detached after core read it reopens first, through
            // the full load — its failure, if the file is gone, is published
            // and is what the continuation reports.
            bool detached;
            lock (_ffiLock)
            {
                detached = _handle is null;
            }
            if (detached && !IsSavedQuery)
            {
                LoadBody(Interlocked.Increment(ref _generation), CancellationToken.None);
            }
            string? json = null;
            string? failure = null;
            bool noViews = false;
            try
            {
                lock (_ffiLock)
                {
                    if (_handle is { } handle)
                    {
                        // A definition without an executable view (saved
                        // empty, filters-only or mid-edit) opens an empty
                        // draft, which Save to View writes as its first view.
                        noViews = _session.BaseViews(handle).Length == 0;
                        if (!noViews)
                        {
                            json = _session.BaseViewEditQueryJson(
                                handle, (uint)viewIndex);
                        }
                    }
                }
                if (noViews)
                {
                    json = BaseQueryBuilderViewModel.NewQuerySeedJson(_session);
                }
            }
            catch (VaultException exception)
            {
                failure = SlateUniffiMethods.VaultErrorDetail(exception);
            }
            // Posted behind the reopen's own publication: a failed reopen's
            // sentence is the state message by then.
            Post(() => continuation(
                json,
                json is null ? failure ?? StateMessage ?? "The base is not open." : null));
        });
    }

    /// <summary>Apply the builder's minimal edit batch (contract C11):
    /// one BaseApplyEdits (validated + serialized whole in core, CAS
    /// guarded), then views reload + re-execute. Runs on the scheduler
    /// (INV-6 — apply-edits shares the FFI lock with executes); every
    /// refusal path announces BasesViewSaveFailed before the
    /// UI-context continuation gets false, so a save is never a
    /// silent no-op (red team round 1). Plan 47 CB-46 (#1955), A9: a
    /// write that landed while the index commit failed is a save; it
    /// completes true and core's caveat follows the builder's own line
    /// (<see cref="ReopenAfterALandedWriteLocked"/>).</summary>
    public void ApplyBuilderEdits(IReadOnlyList<BaseEdit> edits, Action<bool> completed)
    {
        // WB-14 (#1397): a Failed document whose definition was read accepts
        // edits — that is how a base with no executable view is repaired.
        if (IsShutDown
            || IsSavedQuery
            || State == BaseLoadState.Loading
            || DefinitionEditingDisabledReason is not null)
        {
            _announce(new A11yEvent.BasesViewSaveFailed(
                "the base is not ready to accept edits"));
            completed(false);
            return;
        }
        int generation = Interlocked.Increment(ref _generation);
        BaseEdit[] batch = edits.ToArray();
        int editedDefinition = _publishedDefinition;
        StartWork(() =>
        {
            BaseViewSummary[] views;
            int ranBefore;
            VaultException.SavedButUnindexed? landed = null;
            bool reload = false;
            try
            {
                lock (_ffiLock)
                {
                    // The edits name views by index, so they are written only over
                    // the definition they were made on (Codex round 16).
                    if (_handle is not { } handle || _definitionEpoch != editedDefinition)
                    {
                        string refusal = _handle is null
                            ? "the base is not open"
                            : "the base is not ready to accept edits";
                        Post(() =>
                        {
                            _announce(new A11yEvent.BasesViewSaveFailed(refusal));
                            completed(false);
                        });
                        return;
                    }
                    ApplyEditsHookForTests?.Invoke(batch);
                    int definition = _definitionEpoch;
                    try
                    {
                        _session.BaseApplyEdits(handle, batch);
                    }
                    catch (VaultException.SavedButUnindexed unindexed)
                    {
                        landed = unindexed;
                        if (ReopenAfterALandedWriteLocked(unindexed.newContentHash) is { } reopened)
                        {
                            handle = reopened;
                            // The reopen dropped the engine's transient sort with
                            // the old handle (the red team's F4).
                            PostTheSortIndicatorClearLocked();
                        }
                        else
                        {
                            reload = true;
                        }
                    }
                    Volatile.Write(ref _loadedDefinitionHash, _session.BaseDefinitionHash(handle));
                    views = _session.BaseViews(handle);
                    // As the sort save's: the reopen found another program's
                    // definition.
                    reload |= _definitionEpoch != definition;
                    _handleViews = views;
                    int epoch = _handleEpoch;
                    ranBefore = _lastRunGeneration;
                    // Posted under the lock, so an older save's views never
                    // publish over a newer one's (Codex round 15).
                    //
                    // The write LANDED — the watcher echo is coming, unless it
                    // landed unindexed, which raises no vault event (plan 47 CB-46,
                    // the lead's ruling (a)).
                    if (landed is null)
                    {
                        Post(() => DefinitionSelfSaved?.Invoke(Path));
                    }
                    Post(() =>
                    {
                        if (Volatile.Read(ref _generation) == generation)
                        {
                            PublishDefinitionAvailability(unavailable: false);
                            Views = views;
                            SortState = null;
                        }
                        else
                        {
                            PublishTheSavedViews(views, epoch);
                        }
                        completed(true);
                        if (landed is not null)
                        {
                            _announce(WorkspaceViewModel.LandedCaveat(Path, landed));
                        }
                    });
                }
            }
            catch (VaultException failure)
            {
                Post(() =>
                {
                    // WB-14 (red team): core's detail, never the binding's
                    // "@message=" field label — a repair core refuses (YAML
                    // that does not parse, #1398) says why in its words.
                    _announce(new A11yEvent.BasesViewSaveFailed(
                        SlateUniffiMethods.VaultErrorDetail(failure)));
                    completed(false);
                });
                return;
            }
            if (reload)
            {
                ReloadAfterTheSavesPublication();
                return;
            }
            // Plan 47 CB-46 (#1955), Codex round 5: this save writes whatever
            // the generation, so a newer command can run ahead of its write.
            // That command's rows (or its "no executable views") are the
            // replaced definition's, and no vault event brings the written
            // one, since the save's echo swallows it. When it is still the
            // newest, the run here is its own again, under its generation, so
            // nothing it still has to say, as "Base refreshed.", is dropped.
            // Runs post their outcomes under the lock, so its first outcome
            // is published before this one. A command newer than that one
            // runs after the write, and this run declines as superseded.
            ExecuteBody(
                Volatile.Read(ref _generation) == ranBefore ? ranBefore : generation,
                (uint)ClampedViewIndex(views.Length));
        });
    }

    /// <summary>Plan 47 CB-46 (#1955), A8 and A9: core answers
    /// <c>SavedButUnindexed</c> from <c>base_apply_edits</c> when the
    /// definition's bytes landed and the index commit failed, and it answers
    /// before it moves the handle to the new definition, so the handle keeps
    /// the superseded parse and hash and its next edit would be refused as a
    /// conflict with the bytes on disk. The write landed, so the handle is
    /// reopened from the file as a load opens it (<see cref="LoadBody"/>), in
    /// the save's own body under the lock: the save's publication follows, and
    /// nothing a load resets on the way (Loading, the quick filter, the active
    /// view) is touched. The rows come from the index of notes, which the
    /// write does not change. A reopen that fails (the file gone or unreadable
    /// since the write) returns null and leaves the handle open on the
    /// superseded definition; the save then says what it would have said, as
    /// the bytes landed, and reloads the document after its own publication
    /// (<see cref="ReloadAfterTheSavesPublication"/>), since a write that
    /// landed unindexed raises no vault event to reload it. The save reloads
    /// the same way when the reopen found another program's definition
    /// (<see cref="_definitionEpoch"/> moved). The caller holds
    /// <c>_ffiLock</c>.</summary>
    private ulong? ReopenAfterALandedWriteLocked(string landedHash)
    {
        OpenedBase opened;
        using (var cancel = new CancelToken())
        {
            _executeCancel = cancel;
            try
            {
                if (ReopenFaultForTests?.Invoke() is { } fault)
                {
                    throw fault;
                }
                opened = _session.OpenBaseCancellable(Path, cancel);
            }
            catch (VaultException)
            {
                return null;
            }
            finally
            {
                _executeCancel = null;
            }
        }
        CloseHandleLocked();
        _handle = opened.Handle;
        if (!string.Equals(opened.ContentHash, landedHash, StringComparison.Ordinal))
        {
            _definitionEpoch++;
        }
        _ = Interlocked.Increment(ref _handleEpoch);
        _ = Interlocked.Increment(ref _opensForTests);
        // The reopened handle's views, at once: the caller's own read comes after other calls
        // that could fail, and a run must never find the empty list the close left.
        _handleViews = _session.BaseViews(opened.Handle);
        return opened.Handle;
    }

    /// <summary>Plan 47 CB-46 (#1955), the lead's ruling (b): a save that
    /// landed unindexed and whose reopen failed holds the superseded
    /// definition, and no vault event follows the write, so the save reloads
    /// the document itself, posted after its own publication so the reader
    /// hears the save's line and core's caveat first. The save runs no
    /// execute of its own over the superseded definition. The reload is
    /// <see cref="Load()"/>: silent, through Loading (which lands the keys
    /// out of the quick filter and the view picker it turns off, and clears
    /// the quick filter), onto the landed bytes; when its open fails too,
    /// the document is Failed with the open's sentence, as any load's.</summary>
    private void ReloadAfterTheSavesPublication() => Post(Load);

    /// <summary>Plan 47 CB-46 (#1955), Codex round 1: a save's views, published whatever the
    /// generation while the handle it wrote through is still the document's (the
    /// <paramref name="epoch"/> it captured with them is current) and the document is not
    /// shut down. UI thread.</summary>
    private void PublishTheSavedViews(IReadOnlyList<BaseViewSummary> views, int epoch)
    {
        if (!IsShutDown && Volatile.Read(ref _handleEpoch) == epoch)
        {
            PublishViewsIfChanged(views);
        }
    }

    /// <summary>Sets <see cref="Views"/> only when the list differs from the published one:
    /// an equal list in a new array would rebuild the view picker for nothing. UI
    /// thread.</summary>
    private void PublishViewsIfChanged(IReadOnlyList<BaseViewSummary> views)
    {
        if (!ReferenceEquals(views, _views) && !views.SequenceEqual(_views))
        {
            Views = views;
        }
    }

    /// <summary>Plan 47 CB-46 (#1955), the red team's F4 and its shape on
    /// the sort save's ordinary path: the engine's transient sort was just
    /// cleared (a sort saved to the view clears it, and a landed builder
    /// save's reopen drops it with the old handle), so the sort indicator
    /// falls with it whatever the generation, as a load's does. A newer
    /// generation's publication skips the save's own generation-checked
    /// clear, and a kept indicator over rows run without the sort would let
    /// Save Sort to View persist a sort the rows do not show. Posted under
    /// the lock, so a sort a later body applies to the handle posts its
    /// indicator after this clear. The caller holds <c>_ffiLock</c>.</summary>
    private void PostTheSortIndicatorClearLocked() => Post(() => SortState = null);

    /// <summary>Plan 47 CB-46 (#1955): puts <paramref name="sort"/> back on the engine: a sort
    /// that ran ahead of a sort save, after the save's write cleared it, or the one the
    /// indicator shows. False when the engine refuses it. The caller holds
    /// <c>_ffiLock</c>.</summary>
    private bool TrySetTheEngineSortLocked(ulong handle, TransientSort sort)
    {
        try
        {
            _session.BaseSetTransientSort(handle, sort.View, sort.ColumnId, sort.Ascending);
        }
        catch (VaultException)
        {
            return false;
        }
        _engineSort = sort;
        return true;
    }

    /// <summary>Plan 47 CB-46 (#1955), Codex round 14: a sort that ran and was superseded before
    /// it published was never said or shown, so <paramref name="generation"/>'s run, which
    /// superseded it, must not show its order. The engine goes back to the sort the indicator
    /// shows, or to none. Every command starts on the UI thread, where a sort publishes, so by
    /// the time a newer command runs the sort has been shown or never will be. The caller
    /// holds <c>_ffiLock</c>.</summary>
    private void DropASortNeverShownLocked(ulong handle, int generation)
    {
        if (_engineSort is not { } held
            || held.Generation == generation
            || held.Generation <= Volatile.Read(ref _lastShownSortGeneration))
        {
            return;
        }
        if (_shownSort is { } shown && TrySetTheEngineSortLocked(handle, shown))
        {
            return;
        }
        try
        {
            _session.BaseSetTransientSort(handle, held.View, columnId: null, ascending: true);
        }
        catch (VaultException)
        {
            // A refused clear on a dying handle is survivable, as a pending
            // clear's is.
        }
        _engineSort = null;
    }

    /// <summary>Mac's slateSortYAML shape.</summary>
    internal static string SlateSortYaml(string columnId, bool ascending) =>
        "- property: " + QuoteYamlString(columnId) + "\n"
        + "  direction: " + (ascending ? "ASC" : "DESC");

    /// <summary>Mac's quoteYAMLString — THE one YAML string quoter for
    /// the Bases family (the builder shares it). Red team round 1: the
    /// first port's control-character Replaces were no-ops
    /// (`.Replace("\n", "\n")`), emitting broken YAML for ids with
    /// newlines/tabs.</summary>
    internal static string QuoteYamlString(string value)
    {
        string escaped = value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r")
            .Replace("\t", "\\t");
        return "\"" + escaped + "\"";
    }

    /// <summary>The filter the LAST EXECUTE ran with — the where-am-I
    /// readback describes executed state, never the draft still
    /// debouncing in the field (red team round 1).</summary>
    private string? _executedQuickFilter;

    /// <summary>slate.bases.whereAmI — core joins the present parts.</summary>
    public A11yEvent WhereAmIEvent() => new A11yEvent.BaseWhereAmI(
        DisplayName,
        ActiveViewSpokenName,
        QuickFilterActive ? _executedQuickFilter : null);

    /// <summary>slate.bases.resultsPopover — the readback rides only
    /// while a filter is active (the mac shape).</summary>
    public A11yEvent? ResultsPopoverEvent()
    {
        if (Result is not { } result)
        {
            return null;
        }
        string? whereAmI = QuickFilterActive
            ? SlateUniffiMethods.A11yRender(WhereAmIEvent()).Text
            : null;
        return new A11yEvent.BaseResultsPopover(result.AudioSummary, whereAmI);
    }

    /// <summary>Announce the event through the document's channel —
    /// the workspace command layer's post seam.</summary>
    public void AnnounceEvent(A11yEvent @event) => _announce(@event);

    /// <summary>Plan 47 CB-46 (#2056): the detail of every export and copy
    /// refused because the base is not ready, at dispatch or after a
    /// dialog: the words C13's dispatch backstops have always used.</summary>
    internal const string NotReadyDetail = "the base is not ready";

    /// <summary>slate.bases.exportCsv/exportMarkdown/copyMarkdown:
    /// core composes the bytes (contract C14); the CALLER owns the
    /// C14 scope choice (includeQuickFilter), delivery, and its
    /// announcement. Runs on the scheduler — base_export is
    /// result-proportional and shares the FFI lock with executes, so
    /// a dispatcher caller would freeze behind a slow query (INV-6;
    /// red team round 1 blocker). The continuation posts to the UI
    /// context with the text, or with the refusal's words.</summary>
    /// <remarks>Plan 47 CB-46 (#2056): every refusal goes to
    /// <paramref name="refuse"/>, and the caller says it as its own failure,
    /// an export's or a copy's. A base that stopped being ready while a dialog
    /// was up, and one whose handle closed before the compose took it, are
    /// refused in the dispatch backstops' words (<see cref="NotReadyDetail"/>);
    /// a compose that threw, in core's. Before, every caller had null for all
    /// three and read it as a failure already said: the first two said
    /// nothing, and a copy's compose failure said the export's sentence. A
    /// document that has shut down calls neither, so a vault close says
    /// nothing.</remarks>
    public void ExportText(
        ExportFormat format,
        bool includeQuickFilter,
        Action<string> deliver,
        Action<string> refuse)
    {
        if (IsShutDown)
        {
            return;
        }
        if (State is BaseLoadState.Failed or BaseLoadState.Loading)
        {
            refuse(NotReadyDetail);
            return;
        }
        // View and filter are captured at DISPATCH (codex round 5):
        // the worker may queue behind a slow execute, and reading the
        // mutable fields there could export a different view or an
        // unapplied filter than the save dialog and scope prompt just
        // described.
        uint view = (uint)_activeViewIndex;
        string? capturedFilter = includeQuickFilter ? NormalizedFilter() : null;
        StartWork(() =>
        {
            BeforeExportForTests?.Invoke();
            string? text = null;
            string? refusal = null;
            try
            {
                lock (_ffiLock)
                {
                    if (_handle is { } handle)
                    {
                        if (ExportFaultForTests?.Invoke() is { } fault)
                        {
                            throw fault;
                        }
                        text = _session.BaseExport(
                            handle, view, format, capturedFilter);
                    }
                }
            }
            catch (VaultException failure)
            {
                refusal = BasePhrase.ErrorDetail(failure);
            }
            Post(() =>
            {
                if (IsShutDown)
                {
                    return;
                }
                if (text is { } composed)
                {
                    deliver(composed);
                }
                else
                {
                    // No compose and no fault: a reload closed the handle
                    // and left the base loading or failed.
                    refuse(refusal ?? NotReadyDetail);
                }
            });
        });
    }

    /// <summary>The surface-request seams (the mac token pattern):
    /// the ACTIVE tab's surface consumes these — WPF renders only the
    /// selected tab's content, so a group's inactive tabs hold no
    /// live surface.</summary>
    internal event Action? QuickFilterFocusRequested;

    internal event Action<BaseRendererOverride>? RendererOverrideRequested;

    internal event Action? SortCurrentColumnRequested;

    internal event Action? EditSelectedPropertyRequested;

    internal void RequestQuickFilterFocus() => QuickFilterFocusRequested?.Invoke();

    internal void RequestRendererOverride(BaseRendererOverride mode) =>
        RendererOverrideRequested?.Invoke(mode);

    internal void RequestSortCurrentColumn() => SortCurrentColumnRequested?.Invoke();

    internal void RequestEditSelectedProperty() =>
        EditSelectedPropertyRequested?.Invoke();

    private BasesRow? _selectedRow;

    /// <summary>The grid's current row, published by the active
    /// surface (mac updateActiveBaseSelection) — the row commands'
    /// target; null announces BasesRowSelectionNeeded.</summary>
    public BasesRow? SelectedRow
    {
        get => _selectedRow;
        internal set
        {
            // The lead's R5: a surface writes a row it shows, current through no held move.
            if (!EqualityComparer<BasesRow?>.Default.Equals(_selectedRow, value))
            {
                KeepRow(value, Moves.Count > 0 ? Moves[0].Seq - 1 : LastMoveSeq);
            }
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's fix (C) for R3-1: the reader's
    /// column in this document's grid, by its header and its index, kept beside
    /// <see cref="SelectedRow"/>. The surface that shows this document records the
    /// column each time the grid's current cell moves to one, and WPF's drop of the
    /// current cell as the keys leave the grid (#2158) records nothing, so the
    /// column outlives the drop and the surface itself; a landing in the grid reads
    /// it (<c>AccessibleDataGrid.ReadersColumn</c>). A document the workspace makes
    /// for a base renamed, re-docked or re-seated under the reader starts from the
    /// retired document's column, as it starts from its row. Nothing binds it, so
    /// it raises no change.</summary>
    internal (string Header, int Index)? ReadersColumn { get; set; }

    /// <summary>Plan 47 CB-35b (#2070), NVDA route 7D, the lead's R5: one move a rename made, from
    /// <c>Source</c> to <c>Destination</c> (a note's path or a folder's), with its place in this
    /// document's order of moves (<c>Seq</c>, from 1, never reused while the document lives) and
    /// the document's query generation when the move was recorded (<c>Gen</c>).</summary>
    internal readonly record struct RowMove(string Source, string Destination, long Seq, int Gen);

    /// <summary>Plan 47 CB-35b (#2070), Codex round 1: the moves (a folder or a file renamed) that
    /// took rows this document shows, or its kept row, to new paths since its rows last came at
    /// their own paths, in the order they were recorded. Until rows at the new paths arrive, a
    /// surface shows the rows at their old paths, and a landing or a choice there is on an old
    /// path, so the surface finds a row under either path while a move covers it. Codex round 1
    /// on NVDA route 7D: every pair a rename reports that covers a row the document shows is
    /// kept, not only the kept row's, so a sibling chosen on the old rows is found among the new
    /// ones. The list is bounded by what the document shows (<c>WorkspaceViewModel.MovedReaderRow</c>),
    /// and the lead's R5: a move retires at the first publication that brings a row under its
    /// destination or that a query requested after it made (<see cref="RetireTheArrivedMoves"/>).
    /// Nothing binds it, so it raises no change.</summary>
    internal IReadOnlyList<RowMove> Moves { get; private set; } = [];

    /// <summary>The moves as pairs, from <c>Source</c> to <c>Destination</c>, in order.</summary>
    internal IReadOnlyList<(string Source, string Destination)> RowsMovedBy =>
        [.. Moves.Select(move => (move.Source, move.Destination))];

    /// <summary>Plan 47 CB-35b (#2070), the lead's R5: the generation of this document's latest
    /// query request, which a move recorded now carries.</summary>
    internal int QueryGeneration => Volatile.Read(ref _generation);

    /// <summary>Plan 47 CB-35b (#2070), the lead's R5: the last move's <c>Seq</c> handed out.</summary>
    internal long LastMoveSeq { get; private set; }

    /// <summary>Plan 47 CB-35b (#2070), the lead's R5: the <c>Seq</c> the kept row is current
    /// through: it went through every move up to it and none after it. A surface's write of
    /// <see cref="SelectedRow"/> is of a row it shows, which is current through no held move, so
    /// it sets the lowest held move's <c>Seq</c> less one, or the last handed out when none is held;
    /// a rename's write and a seed set it themselves (<see cref="KeepRow"/>).</summary>
    internal long SelectedRowSeq { get; private set; }

    /// <summary>Plan 47 CB-35b (#2070), the lead's R5: the kept row <paramref name="row"/>,
    /// current through the move <paramref name="seq"/>, as a rename or a seed writes it. The red
    /// team's n2: the row's change is raised after its sequence is set, so a listener reads the
    /// two together.</summary>
    internal void KeepRow(BasesRow? row, long seq)
    {
        bool changed = !EqualityComparer<BasesRow?>.Default.Equals(_selectedRow, row);
        _selectedRow = row;
        SelectedRowSeq = seq;
        if (changed)
        {
            OnPropertyChanged(nameof(SelectedRow));
        }
    }

    /// <summary>Plan 47 CB-35b (#2070), the lead's R5: the moves <paramref name="moves"/> and the
    /// last <c>Seq</c> handed out, as a rename leaves them (<c>WorkspaceViewModel.MoveTheKeptReaderRows</c>).</summary>
    internal void KeepMoves(IReadOnlyList<RowMove> moves, long lastSeq)
    {
        Moves = moves;
        LastMoveSeq = lastSeq;
    }

    /// <summary>Plan 47 CB-35b (#2070), the red team's round 6 m-1: a document made for a rename
    /// starts from the retired document's kept row and moves. The moves are numbered again in
    /// their order, from 1, with generation 0, so this document's first query retires them, and
    /// the kept row, which the rename brought through every one of them, is current through the
    /// last.</summary>
    internal void SeedFromRename(BasesRow? row, IReadOnlyList<(string Source, string Destination)> moves)
    {
        Moves = [.. moves.Select((move, index) => new RowMove(move.Source, move.Destination, index + 1, 0))];
        LastMoveSeq = moves.Count;
        KeepRow(row, moves.Count);
    }

    /// <summary>Plan 47 CB-35b (#2070), Codex round 1 on NVDA route 7D: for a document made for a
    /// rename, which has no rows yet, the row paths the retired document showed, which a surface
    /// still shows until this document's rows arrive. The moves of later pairs of the same rename
    /// are bounded by them (<see cref="Moves"/>).</summary>
    internal IReadOnlyList<string> RowPathsBeforeTheMoves { get; set; } = [];

    /// <summary>Plan 47 CB-35b (#2070), Codex round 3 on NVDA route 7D and the lead's R5: rows at
    /// <paramref name="rowPaths"/> have arrived, from a query of <paramref name="generation"/>
    /// when this document publishes them, or none when a surface binds them. A move retires when a
    /// row lies under its destination, as its rows are at their new paths, or when the query was
    /// requested after the move was recorded (its generation is above the move's), as that
    /// query read the index after the rename; a move whose rows are not among them and whose
    /// query came before it stays. The kept row is first caught up through the retiring moves it
    /// has not gone through, each by the first that covers it; its sequence stays, since those
    /// moves leave. It runs at each publication of the document's rows, shown or not, before
    /// <see cref="ResultPublished"/>, and a surface's bind runs it again on the rows it binds.
    /// The cost is one pass over the paths and their folders, and one set lookup a move.</summary>
    internal void RetireTheArrivedMoves(IEnumerable<string> rowPaths, int? generation = null)
    {
        RowPathsBeforeTheMoves = [];
        if (Moves.Count == 0)
        {
            return;
        }

        // Every row path and each folder above it: a move's destination, a note's path or a
        // folder's, has a row under it when it is one of them.
        var under = new HashSet<string>(StringComparer.Ordinal);
        foreach (string row in rowPaths)
        {
            string path = row.Replace('\\', '/').TrimEnd('/');
            while (path.Length > 0 && under.Add(path))
            {
                int slash = path.LastIndexOf('/');
                path = slash > 0 ? path[..slash] : string.Empty;
            }
        }

        List<RowMove>? retiring = null;
        List<RowMove>? waiting = null;
        foreach (RowMove move in Moves)
        {
            if (under.Contains(move.Destination) || generation > move.Gen)
            {
                (retiring ??= []).Add(move);
            }
            else
            {
                (waiting ??= []).Add(move);
            }
        }

        if (retiring is null)
        {
            return;
        }

        if (SelectedRow is { } kept
            && WorkspaceViewModel.TryMovePath(kept.FilePath, retiring, SelectedRowSeq, out string caughtUp)
            && !string.Equals(caughtUp, kept.FilePath, StringComparison.Ordinal))
        {
            KeepRow(kept with { FilePath = caughtUp }, SelectedRowSeq);
        }

        Moves = waiting ?? [];
    }

    public bool ShowEmptyState =>
        State is BaseLoadState.Ready or BaseLoadState.Degraded
        && Result is { Rows.Length: 0 };

    /// <summary>Derived-property re-raise (the W4-4 bare-setter class:
    /// every setter feeding a computed property must notify it).</summary>
    private void NotifyStateChanged() => OnPropertyChanged(nameof(ShowEmptyState));

    /// <summary>
    /// W7-7 PR 7 (#1252, round 28): <see cref="Load"/> — reopen the
    /// source and re-run the active view on the document's worker — as a
    /// Task that completes once that work has published on the dispatcher.
    /// It faults with <see cref="BasePublicationFailedException"/> when the
    /// document's last terminal outcome is an OPERATION failure — the open
    /// failed, or the execute did (codex PR 7 round 5, the owner's
    /// decision) — so a rescan counts it; a result that shows the file's
    /// own truth (a fallback or erroring view) completes it. A shut-down
    /// document completes at once. A rescan awaits it.
    /// </summary>
    /// <remarks>The rescan's <paramref name="cancellation"/> (the ruling on
    /// codex PR 7 round 1, finding 6; round 2, finding 4): checked before
    /// the open and linked into the open's own token
    /// (<c>OpenBaseCancellable</c>) and <c>BaseExecute</c>'s; a result that
    /// arrives after it is discarded, and the returned Task is cancelled at
    /// once.</remarks>
    internal Task LoadAsync(CancellationToken cancellation = default) =>
        PublicationAsync(() => Load(cancellation), cancellation);

    /// <summary>The awaited form of a load or a re-run: completes once
    /// the work it started — and anything queued behind it — has run and
    /// published, faulted when the last terminal outcome is an operation
    /// failure, or cancelled with <paramref name="cancellation"/>.</summary>
    /// <remarks>W7-7 PR 7 (codex PR 7 round 5, fix 1): it used to wait for
    /// the next <see cref="ResultPublished"/>, which an execute failure
    /// (published as Degraded) and a run declined on a closed handle never
    /// raise — a view-less or unparseable base held the rescan, and every
    /// later one, until the vault closed. The document's own drain barrier
    /// ends it whatever its bodies did; the outcome is read after it.</remarks>
    private Task PublicationAsync(Action start, CancellationToken cancellation)
    {
        if (IsShutDown)
        {
            return Task.CompletedTask;
        }

        if (cancellation.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellation);
        }

        int before = Volatile.Read(ref _terminalOutcomes);
        start();
        return TerminalOutcomeAsync(before, cancellation);
    }

    private async Task TerminalOutcomeAsync(int before, CancellationToken cancellation)
    {
        await WhenPublishedAsync().WaitAsync(cancellation).ConfigureAwait(false);
        // A run cancelled meanwhile is cancelled, whatever drained: a body
        // that saw the cancellation published nothing.
        cancellation.ThrowIfCancellationRequested();
        // No terminal outcome since the start (superseded by an operation
        // that publishes nothing, or refused by a shut-down document): the
        // document still shows what it showed, which is not this run's
        // failure.
        if (Volatile.Read(ref _terminalOutcomes) != before
            && Volatile.Read(ref _lastTerminalFailure) is { } failure)
        {
            throw new BasePublicationFailedException(failure);
        }
    }

    // W7-7 PR 7 (codex PR 7 round 5, fix 1): every terminal outcome a body
    // publishes on the dispatcher — a result, a failure, an execute failure
    // published as Degraded, a sort's outcome, a run declined on a closed
    // handle — counted, with the operation failure it was (null for a
    // result, whatever state the result shows).
    private int _terminalOutcomes;
    private string? _lastTerminalFailure;

    private void RecordTerminalOutcome(string? operationFailure)
    {
        Volatile.Write(ref _lastTerminalFailure, operationFailure);
        _ = Interlocked.Increment(ref _terminalOutcomes);
    }

    /// <summary>Open (or reopen) the source and execute the active
    /// view. The full-reload shape: close, open, views, execute — the
    /// mac `load` twin. Never announces by itself (INV-4); the
    /// explicit-refresh caller announces BaseRefreshed.</summary>
    public void Load() => Load(CancellationToken.None);

    /// <returns>The generation this load runs as, or 0 when the document is
    /// shut down and nothing started (#1692: a refresh speaks only for its
    /// own generation's result).</returns>
    private int Load(CancellationToken cancellation)
    {
        if (IsShutDown)
        {
            // A shut-down document must not even MUTATE state: the
            // scheduler would refuse the body, leaving a permanent
            // "Loading" lie on whatever UI still observes this VM.
            return 0;
        }
        int generation = Interlocked.Increment(ref _generation);
        State = BaseLoadState.Loading;
        StateMessage = null;
        ClearQuickFilterState();
        // The reopen discards the engine's transient sort with the
        // handle, so the published indicator must fall with it — a
        // retained tuple would render a sort the rows don't have and
        // let SaveSortToView persist the fiction (red team round 1).
        SortState = null;
        StartWork(() => LoadBody(generation, cancellation));
        return generation;
    }

    private void LoadBody(int generation, CancellationToken cancellation)
    {
        ulong handle;
        int definition;
        BaseViewSummary[] views;
        try
        {
            lock (_ffiLock)
            {
                if (Volatile.Read(ref _generation) != generation
                    || cancellation.IsCancellationRequested)
                {
                    // A cancelled rescan opens nothing (W7-7 PR 7).
                    return;
                }
                CloseHandleLocked();
                BeforeOpenForTests?.Invoke();
                string? definitionHash;
                if (_savedQueryId is { } savedQueryId)
                {
                    handle = _session.OpenSavedQuery(savedQueryId);
                    definitionHash = null;
                }
                else
                {
                    // W7-7 PR 7 (codex AR-18 review round 2, findings 2
                    // and 4): the open takes a token the rescan's
                    // cancellation trips — and Shutdown, as it trips an
                    // execute's — and returns the hash of the exact
                    // definition it parsed. Declared after the token, the
                    // link is disposed first.
                    using var cancel = new CancelToken();
                    _executeCancel = cancel;
                    using CancellationTokenRegistration link = cancellation.Register(cancel.Cancel);
                    try
                    {
                        OpenedBase opened = _session.OpenBaseCancellable(Path, cancel);
                        handle = opened.Handle;
                        definitionHash = opened.ContentHash;
                    }
                    finally
                    {
                        _executeCancel = null;
                    }
                }
                _handle = handle;
                // The hash held is that of the last definition opened or written.
                if (!string.Equals(definitionHash, _loadedDefinitionHash, StringComparison.Ordinal))
                {
                    _definitionEpoch++;
                }
                _ = Interlocked.Increment(ref _handleEpoch);
                _ = Interlocked.Increment(ref _opensForTests);
                Volatile.Write(ref _loadedDefinitionHash, definitionHash);
                definition = _definitionEpoch;
                AfterOpenForTests?.Invoke();
                views = _session.BaseViews(handle);
                _handleViews = views;
            }
        }
        catch (VaultException exception)
        {
            Post(() =>
            {
                if (Volatile.Read(ref _generation) != generation
                    || cancellation.IsCancellationRequested)
                {
                    return;
                }
                Views = [];
                PublishDefinitionAvailability(unavailable: true);
                PublishFailed(BasePhrase.OpenFailed(exception));
            });
            return;
        }
        Post(() =>
        {
            if (Volatile.Read(ref _generation) != generation
                || cancellation.IsCancellationRequested)
            {
                return;
            }
            PublishDefinitionAvailability(unavailable: false);
            Views = views;
            _publishedDefinition = definition;
            if (ActiveViewIndex >= views.Length)
            {
                ActiveViewIndex = 0;
            }
        });
        // The run executes the views of the handle it holds, read under the
        // lock it takes (plan 47 CB-46, #1955), never the published field:
        // the posted Views assignment above may not have landed yet, and
        // reading the field here published the wrong "no executable views"
        // banner on every first asynchronous load (red team round 1 blocker,
        // masked by synchronous test mode, where Post runs inline). Nor this
        // body's own list: a save can write between this lock and the run's.
        ExecuteBody(
            generation,
            (uint)ClampedViewIndex(views.Length),
            cancellation: cancellation);
    }

    private int ClampedViewIndex(int viewCount) =>
        _activeViewIndex < viewCount ? _activeViewIndex : 0;

    /// <summary>W7-7 PR 7 (#1252, round 29): <see cref="Refresh"/> as a
    /// Task that completes when the re-run's result publishes (an
    /// in-flight load's, when one is running), whatever it is; a shut-down
    /// document completes at once. The rescan's
    /// <paramref name="cancellation"/> reaches <c>BaseExecute</c> and
    /// discards a later result, as <see cref="LoadAsync"/>'s does.</summary>
    /// <remarks>Codex PR 7 round 5, fix 1: a document left Failed — its
    /// open failed, or a failed sort rollback closed its handle — has no
    /// view to re-run (the re-run would decline on the closed handle), so
    /// the rescan reopens it: it recovers when its file does, and a failing
    /// reopen is counted.</remarks>
    internal Task RefreshAsync(CancellationToken cancellation = default) =>
        PublicationAsync(
            () =>
            {
                // WB-14 (red team M2): a base Failed for having no executable
                // view keeps its handle and re-runs like a Ready one — a
                // reload would pass through Loading and take the keys off its
                // Edit on every rescan.
                if (State == BaseLoadState.Failed && !_failedWithItsHandle)
                {
                    Load(cancellation);
                }
                else
                {
                    Refresh(cancellation, probe: false);
                }
            },
            cancellation);

    /// <summary>Re-run the active view on the CURRENT handle — the
    /// post-write refresh entry (contract C9). Keeps previous rows on
    /// failure. Refused while LOADING (codex round 1): scheduler
    /// bodies are unordered, so a refresh generation-bump could
    /// overtake a queued LoadBody — the load then bailed before
    /// opening a handle while the execute bailed on the null handle,
    /// stranding the document in Loading forever. The in-flight load
    /// executes against current data anyway, so the refresh is
    /// redundant there (the RefreshForFunnel guard's precedent).</summary>
    public void Refresh() => Refresh(CancellationToken.None, probe: true);

    /// <param name="probe">WB-14 (#1397): whether a file-backed document first
    /// asks if its definition is still there — the retained handle would
    /// execute the parsed definition of a deleted file. The explicit
    /// refreshes probe; the rescan's re-run does not (red team M1): a base
    /// deleted outside Slate would be a counted error on that rescan and on
    /// every later one, and detecting the deletion is the explicit Refresh's,
    /// as on mac. A saved query has no definition file (its Path is empty)
    /// and is never probed.</param>
    private void Refresh(CancellationToken cancellation, bool probe)
    {
        if (IsShutDown || State == BaseLoadState.Loading)
        {
            return;
        }
        int generation = Interlocked.Increment(ref _generation);
        probe = probe && !IsSavedQuery;
        StartWork(() =>
        {
            if (probe && !DefinitionStillReadable(generation, cancellation))
            {
                return;
            }
            ExecuteBody(generation, (uint)_activeViewIndex, cancellation: cancellation);
        });
    }

    /// <summary>WB-14 (#1397): the availability probe — a core read of the
    /// definition under the FFI lock. A read that fails closes the handle
    /// and publishes the document Failed with the open's sentence and its
    /// definition unavailable; false means the run is over (failed, or
    /// superseded and its successor publishes).</summary>
    private bool DefinitionStillReadable(int generation, CancellationToken cancellation)
    {
        try
        {
            lock (_ffiLock)
            {
                if (Volatile.Read(ref _generation) != generation
                    || cancellation.IsCancellationRequested)
                {
                    return false;
                }
                DefinitionReadFaultForTests?.Invoke();
                _ = _session.ReadNoteParts(Path);
            }
            return true;
        }
        catch (VaultException exception)
        {
            try
            {
                lock (_ffiLock)
                {
                    CloseHandleLocked();
                }
            }
            catch (Exception closeFailure) when (closeFailure
                is VaultException or ObjectDisposedException)
            {
                // The handle field is already nulled; the failure below is
                // published whatever the close said.
            }
            // NOT generation-gated (red team M3; the C6 rollback detach's
            // rule): the handle is CLOSED — a superseding run can only decline
            // on it, and skipping this publish would strand a Ready-looking
            // base with no handle and its definition still "available".
            Post(() =>
            {
                Views = [];
                PublishDefinitionAvailability(unavailable: true);
                PublishFailed(BasePhrase.OpenFailed(exception));
            });
            return false;
        }
    }

    /// <summary>Switch the active view (the mac selectView twin):
    /// clears the engine's transient sort on the OLD view, drops the
    /// published sort state, and re-executes. Announcing the switch is
    /// the caller's job (BasesViewSelected — the command/picker path).</summary>
    public void SelectView(int index)
    {
        if (State is BaseLoadState.Failed or BaseLoadState.Loading
            || index < 0
            || index >= _views.Count
            || index == _activeViewIndex)
        {
            return;
        }
        int previousView = _activeViewIndex;
        ActiveViewIndex = index;
        SortState = null;
        ClearQuickFilterState();
        OnPropertyChanged(nameof(ActiveViewName));
        int generation = Interlocked.Increment(ref _generation);
        StartWork(() =>
        {
            lock (_ffiLock)
            {
                // Queued + drained (contract C6, see
                // _pendingSortClears): leaving a view clears its
                // transient sort so returning to it never resurrects
                // an unannounced order — and the queue survives this
                // body being superseded.
                _pendingSortClears.Add((uint)previousView);
                if (_handle is { } handle)
                {
                    DrainPendingSortClearsLocked(handle);
                }
            }
            ExecuteBody(generation, (uint)index);
        });
    }

    private void ExecuteBody(
        int generation,
        uint view,
        bool announceQuickFilterCount = false,
        CancellationToken cancellation = default)
    {
        BeforeExecuteForTests?.Invoke();
        // Captured once per body: the executed filter and the ACTIVE
        // flag must describe the same run (contract C5).
        string? quickFilter = NormalizedFilter();
        lock (_ffiLock)
        {
            // A superseded body publishes nothing: its successor does.
            if (Volatile.Read(ref _generation) != generation)
            {
                return;
            }

            if (_handle is not { } handle)
            {
                PostDeclinedRun(generation, cancellation);
                return;
            }
            _lastRunGeneration = generation;
            // Plan 47 CB-46 (#1955), Codex round 1: the views of the handle this run
            // holds, read under this lock, never the published list a superseded
            // publication left stale, nor a caller's list read before a save that wrote
            // since (the delta pass's route (b)).
            IReadOnlyList<BaseViewSummary> viewList = _handleViews;
            int definition = _definitionEpoch;
            if (viewList.Count == 0)
            {
                // WB-14 (#1397; contract 25 C4 as amended): a definition
                // with no executable view is a failed load — nothing is
                // executed (core would refuse view 0 as out of range), and
                // the handle stays open, since the definition was read
                // and is what the repair edits.
                PostNoExecutableViews(generation, definition, cancellation);
                return;
            }
            BaseViewSummary? summary = viewList.Count > view ? viewList[(int)view] : null;
            DrainPendingSortClearsLocked(handle);
            DropASortNeverShownLocked(handle, generation);
            using var cancel = new CancelToken();
            _executeCancel = cancel;
            // W7-7 PR 7: the rescan's cancellation trips this execute's
            // token, as Shutdown does. Declared after the token, so it
            // is disposed first — a running callback completes before
            // the token goes away.
            using CancellationTokenRegistration link = cancellation.Register(cancel.Cancel);
            BasesResultSet result;
            try
            {
                if (ExecuteFaultForTests?.Invoke() is { } fault)
                {
                    throw fault;
                }
                result = _session.BaseExecute(
                    handle, view, ThisPath, quickFilter, cancel);
            }
            catch (VaultException exception)
            {
                Post(() =>
                {
                    if (Volatile.Read(ref _generation) != generation
                        || cancellation.IsCancellationRequested)
                    {
                        return;
                    }
                    _publishedDefinition = definition;
                    // Previous rows and handle stay in place — a failed
                    // refresh must never blank the pane (contract C9).
                    string message = BasePhrase.ExecuteFailed(exception);
                    PublishDegraded(message);
                    // Codex PR 7 round 5, fix 1: a terminal outcome, and an
                    // operation failure.
                    RecordTerminalOutcome(message);
                    // The write-outcome continuations still run: each
                    // outcome describes its WRITE (which landed), and the
                    // retained rows are what the row-presence check reads
                    // — the mac degraded-refresh shape.
                    SettleFunnelOutcomes(null);
                });
                return;
            }
            finally
            {
                _executeCancel = null;
            }
            // Posted under the lock, as the failure above is, so outcomes
            // publish in the order they ran (ApplyBuilderEdits relies on it).
            Post(() =>
            {
                if (Volatile.Read(ref _generation) != generation
                    || cancellation.IsCancellationRequested)
                {
                    return;
                }
                QuickFilterActive = quickFilter is not null;
                _executedQuickFilter = quickFilter;
                // The run executed views the published list does not hold (a newer generation
                // superseded the publication that carried them): they are published with the
                // result they produced.
                PublishViewsIfChanged(viewList);
                _publishedDefinition = definition;
                PublishResult(result, summary, generation);
                if (announceQuickFilterCount)
                {
                    _announce(new A11yEvent.BaseQuickFilterResult(
                        result.ShownCount, result.UnfilteredShownCount));
                }
            });
        }
    }

    private void PostNoExecutableViews(int generation, int definition, CancellationToken cancellation) =>
        Post(() =>
        {
            if (Volatile.Read(ref _generation) == generation
                && !cancellation.IsCancellationRequested)
            {
                _publishedDefinition = definition;
                PublishFailed(BasePhrase.NoExecutableViews);
                _failedWithItsHandle = true;
            }
        });

    /// <summary>WB-14: Failed for having no executable view, with the handle
    /// open — the one Failed a rescan re-runs instead of reloading. UI
    /// thread; every other publication clears it.</summary>
    private bool _failedWithItsHandle;

    /// <summary>Codex PR 7 round 5, fix 1: a current run with no open
    /// handle (the open failed, or a failed sort rollback closed it) has
    /// nothing to execute — a terminal outcome all the same, and an
    /// operation failure, so nothing that awaits it waits forever.</summary>
    private void PostDeclinedRun(int generation, CancellationToken cancellation) =>
        Post(() =>
        {
            if (Volatile.Read(ref _generation) == generation
                && !cancellation.IsCancellationRequested)
            {
                RecordTerminalOutcome(StateMessage ?? "The base is not open.");
            }
        });

    /// <summary>The dock's follow-the-active-note context: threaded
    /// as base_execute's this_path so `this`-relative queries resolve
    /// against the note the dock follows (contract C12). Tab documents
    /// leave it null.</summary>
    internal string? ThisPath { get; set; }

    private string? NormalizedFilter()
    {
        string trimmed = _quickFilterText.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private void PublishResult(BasesResultSet result, BaseViewSummary? summary, int generation)
    {
        _failedWithItsHandle = false;
        Result = result;
        // Mac's executeActiveView precedence, verbatim wording
        // (contract C4): fallback status, then error status, then the
        // result's own view error; warnings render as their own banner
        // rows in the view.
        if (summary is { Status: BaseViewStatus.Fallback })
        {
            PublishDegraded(BasePhrase.FallbackView(summary.Name));
        }
        else if (summary is { Status: BaseViewStatus.Error })
        {
            PublishDegraded(BasePhrase.ViewHasErrors(summary.Name));
        }
        else if (result.ViewError is { Length: > 0 } viewError)
        {
            PublishDegraded(viewError);
        }
        else if (summary is null)
        {
            PublishDegraded(BasePhrase.NoExecutableViews);
        }
        else
        {
            State = BaseLoadState.Ready;
            StateMessage = null;
        }
        // Codex PR 7 round 5, fix 1: the execute succeeded — whatever the
        // view shows is the file's own truth, not an operation failure.
        RecordTerminalOutcome(null);
        // Plan 47 CB-35b (#2070), Codex round 3 on NVDA route 7D: a rename's moves retire with
        // the publication that brings their rows, whether or not a surface shows this document.
        // The red team's n1: the generation the caller checked, not a second read.
        RetireTheArrivedMoves(result.Rows.Select(row => row.FilePath), generation);
        ResultPublished?.Invoke(this, EventArgs.Empty);
        SettleFunnelOutcomes(result);
    }

    private void PublishDegraded(string message)
    {
        _failedWithItsHandle = false;
        StateMessage = message;
        State = BaseLoadState.Degraded;
    }

    private void PublishFailed(string message)
    {
        _failedWithItsHandle = false;
        StateMessage = message;
        State = BaseLoadState.Failed;
        SortState = null;
        Result = null;
        RecordTerminalOutcome(message);
        ResultPublished?.Invoke(this, EventArgs.Empty);
        // Terminal for this load: pending write outcomes still speak
        // (the writes landed; only the refresh died).
        SettleFunnelOutcomes(null);
    }

    /// <summary>
    /// The grid's external-sort handler (contract C6): transactional.
    /// The engine sort is applied and the view re-executed; only a
    /// successful execute publishes rows, sort state, and the spoken
    /// BaseSortedByColumn — one sentence for the chord, the header
    /// click, and the palette command alike. A failed execute rolls
    /// the engine back with nothing published; a failed ROLLBACK
    /// detaches the document (handle closed, terminal Failed) so no
    /// later execute can render rows that contradict the announced
    /// order.
    /// </summary>
    public bool ApplySortFromGrid(int columnIndex, bool ascending)
    {
        if (State is BaseLoadState.Failed or BaseLoadState.Loading
            || Result is not { } result
            || columnIndex < 0
            || columnIndex >= result.Columns.Length)
        {
            return false;
        }
        BasesColumn column = result.Columns[columnIndex];
        int generation = Interlocked.Increment(ref _generation);
        (int ColumnIndex, bool Ascending)? previous = _sortState;
        string? previousColumnId =
            previous is { } p && p.ColumnIndex < result.Columns.Length
                ? result.Columns[p.ColumnIndex].Id
                : null;
        TransientSort? shown = _shownSort;
        StartWork(() => SortBody(
            generation, (uint)_activeViewIndex, column, columnIndex, ascending,
            previousColumnId, previous, shown));
        return true;
    }

    private void SortBody(
        int generation,
        uint view,
        BasesColumn column,
        int columnIndex,
        bool ascending,
        string? previousColumnId,
        (int ColumnIndex, bool Ascending)? previousSort,
        TransientSort? shown)
    {
        try
        {
            lock (_ffiLock)
            {
                if (Volatile.Read(ref _generation) != generation
                    || _handle is not { } handle)
                {
                    return;
                }
                BasesResultSet result;
                _lastRunGeneration = generation;
                DrainPendingSortClearsLocked(handle);
                // A save that wrote since this sort was asked for cleared the
                // sort it would roll back to, and its indicator: then there is
                // nothing to restore (Codex round 13).
                bool restores = _engineSort is not null
                    && shown is not null
                    && previousColumnId is not null;
                _session.BaseSetTransientSort(handle, view, column.Id, ascending);
                try
                {
                    using var cancel = new CancelToken();
                    // Registered like ExecuteBody's token so Shutdown
                    // can trip a long sort execute too.
                    _executeCancel = cancel;
                    try
                    {
                        if (ExecuteFaultForTests?.Invoke() is { } fault)
                        {
                            throw fault;
                        }
                        result = _session.BaseExecute(
                            handle, view, ThisPath, NormalizedFilter(), cancel);
                    }
                    finally
                    {
                        _executeCancel = null;
                    }
                }
                catch (VaultException executeFailure)
                {
                    // Roll the engine back so the NEXT execute cannot
                    // arrive in an order that was never announced.
                    try
                    {
                        if (RollbackFaultForTests?.Invoke() is { } rollbackFault)
                        {
                            throw rollbackFault;
                        }
                        _session.BaseSetTransientSort(
                            handle, view,
                            restores ? previousColumnId : null,
                            previousSort?.Ascending ?? true);
                        _engineSort = restores ? shown : null;
                    }
                    catch (VaultException)
                    {
                        // The rollback itself failed: detach (C6) —
                        // close the handle so no later execute renders
                        // rows contradicting the published sort.
                        try
                        {
                            CloseHandleLocked();
                        }
                        catch (Exception closeFailure) when (closeFailure
                            is VaultException or ObjectDisposedException)
                        {
                            // The handle field is already nulled — a
                            // throwing CloseBase must not skip the
                            // Failed publication below (codex round
                            // 3) nor fault the tracked task.
                        }
                        Post(() =>
                            // NOT generation-gated (red team round 2):
                            // the handle is CLOSED — a superseding
                            // execute cannot land, and skipping this
                            // publish stranded a Ready-looking zombie
                            // with dead affordances.
                            PublishFailed(
                                BasePhrase.ExecuteFailed(executeFailure)));
                        return;
                    }
                    Post(() =>
                    {
                        if (Volatile.Read(ref _generation) != generation)
                        {
                            return;
                        }
                        string message = BasePhrase.ExecuteFailed(executeFailure);
                        PublishDegraded(message);
                        RecordTerminalOutcome(message);
                        // A rolled-back engine with a STALE previous
                        // tuple (column set shrank underneath it)
                        // cleared the engine sort — the published
                        // indicator must fall with it (INV-3).
                        if (previousSort is not null && previousColumnId is null)
                        {
                            SortState = null;
                        }
                        SettleFunnelOutcomes(null);
                    });
                    return;
                }
                var applied = new TransientSort(generation, view, column.Id, ascending, _definitionEpoch);
                _engineSort = applied;
                // Posted under the lock, as ExecuteBody's result is.
                Post(() =>
                {
                    if (Volatile.Read(ref _generation) != generation)
                    {
                        return;
                    }
                    Result = result;
                    SortState = (columnIndex, ascending);
                    _shownSort = applied;
                    Volatile.Write(ref _lastShownSortGeneration, generation);
                    RecordTerminalOutcome(null);
                    RetireTheArrivedMoves(result.Rows.Select(row => row.FilePath), generation);
                    ResultPublished?.Invoke(this, EventArgs.Empty);
                    _announce(new A11yEvent.BaseSortedByColumn(column.Label, ascending));
                    SettleFunnelOutcomes(result);
                });
            }
        }
        catch (VaultException)
        {
            // BaseSetTransientSort itself refused (non-displayed
            // column, unknown handle): mac is silent here — the state
            // did not change, so there is nothing to announce. Queued
            // funnel outcomes still settle (round 2: they would
            // otherwise wait for a publish that may never come).
            Post(() =>
            {
                if (Volatile.Read(ref _generation) == generation)
                {
                    SettleFunnelOutcomes(null);
                }
            });
        }
    }

    /// <summary>Non-blocking in production: the close runs off the
    /// dispatcher (a non-cancellable FFI call may hold the lock —
    /// INV-6) and is exposed as <see cref="WhenHandleClosed"/> for
    /// the workspace's bounded close-before-session drain (INV-2;
    /// codex rounds 1 and 4). Synchronous test mode closes inline.</summary>
    internal override void Shutdown() => ShutdownCore(IsSynchronousForTests);

    private void ShutdownCore(bool synchronousClose)
    {
        base.Shutdown();
        Interlocked.Increment(ref _generation);
        _pendingFunnelOutcomes.Clear();
        // An in-flight execute holds the lock; trip its token so
        // shutdown does not wait out a long query.
        try
        {
            _executeCancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The body's using-block won the race; the execute is over.
        }
        if (synchronousClose)
        {
            try
            {
                lock (_ffiLock)
                {
                    CloseHandleLocked();
                }
            }
            catch (Exception exception) when (exception
                is VaultException or ObjectDisposedException)
            {
                // Teardown race: the session died first.
            }
            return;
        }
        // The close waits out whatever call still holds the lock, and
        // some (apply-edits, views, export) carry no cancel token — so
        // it must not run on the dispatcher (INV-6; red team round 1).
        // No new handle can appear behind it: every open is inside a
        // generation check that the bump above already invalidated.
        _asyncClose = Task.Run(() =>
        {
            try
            {
                lock (_ffiLock)
                {
                    CloseHandleLocked();
                }
            }
            catch (Exception exception) when (exception
                is VaultException or ObjectDisposedException)
            {
                // Teardown race: the session died first — the handle
                // died with it.
            }
        });
    }

    private Task? _asyncClose;

    /// <summary>The non-blocking shutdown's close task — workspace
    /// teardown awaits every retired document's close before the
    /// session disposes (INV-2; codex round 3).</summary>
    internal Task WhenHandleClosed() => _asyncClose ?? Task.CompletedTask;

    private void CloseHandleLocked()
    {
        _pendingSortClears.Clear();
        _engineSort = null;
        _handleViews = [];
        _ = Interlocked.Increment(ref _handleEpoch);
        if (_handle is { } handle)
        {
            _handle = null;
            _session.CloseBase(handle);
        }
    }

    /// <summary>View indices whose engine sort must be cleared before
    /// the next engine mutation (guarded by _ffiLock). Round 1 found
    /// a generation-gated clear was SKIPPED on rapid double switches
    /// (sort resurrection); round 2 found an ungated clear could land
    /// AFTER a newer sort and clobber its slot under out-of-order
    /// pool scheduling. Queuing the clear and draining it from EVERY
    /// engine-touching body preserves both orders.</summary>
    private readonly List<uint> _pendingSortClears = [];

    private void DrainPendingSortClearsLocked(ulong handle)
    {
        foreach (uint view in _pendingSortClears)
        {
            try
            {
                _session.BaseSetTransientSort(
                    handle, view, columnId: null, ascending: true);
            }
            catch (VaultException)
            {
                // A refused clear on a dying handle is survivable.
            }
            _engineSort = null;
        }
        _pendingSortClears.Clear();
    }
}

/// <summary>Host-composed BANNER text only — labels, never
/// announcements (the TaskStatusPhrase category: static UI copy is a
/// §W-C label concern, not §W-D vocabulary). Wording is mac's
/// verbatim where mac has the sentence.</summary>
internal static class BasePhrase
{
    public const string NoExecutableViews = "No executable base views were found.";

    public const string EmptyResults = "No base results.";

    public static string FallbackView(string viewName) =>
        $"Using fallback view for {viewName}.";

    public static string ViewHasErrors(string viewName) =>
        $"View {viewName} has errors.";

    public static string OpenFailed(VaultException exception) =>
        $"This Base could not be opened: {Message(exception)}";

    public static string ExecuteFailed(VaultException exception) =>
        $"Base view could not be executed: {Message(exception)}";

    /// <summary>WB-14 (#1397): the failed state's group — mac's
    /// <c>BaseLoadFailedView</c> copy verbatim, host literals until plan 43
    /// PR 35 (#1398) moves the failed-state copy into core.</summary>
    public const string LoadFailedHeading = "This base could not be loaded";

    public const string RepairSentence = "Edit the base definition to repair it.";

    public const string RepairEditHelp = "Opens the base definition in the query builder.";

    /// <summary>WB-14: why the definition cannot be edited — mac's
    /// <c>baseDocumentOpeningDisabledReason</c> and
    /// <c>baseDocumentUnavailableDisabledReason</c> verbatim.</summary>
    public const string DefinitionOpening =
        "This Base is still opening. Wait for it to finish before making changes.";

    public const string DefinitionUnavailable =
        "This Base is no longer available. Choose Refresh if the file is restored.";

    /// <summary>The detail core put in the variant, without the binding's
    /// field label (WB-14: <c>Message</c> was "@message=…").</summary>
    private static string Message(VaultException exception) =>
        SlateUniffiMethods.VaultErrorDetail(exception);

    /// <summary>#1697: the detail a Bases failure sentence speaks: core's
    /// rendering for a vault error, never the binding's field dump
    /// ("@message=..."), and any other exception's own message. #1890: the
    /// shell's one helper says it (FailureDetail.Of).</summary>
    internal static string ErrorDetail(Exception failure) => FailureDetail.Of(failure);
}

/// <summary>W7-7 PR 7 (codex PR 7 round 5, fix 1): an awaited base
/// publication whose last terminal outcome was an operation failure — the
/// open or the execute failed. A rescan counts it; the log records its
/// type only.</summary>
internal sealed class BasePublicationFailedException(string message) : Exception(message);
