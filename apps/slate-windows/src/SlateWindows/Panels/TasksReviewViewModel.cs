// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using uniffi.slate_uniffi;

namespace SlateWindows.Panels;

/// <summary>The mac TaskReviewFilter, ported: chips over the FFI
/// TaskFilter. Windows are UTC-midnight based — the documented V1
/// limitation both platforms share, so the two platforms agree on
/// which tasks are overdue.</summary>
internal enum TaskReviewFilter
{
    All,
    DueToday,
    Overdue,
    ThisWeek,
}

/// <summary>What the workspace did with a review toggle request
/// (adversarial round 1): the states are NOT collapsible — only a
/// STARTED toggle may arm a pending refresh, only a STALE refusal
/// should reload the snapshot, and a dirty refusal changes nothing.</summary>
internal enum ReviewToggleRoute
{
    /// <summary>No open tab holds the file — the review toggles the
    /// session directly.</summary>
    NoOpenTab,

    /// <summary>An open tab holds unsaved changes; the refusal was
    /// announced. Nothing changed.</summary>
    RefusedDirty,

    /// <summary>The tab refused because an earlier toggle is still
    /// in flight; the refusal was announced. Nothing changed —
    /// mapping this to Started would arm a refresh for an operation
    /// that never ran (adversarial round 2).</summary>
    RefusedBusy,

    /// <summary>The row's snapshot no longer matches the open tab's
    /// saved content; the conflict was announced. The snapshot needs
    /// a reload.</summary>
    RefusedStale,

    /// <summary>The tab's guarded toggle started; its completion
    /// arrives as a whole-document refresh.</summary>
    Started,
}

/// <summary>Plan 47 CB-46 (#1955, 6934738955.5): what the workspace did with a
/// review toggle at its turn, inside the review's ticket. A refusal is
/// announced as at request. <see cref="ReviewToggleRoute.Started"/> comes with
/// the tab that passed the workspace's gates and the completion its toggle
/// reports to: the review runs that tab's toggle inside its own ticket, so a
/// write queued behind the review meanwhile still waits for it.</summary>
internal readonly record struct ReviewToggleTurn(
    ReviewToggleRoute Route,
    WorkspaceTabViewModel? Tab,
    Action<SaveReport?, VaultException?, string?, bool>? Completion)
{
    /// <summary>The route. <see cref="ReviewToggleRoute.Started"/> holds only
    /// with a tab to run the toggle on: with none it reads as
    /// <see cref="ReviewToggleRoute.NoOpenTab"/>, so no toggle is taken as
    /// started that nothing runs.</summary>
    public ReviewToggleRoute Route { get; } =
        Route == ReviewToggleRoute.Started && Tab is null ? ReviewToggleRoute.NoOpenTab : Route;
}

/// <summary>What the workspace did with a review row ACTIVATION
/// (adversarial round 6): the snapshot's byte offset and line are
/// only meaningful against the content they were read from, so the
/// workspace verifies the row's hash against the target tab's SAVED
/// content before scrolling — the toggle paths already guard this
/// same stale-identity condition, and an unguarded scroll lands on
/// unrelated text while announcing success.</summary>
internal enum ReviewOpenRoute
{
    /// <summary>The task's file was already the active note; the
    /// caret moved in place.</summary>
    ScrolledInPlace,

    /// <summary>The file was opened first, then the caret moved.</summary>
    Opened,

    /// <summary>The target's saved content no longer matches the
    /// row's snapshot; nothing scrolled. The snapshot needs a
    /// reload.</summary>
    RefusedStale,

    /// <summary>The target tab holds unsaved edits (adversarial
    /// round 8): the saved hash still matches, but the LIVE text the
    /// caret would move through has shifted — a saved-content offset
    /// can land on unrelated words. Nothing scrolled; the snapshot
    /// stays valid.</summary>
    RefusedDirty,

    /// <summary>The file could not be opened; nothing scrolled and
    /// nothing is announced (the refused-open posture).</summary>
    OpenFailed,
}

/// <summary>
/// W4-3 (#735): the vault-wide Tasks Review leaf — the mac
/// TasksReviewPanel flow, ported. An explicit SNAPSHOT: it loads on
/// first reveal, filter change, or the review command, and
/// deliberately does NOT auto-refresh on unrelated saves (a mac
/// auto-refresh was tried and removed: it reset paging and
/// re-queried a hidden pane). Toggles re-query page one because
/// filter-window membership may change.
/// </summary>
internal sealed class TasksReviewViewModel : PanelWorkScheduler
{
    /// <summary>Mac page size.</summary>
    internal const uint PageSize = 200;

    private const long DayMs = 24L * 60 * 60 * 1000;

    private readonly VaultSession _session;
    private readonly Action<A11yEvent> _announce;
    private readonly Func<string, TaskItem, string, ReviewOpenRoute> _activateRow;
    private readonly Func<string, TaskItem, string, ReviewToggleRoute> _toggleViaOpenTab;
    private readonly Func<string, TaskItem, string, ReviewToggleTurn>? _toggleViaOpenTabAtItsTurn;
    private readonly INoteSaveChain _chain;
    private readonly Func<DateTimeOffset> _clock;

    private TaskReviewFilter _activeFilter = TaskReviewFilter.All;
    private string? _nextCursor;
    private long _totalFiltered;
    private bool _isLoading;
    private bool _isLoadingMore;
    private string? _loadError;
    private int _loadRequestId;

    /// <summary>#2004: the task a direct toggle changed, with the page-one
    /// request its reload made. Any other page one replaces it with null,
    /// and the publication of its request spends it.</summary>
    private (int RequestId, string Path, TaskItem Task)? _toggledReload;
    private int _loadMoreToken;
    private ulong _snapshotGeneration;
    private TaskFilter? _snapshotFilter;
    private TaskReviewFilter? _publishedFilter;

    /// <summary>Each filter's last published total — what a chip names
    /// while its own page loads — and the filters DEPARTED since the last
    /// page published, whose chips keep that name until one does
    /// (<see cref="FilterAutomationName"/>).</summary>
    private readonly Dictionary<TaskReviewFilter, long> _publishedTotals = [];
    private readonly HashSet<TaskReviewFilter> _departedSincePublication = [];
    /// <summary>Each path a tab-routed toggle started on, with the task it
    /// toggled, whose reload keeps that task's row (#2004).</summary>
    private readonly Dictionary<string, TaskItem> _pendingToggleRefreshPaths =
        new(StringComparer.Ordinal);

    /// <summary>Fired on the UI thread for each path whose pending
    /// repair succeeded inside a load worker (adversarial round 15):
    /// the workspace refreshes the note panel so both task surfaces
    /// converge, not just this one.</summary>
    internal Action<string>? RepairLanded { get; set; }

    private readonly TaskIndexRepairCoordinator _repairs;

    public TasksReviewViewModel(
        VaultSession session,
        Action<A11yEvent> announce,
        Func<string, TaskItem, string, ReviewOpenRoute> activateRow,
        Func<string, TaskItem, string, ReviewToggleRoute> toggleViaOpenTab,
        INoteSaveChain chain,
        Func<DateTimeOffset>? clock = null,
        TaskIndexRepairCoordinator? repairs = null,
        bool synchronousForTests = false,
        Func<string, TaskItem, string, ReviewToggleTurn>? toggleViaOpenTabAtItsTurn = null)
        : base(synchronousForTests)
    {
        _session = session;
        _announce = announce;
        _activateRow = activateRow;
        _toggleViaOpenTab = toggleViaOpenTab;
        _toggleViaOpenTabAtItsTurn = toggleViaOpenTabAtItsTurn;
        _chain = chain;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _repairs = repairs ?? new TaskIndexRepairCoordinator(session);
    }

    public ObservableCollection<ReviewTaskRowViewModel> Rows { get; } = [];

    public TaskReviewFilter ActiveFilter
    {
        get => _activeFilter;
        private set
        {
            if (SetField(ref _activeFilter, value))
            {
                RaiseStateChanges();
            }
        }
    }

    public bool IsLoading => _isLoading;

    public bool IsLoadingMore => _isLoadingMore;

    public bool HasMore => _nextCursor is not null;

    /// <summary>The index of the first row the last load-more appended —
    /// where the keys go when "Load more" disappears under them (W7-7 PR
    /// 4b, the sweep's G4); null when it appended none.</summary>
    internal int? LastAppendStart { get; private set; }

    /// <summary>#2004: the row the window selects when a direct toggle's own
    /// page one publishes: the toggled task's row, else the nearest row after
    /// it on the page it replaced that is still shown, else the nearest row
    /// before it, else null. It is set only while <see
    /// cref="FirstPagePublished"/> runs, and null for every other
    /// publication.</summary>
    internal ReviewTaskRowViewModel? RowToKeep { get; private set; }

    /// <summary>#2004: raised at the end of every page one that publishes
    /// rows, after its state changes.</summary>
    internal event EventHandler? FirstPagePublished;

    internal int LoadRequestIdForTests => _loadRequestId;

    /// <summary>Mac header, verbatim: "Tasks Review, showing N of M"
    /// while a next page exists, else "Tasks Review, N shown".</summary>
    public string Header => _nextCursor is not null
        ? $"Tasks Review, showing {Rows.Count} of {_totalFiltered}"
        : $"Tasks Review, {Rows.Count} shown";

    /// <summary>Mac state sentences, verbatim (the error header uses
    /// the typographic apostrophe the mac source ships).</summary>
    public string? EmptyMessage =>
        _loadError is { Length: > 0 } error
            ? $"Couldn’t load tasks. {error}"
        : _isLoading && Rows.Count == 0 ? "Loading tasks…"
        : Rows.Count == 0 ? $"No tasks matching {DisplayName(ActiveFilter)}."
        : null;

    /// <summary>Mac load-more strings, verbatim; remaining clamped
    /// to zero.</summary>
    public string LoadMoreLabel =>
        _isLoadingMore ? "Loading more tasks…" : "Load more tasks";

    public string LoadMoreAutomationName => _isLoadingMore
        ? "Loading more tasks"
        : $"Load more tasks. {Math.Max(0, _totalFiltered - Rows.Count)} remaining.";

    public string LoadMoreHelpText =>
        "Fetches the next page of vault tasks matching the active filter.";

    public static string DisplayName(TaskReviewFilter filter) => filter switch
    {
        TaskReviewFilter.DueToday => "Due today",
        TaskReviewFilter.Overdue => "Overdue",
        TaskReviewFilter.ThisWeek => "This week",
        _ => "All",
    };

    /// <summary>
    /// The active chip speaks the filter TOTAL, not the loaded-page count
    /// (mac chip labels, verbatim).
    /// </summary>
    /// <remarks>
    /// W7-7 PR 4 (#1247; the owner's decision, the completeness sweep's
    /// G22): a count is only ever one that was PUBLISHED. While a newly
    /// chosen filter's page loads, its chip names that filter's last
    /// published total, else no count at all — never the "0 tasks" of the
    /// cleared page, which an arrow's check-then-focus would put into the
    /// focus speech itself — and every chip departed since the last page
    /// published keeps its name until a page publishes, so the radio an
    /// arrow leaves is not renamed while it still holds the keys. The
    /// departures are tracked apart from the publications (codex PR 4 round
    /// 7 finding 3): arrowing A→B and back to A before B's page arrived
    /// renamed B while it still held the keys, because only the last
    /// PUBLISHED filter — A — kept its count.
    /// </remarks>
    public string FilterAutomationName(TaskReviewFilter filter)
    {
        long? count = filter == ActiveFilter
            ? _publishedFilter == filter ? _totalFiltered : HeldTotal(filter)
            : _departedSincePublication.Contains(filter) ? HeldTotal(filter) : null;
        return count is { } total
            ? $"{DisplayName(filter)}, {total} " + (total == 1 ? "task" : "tasks")
            : DisplayName(filter);
    }

    private long? HeldTotal(TaskReviewFilter filter) =>
        _publishedTotals.TryGetValue(filter, out long total) ? total : null;

    public static string FilterHelpText(TaskReviewFilter filter) =>
        $"Filter the review to {DisplayName(filter).ToLowerInvariant()} tasks.";

    /// <summary>The mac filter windows: UTC-midnight based. dueToday
    /// = open + [today, +1d); overdue = open + [0, today); thisWeek
    /// = open + [today, +7d); all = everything including done.</summary>
    internal TaskFilter ToTaskFilter(TaskReviewFilter filter)
    {
        long todayStart = _clock().ToUnixTimeMilliseconds() / DayMs * DayMs;
        return filter switch
        {
            TaskReviewFilter.DueToday => new TaskFilter(
                false, todayStart, todayStart + DayMs, null),
            TaskReviewFilter.Overdue => new TaskFilter(
                false, 0, todayStart, null),
            TaskReviewFilter.ThisWeek => new TaskFilter(
                false, todayStart, todayStart + (7 * DayMs), null),
            _ => new TaskFilter(null, null, null, null),
        };
    }

    /// <summary>Rail reveal (mac ensureVaultTasksLoaded): idempotent
    /// — loads only when no page for the chosen filter has published,
    /// nothing is in flight, and no error is showing. An EMPTY published
    /// page counts as loaded (W7-7 PR 4b, AR-59): the rail's arrows reveal
    /// the leaf on every pass, and testing for rows re-ran the query on
    /// each.</summary>
    public void EnsureLoaded()
    {
        if (_publishedFilter == ActiveFilter || _isLoading || _loadError is not null)
        {
            return;
        }
        LoadFirstPage();
    }

    /// <summary>The review command (mac openTasksReview): always a
    /// FRESH first page; the caller announces TasksReviewShown.</summary>
    public void ForceReload() => LoadFirstPage();

    /// <summary>Filter chip commit: re-query and announce (mac
    /// applyTaskReviewFilter). Re-selecting the active filter is a
    /// no-op.</summary>
    /// <param name="announce">False on the radio group's arrow route
    /// (W7-7 PR 4, #1247): the chip is checked before it takes focus, and
    /// its focus speech names the filter — the line would repeat it.</param>
    public void ApplyFilter(TaskReviewFilter filter, bool announce = true)
    {
        if (filter == ActiveFilter)
        {
            return;
        }
        // The chip departed keeps its name until a page publishes.
        _ = _departedSincePublication.Add(ActiveFilter);
        ActiveFilter = filter;
        if (announce)
        {
            _announce(new A11yEvent.TasksFilterSet(DisplayName(filter)));
        }
        LoadFirstPage();
    }

    /// <param name="toggled">The task a direct toggle changed, when this is
    /// that toggle's reload (#2004).</param>
    private void LoadFirstPage((string Path, TaskItem Task)? toggled = null)
    {
        int requestId = ++_loadRequestId;
        _toggledReload = toggled is { } changed ? (requestId, changed.Path, changed.Task) : null;
        // Starting a fresh page invalidates any in-flight load-more
        // (adversarial round 1): its stale completion must neither
        // append nor leave the button stuck on "Loading more tasks…".
        _ = ++_loadMoreToken;
        _isLoadingMore = false;
        // The CONCRETE filter (clock-derived UTC bounds) is fixed at
        // request time and rides with the page (adversarial round 3):
        // load-more must page the SAME population, so recomputing the
        // window from a later clock — after a UTC midnight — would
        // append rows from a different day's window to this page.
        TaskReviewFilter requestFilter = ActiveFilter;
        TaskFilter concreteFilter = ToTaskFilter(requestFilter);
        // A DIFFERENT filter than the published rows clears them NOW,
        // not at publication (adversarial round 5): during the
        // in-flight window the old population would render under the
        // new chip — mislabeled rows, the old total, and toggles
        // acting outside the selected filter. Same-filter reloads
        // keep their rows (a refresh over a still-valid population).
        if (_publishedFilter is { } published && requestFilter != published)
        {
            Rows.Clear();
            _nextCursor = null;
            _totalFiltered = 0;
            _snapshotFilter = null;
            _publishedFilter = null;
        }
        _isLoading = true;
        _loadError = null;
        RaiseStateChanges();
        StartWork(() =>
        {
            // Retry outstanding repairs first; while ANY remains
            // failed the index is known stale and the query is
            // BARRED (adversarial round 15) — publishing it would
            // resurrect rolled-back rows as ghosts. The failure
            // keeps the last honest snapshot (same-filter posture).
            RepairSweep sweep = _repairs.Retry();
            // The clean-state ticket is ATOMIC (round 18): a
            // pending-check followed by a separate epoch capture let
            // a failing repair register in the gap with its advanced
            // epoch as the baseline — the post-read comparison then
            // passed over a known-stale read.
            if (!TryAwaitCleanTicket(out long quarantineEpoch))
            {
                Post(() =>
                {
                    AnnounceRepairsLanded(sweep);
                    PublishFirstPage(
                        requestId,
                        page: null,
                        sweep.LastError ?? "The vault index needs repair.",
                        0,
                        concreteFilter,
                        requestFilter);
                });
                return;
            }
            TaskWithLocationPage? page = null;
            string? failure = null;
            ulong generation = 0;
            try
            {
                // The generation and the page must describe the SAME
                // index state, so the generation is re-read after the
                // query (adversarial round 2: checking only before
                // leaves a window where a save lands between check
                // and query). A mismatch retries; if writes keep
                // landing, the PRE-query generation is kept — it can
                // never match the live index again, so the next
                // load-more reloads instead of appending. The safe
                // direction, never the corrupt one.
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    generation = _session.TasksIndexRevision();
                    InterleaveForTests?.Invoke();
                    page = _session.TasksInVault(
                        concreteFilter, new Paging(null, PageSize));
                    if (_session.TasksIndexRevision() == generation)
                    {
                        break;
                    }
                }
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                failure = FailureDetail.Of(exception);
            }
            // Re-validated AFTER the query, BEFORE publication
            // (adversarial round 16): a post-write failure that
            // registered between the sweep and the query moved no
            // revision counter — its index transaction ROLLED BACK —
            // so only the quarantine epoch can prove the rows were
            // read from a clean index.
            if (failure is null && _repairs.Epoch != quarantineEpoch)
            {
                page = null;
                failure = "The vault index needs repair.";
            }
            Post(() =>
            {
                AnnounceRepairsLanded(sweep);
                PublishFirstPage(
                    requestId, page, failure, generation, concreteFilter,
                    requestFilter);
            });
        });
    }

    /// <summary>Worker-side clean-ticket acquisition (round 19): a
    /// ticket blocked ONLY by mutation leases is a live write a few
    /// milliseconds from settling — retry briefly instead of
    /// flashing the repair banner at every ordinary toggle. A ticket
    /// blocked by pending repairs refuses immediately.</summary>
    private bool TryAwaitCleanTicket(out long epoch)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (_repairs.TryBeginCleanQuery(out epoch, out bool leasesOnly))
            {
                return true;
            }
            // Leases are transient (one bounded file write), but a
            // loaded CI runner can hold one past a short budget —
            // and a barred FIRST page has no auto-retry, so patience
            // here beats a stuck banner (10s total).
            if (!leasesOnly || attempt >= 200)
            {
                return false;
            }
            Thread.Sleep(50);
        }
    }

    /// <summary>UI-thread tail of a repair sweep: paths repaired
    /// inside a load worker also refresh the note panel through the
    /// workspace seam (round 15 — both surfaces converge, not just
    /// this one).</summary>
    private void AnnounceRepairsLanded(RepairSweep sweep)
    {
        foreach (string repaired in sweep.Repaired)
        {
            RepairLanded?.Invoke(repaired);
        }
    }

    /// <summary>Test seam: runs between the generation snapshot and
    /// the index query inside both load workers, where a concurrent
    /// save is otherwise impossible to schedule deterministically.</summary>
    internal Action? InterleaveForTests { get; set; }

    /// <summary>Test seam (adversarial round 11): runs inside the
    /// direct-toggle worker after the core write succeeded —
    /// throwing here simulates the core's partial-failure window
    /// (file written, index commit failed) with a real landed
    /// write.</summary>
    internal Action? DirectToggleFaultForTests { get; set; }

    /// <summary>Plan 47 CB-9a test seam: runs on the direct (tabless)
    /// toggle's worker before its core call, inside the repair lease. A fact
    /// holds the toggle there, counts it, or throws.</summary>
    internal Action? DirectToggleBeforeWriteForTests { get; set; }

    /// <summary>Plan 47 CB-14 test seam: runs inside the direct toggle's
    /// read-back after a failed write, within its guard, so a fact can make
    /// that read-back unreadable (the disk's hash unknown).</summary>
    internal Action? DirectToggleReadBackFaultForTests { get; set; }

    /// <summary>Internal so stale-ordering is testable
    /// deterministically (the PublishOutline pattern).</summary>
    internal void PublishFirstPage(
        int requestId,
        TaskWithLocationPage? page,
        string? failure,
        ulong generation = 0,
        TaskFilter? concreteFilter = null,
        TaskReviewFilter? requestFilter = null)
    {
        if (requestId != _loadRequestId)
        {
            return;
        }
        // #2004: this request's publication spends the toggle's record,
        // whether it lands rows or fails.
        (int RequestId, string Path, TaskItem Task)? toggled =
            _toggledReload is { } record && record.RequestId == requestId ? record : null;
        _toggledReload = null;
        if (failure is not null || page is null)
        {
            // A failed SAME-filter refresh keeps existing rows (mac
            // keeps rows on failed load-more; first-page parity). A
            // failed load for a DIFFERENT filter than the published
            // rows must NOT leave them actionable (adversarial round
            // 4): the new chip would label old-filter rows, Load More
            // would page the dead population, and toggles would act
            // outside the selected filter — mac hides the list here.
            _loadError = failure ?? "The vault could not be read.";
            _isLoading = false;
            if (requestFilter is { } requested
                && requested != _publishedFilter)
            {
                Rows.Clear();
                _nextCursor = null;
                _totalFiltered = 0;
                _snapshotFilter = null;
                _publishedFilter = null;
            }
            RaiseStateChanges();
            return;
        }
        _snapshotGeneration = generation;
        // Stored only on SUCCESS: rows and cursor stay bound to the
        // concrete window they were queried with (round 3), and the
        // chip state to the population it actually shows (round 4).
        _snapshotFilter = concreteFilter;
        _publishedFilter = requestFilter ?? ActiveFilter;
        ReviewTaskRowViewModel[] replaced = toggled is null ? [] : [.. Rows];
        Rows.Clear();
        foreach (TaskWithLocation row in page.Items)
        {
            Rows.Add(new ReviewTaskRowViewModel(row));
        }
        _nextCursor = page.NextCursor;
        _totalFiltered = checked((long)page.TotalFiltered);
        _publishedTotals[_publishedFilter.Value] = _totalFiltered;
        // The winning page is installed: the chips departed while it loaded
        // stop naming their held totals — only now (codex PR 4's final
        // check: a FAILED winning request cleared them, and the departed
        // chips lost their names with no page to show).
        _departedSincePublication.Clear();
        _loadError = null;
        _isLoading = false;
        RaiseStateChanges();
        // #2004: the clear above drops the list's selection, and the keeper
        // lands removed keys on the selected row, else the first. The window
        // selects the row kept for a toggle's own page, so the keys land on
        // it and not on the first row.
        RowToKeep = toggled is { } kept ? RowAfterToggle(replaced, kept.Path, kept.Task) : null;
        try
        {
            FirstPagePublished?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            RowToKeep = null;
        }
    }

    /// <summary>#2004: the toggled task's row on the published page; else
    /// the nearest task after it on the replaced page that is still shown;
    /// else the nearest before it; else null. A status toggle changes
    /// neither a task's ordinal nor its text, but the reloads after a stale
    /// refusal, a write conflict or a repair run because the file changed,
    /// and an edit above a task shifts its ordinal. So a task is found by
    /// its file, ordinal and text; else by its file and text, at the
    /// ordinal nearest its own.</summary>
    private ReviewTaskRowViewModel? RowAfterToggle(
        IReadOnlyList<ReviewTaskRowViewModel> replaced, string path, TaskItem task)
    {
        if (Shown(path, task) is { } same)
        {
            return same;
        }
        int at = -1;
        for (int index = 0; index < replaced.Count; index++)
        {
            if (IsTask(replaced[index], path, task))
            {
                at = index;
                break;
            }
        }
        if (at < 0)
        {
            return null;
        }
        for (int index = at + 1; index < replaced.Count; index++)
        {
            if (Shown(replaced[index].Path, replaced[index].Task) is { } next)
            {
                return next;
            }
        }
        for (int index = at - 1; index >= 0; index--)
        {
            if (Shown(replaced[index].Path, replaced[index].Task) is { } previous)
            {
                return previous;
            }
        }
        return null;
    }

    /// <summary>The published row of the task <paramref name="path"/> held
    /// as <paramref name="task"/>: the same ordinal and text; else the same
    /// text in that file, at the ordinal nearest its own; else null.</summary>
    private ReviewTaskRowViewModel? Shown(string path, TaskItem task)
    {
        ReviewTaskRowViewModel? nearest = null;
        long nearestDistance = long.MaxValue;
        foreach (ReviewTaskRowViewModel row in Rows)
        {
            if (!string.Equals(row.Path, path, StringComparison.Ordinal)
                || !string.Equals(row.Task.Text, task.Text, StringComparison.Ordinal))
            {
                continue;
            }
            if (row.Task.Ordinal == task.Ordinal)
            {
                return row;
            }
            long distance = Math.Abs((long)row.Task.Ordinal - task.Ordinal);
            if (distance < nearestDistance)
            {
                nearest = row;
                nearestDistance = distance;
            }
        }
        return nearest;
    }

    /// <summary>The replaced page's row of the task: its own page, read
    /// before the file changed, so its ordinal and text are both its
    /// own.</summary>
    private static bool IsTask(ReviewTaskRowViewModel row, string path, TaskItem task) =>
        string.Equals(row.Path, path, StringComparison.Ordinal)
        && row.Task.Ordinal == task.Ordinal
        && string.Equals(row.Task.Text, task.Text, StringComparison.Ordinal);

    /// <summary>Load more appends via the opaque cursor; a failed
    /// load-more keeps existing rows (mac parity). The cursor is only
    /// honored against the SNAPSHOT it came from: an index-generation
    /// drift (any vault mutation since the first page) reloads
    /// instead of appending — a live cursor over a mutated index can
    /// duplicate moved rows and skip others (adversarial round 1).</summary>
    public void LoadMore()
    {
        if (_nextCursor is not { } cursor || _isLoadingMore || _isLoading)
        {
            return;
        }
        int token = ++_loadMoreToken;
        // The SNAPSHOT's concrete window, never a recomputed one
        // (adversarial round 3): recomputing from the live clock lets
        // a UTC midnight change the query population underneath the
        // cursor while the interaction generation stays put — rows
        // from the new day's window would append to the old page.
        TaskFilter concreteFilter =
            _snapshotFilter ?? ToTaskFilter(ActiveFilter);
        ulong snapshotGeneration = _snapshotGeneration;
        _isLoadingMore = true;
        RaiseStateChanges();
        StartWork(() =>
        {
            // Retry outstanding repairs first. Still-pending → the
            // query is BARRED (round 15). A successful retry bumps
            // the revision, so the drift check below converts the
            // repair into a page-one reload — never an append over
            // the previously stale index.
            RepairSweep sweep = _repairs.Retry();
            // Atomic clean-state ticket (round 18) — see the
            // first-page worker.
            if (!TryAwaitCleanTicket(out long quarantineEpoch))
            {
                Post(() =>
                {
                    AnnounceRepairsLanded(sweep);
                    PublishLoadMore(
                        token,
                        page: null,
                        sweep.LastError ?? "The vault index needs repair.",
                        drifted: false);
                });
                return;
            }
            TaskWithLocationPage? page = null;
            string? failure = null;
            bool drifted = false;
            try
            {
                if (_session.TasksIndexRevision() != snapshotGeneration)
                {
                    drifted = true;
                }
                else
                {
                    InterleaveForTests?.Invoke();
                    page = _session.TasksInVault(
                        concreteFilter, new Paging(cursor, PageSize));
                    // Re-checked AFTER the query (adversarial round
                    // 2): a save can land between the check above and
                    // the query, bump the generation, and hand this
                    // cursor rows from the mutated index — which
                    // appended against the old page duplicates moved
                    // rows and skips others.
                    if (_session.TasksIndexRevision() != snapshotGeneration)
                    {
                        drifted = true;
                        page = null;
                    }
                }
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                failure = FailureDetail.Of(exception);
            }
            // Round 16: a quarantine registration during the query
            // means the appended rows may be ghosts — treat it as
            // drift. The page-one reload re-sweeps and bars itself
            // while any repair remains pending.
            if (failure is null && !drifted && _repairs.Epoch != quarantineEpoch)
            {
                drifted = true;
                page = null;
            }
            Post(() =>
            {
                AnnounceRepairsLanded(sweep);
                PublishLoadMore(token, page, failure, drifted);
            });
        });
    }

    /// <summary>Internal so token staleness and drift are testable
    /// deterministically.</summary>
    internal void PublishLoadMore(
        int token, TaskWithLocationPage? page, string? failure, bool drifted)
    {
        if (token != _loadMoreToken)
        {
            // Superseded by a fresh first page, which already cleared
            // the loading flag — nothing to do.
            return;
        }
        _isLoadingMore = false;
        if (drifted)
        {
            // The snapshot moved under the cursor: reload page one
            // rather than appending against a different index.
            LoadFirstPage();
            return;
        }
        if (failure is not null || page is null)
        {
            _loadError = failure ?? "The vault could not be read.";
            RaiseStateChanges();
            return;
        }
        LastAppendStart = page.Items.Length > 0 ? Rows.Count : null;
        foreach (TaskWithLocation row in page.Items)
        {
            Rows.Add(new ReviewTaskRowViewModel(row));
        }
        _nextCursor = page.NextCursor;
        _totalFiltered = checked((long)page.TotalFiltered);
        if (_publishedFilter is { } appended)
        {
            _publishedTotals[appended] = _totalFiltered;
        }
        // A successful append is a recovery: a banner left over from
        // an earlier failed load-more would report an ongoing vault
        // failure forever (adversarial round 5).
        _loadError = null;
        RaiseStateChanges();
    }

    /// <summary>Row toggle: a file with an open tab routes through
    /// that tab's guarded ToggleTask; a file with NO open tab toggles
    /// the session directly — WITH the row's snapshot hash as the
    /// expected hash (adversarial round 1, a deliberate divergence
    /// from the mac review's nil hash): task ordinals are only stable
    /// for a given source text, so a hash mismatch means the clicked
    /// row could name a DIFFERENT task now. Conflicts refuse loudly
    /// and reload the snapshot.</summary>
    /// <remarks>Plan 47 CB-9a (#1889): the direct toggle rewrites the note,
    /// so it joins the note's save chain through <see cref="INoteSaveChain"/>.
    /// It never writes beside a save or an operation admitted for the note
    /// before it, and a save asked for after it waits for its
    /// publication.</remarks>
    public void ToggleTask(ReviewTaskRowViewModel row)
    {
        if (RoutedThroughAnOpenTab(row))
        {
            return;
        }
        _ = _chain.Admit(row.Path, () => DirectToggleAtItsTurn(row));
    }

    /// <summary>The open-tab route: true when a tab on the row's file took
    /// the toggle or refused it, so the direct toggle must not run.</summary>
    private bool RoutedThroughAnOpenTab(ReviewTaskRowViewModel row) =>
        AnsweredByAnOpenTab(row, _toggleViaOpenTab(row.Path, row.Task, row.ContentHash));

    /// <summary>Plan 47 CB-46 (#1955, 6934738955.5): the open-tab route at the
    /// toggle's turn. A tab that opened on the note while the toggle waited
    /// takes it inside this operation's ticket and takes no ticket of its own,
    /// so the toggle keeps its place: a write queued behind it meanwhile runs
    /// after its publication. Null when no tab holds the note; otherwise the
    /// Task that ends with the tab's publication, or at once for a
    /// refusal.</summary>
    private Task? RoutedThroughAnOpenTabAtItsTurn(ReviewTaskRowViewModel row)
    {
        if (_toggleViaOpenTabAtItsTurn is null)
        {
            return RoutedThroughAnOpenTab(row) ? Task.CompletedTask : null;
        }
        ReviewToggleTurn turn = _toggleViaOpenTabAtItsTurn(row.Path, row.Task, row.ContentHash);
        if (turn is not { Route: ReviewToggleRoute.Started, Tab: { } tab })
        {
            return AnsweredByAnOpenTab(row, turn.Route) ? Task.CompletedTask : null;
        }
        // The refresh is armed before the tab's call: a toggle that ends at
        // once runs its completion inside the call, and an arm set after it
        // would wait for a refresh that never comes. A tab that refuses (busy,
        // no Markdown note, unsaved changes) ran nothing, so the note's arm
        // goes back to what it was before.
        bool armedBefore = _pendingToggleRefreshPaths.TryGetValue(row.Path, out TaskItem? earlier);
        _pendingToggleRefreshPaths[row.Path] = row.Task;
        (TabTaskToggle Outcome, Task Published) toggled;
        try
        {
            toggled = tab.ToggleTaskInsideTheTicket(row.Task, _announce, turn.Completion);
        }
        catch
        {
            PutBackTheArm(row.Path, armedBefore, earlier);
            throw;
        }
        if (toggled.Outcome != TabTaskToggle.Started)
        {
            PutBackTheArm(row.Path, armedBefore, earlier);
        }
        return toggled.Published;
    }

    /// <summary>Puts a note's pending refresh back as it was before a tab
    /// toggle that ran nothing.</summary>
    private void PutBackTheArm(string path, bool armedBefore, TaskItem? earlier)
    {
        if (armedBefore && earlier is not null)
        {
            _pendingToggleRefreshPaths[path] = earlier;
        }
        else
        {
            _ = _pendingToggleRefreshPaths.Remove(path);
        }
    }

    /// <summary>What an open tab's answer means for the review: true when the
    /// tab took the toggle or refused it, so the direct toggle must not
    /// run.</summary>
    private bool AnsweredByAnOpenTab(ReviewTaskRowViewModel row, ReviewToggleRoute route)
    {
        switch (route)
        {
            case ReviewToggleRoute.Started:
                _pendingToggleRefreshPaths[row.Path] = row.Task;
                return true;
            case ReviewToggleRoute.RefusedStale:
                // The conflict was announced; the snapshot is stale. The
                // reload keeps the toggled row (#2004).
                LoadFirstPage((row.Path, row.Task));
                return true;
            case ReviewToggleRoute.RefusedDirty:
            case ReviewToggleRoute.RefusedBusy:
                return true;
            default:
                return false;
        }
    }

    /// <summary>The admitted direct toggle, run once every save and
    /// operation admitted for the note before it has ended. The route is
    /// decided again: a tab that opened on the note while this waited takes
    /// the toggle inside this operation's ticket, which ends with that tab's
    /// publication (plan 47 CB-46, #1955, 6934738955.5), so a write asked for
    /// the note while this waited still runs after it; or the tab refuses with
    /// its route's sentence, and this operation ends having written nothing.
    /// Either way the direct toggle does not run. Otherwise the worker runs,
    /// tracked by the chain, with the row's snapshot hash as core's compare-and-swap
    /// token: the task is an ordinal in the text the row was read from, so
    /// a note that a save ahead of it changed is refused and the conflict
    /// spoken. The operation ends when the publication has run, when the
    /// publication throws, and when the worker ends without posting one (a
    /// shutdown skipped its body, or it faulted outside its catch).</summary>
    private Task DirectToggleAtItsTurn(ReviewTaskRowViewModel row)
    {
        if (IsShutDown)
        {
            return Task.CompletedTask;
        }
        Task? routed;
        try
        {
            routed = RoutedThroughAnOpenTabAtItsTurn(row);
        }
        catch
        {
            // The open-tab route speaks a refusal and then answers, so a
            // sentence that throws leaves its answer unknown (codex round
            // 1's class). The stale refusal is the one answer with a step
            // after its sentence, the rows' reload, so an unknown answer
            // reloads them: at worst a reload nobody needed. The fault
            // still ends the operation.
            LoadFirstPage();
            throw;
        }
        if (routed is not null)
        {
            return routed;
        }

        string path = row.Path;
        string fileName = row.FileName;
        TaskItem task = row.Task;
        string expectedHash = row.ContentHash;
        string nextStatus = task.Completed ? " " : "x";
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool posted = false;
        Task worker = StartTrackedWork(() =>
        {
            SaveReport? report = null;
            bool conflict = false;
            string? failure = null;
            // Core renders a VaultException's detail; any other fault
            // speaks its own message (#1467).
            VaultException? vaultFailure = null;
            string? postFailureDiskHash = null;
            // Round 19: the LEASE brackets the session write — the
            // stale-index interval starts at the file write, not at
            // this worker's publish. A non-conflict failure converts
            // the lease into the pending repair atomically.
            _repairs.BeginMutation(path);
            bool leaseSettled = false;
            try
            {
                DirectToggleBeforeWriteForTests?.Invoke();
                report = _session.ToggleTaskStatus(
                    path, task.Ordinal, nextStatus, expectedHash);
                DirectToggleFaultForTests?.Invoke();
                _repairs.EndMutation(path, indexConsistent: true);
                leaseSettled = true;
            }
            catch (VaultException.WriteConflict)
            {
                conflict = true;
                _repairs.EndMutation(path, indexConsistent: true);
                leaseSettled = true;
            }
            catch (Exception exception) when (
                exception is not OutOfMemoryException
                    and not StackOverflowException
                    and not AccessViolationException)
            {
                _repairs.EndMutation(path, indexConsistent: false);
                leaseSettled = true;
                failure = FailureDetail.Of(exception);
                vaultFailure = exception as VaultException;
                // Round 11: the core writes the FILE before
                // committing the index, so a non-conflict failure
                // does NOT mean disk is unchanged — read it back.
                try
                {
                    DirectToggleReadBackFaultForTests?.Invoke();
                    postFailureDiskHash =
                        _session.ReadNoteParts(path).ContentHash;
                }
                catch (Exception readBack) when (
                    readBack is not OutOfMemoryException)
                {
                    postFailureDiskHash = null;
                }
            }
            finally
            {
                // Fail-closed for exception types the arms miss - a
                // leaked lease bars every task query forever.
                if (!leaseSettled)
                {
                    _repairs.EndMutation(path, indexConsistent: false);
                }
            }
            Post(() =>
            {
                try
                {
                    PublishDirectToggle(
                        path, fileName, task, expectedHash, report, conflict, failure, vaultFailure, postFailureDiskHash);
                }
                catch (Exception exception)
                {
                    // A sentence or a callback that throws still ends the
                    // operation; the chain logs the fault once.
                    _ = done.TrySetException(exception);
                    return;
                }
                _ = done.TrySetResult();
            });
            Volatile.Write(ref posted, true);
        });
        _chain.TrackWorker(worker);
        // The worker ended without posting its publication: a shutdown
        // skipped the body, or it faulted outside its catch. Nothing else
        // would end the operation, so this does.
        _ = worker.ContinueWith(
            ended =>
            {
                if (Volatile.Read(ref posted))
                {
                    return;
                }
                if (!ended.IsFaulted)
                {
                    // A shutdown skipped the body: nothing was written, and
                    // the panel is going, so there is nothing to say.
                    _ = done.TrySetResult();
                    return;
                }
                // The toggle still fails aloud, with the fault's own message
                // (#1467), and the operation ends carrying the fault.
                Exception fault = ended.Exception!.GetBaseException();
                try
                {
                    Post(() =>
                    {
                        try
                        {
                            if (!IsShutDown)
                            {
                                _announce(new A11yEvent.TaskToggleFailed(FailureDetail.Of(fault)));
                            }
                        }
                        catch (Exception exception)
                        {
                            _ = done.TrySetException(new AggregateException(fault, exception));
                            return;
                        }
                        _ = done.TrySetException(fault);
                    });
                }
                catch (Exception exception)
                {
                    _ = done.TrySetException(new AggregateException(fault, exception));
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return done.Task;
    }

    /// <summary>The direct toggle's publication, on the UI thread.</summary>
    private void PublishDirectToggle(
        string path,
        string fileName,
        TaskItem task,
        string expectedHash,
        SaveReport? report,
        bool conflict,
        string? failure,
        VaultException? vaultFailure,
        string? postFailureDiskHash)
    {
        if (IsShutDown)
        {
            return;
        }
        if (conflict)
        {
            // The file changed since the snapshot: refusing is
            // the point — the stale ordinal could have toggled
            // a different task. Reload so the rows are true.
            // Both are attempted (plan 47 CB-9a; codex round 1): a
            // sentence that throws does not skip the rows' reload.
            AdmittedPublication.RunEvery(
                () => _announce(new A11yEvent.TaskToggleConflict(fileName)),
                () => LoadFirstPage((path, task)));
            return;
        }
        if (failure is not null)
        {
            // The write may have landed before the failure
            // (round 12: the real window leaves the index
            // uncommitted). Hash moved → certain; hash
            // UNREADABLE → unknown, and unknown fails CLOSED
            // (round 16): treating it as "no write" would let
            // both surfaces query a possibly-stale index with
            // nothing barring them. Either way the repair
            // must succeed before any reload (rounds 14-15).
            //
            // Plan 47 CB-14 (#1660, CD8): a write that landed with only its
            // index commit failed names the hash it wrote, so an unreadable
            // read-back still reconciles a tab that opened on the note while
            // the write ran (the tab routes' rule); and it says it landed
            // (task.Completed is the state before the toggle) AFTER that
            // reconcile, which would cut it at High. Every other failure says
            // it failed, first, as before.
            var landedWrite = vaultFailure as VaultException.SavedButUnindexed;
            string? landedHash = postFailureDiskHash ?? landedWrite?.newContentHash;
            bool diskMoved = landedHash is not null
                && !string.Equals(
                    landedHash, expectedHash, StringComparison.Ordinal);
            bool outcomeUnknown = landedHash is null;
            // Every step is attempted (plan 47 CB-9a; codex round 1): a
            // sentence that throws, here or in the tab the workspace
            // reconciles, skips neither the repair nor the rows' reload.
            bool repaired = false;
            AdmittedPublication.RunEvery(
                () =>
                {
                    if (landedWrite is null)
                    {
                        _announce(new A11yEvent.TaskToggleFailed(
                            vaultFailure is not null
                                ? SlateUniffiMethods.VaultErrorDetail(vaultFailure)
                                : failure));
                    }
                },
                () => repaired = (diskMoved || outcomeUnknown) && _repairs.TryRepairNow(path, out _),
                () =>
                {
                    if (diskMoved)
                    {
                        DiskWriteLanded?.Invoke(path, landedHash!);
                    }
                },
                () =>
                {
                    if (landedWrite is not null)
                    {
                        _announce(new A11yEvent.TaskToggledUnindexed(!task.Completed, landedWrite.detail));
                    }
                },
                () =>
                {
                    // #2004: the repaired reload keeps the toggled row. A
                    // failure with no reload starts no page one, so a record
                    // still waiting for its page stands, as only another
                    // load supersedes it (the red team's F7).
                    if (repaired)
                    {
                        LoadFirstPage((path, task));
                    }
                });
            return;
        }
        // The NoOpenTab route was decided BEFORE this write
        // (adversarial round 3): a tab can have opened for the
        // file in the meantime and loaded pre-write content —
        // the workspace re-checks now that the disk moved. It runs
        // inside the toggle's admitted operation, so a save queued
        // behind the toggle starts against a tab already reconciled.
        //
        // The editor precedent (mac is silent on success);
        // task.Completed is the state before the toggle.
        //
        // Every step is attempted (codex round 1): a sentence that
        // throws, the toggle's own or the one a tab that opened is
        // told, skips neither the other nor the rows' reload.
        AdmittedPublication.RunEvery(
            () => DiskWriteLanded?.Invoke(path, report!.NewContentHash),
            () => _announce(new A11yEvent.TaskToggled(!task.Completed)),
            () => LoadFirstPage((path, task)));
    }

    /// <summary>Workspace seam (adversarial round 3): fired on the UI
    /// thread after a DIRECT (tabless) toggle wrote to disk, with the
    /// note's new content hash — the workspace reconciles any tab
    /// that raced open between the route decision and the write.</summary>
    internal Action<string, string>? DiskWriteLanded { get; set; }

    /// <summary>A tab-routed toggle reached its terminal state
    /// WITHOUT changing disk (adversarial round 3): disarm the
    /// pending refresh so a later unrelated save of the same path
    /// cannot reset paging (the round-1 refusal concern, extended to
    /// failures that surface after Started).</summary>
    public void ToggleAbandoned(string path) =>
        _ = _pendingToggleRefreshPaths.Remove(path);

    /// <summary>A whole-document refresh landed for <paramref
    /// name="path"/> (the task-toggle publish): re-query page one
    /// ONLY when this review started a tab-routed toggle for that
    /// same path — the snapshot must not chase unrelated saves (mac
    /// removed exactly that auto-refresh), and refusals never arm
    /// the flag (adversarial round 1).</summary>
    public void NoteRefreshed(string path)
    {
        if (!_pendingToggleRefreshPaths.Remove(path, out TaskItem? task))
        {
            return;
        }
        // #2004: the reload keeps the row the tab toggled.
        LoadFirstPage((path, task));
    }

    /// <summary>Row activation (mac openTaskRowInEditor): scroll in
    /// place when the task's file IS the active note, else open it
    /// first. Announces the mac verbs, only on what actually
    /// happened — and the workspace verifies the row's snapshot hash
    /// before any scroll (adversarial round 6): a stale offset lands
    /// on unrelated text, so staleness refuses, reloads, and says
    /// why instead of announcing a landing that never happened.</summary>
    public void OpenRow(ReviewTaskRowViewModel row)
    {
        switch (_activateRow(row.Path, row.Task, row.ContentHash))
        {
            case ReviewOpenRoute.ScrolledInPlace:
                _announce(new A11yEvent.ScrolledToLine(
                    row.FileName, row.Task.Line));
                return;
            case ReviewOpenRoute.Opened:
                _announce(new A11yEvent.OpenedAtLine(
                    row.FileName, row.Task.Line));
                return;
            case ReviewOpenRoute.RefusedStale:
                // W0.5-3 residue: the review's stale-activation
                // refusal (no mac counterpart — the mac review
                // scrolls unverified; the recorded W4-3 divergence).
                _announce(new A11yEvent.HostComposed(
                    $"{row.FileName} changed since these tasks loaded. Refreshing.",
                    A11yPriority.Medium));
                LoadFirstPage();
                return;
            case ReviewOpenRoute.RefusedDirty:
                // W0.5-3 residue: the TaskToggleUnsaved family's
                // wording with the activation verb — dirty buffers
                // shift live offsets under saved-content rows
                // (adversarial round 8). The snapshot stays valid;
                // no reload.
                _announce(new A11yEvent.HostComposed(
                    $"Cannot open this task. The editor has unsaved changes in {row.FileName}. Save the note first.",
                    A11yPriority.High));
                return;
            case ReviewOpenRoute.OpenFailed:
                // Refused opens announce nothing (existing posture).
                return;
        }
    }

    internal override void Shutdown()
    {
        base.Shutdown();
        _ = ++_loadRequestId;
    }

    private void RaiseStateChanges()
    {
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(EmptyMessage));
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(IsLoadingMore));
        OnPropertyChanged(nameof(LoadMoreLabel));
        OnPropertyChanged(nameof(LoadMoreAutomationName));
        OnPropertyChanged(nameof(ActiveFilter));
        OnPropertyChanged(nameof(AllFilterName));
        OnPropertyChanged(nameof(DueTodayFilterName));
        OnPropertyChanged(nameof(OverdueFilterName));
        OnPropertyChanged(nameof(ThisWeekFilterName));
        OnPropertyChanged(nameof(AllFilterActive));
        OnPropertyChanged(nameof(DueTodayFilterActive));
        OnPropertyChanged(nameof(OverdueFilterActive));
        OnPropertyChanged(nameof(ThisWeekFilterActive));
    }

    // Per-chip binding surfaces (WPF bindings cannot pass the enum
    // through a method call).
    public string AllFilterName => FilterAutomationName(TaskReviewFilter.All);

    public string DueTodayFilterName =>
        FilterAutomationName(TaskReviewFilter.DueToday);

    public string OverdueFilterName =>
        FilterAutomationName(TaskReviewFilter.Overdue);

    public string ThisWeekFilterName =>
        FilterAutomationName(TaskReviewFilter.ThisWeek);

    // Per-chip selection surfaces (adversarial round 3): the chips
    // render as radio buttons so the active filter is a real UIA
    // selection state, not a name suffix. TwoWay: the radio click
    // drives the setter (a OneWay binding would be replaced by the
    // click's local value and never update again); false writes are
    // the group unchecking a sibling and are ignored.
    public bool AllFilterActive
    {
        get => ActiveFilter == TaskReviewFilter.All;
        set => ApplyFilterWhenChecked(value, TaskReviewFilter.All);
    }

    public bool DueTodayFilterActive
    {
        get => ActiveFilter == TaskReviewFilter.DueToday;
        set => ApplyFilterWhenChecked(value, TaskReviewFilter.DueToday);
    }

    public bool OverdueFilterActive
    {
        get => ActiveFilter == TaskReviewFilter.Overdue;
        set => ApplyFilterWhenChecked(value, TaskReviewFilter.Overdue);
    }

    public bool ThisWeekFilterActive
    {
        get => ActiveFilter == TaskReviewFilter.ThisWeek;
        set => ApplyFilterWhenChecked(value, TaskReviewFilter.ThisWeek);
    }

    private void ApplyFilterWhenChecked(bool isChecked, TaskReviewFilter filter)
    {
        if (isChecked)
        {
            ApplyFilter(filter, announce: !RadioGroupArrows.IsCommittingByArrow);
        }
    }
}

/// <summary>One review row (mac TasksReviewPanel row): the record
/// stays exact; rendered strings bound at the display ceiling. The
/// label leads with the FILENAME (not a status word) — the review
/// row shape.</summary>
internal sealed class ReviewTaskRowViewModel
{
    public ReviewTaskRowViewModel(TaskWithLocation row)
    {
        Task = row.Task;
        Path = row.Path;
        FileName = row.FileName;
        ContentHash = row.ContentHash;
        DisplayText = EditorInteractionCoordinator.BoundDisplayText(
            row.Task.Text);
        MetadataCaption = string.Join(
            " · ",
            TaskStatusPhrase.MetadataParts(row.Task)
                .Select(EditorInteractionCoordinator.BoundDisplayText));
    }

    public TaskItem Task { get; }

    public string Path { get; }

    public string FileName { get; }

    /// <summary>The file's hash at snapshot time — the toggle's
    /// identity check (round 1).</summary>
    public string ContentHash { get; }

    public string DisplayText { get; }

    public bool Completed => Task.Completed;

    public string MetadataCaption { get; }

    public bool HasMetadata => MetadataCaption.Length > 0;

    /// <summary>"&lt;fileName&gt;. &lt;text&gt;. Due &lt;date&gt;.
    /// Priority &lt;level&gt;. Repeats &lt;rec&gt;.
    /// &lt;statusPhrase&gt;" — the mac review row label.</summary>
    public string AutomationName => string.Join(
        ". ",
        new[] { FileName, DisplayText }
            .Concat(TaskStatusPhrase.MetadataParts(Task)
                .Select(EditorInteractionCoordinator.BoundDisplayText))
            .Append(TaskStatusPhrase.StatusPhrase(Task)));

    public string AutomationHelpText =>
        "Opens the source note at this task's line.";

    public string CheckboxLabel =>
        Completed ? "Mark incomplete" : "Mark complete";

    public string CheckboxHelpText => "Toggles the task between open and done.";
}
