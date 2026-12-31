// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Globalization;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// Owns the debounced sidebar-filter operation: cancellation, generation
/// ordering, worker execution, UI publication, and date-window conversion.
/// </summary>
internal sealed partial class FilesSidebarViewModel
{
    private const int FilterDebounceMilliseconds = 200;

    /// <summary>Plan 47 CB-16 (#1791): a user's filter run's transient line
    /// (<see cref="ShowTransientStatus"/>).</summary>
    private const string FilteringFilesStatus = "Filtering files…";

    /// <summary>The Files line of a filter whose results the list does not
    /// show: a query core refused, and a run the close cancelled.</summary>
    private const string FilterNotAppliedStatus = "Filter could not be applied.";

    private readonly SynchronizationContext? _filterUiContext;
    private readonly Func<Action, CancellationToken, Task> _runFilterWorker;
    private readonly Func<CancellationToken, Task> _filterDelay;
    private readonly object _filterCancellationGate = new();
    private CancellationTokenSource? _filterCancellation;
    private Task _filterCompletion = Task.CompletedTask;
    private int _filterGeneration;
    private string _filterText = string.Empty;
    private string? _scopeTag;

    /// <summary>Plan 47 CB-40 (#1669; the delta judge's Minor 1): the
    /// reader's result a failed run took out of the list without deciding
    /// anything, judged by its path at the next run that decides.</summary>
    private FileTreeNodeViewModel? _detachedResult;

    /// <summary>Plan 47 CB-46 (#1955, 7287169201.3): the detached pick, read
    /// by the fact that it does not outlive the filter. It cannot misfire, so
    /// only the record itself shows it pinned.</summary>
    internal FileTreeNodeViewModel? DetachedResultForTests => _detachedResult;

    /// <summary>Plan 47 CB-46 (#1955, 7287169201.2): the picked note's tree
    /// row that a run's hand-off seated when the run dropped the reader's
    /// result (<see cref="HandAnUnshownSelectionToTheTree"/>). A later run
    /// that decides and lists the note again while that row is still the
    /// selection makes the note's new row the selection, silently, marked
    /// in the list, as the refused-query route does for
    /// <see cref="_detachedResult"/>. Dropped by that run, by a run that finds
    /// the selection moved, and by the reader's own selection.</summary>
    private FileTreeNodeViewModel? _handedOffSeat;

    /// <summary>The last spoken count, de-duplicated on (query, scope,
    /// total) — mac's (key, total) with its <c>tagScopeAnnounceKey</c>: the
    /// same request published again with the same total (a refresh) is not
    /// news; a changed total (a rescan), or an equal total for another
    /// query or tag scope, is (W7-7 R-3, codex round 4). A request's
    /// staleness is (query, scope) alone — the total is its answer.</summary>
    private (string Query, string? ScopeTag, ulong Total)? _lastFilterAnnouncement;

    public ObservableCollection<FileTreeNodeViewModel> FilterResults { get; } = [];

    /// <summary>Plan 47 CB-35 (#1837): the filter's list was published, raised as the last
    /// thing the publication does: a keystroke's swap or clear at the true end of
    /// <see cref="FilterText"/>'s setter, after its status writes; the field's clear at the end
    /// of <see cref="ClearFilter"/>; a filter run, or its failure's report, at the end of the
    /// operation it posts. Never
    /// from <see cref="ScheduleFilter"/>: a tree publication calls it in the middle of its own
    /// operation. The view lays the list out there, before TSF can be granted its lock
    /// (<see cref="PublishedList"/>).</summary>
    internal event EventHandler<RowsPublishedEventArgs>? FilterRowsPublished;
    internal Task FilterCompletion
    {
        get
        {
            lock (_filterCancellationGate)
            {
                return _filterCompletion;
            }
        }
    }

    internal bool IsFiltering => !FilterCompletion.IsCompleted;

    public string FilterText
    {
        get => _filterText;
        set
        {
            bool wasActive = IsFilterActive;
            if (SetField(ref _filterText, value))
            {
                // W7-7 (R-3): typing narrows WITHIN a tag scope (core ANDs
                // the query with scope_tag); emptying the field is the
                // user's clear, and the scope goes with the text. Only an
                // EMPTY field clears: a whitespace-only edit (a leading
                // space before the words) keeps the scope, and core runs
                // the trimmed query inside it (codex PR 2 round 1).
                if (string.IsNullOrEmpty(value) && _scopeTag is not null)
                {
                    _scopeTag = null;
                    OnPropertyChanged(nameof(ScopeTag));
                }

                // A Tags-tree selection stands for "this tag is the filter";
                // a typed change ends that, and an emptied field is a clear.
                ReleaseTagSelection();
                OnPropertyChanged(nameof(IsFilterActive));
                ScheduleFilter();
                RaiseCommandStates();
                if (wasActive && string.IsNullOrEmpty(value))
                {
                    // The field emptied by typing is the same clear as the
                    // command: seen and heard once (codex PR 2 round 2).
                    ShowAndSpeakFilterCleared();
                }

                if (wasActive && !IsFilterActive)
                {
                    // Plan 47 CB-40 (#1669, D7): an edit that ends the filter,
                    // the field emptied or left with only spaces, hands a
                    // result no list shows any more to the tree, as the
                    // command does (the diff red team's Minor 2).
                    HandAnUnshownSelectionToTheTree(pickedRowOnly: false);
                }

                // CB-35: the swap, the clear and the status line, at the true end of the setter.
                FilterRowsPublished?.Invoke(this, RowsPublishedEventArgs.SelectionKept);
            }
        }
    }

    /// <summary>W7-7 (R-3): the out-of-band tag scope, passed as core's
    /// <c>filter_files</c> <c>scope_tag</c>, for a tag the query grammar
    /// cannot express because it contains whitespace. Set by a tag
    /// activation with the field emptied; text typed afterwards filters
    /// within it; emptying the field or Clear Sidebar Filter drops it. Both
    /// core renderings name the tag: the status line's summary and the
    /// count announcement, which carries the scope.</summary>
    public string? ScopeTag => _scopeTag;

    public bool IsFilterActive => !string.IsNullOrWhiteSpace(FilterText) || _scopeTag is not null;

    /// <summary>A tag activation (core's answer), from the Tags tree's selection or the
    /// editor's tag: the field's text and the scope together, one run. Plan 47 CB-35 (#1837):
    /// an activation that changed the filter raises <see cref="FilterRowsPublished"/> as its
    /// last step, after the swap, the run's start and the command states. One that changes
    /// nothing raises nothing: the Tags tree's re-selection of the applied tag inside its own
    /// publication (<c>ApplyTags</c>) is such an activation, so no tree publication lays out
    /// in its middle.</summary>
    private void ApplyTagActivation(string filterText, string? scopeTag)
    {
        if (WriteTagFilter(filterText, scopeTag))
        {
            FilterRowsPublished?.Invoke(this, RowsPublishedEventArgs.SelectionKept);
        }
    }

    /// <summary>One filter change for a tag activation or a clear: the field's text and the
    /// scope together, one run. Answers whether anything changed.</summary>
    private bool WriteTagFilter(string filterText, string? scopeTag)
    {
        bool textChanged = !string.Equals(_filterText, filterText, StringComparison.Ordinal);
        bool scopeChanged = !string.Equals(_scopeTag, scopeTag, StringComparison.Ordinal);
        if (!textChanged && !scopeChanged)
        {
            return false;
        }

        // Written past the FilterText setter, whose emptied-field rule
        // would drop the scope being entered.
        _filterText = filterText;
        _scopeTag = scopeTag;
        if (textChanged)
        {
            OnPropertyChanged(nameof(FilterText));
        }

        if (scopeChanged)
        {
            OnPropertyChanged(nameof(ScopeTag));
        }

        OnPropertyChanged(nameof(IsFilterActive));
        ScheduleFilter();
        RaiseCommandStates();
        return true;
    }

    /// <summary>Clear Sidebar Filter: the text and the scope in one change,
    /// then the clear's own voice. Plan 47 CB-40 (#1669, D7): the reader's
    /// clear (<paramref name="handOff"/>) hands a selection no list shows any
    /// more to the tree before the clear's publication lays the swap out, as
    /// the emptied field does (the merge judge's Minor 1); a Reveal's own
    /// clear hands nothing, since its seat selects, opens and says the row
    /// itself.</summary>
    private void ClearFilter(bool handOff)
    {
        if (!IsFilterActive)
        {
            return;
        }

        _ = WriteTagFilter(string.Empty, scopeTag: null);
        ReleaseTagSelection();
        ShowAndSpeakFilterCleared();
        if (handOff)
        {
            HandAnUnshownSelectionToTheTree(pickedRowOnly: false);
        }

        // CB-35: the field's Escape and Clear swap back to the tree as typing does.
        FilterRowsPublished?.Invoke(this, RowsPublishedEventArgs.SelectionKept);
    }

    /// <summary>A filter clear — Clear Sidebar Filter, or the field emptied
    /// by the user — speaks for itself (W7-7 R-3, codex PR 2 rounds 1–2):
    /// no filter run follows an empty, unscoped field, so the status line,
    /// which still carried the cleared filter's summary, shows core's
    /// SidebarFilterCleared sentence and that event is announced once. The
    /// count de-duplication key is RETAINED across the clear (contract 38
    /// D-5, matching Mac, whose key resets on vault close — a new sidebar
    /// here — not on an ordinary clear): the identical query re-entered on
    /// unchanged results shows its count in the status line and stays
    /// silent, while a different query, scope or total speaks.</summary>
    private void ShowAndSpeakFilterCleared()
    {
        var cleared = new A11yEvent.SidebarFilterCleared();
        Status = SlateUniffiMethods.A11yRender(cleared).Text;
        // A tree publication still to come would otherwise overwrite the
        // sentence; one that has already published has nothing to take
        // (codex PR 2 round 2).
        HoldStatusForPendingPublication();
        _announce(cleared);
    }

    /// <summary>W7-7 (R-3, codex PR 2 round 2): a filter clear — and any
    /// filter change that is not the Tags tree's own row — releases the
    /// tree's selection. The tree applies a tag only when its selection
    /// CHANGES, so a tag still selected after its filter ended could never
    /// be applied again — in a one-tag vault, not at all.</summary>
    private void ReleaseTagSelection()
    {
        var pending = new Stack<SidebarTagViewModel>(Tags);
        while (pending.TryPop(out SidebarTagViewModel? tag))
        {
            tag.IsSelected = false;
            foreach (SidebarTagViewModel child in tag.Children)
            {
                pending.Push(child);
            }
        }
    }

    private void ScheduleFilter(bool automatic = false)
    {
        if (!automatic)
        {
            // Every user-driven request — typing, a tag, a clear — owns the
            // status line from here: a status held for a publication is
            // obsolete (codex round 6, for a clear; codex PR 2 round 2 for
            // every request — a held "Filter cleared." must not outlive the
            // tag the user activated next and silence its count).
            _statusToReassert = null;
        }

        Task previous = FilterCompletion;
        CancelFilterCore();
        int generation = ++_filterGeneration;
        string query = FilterText.Trim();
        string? scopeTag = _scopeTag;
        if (query.Length == 0 && scopeTag is null)
        {
            FilterResults.Clear();
            // Plan 47 CB-46 (#1955, 7287169201.3): the filter's records of the
            // reader's pick end with it, on every route: the field emptied or
            // left with only spaces, and Clear filter, which reaches here
            // through WriteTagFilter. Else the detached pick kept its row
            // object until the next run that decided, and a later filter that
            // listed the note would take the selection from the tree row the
            // reader is on once the filter ended to the note's results row.
            _detachedResult = null;
            _handedOffSeat = null;
            lock (_filterCancellationGate)
            {
                _filterCompletion = previous;
            }

            // Plan 47 CB-16 (P3b): a request that ends the filter ends the
            // "Filtering files…" of the run it cancelled. Nothing is spoken
            // here: a field that starts with a space is typing (the setter's
            // rule), and a clear speaks for itself after this.
            EndTransientStatus(FilteringFilesStatus);
            if (_statusWrittenByFilter)
            {
                // Plan 47 CB-46 (#1955, 7167250354.3; the lead's call (g)): a
                // run's summary still on the line, written by the filter and by
                // no one since, is stale once the filter ends, so the line is
                // left empty, silently. A field of spaces ends the filter with
                // no clear sentence of its own; a clear writes its sentence
                // after this.
                Status = string.Empty;
            }

            if (_transientStatus is not null && _filterWroteStatusBeforeTransient)
            {
                // The round-2 red team's L1: another transient ("Loading
                // files…", a tree refresh's) owns the line and remembers that
                // summary, so its end would put the stale summary back. The
                // memory is forgotten, and that end leaves the line empty.
                _statusBeforeTransient = string.Empty;
                _filterWroteStatusBeforeTransient = false;
            }

            return;
        }

        if (_filterUiContext is null)
        {
            if (!TryBeginSessionWork(out SessionWorkLease? lease))
            {
                return;
            }

            try
            {
                FilterOutcome outcome;
                using (lease)
                {
                    outcome = RunFilterQuery(query, scopeTag, CancellationToken.None);
                }

                ApplyFilterOutcome(query, scopeTag, outcome, automatic);
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.SidebarFilterFailed, exception);
                ReportFilterFailure("Could not filter files.");
            }

            lock (_filterCancellationGate)
            {
                _filterCompletion = Task.CompletedTask;
            }

            return;
        }

        var cancellation = new CancellationTokenSource();
        CancellationToken cancellationToken = cancellation.Token;
        lock (_filterCancellationGate)
        {
            if (SessionShutdownStarted)
            {
                cancellation.Dispose();
                _filterCompletion = previous;
                return;
            }

            _filterCancellation = cancellation;
        }

        if (!automatic)
        {
            // Plan 47 CB-16 (#1791, W9): transient. The run's outcome or
            // failure writes its own line; a successor writes; a cancel with
            // no successor (CancelPendingFilter) and an ended filter put it back.
            ShowTransientStatus(FilteringFilesStatus);
        }

        Task completion = FilterAfterDelayAsync(
            previous,
            query,
            scopeTag,
            generation,
            automatic,
            cancellation,
            cancellationToken);
        lock (_filterCancellationGate)
        {
            _filterCompletion = completion;
        }
    }

    /// <summary>The close's cancel: a run still pending refuses the close, and
    /// no run follows it. Plan 47 CB-46 (#1955): the field keeps its text, so
    /// the rows of an earlier run would stand under a query they do not
    /// answer. They go as a failed run's rows go, leaving a picked result
    /// detached for the next run that decides, and the Files line says the filter
    /// could not be applied, silently: the close's refusal is what is spoken.
    /// The next run, typed or a publication's, lists the field's results and
    /// writes its own line.</summary>
    internal bool CancelFilter()
    {
        bool wasPending = CancelPendingFilter();
        if (wasPending && IsFilterActive)
        {
            PublishFilterResults([], decidesMatching: false);
            KeysRowsChanged();
            WriteFilterStatus(FilterNotAppliedStatus);
            FilterRowsPublished?.Invoke(this, RowsPublishedEventArgs.SelectionKept);
        }

        return wasPending;
    }

    private bool CancelPendingFilter()
    {
        bool wasPending = IsFiltering;
        if (wasPending)
        {
            ++_filterGeneration;
        }

        CancelFilterCore();
        // Plan 47 CB-16 (P3a): no run follows this cancel (the close's
        // admission, a shutdown), so a "Filtering files…" still shown ends
        // here, whichever run showed it last: the user's, or a publication's
        // automatic run that superseded it. The close does not run the filter
        // again (XD1; the red team's M2).
        EndTransientStatus(FilteringFilesStatus);
        return wasPending;
    }

    internal Task CancelFilterAndGetCompletion()
    {
        _ = CancelPendingFilter();
        return FilterCompletion;
    }

    private void CancelFilterCore()
    {
        CancellationTokenSource? cancellation;
        lock (_filterCancellationGate)
        {
            cancellation = _filterCancellation;
            _filterCancellation = null;
        }

        if (cancellation is null)
        {
            return;
        }

        try
        {
            try
            {
                cancellation.Cancel();
            }
            catch (Exception exception)
            {
                // Cancellation is best-effort during teardown. A callback
                // failure must not prevent later producers from being canceled.
                HostLog.Write(HostDiagnosticEvent.SidebarFilterShutdownFailed, exception);
            }
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private async Task FilterAfterDelayAsync(
        Task previous,
        string query,
        string? scopeTag,
        int generation,
        bool automatic,
        CancellationTokenSource cancellation,
        CancellationToken cancellationToken)
    {
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // A prior request is terminal even when its UI callback
                // faulted. Keep the newest filter moving and retain a
                // privacy-safe diagnostic for the unexpected fault.
                HostLog.Write(HostDiagnosticEvent.SidebarFilterFailed, exception);
            }

            cancellationToken.ThrowIfCancellationRequested();
            await _filterDelay(cancellationToken).ConfigureAwait(false);
            if (!TryBeginSessionWork(out SessionWorkLease? lease))
            {
                return;
            }

            FilterOutcome? outcome = null;
            using (lease)
            {
                await _runFilterWorker(
                    () => outcome = RunFilterQuery(query, scopeTag, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (outcome is null)
            {
                throw new InvalidOperationException("Filter worker completed without an outcome.");
            }

            var applied = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _filterUiContext!.Post(
                _ =>
                {
                    try
                    {
                        if (!cancellationToken.IsCancellationRequested
                            && generation == _filterGeneration
                            && string.Equals(FilterText.Trim(), query, StringComparison.Ordinal)
                            && string.Equals(_scopeTag, scopeTag, StringComparison.Ordinal))
                        {
                            ApplyFilterOutcome(query, scopeTag, outcome, automatic);
                            // CB-35: last, after the outcome's rows and its status writes.
                            FilterRowsPublished?.Invoke(this, RowsPublishedEventArgs.SelectionKept);
                        }

                        applied.TrySetResult();
                    }
                    catch (Exception exception)
                    {
                        applied.TrySetException(exception);
                    }
                },
                null);
            await applied.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                HostLog.Write(HostDiagnosticEvent.SidebarFilterFailed, exception);
                await ReportFilterFailureAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            bool ownsCancellation = false;
            lock (_filterCancellationGate)
            {
                if (ReferenceEquals(_filterCancellation, cancellation))
                {
                    _filterCancellation = null;
                    ownsCancellation = true;
                }
            }

            if (ownsCancellation)
            {
                cancellation.Dispose();
            }
        }
    }

    private async Task ReportFilterFailureAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        var applied = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _filterUiContext!.Post(
                _ =>
                {
                    try
                    {
                        if (!cancellationToken.IsCancellationRequested)
                        {
                            ReportFilterFailure("Could not filter files.");
                            // CB-35: the failure's status line, laid out last, as a run's is.
                            FilterRowsPublished?.Invoke(this, RowsPublishedEventArgs.SelectionKept);
                        }

                        applied.TrySetResult();
                    }
                    catch (Exception exception)
                    {
                        applied.TrySetException(exception);
                    }
                },
                null);
            await applied.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            HostLog.Write(HostDiagnosticEvent.SidebarFilterFailed, exception);
        }
    }

    /// <summary>Plan 47 CB-40 (#1669, D9): a filter run's results, published
    /// over the list's rows. A row whose path and name are still a result's
    /// stays the same row, its container and UI Automation element with it,
    /// and takes the result's summary in place
    /// (<see cref="FileTreeNodeViewModel.TakeRowStateOf"/>); a row no longer a
    /// result leaves, and a new result arrives in its place in core's order. A
    /// kept row moves only when its place changed, by the tree's rule
    /// (<see cref="RowsThatStay"/>), with the reader's rows as anchors: the
    /// selected result and the result holding the keys. So a refresh under
    /// the filter, or a keystroke that leaves the reader's result a result,
    /// keeps the list's selection and the keys on it; every run rebuilt every
    /// row before, and the list's keeper landed the keys again. A run that
    /// publishes without the selected result hands it to the picked note's
    /// own tree row, or lets it go, silently, before the run's publication
    /// raises <see cref="FilterRowsPublished"/>
    /// (<see cref="HandAnUnshownSelectionToTheTree"/>).</summary>
    /// <param name="files">The run's results, in core's order.</param>
    /// <param name="decidesMatching">False for a failed run, whose empty list
    /// says nothing about what matches (the delta red team's Minor 2).</param>
    private void PublishFilterResults(IReadOnlyList<FileSummary> files, bool decidesMatching)
    {
        var current = new Dictionary<string, FileTreeNodeViewModel>(StringComparer.Ordinal);
        foreach (FileTreeNodeViewModel row in FilterResults)
        {
            _ = current.TryAdd(row.Path, row);
        }

        var kept = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        var desired = new List<FileTreeNodeViewModel>(files.Count);
        foreach (FileSummary summary in files)
        {
            var fresh = new FileTreeNodeViewModel(
                this,
                summary.Path,
                summary.Name,
                isDirectory: false,
                level: 1,
                hasChildren: false,
                summary: summary);
            if (current.Remove(summary.Path, out FileTreeNodeViewModel? row)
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

        // The merge judge's Minor 2: a run that publishes without the
        // selected result leaves the selection on a row no list shows, so it
        // goes to the picked note's own tree row, or lets go (the lead's
        // ruling on the delta red team's Minor 1). The usual cause is a
        // result that no longer matches, its file still there. The same holds
        // for a result pushed past the run's 500-row page while it still
        // matches, and for a gone file the tree's publication has not let go
        // of yet (its lookup failed, CB40-5, or a typed run published first),
        // where the tree's next publication lets go of the row. When the run
        // empties the list, the keys that were on the result land on its empty
        // notice. A failed run decides nothing and hands nothing off: it
        // leaves the reader's result detached, and the next run that decides
        // judges it by its path (the delta judge's Minor 1), dropping it as
        // above, or, when it lists the note again, making the note's new row
        // the selection, silently, marked in the list.
        FileTreeNodeViewModel? pickedResult = SelectedNode is { } picked
            && (FilterResults.Contains(picked) || ReferenceEquals(picked, _detachedResult))
                ? picked
                : null;
        FileTreeNodeViewModel? listedAgain = pickedResult is null
            ? null
            : desired.FirstOrDefault(row => string.Equals(row.Path, pickedResult.Path, StringComparison.Ordinal));
        bool dropsTheSelection = decidesMatching && pickedResult is not null && listedAgain is null;
        bool comesBack = decidesMatching && pickedResult is not null && listedAgain is not null && !ReferenceEquals(listedAgain, pickedResult);

        // Plan 47 CB-46 (#1955, 7287169201.2): after a hand-off the selection
        // is the note's tree row, which is no result, so the judgement above
        // never sees it. A run that decides and lists the note again while
        // that row is still the selection gives it back to the list. A
        // record whose row is no longer the selection is dropped.
        FileTreeNodeViewModel? handedOff = _handedOffSeat is { } recorded && ReferenceEquals(SelectedNode, recorded)
            ? recorded
            : null;
        if (handedOff is null)
        {
            _handedOffSeat = null;
        }

        FileTreeNodeViewModel? handedBack = decidesMatching && handedOff is not null
            ? desired.FirstOrDefault(row => string.Equals(row.Path, handedOff.Path, StringComparison.Ordinal))
            : null;
        if (!decidesMatching && pickedResult is not null)
        {
            _detachedResult = pickedResult;
        }
        else if (decidesMatching)
        {
            _detachedResult = null;
        }

        for (int index = FilterResults.Count - 1; index >= 0; index--)
        {
            if (!kept.Contains(FilterResults[index]))
            {
                FilterResults.RemoveAt(index);
            }
        }

        var selected = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        if (SelectedNode is { } selection && kept.Contains(selection))
        {
            _ = selected.Add(selection);
        }

        // The list's own mark, which it keeps while another list's row holds
        // the selection (Codex round 1).
        if (ResultsMarkProbe?.Invoke() is { } marked && kept.Contains(marked))
        {
            _ = selected.Add(marked);
        }

        var keys = new HashSet<FileTreeNodeViewModel>(ReferenceEqualityComparer.Instance);
        if (KeysRowProbe?.Invoke() is { } focused && kept.Contains(focused))
        {
            _ = keys.Add(focused);
        }

        // Plan 47 CB-41 (#1668, Call 14): the tree's move rule, shared with a
        // publication and a pin.
        OrderLevel(FilterResults, desired, selected, keys, moved: null, attachNew: null);
        if (dropsTheSelection)
        {
            HandAnUnshownSelectionToTheTree(pickedRowOnly: true);
            // Plan 47 CB-46 (#1955, 7287169201.2): the note's own tree row the
            // hand-off seated, if it seated one, for a later run that lists the
            // note again.
            _handedOffSeat = SelectedNode is { } seatedRow && InTree(seatedRow) ? seatedRow : null;
        }
        else if (comesBack && listedAgain is not null)
        {
            // The same note, listed again: its new row is the selection, as
            // the pick was, and the list marks it; the setter would open it
            // and say it again, so the seat is silent.
            if (SetField(ref _selectedNode, listedAgain, nameof(SelectedNode)))
            {
                RaiseCommandStates();
            }

            ResultsMarkSetter?.Invoke(listedAgain);
        }
        else if (handedBack is not null && handedOff is not null)
        {
            // Plan 47 CB-46 (#1955, 7287169201.2): the note a hand-off seated
            // in the tree, listed again: its new row is the selection, as the
            // pick was, and the list marks it, silently, as above. The tree's
            // row gives back the tree's selection the hand-off gave it.
            _handedOffSeat = null;
            if (SetField(ref _selectedNode, handedBack, nameof(SelectedNode)))
            {
                RaiseCommandStates();
            }

            handedOff.IsSelected = false;
            ResultsMarkSetter?.Invoke(handedBack);
        }
    }

    private FilterOutcome RunFilterQuery(string query, string? scopeTag, CancellationToken cancellationToken)
    {
        try
        {
            string[] requirements = _session.SidebarFilterDateRequirements(query);
            SidebarFilterDateWindow[] windows = BuildDateWindows(requirements);
            var files = new List<FileSummary>();
            string? cursor = null;
            ulong total = 0;
            string audioSummary = string.Empty;
            do
            {
                cancellationToken.ThrowIfCancellationRequested();
                SidebarFilterPage page = _session.FilterFiles(
                    query,
                    null,
                    scopeTag,
                    windows,
                    new Paging(cursor, PageLimit));
                files.AddRange(page.Files.Take((int)PageLimit - files.Count));
                total = page.Total;
                cursor = files.Count >= PageLimit ? null : page.NextCursor;
                audioSummary = page.AudioSummary;
            }
            while (cursor is not null);

            return new FilterOutcome(files, total, audioSummary, null);
        }
        catch (Exception exception) when (
            exception is VaultException or FormatException or ArgumentOutOfRangeException)
        {
            HostLog.Write(HostDiagnosticEvent.SidebarFilterFailed, exception);
            return new FilterOutcome([], 0, string.Empty, FilterNotAppliedStatus);
        }
    }

    private void ApplyFilterOutcome(string query, string? scopeTag, FilterOutcome outcome, bool automatic)
    {
        PublishFilterResults(outcome.Files, decidesMatching: outcome.Error is null);
        // Plan 47 CB-46 (#1955): a run that took away or brought back the result
        // the keys came from asks the File actions' states again.
        KeysRowsChanged();

        if (outcome.Error is not null)
        {
            _statusToReassert = null;
            ReportFilterFailure(outcome.Error);
        }
        else if (automatic && _statusToReassert is string reassert)
        {
            // Codex round 5: an AUTOMATIC refilter (tree publication)
            // must not erase the mutation's final status with the
            // filter summary, nor speak a redundant count after the
            // mutation result.
            _statusToReassert = null;
            WriteReassertedStatus(reassert);
        }
        else
        {
            // A USER-driven filter supersedes any pending mutation
            // reassert — the user asked for the summary.
            _statusToReassert = null;
            WriteFilterStatus(outcome.AudioSummary);
            if (_lastFilterAnnouncement != (query, scopeTag, outcome.Total))
            {
                _lastFilterAnnouncement = (query, scopeTag, outcome.Total);
                // W7-7 (R-3): the field never shows a tag scope, so the
                // count carries it and core renders the tag into the
                // sentence ("File list, 1 item. Filtered by tag two words.").
                _announce(new A11yEvent.FileListCount(
                    (uint)Math.Min(outcome.Total, uint.MaxValue),
                    scopeTag));
            }
        }
    }

    /// <summary>Plan 47 CB-46 (#1955, the round-2 red team's N2): a filter run's
    /// failure, shown and said as <see cref="ReportFailure(string, bool, bool, A11yPriority)"/> says it,
    /// and marked as the filter's line, so the filter's end can leave the line empty while
    /// no one else has written it since. A run with the filter still on writes its own
    /// line over it; only the end of the filter blanks it.</summary>
    private void ReportFilterFailure(string message) =>
        ReportFailure(message, writtenByFilter: true);

    /// <summary>Plan 47 CB-46 (#1955, 7167250354.3): a line the filter writes,
    /// a run's summary, marked as the filter's
    /// (<see cref="_statusWrittenByFilter"/>), so the filter's end can leave
    /// the line empty while no one else has written it since.</summary>
    private void WriteFilterStatus(string text) =>
        WriteStatus(text, writtenByTree: false, writtenByFilter: true);

    private sealed record FilterOutcome(
        IReadOnlyList<FileSummary> Files,
        ulong Total,
        string AudioSummary,
        string? Error);

    internal static SidebarFilterDateWindow[] BuildDateWindows(
        IEnumerable<string> requirements,
        DateTimeOffset? now = null,
        TimeZoneInfo? timeZone = null)
    {
        TimeZoneInfo zone = timeZone ?? TimeZoneInfo.Local;
        DateTimeOffset current = now ?? DateTimeOffset.Now;
        DateTime localNow = TimeZoneInfo.ConvertTime(current, zone).DateTime;
        DateTime today = DateTime.SpecifyKind(localNow.Date, DateTimeKind.Unspecified);
        var windows = new List<SidebarFilterDateWindow>();
        foreach (string requirement in requirements)
        {
            DateTime start = requirement switch
            {
                "@today" => today,
                "@yesterday" => today.AddDays(-1),
                "@last7d" => today.AddDays(-6),
                "@last30d" => today.AddDays(-29),
                _ when requirement.StartsWith('@')
                    && DateTime.TryParseExact(
                        requirement[1..],
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out DateTime parsed) => DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified),
                _ => throw new FormatException($"Unsupported date term {requirement}."),
            };
            DateTime end = requirement switch
            {
                "@last7d" or "@last30d" => today.AddDays(1),
                _ => start.AddDays(1),
            };
            windows.Add(new SidebarFilterDateWindow(
                requirement,
                ToUnixMilliseconds(start, zone),
                ToUnixMilliseconds(end, zone)));
        }

        return [.. windows];
    }

    private static long ToUnixMilliseconds(DateTime local, TimeZoneInfo zone)
    {
        DateTime safe = zone.IsInvalidTime(local) ? local.AddHours(1) : local;
        DateTime utc = TimeZoneInfo.ConvertTimeToUtc(safe, zone);
        return new DateTimeOffset(utc).ToUnixTimeMilliseconds();
    }
}
