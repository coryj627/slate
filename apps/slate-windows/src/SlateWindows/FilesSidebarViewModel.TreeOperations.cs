// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using uniffi.slate_uniffi;

namespace SlateWindows;

/// <summary>
/// Owns asynchronous tree refresh and snapshot-based bulk expansion, including
/// their shared generation boundary, cancellation, completion, and UI publish.
/// </summary>
internal sealed partial class FilesSidebarViewModel
{
    /// <summary>Plan 47 CB-16 (#1791): the asynchronous refresh's transient
    /// line (<see cref="ShowTransientStatus"/>).</summary>
    private const string LoadingFilesStatus = "Loading files…";

    // When present, tree providers and projection run through _runTreeWorker,
    // which must not execute inline on this context. RootNodes, Tags, Status,
    // and announcements are published only after posting back to this context.
    // A null context is the explicit synchronous/headless fallback.
    private readonly SynchronizationContext? _treeUiContext;
    private readonly Func<Action, CancellationToken, Task> _runTreeWorker;
    private readonly HashSet<string> _expandedPaths;
    private readonly object _treeRefreshCancellationGate = new();
    private readonly object _bulkExpandCancellationGate = new();
    private readonly SemaphoreSlim _treeProviderLane = new(1, 1);
    private CancellationTokenSource? _treeRefreshCancellation;
    private CancellationTokenSource? _bulkExpandCancellation;

    /// <summary>Plan 47 CB-46 (#1955 comment 7080803604, item 5): how many
    /// Expand loaded folders runs were cancelled while live and have not yet
    /// reached their last step. Such a run's read may still be out, so it
    /// counts as a folder load (<see cref="IsLoadingChildren"/>) while
    /// Expand loaded folders already reads as free.</summary>
    private int _cancelledBulkRunsReading;
    private Task _treeRefreshCompletion = Task.CompletedTask;
    private Task _expandLoadedCompletion = Task.CompletedTask;
    private int _treeGeneration;
    /// <summary>The tree generation whose outcome — its publication, or
    /// its failure report — has been applied (W7-7, codex PR 2 round 2):
    /// a refresh still running after that has nothing left to
    /// overwrite.</summary>
    private int _settledTreeGeneration;
    /// <summary>Plan 47 CB-41 (#1668, Codex rounds 2 and 3): the ordering the
    /// tree shows: the sort, the grouping and the pins its latest publication
    /// listed with, and the pins stepped in memory since. A later change whose
    /// refresh failed or was cancelled leaves it apart from the settings; null
    /// before the first publication.</summary>
    private DirectoryOrdering? _shownOrdering;
    /// <summary>Plan 47 CB-41 (#1668, Codex round 7): a folder's level was
    /// published since the latest whole-tree publication with another sort,
    /// grouping or pins than <see cref="_shownOrdering"/> records, so the tree
    /// shows levels in two orderings and the record cannot say which. Cleared
    /// by the next whole-tree publication.</summary>
    private bool _treeShowsMixedOrderings;
    private ObservableCollection<FileTreeNodeViewModel> _rootNodes = [];
    private bool _isExpandingLoaded;

    public ObservableCollection<FileTreeNodeViewModel> RootNodes
    {
        get => _rootNodes;
        private set => SetField(ref _rootNodes, value);
    }

    public IReadOnlySet<string> RestoredExpandedPaths => _expandedPaths;
    internal Task TreeRefreshCompletion => _treeRefreshCompletion;
    internal bool IsRefreshingTree => !_treeRefreshCompletion.IsCompleted;
    internal bool IsTreePublicationPending =>
        IsRefreshingTree && _settledTreeGeneration != _treeGeneration;
    internal Task ExpandLoadedCompletion => _expandLoadedCompletion;

    // W7-7 PR 7 (#1252, round 30): the awaited refreshes, each settled by
    // the publication of its generation or any later one, faulted by a
    // reported failure of one, cancelled when a cancellation leaves
    // nothing to publish (a close, a shutdown).
    // The result is whether the settling publication's tag tree failed.
    private readonly List<TreeRefreshWaiter> _treeRefreshWaiters = [];

    /// <summary>One awaited refresh: the generation that settles it, and —
    /// for the rescan's own refresh (codex AR-18 review round 2, finding 6)
    /// — the context a REPLACEMENT refresh inherits, since that
    /// replacement's publication settles this waiter: silent, the count
    /// report, and the run's cancellation.</summary>
    private sealed record TreeRefreshWaiter(
        int Generation,
        TaskCompletionSource<bool> Published,
        bool Silent,
        bool ReportCount,
        CancellationToken Cancellation);

    /// <summary>
    /// W7-7 PR 7 (#1252, round 30): <see cref="Refresh"/> as the Task a
    /// rescan awaits with its last page, before the Applied mark and the
    /// release — it completes when the tree this request produced (or a
    /// later one) has PUBLISHED on the owner context, faults when the
    /// refresh reported its failure ("Could not load files."), and is
    /// cancelled when the refresh was cancelled with nothing left to
    /// publish.
    /// </summary>
    /// <remarks>W7-7 PR 7 (F5): the caller's <paramref name="cancellation"/>
    /// — a rescan run's — is linked into this refresh's own, so it reaches
    /// the tree read and the tag tree: WB-25 pages the tag tree under a core
    /// token that cancellation cancels, checked after every page; a cancel
    /// stops inside core or between pages, nothing publishes, and the
    /// returned Task is cancelled at once.</remarks>
    internal Task RefreshAsync(bool reportCount = false, CancellationToken cancellation = default) =>
        StartAwaitedRefresh(reportCount, cancellation, silent: false);

    /// <summary>
    /// WB-10 (#1293, the owner's decision Q8): whether the tree shows a
    /// failure an explicit Refresh's recovery set re-checks — its latest
    /// refresh could not list the root or load the tags, or a folder level
    /// could not be listed ("Could not load folder").
    /// </summary>
    internal bool ShowsFailedLevelForRescan =>
        Volatile.Read(ref _treeShowsFailure) || Flatten(RootNodes).Any(node => node.ChildLoadFailed);

    // Written where a refresh settles, which can be its worker's thread.
    private bool _treeShowsFailure;

    /// <summary>How many tree refreshes have begun — for the facts.</summary>
    internal int TreeGenerationForTests => _treeGeneration;

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9; v2 §3, §6): the rescan's OWN tree refresh —
    /// <see cref="RefreshAsync"/> made silent, with a structured outcome.
    /// Nothing it hears speaks: a root-list failure ("Could not load
    /// files.") and a tag-tree failure ("Could not load tags: …") are shown
    /// on the sidebar's status line and returned as the number of failed
    /// operations (0, 1 or 2) for the rescan's one sentence to count. The
    /// run's token is linked in (F5); a cancellation throws.
    /// </summary>
    internal async Task<ulong> RefreshForRescanAsync(bool reportCount, CancellationToken cancellation)
    {
        try
        {
            bool tagTreeFailed = await StartAwaitedRefresh(reportCount, cancellation, silent: true);
            return tagTreeFailed ? 1UL : 0UL;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // The root list failed: nothing published.
            return 1UL;
        }
    }

    private Task<bool> StartAwaitedRefresh(bool reportCount, CancellationToken cancellation, bool silent)
    {
        if (cancellation.IsCancellationRequested)
        {
            return Task.FromCanceled<bool>(cancellation);
        }

        var published = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiter = new TreeRefreshWaiter(_treeGeneration + 1, published, silent, reportCount, cancellation);
        lock (_treeRefreshWaiters)
        {
            _treeRefreshWaiters.Add(waiter);
        }

        Refresh(reportCount, cancellation, silent);
        if (_treeGeneration < waiter.Generation)
        {
            // Refused before it began: the session is shutting down.
            lock (_treeRefreshWaiters)
            {
                _ = _treeRefreshWaiters.Remove(waiter);
            }

            _ = published.TrySetCanceled();
        }

        if (cancellation.CanBeCanceled)
        {
            CancellationTokenRegistration registration =
                cancellation.Register(() => published.TrySetCanceled(cancellation));
            _ = published.Task.ContinueWith(
                _ => registration.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        return published.Task;
    }

    /// <summary>Settle every awaited refresh up to
    /// <paramref name="generation"/>: published (no failure), failed, or
    /// cancelled.</summary>
    private void SettleTreeRefreshWaiters(
        int generation,
        Exception? failure,
        bool cancelled = false,
        bool tagTreeFailed = false)
    {
        if (!cancelled && generation == _treeGeneration)
        {
            // WB-10 (#1293): what the latest refresh left the tree showing.
            Volatile.Write(ref _treeShowsFailure, failure is not null || tagTreeFailed);
        }

        List<TreeRefreshWaiter> settled;
        lock (_treeRefreshWaiters)
        {
            settled = [.. _treeRefreshWaiters.Where(waiter => waiter.Generation <= generation)];
            _ = _treeRefreshWaiters.RemoveAll(waiter => waiter.Generation <= generation);
        }

        foreach (TaskCompletionSource<bool> published in settled.Select(waiter => waiter.Published))
        {
            _ = cancelled
                ? published.TrySetCanceled()
                : failure is null
                    ? published.TrySetResult(tagTreeFailed)
                    : published.TrySetException(failure);
        }
    }

    public bool IsExpandingLoaded
    {
        get => _isExpandingLoaded;
        private set => SetField(ref _isExpandingLoaded, value);
    }

    public IReadOnlyList<string> ExpandedDirectoryPaths() =>
        Flatten(RootNodes)
            .Where(node => node.IsDirectory && node.IsExpanded)
            .Select(node => node.Path)
            .ToArray();

    public void Refresh(bool reportCount = false) => Refresh(reportCount, CancellationToken.None, silent: false);

    /// <summary>The refresh, with a caller's cancellation linked into its
    /// own (W7-7 PR 7, F5): a cancelled caller publishes nothing.
    /// <paramref name="silent"/> — the rescan's own refresh — shows its
    /// failures on the status line without speaking them.</summary>
    private void Refresh(bool reportCount, CancellationToken external, bool silent)
    {
        if (SessionShutdownStarted)
        {
            return;
        }

        // W7-7 PR 7 (codex AR-18 review round 2, finding 6): this refresh's
        // publication settles every pending awaited refresh — a rescan's
        // among them — so it inherits a pending rescan refresh's context:
        // silent (its failures counted by the rescan, never spoken), the
        // count report, and the run's cancellation.
        CancellationToken[] inherited = [];
        lock (_treeRefreshWaiters)
        {
            TreeRefreshWaiter[] rescans =
            [
                .. _treeRefreshWaiters.Where(waiter => waiter.Silent && !waiter.Published.Task.IsCompleted),
            ];
            if (rescans.Length > 0)
            {
                silent = true;
                reportCount |= rescans.Any(waiter => waiter.ReportCount);
                inherited =
                [
                    .. rescans
                        .Select(waiter => waiter.Cancellation)
                        .Where(token => token.CanBeCanceled && token != external),
                ];
            }
        }

        CancellationTokenSource? inheritedLink = inherited.Length > 0
            ? CancellationTokenSource.CreateLinkedTokenSource([external, .. inherited])
            : null;
        if (inheritedLink is not null)
        {
            external = inheritedLink.Token;
        }

        CancelBulkExpansion();
        // Plan 47 CB-39: this refresh restores every open folder, so a Reveal
        // waiting on a folder load it cancels keeps waiting for its publication.
        CancelChildExpansions(listsTheFoldersItself: true);
        CancelTreeRefreshCore();
        if (RootNodes.Count > 0)
        {
            string[] liveExpansions = ExpandedDirectoryPaths().ToArray();
            _expandedPaths.Clear();
            _expandedPaths.UnionWith(liveExpansions);
        }

        int generation = ++_treeGeneration;
        DirectoryOrdering ordering = CaptureDirectoryOrdering();
        var expandedPaths = _expandedPaths.ToHashSet(StringComparer.Ordinal);
        int tagGeneration = _tagGeneration;
        // Plan 47 CB-40 (#1669, D2 (c)): a list's selection's file, which the
        // refresh's worker looks up, so the publication can let go of it if
        // it is gone.
        string? listRowPath = SelectedNode is { IsPlaceholder: false, IsGroupHeader: false, IsDirectory: false } selected
            && !InTree(selected)
                ? selected.Path
                : null;
        // Plan 47 CB-46 (46-50a, #2110): the folders the dual pane lists at
        // this publication, which the worker reads with the tree.
        PaneFolders? paneFolders = PaneFoldersToList();
        if (_treeUiContext is null)
        {
            using CancellationTokenSource? synchronousLink = inheritedLink;
            if (!TryBeginSessionWork(out SessionWorkLease? lease))
            {
                SettleTreeRefreshWaiters(generation, failure: null, cancelled: true);
                return;
            }

            try
            {
                TreeRefreshOutcome outcome;
                using (lease)
                {
                    outcome = BuildTreeRefresh(
                        ordering,
                        expandedPaths,
                        tagGeneration,
                        listRowPath,
                        paneFolders,
                        external);
                }

                ApplyTreeRefresh(outcome, reportCount, silent);
                _treeRefreshCompletion = Task.CompletedTask;
                SettleTreeRefreshWaiters(generation, failure: null, tagTreeFailed: outcome.Tags.Error is not null);
            }
            catch (OperationCanceledException) when (external.IsCancellationRequested)
            {
                // The caller was cancelled (a closing rescan): nothing
                // publishes and nothing is reported.
                SettleTreeRefreshWaiters(generation, failure: null, cancelled: true);
                _treeRefreshCompletion = Task.CompletedTask;
            }
            catch (VaultException exception)
            {
                // Plan 47 CB-39: this refresh cancelled a Reveal's folder load to
                // list the folder itself, and will not; the wait ends.
                EndWaitingReveal();
                SettleTreeRefreshWaiters(generation, exception);
                ReportTreeFailure($"Could not load files: {FailureDetail.Of(exception)}", silent);
                _treeRefreshCompletion = Task.CompletedTask;
            }
            catch (Exception exception)
            {
                HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, exception);
                EndWaitingReveal();
                SettleTreeRefreshWaiters(generation, exception);
                try
                {
                    ReportTreeFailure("Could not load files.", silent);
                }
                catch (Exception callbackException)
                {
                    HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, callbackException);
                }

                _treeRefreshCompletion = Task.CompletedTask;
            }

            return;
        }

        CancellationTokenSource cancellation = inheritedLink
            ?? (external.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(external)
                : new CancellationTokenSource());
        CancellationToken token = cancellation.Token;
        lock (_treeRefreshCancellationGate)
        {
            _treeRefreshCancellation = cancellation;
        }

        Task previous = _treeRefreshCompletion;
        // Plan 47 CB-16 (#1791, W9): transient. It ends at the publication
        // (ApplyTreeRefresh), at a cancel with no successor
        // (CancelTreeRefresh) and at a refused admission; a failure writes
        // its own line, and a successor keeps this one's memory.
        ShowTransientStatus(LoadingFilesStatus);
        _treeRefreshCompletion = RefreshTreeAsync(
            previous,
            generation,
            ordering,
            expandedPaths,
            tagGeneration,
            listRowPath,
            paneFolders,
            reportCount,
            silent,
            cancellation,
            token);
    }

    /// <summary>A tree failure's line: spoken, or — for the rescan's own
    /// refresh — shown on the status line only (the rescan counts it).</summary>
    private void ReportTreeFailure(string message, bool silent)
    {
        // Plan 47 CB-16 (#1791, W9): either way the line is the tree's own,
        // so a later refresh never puts it back.
        if (silent)
        {
            WriteTreeStatus(message);
            HoldStatusForPendingPublication();
            return;
        }

        ReportTreeReadFailure(message);
    }

    private async Task RefreshTreeAsync(
        Task previous,
        int generation,
        DirectoryOrdering ordering,
        IReadOnlySet<string> expandedPaths,
        int tagGeneration,
        string? listRowPath,
        PaneFolders? paneFolders,
        bool reportCount,
        bool silent,
        CancellationTokenSource cancellation,
        CancellationToken token)
    {
        // Publish the completion task before provider work can begin. Shutdown
        // can then cancel and observe a single coherent operation boundary.
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // A prior request is terminal even when its UI callback
                // faulted. Keep the newest refresh moving and retain a
                // privacy-safe diagnostic for the unexpected fault.
                HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, exception);
            }

            token.ThrowIfCancellationRequested();
            TreeRefreshOutcome? outcome = null;
            bool admitted = await RunAdmittedTreeWorkerAsync(
                () => outcome = BuildTreeRefresh(
                    ordering,
                    expandedPaths,
                    tagGeneration,
                    listRowPath,
                    paneFolders,
                    token),
                token).ConfigureAwait(false);
            if (!admitted)
            {
                // Plan 47 CB-16 (#1791, W9): refused (the session is shutting
                // down), so nothing publishes; the line ends on the tree's
                // context, as every other write of this refresh does, unless
                // a later refresh or a cancel owns it by then.
                _treeUiContext!.Post(
                    _ =>
                    {
                        try
                        {
                            if (generation == _treeGeneration)
                            {
                                EndTransientStatus(LoadingFilesStatus);
                            }
                        }
                        catch (Exception exception)
                        {
                            HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, exception);
                        }
                    },
                    null);
                return;
            }

            token.ThrowIfCancellationRequested();
            if (outcome is null)
            {
                throw new InvalidOperationException("Tree worker completed without an outcome.");
            }

            var applied = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _treeUiContext!.Post(
                _ =>
                {
                    try
                    {
                        if (!token.IsCancellationRequested && generation == _treeGeneration)
                        {
                            ApplyTreeRefresh(outcome, reportCount, silent);
                            SettleTreeRefreshWaiters(
                                generation,
                                failure: null,
                                tagTreeFailed: outcome.Tags.Error is not null);
                        }

                        applied.TrySetResult();
                    }
                    catch (Exception exception)
                    {
                        applied.TrySetException(exception);
                    }
                },
                null);
            try
            {
                await applied.Task.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (VaultException exception)
        {
            await ReportTreeRefreshFailureAsync(
                generation,
                $"Could not load files: {FailureDetail.Of(exception)}",
                exception,
                silent,
                token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            if (token.IsCancellationRequested)
            {
                return;
            }

            HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, exception);
            await ReportTreeRefreshFailureAsync(
                generation,
                "Could not load files.",
                exception,
                silent,
                token).ConfigureAwait(false);
        }
        finally
        {
            bool ownsCancellation = false;
            lock (_treeRefreshCancellationGate)
            {
                if (ReferenceEquals(_treeRefreshCancellation, cancellation))
                {
                    _treeRefreshCancellation = null;
                    ownsCancellation = true;
                }
            }

            if (ownsCancellation)
            {
                cancellation.Dispose();
            }
        }
    }

    private async Task ReportTreeRefreshFailureAsync(
        int generation,
        string message,
        Exception cause,
        bool silent,
        CancellationToken token)
    {
        if (token.IsCancellationRequested)
        {
            return;
        }

        var applied = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _treeUiContext!.Post(
                _ =>
                {
                    try
                    {
                        if (generation == _treeGeneration)
                        {
                            // Settled before the report: this generation will
                            // never publish, so its failure is not held for a
                            // publication — a later refresh must not revive it.
                            _settledTreeGeneration = generation;
                            // Plan 47 CB-39: this refresh cancelled a Reveal's
                            // folder load to list the folder itself, and will
                            // not; the wait ends.
                            EndWaitingReveal();
                            SettleTreeRefreshWaiters(generation, cause);
                            ReportTreeFailure(message, silent);
                        }

                        applied.TrySetResult();
                    }
                    catch (Exception exception)
                    {
                        applied.TrySetException(exception);
                    }
                },
                null);
            await applied.Task.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // Refresh is terminal even when dispatch or presentation fails.
            // Teardown joins this task, so retain diagnostics without faulting it.
            HostLog.Write(HostDiagnosticEvent.SidebarTreeRefreshFailed, exception);
            SettleTreeRefreshWaiters(generation, cause);
        }
    }

    private TreeRefreshOutcome BuildTreeRefresh(
        DirectoryOrdering ordering,
        IReadOnlySet<string> expandedPaths,
        int tagGeneration,
        string? listRowPath,
        PaneFolders? paneFolders,
        CancellationToken cancellationToken)
    {
        DirectoryLevel level = LoadDirectoryLevel(
            string.Empty,
            1,
            ordering: ordering,
            cancellationToken: cancellationToken);
        string? restoredOverflowPath = RestoreExpansionsForRefresh(
            level.Nodes,
            expandedPaths,
            ordering,
            cancellationToken);
        TagLoadOutcome tags = BuildTags(cancellationToken);
        var rootNodes = new ObservableCollection<FileTreeNodeViewModel>(level.Nodes);
        foreach (FileTreeNodeViewModel node in rootNodes)
        {
            node.AttachToTree(rootNodes);
        }

        return new TreeRefreshOutcome(
            rootNodes,
            level,
            restoredOverflowPath,
            tags,
            tagGeneration,
            listRowPath is null ? null : new ListRowFile(listRowPath, IndexHolds(listRowPath)),
            ordering,
            paneFolders,
            paneFolders is null ? null : ListThePaneFolders(paneFolders, rootNodes, cancellationToken));
    }

    /// <summary>Plan 47 CB-46 (46-50a, #2110): the refresh's worker reads the
    /// files of each folder the dual pane lists at the publication
    /// (<paramref name="pane"/>), so the window's thread reads none: the
    /// pane's folder, where a rename, a move or an undo moved it, and the
    /// folder the publication seats, when the fresh tree holds it. A read that
    /// fails is kept, for the step that would have shown it to
    /// report.</summary>
    private Dictionary<string, PaneListing> ListThePaneFolders(
        PaneFolders pane,
        IEnumerable<FileTreeNodeViewModel> rootNodes,
        CancellationToken cancellationToken)
    {
        var listings = new Dictionary<string, PaneListing>(StringComparer.Ordinal);
        void Read(string? folder)
        {
            if (folder is null || listings.ContainsKey(folder))
            {
                return;
            }

            try
            {
                listings[folder] = new PaneListing(
                    LoadDirectoryLevel(folder, 1, includeDirectories: false, cancellationToken: cancellationToken),
                    Failure: null);
            }
            catch (VaultException exception)
            {
                listings[folder] = new PaneListing(Level: null, exception);
            }
        }

        Read(pane.Relist);
        Read(pane.MovedTo);
        if (pane.Seat is { } seat
            && Flatten(rootNodes).Any(node => node is { IsDirectory: true, IsPlaceholder: false } && node.Path == seat))
        {
            Read(seat);
        }

        return listings;
    }

    /// <summary>Plan 47 CB-40 (#1669, D2 (c)): whether the index holds the
    /// file at <paramref name="path"/>, by its exact path; null when the
    /// lookup failed with a vault error, which decides nothing (any other
    /// failure fails the refresh, as the listing before it does). A list's row
    /// is a file (the dual
    /// pane lists files only, and every filter result is one), whose folder
    /// the tree need not have listed: the dual pane's folder is selected, not
    /// opened, in its usual use.</summary>
    private bool? IndexHolds(string path)
    {
        try
        {
            return _session.GetFileSummary(path) is not null;
        }
        catch (VaultException)
        {
            return null;
        }
    }

    private string? RestoreExpansionsForRefresh(
        IEnumerable<FileTreeNodeViewModel> nodes,
        IReadOnlySet<string> expandedPaths,
        DirectoryOrdering ordering,
        CancellationToken cancellationToken)
    {
        string? overflowPath = null;
        foreach (FileTreeNodeViewModel node in nodes.Where(node => node.IsDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!expandedPaths.Contains(node.Path))
            {
                continue;
            }

            node.MarkExpandedWithoutLoading();
            if (node.Children.Count > 0 && node.Children[0].IsPlaceholder)
            {
                DirectoryLevel childLevel = LoadDirectoryLevel(
                    node.Path,
                    node.Level + 1,
                    ordering: ordering,
                    cancellationToken: cancellationToken);
                node.ReplaceChildren(childLevel.Nodes);
                if (childLevel.Truncated)
                {
                    overflowPath ??= node.Path;
                }
            }

            string? descendantOverflowPath = RestoreExpansionsForRefresh(
                node.Children,
                expandedPaths,
                ordering,
                cancellationToken);
            overflowPath ??= descendantOverflowPath;
        }

        return overflowPath;
    }

    private void ApplyTreeRefresh(TreeRefreshOutcome outcome, bool reportCount, bool silent = false)
    {
        // Plan 47 CB-17b (#1866, D4): a publication raises each command once, at its end,
        // for the state it ends in. Its reconcile lets go of the selected row and seats the
        // renamed or rebuilt one again, so a selection verb (Rename, Move to…) went off and
        // on under the keys inside one publication. One that ends off moves the keys first
        // (CommandKeysFirst). The hold ends on a throw too.
        using IDisposable held = Commands.CommandKeysFirst.Hold();
        _settledTreeGeneration = _treeGeneration;
        _treePublishedOnce = true;
        _shownOrdering = outcome.Ordering;
        _treeShowsMixedOrderings = false;
        // WB-6 (#1515): the selected row's place, read before anything moves
        // — the reconcile removes a row from its kept folder's or group's own
        // rows, so the old tree cannot be walked afterwards — and an earlier
        // removal's landing nobody took is stale. Every publication, organic
        // or a rescan's, keeps the rows it did not change.
        SelectionPlace? place = SnapshotSelectionPlace(SelectedNode);
        SelectionPlace? treeRow = Flatten(RootNodes).FirstOrDefault(row => row.IsSelected) is { } selectedRow
            && !ReferenceEquals(selectedRow, SelectedNode)
                ? SnapshotSelectionPlace(selectedRow)
                : null;
        // Plan 47 CB-40 (#1669, D4): the tree row the keys are on, selected
        // or not, read with the selection before anything moves.
        SelectionPlace? keysRow = KeysRowProbe?.Invoke() is { } focused
            && SnapshotSelectionPlace(focused) is { InTree: true } keysPlace
                ? keysPlace
                : null;
        _ = TakeVanishedSelection();
        HashSet<FileTreeNodeViewModel> moved = PublishKeepingUnchangedRows(outcome.RootNodes, keysRow?.Row);
        if (outcome.TagGeneration == _tagGeneration)
        {
            ApplyTags(outcome.Tags, announce: !silent);
        }

        ScheduleFilter(automatic: true);
        // W5-4 F1/F2: a create staged an inline-rename hand-off; the
        // published tree is the first moment the new node exists to
        // select. Other mutations stage a plain selection/focus
        // reconciliation (red team, a11y 2).
        ConsumePendingRenameArm();
        ConsumePendingSelection(outcome.PaneListings);
        // Plan 47 CB-46 (46-50a, #2110): the dual pane's folder, read with the
        // tree, so the pane shows the vault as it is at every publication.
        RelistThePane(outcome.PaneFolders, outcome.PaneListings);
        // W6-2 PR A (contract A-8): a surface's "Reveal in File Tree" whose
        // node the previous tree had not materialised. Plan 47 CB-39: one more
        // listing step for it, which seats it, opens the next folder on its
        // path, or ends a wait for a row this publication shows is not there.
        // Plan 47 CB-46 (#1955): a step that throws is logged and ends the
        // wait; the tree has published, so the rest of this publication (the
        // selection's reconcile, the check projection, the status) runs, and
        // no failure line is said.
        AdvanceWaitingRevealKeepingThePublication();
        ReconcileSelectionAfterPublication(place, treeRow, keysRow, outcome.ListRowFile, moved);
        // Plan 47 CB-46 (#1955): a publication that took away or brought back
        // the row the keys came from asks the File actions' states again, at
        // the hold's end.
        KeysRowsChanged();

        // Project the AUTHORITATIVE checked set onto the published
        // nodes (codex rounds 4-5): a fresh node whose path is
        // checked re-checks silently; an entry is pruned only when
        // its ABSENCE is provable (the parent's real children are
        // materialized — or the root — and the path is not among
        // them). A checked descendant inside a COLLAPSED folder is
        // merely unmaterialized and survives. A truncated publication
        // proves nothing and prunes nothing.
        if (_batchChecked.Count > 0)
        {
            var materialized = new Dictionary<string, FileTreeNodeViewModel>(
                StringComparer.Ordinal);
            foreach (FileTreeNodeViewModel node in Flatten(RootNodes))
            {
                materialized[node.Path] = node;
            }

            // Absence pruning only from a COMPLETE publication (codex
            // round 6): any truncation — the root level or a restored
            // folder's overflow — makes the listing non-authoritative
            // for what does NOT exist.
            bool publicationComplete = !outcome.Level.Truncated
                && outcome.RestoredOverflowPath is null;
            foreach (string path in _batchChecked.Keys.ToList())
            {
                if (materialized.TryGetValue(path, out FileTreeNodeViewModel? node))
                {
                    _ = node.MarkBatchSelectedSilently();
                    continue;
                }

                if (!publicationComplete)
                {
                    continue;
                }

                string parent = ParentPath(path);
                bool absenceProvable = parent.Length == 0
                    || (materialized.TryGetValue(
                            parent, out FileTreeNodeViewModel? parentNode)
                        && parentNode.HasLoadedChildren);
                if (absenceProvable)
                {
                    _batchChecked.Remove(path);
                }
            }
        }

        BatchSelectionCount = _batchChecked.Count;
        // Plan 47 CB-16 (#1791, W9): every arm's line is the tree's own
        // (WriteTreeStatus), so no later refresh puts it back.
        if (outcome.Level.Truncated)
        {
            WriteTreeStatus(DirectoryOverflowStatus(string.Empty));
        }
        else if (reportCount)
        {
            WriteTreeStatus($"{outcome.Level.MaterializedCount:N0} top-level items."
                + (_settingsNotice is null ? string.Empty : $" {_settingsNotice}"));
        }
        else if (_settingsNotice is not null)
        {
            // Plan 47 CB-16 (drift 5, CD10): a refresh that does not count
            // writes the notice alone; no plain refresh writes a count.
            WriteTreeStatus(_settingsNotice);
        }
        else if (outcome.RestoredOverflowPath is string overflowPath)
        {
            WriteTreeStatus(DirectoryOverflowStatus(overflowPath));
        }

        // W7-7 PR 7 (v2 §6): a silent refresh's tag-tree failure is not
        // spoken — so it stays on the status line over this publication's
        // count, where it is seen; the rescan counts it.
        if (silent && outcome.TagGeneration == _tagGeneration && outcome.Tags.Error is string tagError)
        {
            WriteTreeStatus(tagError);
        }

        // The mutation result wins the turn over this publication's
        // own status arms (codex round 2) — a persistent condition
        // (overflow, settings notice) returns on the next organic
        // refresh.
        ReassertStatusAfterPublication();
        // WB-12 (#1505): the published levels' stale pins, after the
        // publication; the prune itself is silent.
        StartReportedPinPrunes();
        // Plan 47 CB-16 (#1791, W9): last, after the arms and the reassert. A
        // publication with nothing of its own to say puts back what
        // "Loading files…" replaced; a line any of them wrote stays.
        EndTransientStatus(LoadingFilesStatus);
    }

    internal bool CancelTreeRefresh()
    {
        bool wasPending = IsRefreshingTree;
        if (wasPending)
        {
            CancelBulkExpansion();
            CancelChildExpansions();
            ++_treeGeneration;
        }

        CancelTreeRefreshCore();
        if (wasPending)
        {
            // Plan 47 CB-39: the refresh a Reveal may be waiting for will not
            // publish (a close, a shutdown). Ending the wait is Call 15's choice:
            // a close refused after this re-issues a refresh, which would list
            // the folder, and a Reveal seated then is the late seat #1670 names.
            EndWaitingReveal();
        }

        SettleTreeRefreshWaiters(int.MaxValue, failure: null, cancelled: true);
        // Plan 47 CB-16 (#1791, P2e): the cancelled refresh has no successor
        // (the close's path, a shutdown), so its "Loading files…" ends here.
        EndTransientStatus(LoadingFilesStatus);

        return wasPending;
    }

    internal Task CancelTreeRefreshAndGetCompletion()
    {
        CancelTreeRefresh();
        return TreeRefreshCompletion;
    }

    private void CancelTreeRefreshCore()
    {
        CancellationTokenSource? cancellation;
        lock (_treeRefreshCancellationGate)
        {
            cancellation = _treeRefreshCancellation;
            _treeRefreshCancellation = null;
        }

        CancelAndDisposeWithoutThrowing(
            cancellation,
            HostDiagnosticEvent.SidebarTreeRefreshShutdownFailed);
    }

    private void CollapseAll()
    {
        // Plan 47 CB-46 (#1955): each folder closed asks the
        // File actions' states again; the hold asks each once, at the end, for
        // the state Collapse All ends in.
        using IDisposable held = Commands.CommandKeysFirst.Hold();
        CancelBulkExpansion();
        CancelChildExpansions();
        foreach (FileTreeNodeViewModel node in Flatten(RootNodes).Where(node => node.IsDirectory))
        {
            node.IsExpanded = false;
        }
    }

    private async Task ExpandLoadedAsync()
    {
        CancelBulkExpansion();
        // Plan 47 CB-39: this run lists the folders itself, so a waiting Reveal
        // keeps waiting.
        CancelChildExpansions(listsTheFoldersItself: true);
        var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        if (SessionShutdownStarted)
        {
            cancellation.Dispose();
            return;
        }

        lock (_bulkExpandCancellationGate)
        {
            _bulkExpandCancellation = cancellation;
        }

        Task treeRefresh = _treeRefreshCompletion;
        // Plan 47 CB-39: the folder the run is reading, until it lists it.
        FileTreeNodeViewModel? reading = null;
        try
        {
            // Plan 47 CB-46 (the red team's N-2): inside the try, so a handler
            // that throws as the flag turns on fails the run like any other
            // failure, and the finally still lets the run go.
            IsExpandingLoaded = true;
            await treeRefresh.WaitAsync(token);
            token.ThrowIfCancellationRequested();
            int generation = _treeGeneration;
            DirectoryOrdering ordering = CaptureDirectoryOrdering();
            FileTreeNodeViewModel[] materializedDirectories = Flatten(RootNodes)
                .Where(node => node.IsDirectory)
                .ToArray();
            foreach (FileTreeNodeViewModel node in materializedDirectories)
            {
                token.ThrowIfCancellationRequested();
                if (generation != _treeGeneration)
                {
                    return;
                }

                if (node.MarkExpandedWithoutLoading())
                {
                    // Plan 47 CB-46 (#1955): a row the keys
                    // came from inside it is shown again.
                    KeysRowsChanged();
                }

                if (node.IsPlaceholder
                    || (node.Children.Count > 0 && !node.Children[0].IsPlaceholder))
                {
                    await Task.Yield();
                    continue;
                }

                reading = node;
                (bool admitted, DirectoryLevel? level) = await LoadExpandedLevelAsync(
                    node,
                    ordering,
                    token);
                if (!admitted)
                {
                    return;
                }

                token.ThrowIfCancellationRequested();
                if (level is null)
                {
                    throw new InvalidOperationException(
                        "Tree worker completed without an expanded directory level.");
                }

                if (generation != _treeGeneration || !node.IsExpanded)
                {
                    return;
                }

                // Expand Loaded is deliberately snapshot-based: children that
                // materialize here are not recursively expanded in this run.
                // Plan 47 CB-41 (Codex round 4): a pin made while the run read
                // the folder.
                List<FileTreeNodeViewModel> listed = [.. level.Nodes];
                SortListedRows(listed, ordering);
                node.ReplaceChildren(listed);
                KeysRowsChanged();
                NoteLevelPublished(node.Path, ordering);
                reading = null;
                // Dispatcher publication boundary (codex round 7):
                // recursive check projection.
                ProjectBatchChecksOnto(level.Nodes);
                if (level.Truncated)
                {
                    // Plan 47 CB-16 (#1791, W9): the tree's own line.
                    WriteTreeStatus(DirectoryOverflowStatus(node.Path));
                }

                // Plan 47 CB-39: a waiting Reveal seats when this run lists
                // its row; it opens no folder here (the run opens them, and a
                // load would cancel the run). Plan 47 CB-46 (#1955): a step
                // that throws is logged and ends the wait; the folder stays
                // listed and the run goes on.
                AdvanceWaitingRevealKeepingThePublication(mayExpand: false);
                await Task.Yield();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            // Plan 47 CB-46 (the red team's L-A on ec891975; Codex round 1 on
            // 27ae92b3..43258678): a read that did not stop at the run's cancel
            // can still fail afterwards. A cancelled run's failure is logged
            // only: the reader cancelled it (Collapse all, a folder opened by
            // hand, a refresh, a refused close, a newer run), so it says no
            // failure line and ends no Reveal. A Reveal still waiting then is
            // one its canceller left or one asked after the cancel: a newer run
            // or the folder's own load lists the folder for it, or the step
            // below loads it afresh. A newer run owns the work only after its
            // cancel, so it is counted as cancelled too.
            if (token.IsCancellationRequested || ANewerBulkRunOwns(cancellation))
            {
                HostLog.Write(HostDiagnosticEvent.SidebarBulkExpansionFailed, exception);
            }
            else
            {
                // Plan 47 CB-39: a Reveal waiting through the folder whose read
                // failed ends, as it does when that folder's own load fails. A
                // Reveal waiting through any other folder keeps its step below.
                if (reading is not null)
                {
                    EndWaitingRevealThrough(reading);
                }

                ReportExpansionFailure(exception);
            }
        }
        finally
        {
            // Plan 47 CB-39: a Reveal still waiting takes its next step, which may
            // open a folder the run listed but did not, cancelled or not. A run
            // cancelled by a folder the reader opened by hand leaves the Reveal's
            // own folder unlisted, and that folder's load lists nothing on the
            // Reveal's path (and may fail), so this step is what lists it. A
            // refused close, the shutdown, a close's cancelled refresh, Collapse
            // all and a live run's failed read of the Reveal's own folder have
            // ended the wait already, so the step finds nothing; a Reveal asked
            // after one of them is the reader's, and the step walks it (a
            // folder whose own load is running is left to that load). After a
            // refresh, the load the step may start is the one that lists the
            // folder: the refresh leaves a folder whose own load runs to that
            // load (ListsItsRowsAgain). Plan 47 CB-46 (#1955): a step that throws
            // is logged and ends the wait.
            //
            // Plan 47 CB-46 (#1955 comment 7080803604, item 5; the lead's
            // calls): the run lets go of its cancellation before the step, so a
            // load the step starts cancels nothing of this run's. A run that
            // still owns it turns Expand loaded folders off here; a run that
            // was cancelled while live was turned off by that cancel, and only
            // stops counting as a folder load. When a newer run owns the
            // cancellation, that run lists the folders and takes its own steps,
            // so this run takes none: a load it started would cancel the newer
            // run. When no run owns it, the step runs as before.
            bool ownsCancellation = false;
            bool newerRunOwns = false;
            lock (_bulkExpandCancellationGate)
            {
                if (ReferenceEquals(_bulkExpandCancellation, cancellation))
                {
                    _bulkExpandCancellation = null;
                    ownsCancellation = true;
                }
                else
                {
                    newerRunOwns = _bulkExpandCancellation is not null;
                }
            }

            if (ownsCancellation)
            {
                IsExpandingLoaded = false;
            }
            else
            {
                _ = Interlocked.Decrement(ref _cancelledBulkRunsReading);
            }

            if (!newerRunOwns)
            {
                AdvanceWaitingRevealKeepingThePublication();
            }

            if (ownsCancellation)
            {
                cancellation.Dispose();
            }
        }
    }

    /// <summary>Plan 47 CB-46 (the red team's L-A): whether a run other than
    /// the one <paramref name="cancellation"/> belongs to owns Expand loaded
    /// folders now.</summary>
    private bool ANewerBulkRunOwns(CancellationTokenSource cancellation)
    {
        lock (_bulkExpandCancellationGate)
        {
            return _bulkExpandCancellation is not null
                && !ReferenceEquals(_bulkExpandCancellation, cancellation);
        }
    }

    private async Task<(bool Admitted, DirectoryLevel? Level)> LoadExpandedLevelAsync(
        FileTreeNodeViewModel node,
        DirectoryOrdering ordering,
        CancellationToken cancellationToken)
    {
        DirectoryLevel? level = null;
        bool admitted = await RunAdmittedTreeWorkerAsync(
            () => level = LoadDirectoryLevel(
                node.Path,
                node.Level + 1,
                ordering: ordering,
                cancellationToken: cancellationToken),
            cancellationToken).ConfigureAwait(false);

        return (admitted, level);
    }

    private async Task<bool> RunAdmittedTreeWorkerAsync(
        Action work,
        CancellationToken cancellationToken)
    {
        await _treeProviderLane.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Plan 47 CB-46 (#1955): a wait canceled as the lane frees can still
            // take it, so the lane goes back before any work starts.
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryBeginSessionWork(out SessionWorkLease? lease))
            {
                return false;
            }

            using (lease)
            {
                await _runTreeWorker(work, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            _treeProviderLane.Release();
        }
    }

    private void ReportExpansionFailure(Exception exception)
    {
        HostLog.Write(HostDiagnosticEvent.SidebarBulkExpansionFailed, exception);
        try
        {
            ReportTreeReadFailure("Could not expand loaded folders.");
        }
        catch (Exception callbackException)
        {
            HostLog.Write(HostDiagnosticEvent.SidebarBulkExpansionFailed, callbackException);
        }
    }

    private void CancelBulkExpansion()
    {
        CancellationTokenSource? cancellation;
        lock (_bulkExpandCancellationGate)
        {
            cancellation = _bulkExpandCancellation;
            _bulkExpandCancellation = null;
        }

        if (cancellation is not null)
        {
            // Plan 47 CB-46 (#1955 comment 7080803604, item 5): a live run is
            // cancelled, so Expand loaded folders is free at once and a press
            // starts a new run. The cancelled run's read may still be out; it
            // counts as a folder load until the run's last step, so a close is
            // still refused under it (the lead's option (i)).
            _ = Interlocked.Increment(ref _cancelledBulkRunsReading);
            try
            {
                IsExpandingLoaded = false;
            }
            catch (Exception exception)
            {
                // A handler that throws on the state change must not keep the
                // run from being cancelled below: nothing else holds its
                // cancellation any more (Codoki on #2225).
                HostLog.Write(HostDiagnosticEvent.SidebarBulkExpansionShutdownFailed, exception);
            }
        }

        CancelAndDisposeWithoutThrowing(
            cancellation,
            HostDiagnosticEvent.SidebarBulkExpansionShutdownFailed);
    }

    private static void CancelAndDisposeWithoutThrowing(
        CancellationTokenSource? cancellation,
        HostDiagnosticEvent failureEvent)
    {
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
                HostLog.Write(failureEvent, exception);
            }
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    /// <summary>Cancels a running Expand loaded folders run. Plan 47 CB-39: a
    /// Reveal waiting for the run to list its folder ends. A refused close and
    /// the shutdown cancel the run here, and ending the wait there is Call 15's
    /// choice: a later refresh may list the folder, and a Reveal seated then is
    /// the late seat #1670 names.</summary>
    public void CancelExpandLoaded()
    {
        // Plan 47 CB-46 (item 5): a run cancelled earlier whose read is still
        // out is running here too, so a refused close still ends the wait.
        bool running = IsExpandingLoaded || Volatile.Read(ref _cancelledBulkRunsReading) > 0;
        CancelBulkExpansion();
        if (running)
        {
            EndWaitingReveal();
        }
    }

    private sealed record TreeRefreshOutcome(
        ObservableCollection<FileTreeNodeViewModel> RootNodes,
        DirectoryLevel Level,
        string? RestoredOverflowPath,
        TagLoadOutcome Tags,
        int TagGeneration,
        ListRowFile? ListRowFile,
        DirectoryOrdering Ordering,
        PaneFolders? PaneFolders,
        Dictionary<string, PaneListing>? PaneListings);

    /// <summary>Plan 47 CB-40 (#1669, D2 (c)): the file of the list's row that
    /// held the selection when the refresh was asked for, and whether the
    /// index holds it (null: the lookup failed).</summary>
    private sealed record ListRowFile(string Path, bool? Indexed);
}
