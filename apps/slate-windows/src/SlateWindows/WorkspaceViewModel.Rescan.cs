// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using ICSharpCode.AvalonEdit.Document;
using SlateWindows.Bases;
using SlateWindows.Canvas;
using SlateWindows.Graph;
using SlateWindows.Panels;
using SlateWindows.Reading;

namespace SlateWindows;

/// <summary>
/// W7-7 PR 7 (#1252, contract R-9; AR-18's fallback): the workspace's half of
/// a rescan's re-sync from the index. After every rescan the lifecycle reads,
/// on a worker, the index's content hash of every document the workspace
/// shows (<see cref="RescanPathsToHash"/>); the workspace compares, reloads
/// and marks — through the seams below, never through the file-change event
/// channel, which stays Slate-owned writes only (locked decision
/// <c>05_locked_architecture_decisions.md:338-342</c>). Nothing is retained
/// between runs: every run re-syncs from what the index holds now.
/// </summary>
internal sealed partial class WorkspaceViewModel
{
    private int _silentReconciliationDepth;

    /// <summary>True while a rescan invalidates missing documents.</summary>
    internal bool IsReconcilingSilently => _silentReconciliationDepth > 0;

    /// <summary>
    /// Run the funnel's operations silently for the scope's lifetime.
    /// <see cref="InvalidatePath(string)"/>'s "missing from disk" line is
    /// host-composed residue that must not speak during a re-sync — an open
    /// file's external deletion, and a case-only rename's removal before its
    /// re-seat, speak only the rescan's one core-rendered completion
    /// sentence. The scope is held only around the synchronous invalidation,
    /// so a Slate-owned deletion handled while the re-sync awaits still
    /// speaks.
    /// </summary>
    internal IDisposable BeginSilentReconciliation()
    {
        _silentReconciliationDepth++;
        return new SilentReconciliationScope(this);
    }

    /// <summary>Test seam (W7-7 PR 7, rounds 28-29): wraps EVERY publication
    /// a rescan awaits — (kind, path, the real publication) to the Task the
    /// re-sync awaits — so a fact can park one or fail it. Kinds: the
    /// document kinds (markdown, canvas, base) and the dependents (reading,
    /// history, bases, graph).</summary>
    internal Func<string, string, Func<Task>, Task>? RescanPublicationForTests { get; set; }

    /// <summary>Test seam (W7-7 PR 7, codex's final merge-delta check, note
    /// 3): the editor interaction workers' fault seam, handed to every tab
    /// the workspace builds from now on — a fact parks a tab's cache load
    /// inside it.</summary>
    internal Func<EditorInteractionWorkerKind, Exception?>? InteractionBackgroundFaultForTests { get; set; }

    private Task RunKindReload(string kind, string path, Func<Task> reload) =>
        RescanPublicationForTests is { } seam ? seam(kind, path, reload) : reload();

    /// <summary>A reload that reports how many of its own operations failed
    /// (codex PR 7 round 4, finding 6) — a group's children, a path's tabs'
    /// projections — through the same seam.</summary>
    private async Task<ulong> RunCountedReload(string kind, string path, Func<Task<ulong>> reload)
    {
        if (RescanPublicationForTests is not { } seam)
        {
            return await reload();
        }

        ulong counted = 0;
        await seam(kind, path, async () => counted = await reload());
        return counted;
    }

    /// <summary>The index's view of one path, as the lifecycle read it on a
    /// worker: its content hash (null — no index row), and whether a file is
    /// on disk there under this spelling (asked only when there is no row:
    /// an unindexed file that exists — a dot-folder note, say — is never
    /// marked missing). <paramref name="ProbeFailed"/> (codex AR-18 review
    /// round 2, finding 7): that probe failed — the path is kept as present
    /// (never marked missing on a guess, contract I7) and the failure counts
    /// one error in the rescan's sentence.</summary>
    internal readonly record struct IndexedPath(string? Hash, bool OnDisk, bool ProbeFailed = false);

    /// <summary>A missing tab's path as the re-sync's worker probed it
    /// (codex AR-18 review round 2, finding 1): the spelling the filesystem
    /// stores (null — nothing there), whether that probe failed, and — for
    /// a Markdown path — the index's hash of the stored spelling and the
    /// worker's read of it. A clean tab re-seats only onto bytes whose hash
    /// is that index hash.</summary>
    internal readonly record struct ReseatProbe(
        string? Stored,
        bool Failed,
        string? IndexHash,
        RescanRead? Read);

    /// <summary>A worker's read of one Markdown path: its text and that
    /// text's content hash — the index's hash function, over the same bytes.</summary>
    internal readonly record struct RescanRead(string Text, string Hash, string? FileIdentity = null);

    /// <summary>What the document re-sync did, for the dependents: how many
    /// operations failed, which open paths the index showed changed (a tab
    /// whose baseline, a board whose basis, a base whose definition hash
    /// differed), the base documents it reopened, which open paths it
    /// actually reloaded (WB-10: a dirty tab only marked stale is changed,
    /// not reloaded), whether a base's reopen or load failed (a re-seated
    /// base's included), and whether a reloaded or re-seated note's reading
    /// projection failed (WB-10, codex round 2): each is its surface's to
    /// retry, since the document reads as current on the next run.</summary>
    internal sealed record RescanDocumentsOutcome(
        ulong Failed,
        IReadOnlySet<string> ChangedOpenPaths,
        IReadOnlySet<BaseDocumentViewModel> ReopenedBases,
        IReadOnlySet<string> ReloadedOpenPaths,
        bool BasesFailed = false,
        bool ReadingFailed = false)
    {
        /// <summary>What the dependents see when the document re-sync
        /// itself failed (codex PR 7 round 3, finding 4): nothing changed,
        /// nothing reopened — every dependent still re-syncs.</summary>
        internal static RescanDocumentsOutcome Empty { get; } = new(
            0,
            new HashSet<string>(StringComparer.Ordinal),
            new HashSet<BaseDocumentViewModel>(ReferenceEqualityComparer.Instance),
            new HashSet<string>(StringComparer.Ordinal));
    }

    /// <summary>
    /// WB-10 (#1293, design §4.3; the owner's decision Q8): what a change-feed
    /// window touched, for its dependents pass. <paramref name="Paths"/> are
    /// every record's path (a rename's origin too) — a folder another session
    /// renamed or removed is a record for each file under it as well, so the
    /// exact paths name every note it moved; <paramref name="AnyRecord"/> —
    /// the window has a record, the trigger WB-10a drops the graph on
    /// (folders included). <paramref name="Retry"/> holds the dependent
    /// surfaces the retry set carries, and <paramref name="Recover"/> is an
    /// explicit Refresh's recovery set: both ride the run's first dependents
    /// pass, whatever the window holds. <paramref name="Ungated"/> is R-9's
    /// full re-sync (a gap, an oversized window, a feed read that failed):
    /// every dependent runs as before WB-10, and the retries and the
    /// recovery set still ride it.
    /// </summary>
    internal sealed record RescanTouch(
        IReadOnlySet<string> Paths,
        bool AnyRecord,
        IReadOnlySet<RescanSurface> Retry,
        bool Recover,
        bool Ungated = false)
    {
        /// <summary>The full re-sync's pass, carrying the run's retries and
        /// recovery set.</summary>
        internal static RescanTouch Full(IReadOnlySet<RescanSurface> retry, bool recover) =>
            new(new HashSet<string>(StringComparer.Ordinal), AnyRecord: true, retry, recover, Ungated: true);

        /// <summary>Whether a record of the window names
        /// <paramref name="path"/>.</summary>
        internal bool Touches(string path) => Paths.Contains(path);
    }

    /// <summary>One move a change-feed <c>Renamed</c> record asks for: the
    /// tabs that held the file at <paramref name="From"/> (its baseline
    /// <paramref name="FromHash"/>) go to <paramref name="To"/>;
    /// <paramref name="OldIsGone"/> — nothing is at <paramref name="From"/>
    /// at the window's target. <paramref name="Provenance"/> (codex round 2)
    /// — the tabs at <paramref name="From"/> are the file's because an
    /// unacknowledged run moved them there, so they go whatever their
    /// baseline has become. <paramref name="FollowersOnly"/> (codex round 5)
    /// — only the Connections pin and the closed tabs at
    /// <paramref name="From"/> go, which an unacknowledged run moved there;
    /// no tab is touched. <paramref name="KeepFollowers"/> (codex round 6) —
    /// the pin and the closed tabs at <paramref name="From"/> are another
    /// file's, put there by an unacknowledged run, so only tabs move.
    /// <paramref name="ToHash"/> (plan 47 CB-11): the content hash the
    /// window's present record gives the file at <paramref name="To"/>,
    /// or null when the window has none. <paramref name="FromHash"/> is
    /// the hash this window was shown at the origin, which a coalesced
    /// window keeps across another session's deletion and re-creation of
    /// that path, so it alone does not say which file moved.</summary>
    internal readonly record struct FeedRename(
        string From,
        string To,
        string? FromHash,
        bool OldIsGone,
        bool Provenance = false,
        bool FollowersOnly = false,
        bool KeepFollowers = false,
        string? ToHash = null);

    /// <summary>What <see cref="RetargetPathsForFeedRenames"/> moved, by the
    /// renames' indexes: the renames that moved a tab, and those that moved
    /// the Connections pin or a closed tab.</summary>
    internal readonly record struct FeedRetarget(IReadOnlySet<int> MovedTabs, IReadOnlySet<int> MovedFollowers)
    {
        internal static FeedRetarget None { get; } = new(new HashSet<int>(), new HashSet<int>());
    }

    /// <summary>
    /// WB-10 (#1293, design §4.3; the owner's decision Q3, AR-8 amended): a
    /// window's <c>Renamed</c> records — another Slate session renamed or
    /// moved files — move the tabs that held those files, buffers kept,
    /// dirty or not. Every move is planned against the tabs as they were
    /// before any of them moves, so a swap or a chain moves each tab once.
    /// A loaded Markdown tab moves when its saved baseline, or the hash it
    /// was marked stale against, is the record's <c>from_hash</c>; one whose
    /// baseline differs stays, as a note the user has since put at that path
    /// does, and the run's tab comparison decides it from the index. A tab
    /// with no baseline of its own — a Markdown tab whose load failed, a
    /// board, a base — moves only when nothing is at the origin at the
    /// window's target. The closed tabs, the Connections pin and the board
    /// and base registries follow only when the file left the origin and no
    /// open tab stayed there. <see cref="RetargetPath(string, string)"/>
    /// stays for Slate's own renames. Returns what each rename moved (codex
    /// rounds 4 and 5: the lifecycle's provenance holds only those).
    /// </summary>
    internal FeedRetarget RetargetPathsForFeedRenames(IReadOnlyList<FeedRename> renames)
    {
        WorkspaceTabViewModel[] tabs = [.. Groups.SelectMany(group => group.Tabs)];
        var claimed = new HashSet<WorkspaceTabViewModel>(ReferenceEqualityComparer.Instance);
        var moves = new List<(WorkspaceTabViewModel Tab, string Destination, FeedRename Rename)>();
        var follows = new List<(int Index, string Source, string Destination, bool FollowersOnly)>();
        var moved = new HashSet<int>();
        for (int index = 0; index < renames.Count; index++)
        {
            FeedRename rename = renames[index];
            string source = NormalizeWorkspacePath(rename.From);
            string destination = NormalizeWorkspacePath(rename.To);
            if (source.Length == 0 || destination.Length == 0 || string.Equals(source, destination, StringComparison.Ordinal))
            {
                continue;
            }

            if (rename.FollowersOnly)
            {
                follows.Add((index, source, destination, true));
                continue;
            }

            bool stayed = false;
            foreach (WorkspaceTabViewModel tab in tabs)
            {
                if (!IsPathBacked(tab.Item)
                    || claimed.Contains(tab)
                    || !string.Equals(NormalizeWorkspacePath(tab.Path), source, StringComparison.Ordinal))
                {
                    continue;
                }

                if (FollowsFeedRename(tab, rename))
                {
                    _ = claimed.Add(tab);
                    moves.Add((tab, destination, rename));
                    _ = moved.Add(index);
                }
                else
                {
                    stayed = true;
                }
            }

            if (rename.OldIsGone && !stayed && !rename.KeepFollowers)
            {
                follows.Add((index, source, destination, false));
            }
        }

        foreach ((WorkspaceTabViewModel tab, string destination, FeedRename rename) in moves)
        {
            _saves.ContinueChain(tab.Path, destination);
            FollowParkedSummaryThroughFeed(tab, destination, rename);
            tab.RetargetPath(destination);
        }

        var followed = new HashSet<int>();
        foreach ((int index, string source, string destination, bool followersOnly) in follows)
        {
            bool any = false;
            for (int closed = 0; closed < _closedTabs.Count; closed++)
            {
                (WorkspaceItemState item, Guid group) = _closedTabs[closed];
                if (IsPathBacked(item)
                    && string.Equals(NormalizeWorkspacePath(item.Path), source, StringComparison.Ordinal))
                {
                    _closedTabs[closed] = (item with { Path = destination }, group);
                    any = true;
                }
            }

            string? pin = Connections.Pin;
            (string? Pin, string Effective)[] backStack = [.. Connections.BackStack];
            Connections.Retarget(source, destination, ConnectionsActiveAndMounted());
            any |= !string.Equals(pin, Connections.Pin, StringComparison.Ordinal)
                || !backStack.SequenceEqual(Connections.BackStack);
            if (!followersOnly)
            {
                // The registries can hold a tab's own document, so only a
                // rename that moved its tabs, or found none, moves them.
                // Plan 47 CB-35b (#2070), the merge judge's reviews of #2174: another session's
                // rename records no move and moves no kept row (#2175); a moved base carries its
                // own moves and kept row, caught up through them, found again by key.
                RetargetBaseDocuments(source, destination, BaseRetargetOrigin.ChangeFeed);
                RetargetCanvasDocuments(source, destination);
            }

            if (any)
            {
                _ = followed.Add(index);
            }
        }

        if (moves.Count > 0 || follows.Count > 0)
        {
            Persist();
            SyncPanels();
        }

        return new FeedRetarget(moved, followed);
    }

    private static bool FollowsFeedRename(WorkspaceTabViewModel tab, FeedRename rename)
    {
        if (rename.Provenance)
        {
            return true;
        }

        if (!tab.IsMarkdown || tab.SavedContentHash is not string baseline)
        {
            return rename.OldIsGone;
        }

        return string.Equals(baseline, rename.FromHash, StringComparison.Ordinal)
            || (tab.StaleAgainstHash is string stale && string.Equals(stale, rename.FromHash, StringComparison.Ordinal));
    }

    /// <summary>
    /// The distinct vault paths a re-sync reads index hashes for: every
    /// path-backed open tab, every open canvas and file-backed base document
    /// (a docked base included), and the history panel's note.
    /// </summary>
    internal IReadOnlyList<string> RescanPathsToHash()
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (IsPathBacked(tab.Item) && NormalizeWorkspacePath(tab.Path) is { Length: > 0 } path)
            {
                _ = paths.Add(path);
            }
        }

        foreach (CanvasDocumentViewModel canvas in _canvasDocuments.Values)
        {
            if (NormalizeWorkspacePath(canvas.Path) is { Length: > 0 } path)
            {
                _ = paths.Add(path);
            }
        }

        foreach (BaseDocumentViewModel document in FileBackedBaseDocuments())
        {
            if (NormalizeWorkspacePath(document.Path) is { Length: > 0 } path)
            {
                _ = paths.Add(path);
            }
        }

        if (History.Path is string historyPath && NormalizeWorkspacePath(historyPath) is { Length: > 0 } shown)
        {
            _ = paths.Add(shown);
        }

        return [.. paths.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9): re-sync every open document from the index's
    /// hashes <paramref name="indexed"/>. In order: a path-backed tab whose
    /// file has no index row and nothing on disk is marked missing —
    /// silently; missing tabs whose file is back (under its own spelling or
    /// another) re-seat (#1077); then, each awaited to its publication, a
    /// Markdown path whose index hash differs from a tab's baseline is read
    /// once on a worker and applied per tab (<see cref="ReloadMarkdownPathAsync"/>),
    /// a board whose published basis differs — or that shows a load error —
    /// reloads, and a base whose definition's hash differs reopens. The
    /// returned count is the operations that failed.
    /// </summary>
    internal async Task<RescanDocumentsOutcome> ReSyncOpenDocumentsAsync(
        IReadOnlyDictionary<string, IndexedPath> indexed,
        Func<string, Task<RescanRead?>> readOnWorker,
        Func<IReadOnlyList<(string Path, bool Markdown)>, Task<IReadOnlyDictionary<string, ReseatProbe>>> probeReseatOnWorker,
        CancellationToken cancellation)
    {
        // A new run registers its own work for the close's drain; what an
        // earlier run registered stays only while it is still running.
        CompleteRescanWork();

        // Finding 7: a path whose spelling probe failed was kept as present
        // and counts one error.
        ulong failed = (ulong)indexed.Values.Count(entry => entry.ProbeFailed);
        string[] missing =
        [
            .. Groups.SelectMany(group => group.Tabs)
                .Where(tab => IsPathBacked(tab.Item) && !tab.IsMissingFromDisk)
                .Select(tab => NormalizeWorkspacePath(tab.Path))
                .Where(path => indexed.TryGetValue(path, out IndexedPath entry)
                    && entry.Hash is null
                    && !entry.OnDisk)
                .Distinct(StringComparer.Ordinal),
        ];
        if (missing.Length > 0)
        {
            using (BeginSilentReconciliation())
            {
                InvalidatePaths(missing);
            }
        }

        // The boards and bases the re-seat attached and loaded (codex PR 7
        // round 4, finding 1): the run's load is their one load (round 5,
        // fix 3) — the passes below and the Bases dependent skip them.
        var reseated = new HashSet<object>(ReferenceEqualityComparer.Instance);
        // The surfaces whose publications failed here (codex round 2).
        var failedSurfaces = new HashSet<RescanSurface>();
        failed += await ReseatMissingTabsAsync(probeReseatOnWorker, reseated, failedSurfaces, cancellation);

        var changed = new HashSet<string>(StringComparer.Ordinal);
        var reloaded = new HashSet<string>(StringComparer.Ordinal);
        var baseReopens = new List<Task>();
        var reopened = new HashSet<BaseDocumentViewModel>(
            reseated.OfType<BaseDocumentViewModel>(),
            ReferenceEqualityComparer.Instance);
        var work = new List<Task>();
        foreach (IGrouping<string, WorkspaceTabViewModel> group in Groups.SelectMany(group => group.Tabs)
            .Where(tab => tab.IsMarkdown && !tab.IsMissingFromDisk)
            .GroupBy(tab => NormalizeWorkspacePath(tab.Path), StringComparer.Ordinal))
        {
            if (!indexed.TryGetValue(group.Key, out IndexedPath entry) || entry.Hash is not string indexHash)
            {
                continue;
            }

            WorkspaceTabViewModel[] tabs = [.. group];
            if (tabs.All(tab => string.Equals(tab.SavedContentHash, indexHash, StringComparison.Ordinal)))
            {
                // Current: re-derive the staleness mark (a tab re-baselined
                // since an earlier mark clears it). The index holds the bytes
                // of a tab owed the side leaves' follow: the shown one is
                // followed, and the leaves read another's note when it is
                // shown.
                WorkspaceTabViewModel? owed = null;
                foreach (WorkspaceTabViewModel tab in tabs)
                {
                    tab.ApplyExternalStaleness(indexHash);
                    if (_leafFollowsOwed.Remove(tab) && ReferenceEquals(tab, ActiveGroup.ActiveTab))
                    {
                        owed = tab;
                    }
                }
                if (owed is not null)
                {
                    FollowReseatInTheLeaves(owed, owed.Path, owed.Path);
                }

                continue;
            }

            string path = group.Key;
            _ = changed.Add(path);
            TabTicket[] tickets = [.. tabs.Select(TabTicket.Capture)];
            work.Add(RunCountedReload(
                "markdown",
                path,
                () => ReloadMarkdownPathAsync(path, indexHash, tickets, readOnWorker, reloaded, failedSurfaces, cancellation)));
        }

        foreach (CanvasDocumentViewModel canvas in _canvasDocuments.Values.Distinct())
        {
            string path = NormalizeWorkspacePath(canvas.Path);
            if (reseated.Contains(canvas)
                || !indexed.TryGetValue(path, out IndexedPath entry)
                || entry.Hash is not string indexHash)
            {
                continue;
            }

            bool stale = canvas.State switch
            {
                CanvasLoadState.Ready => !string.Equals(canvas.PublishedBasis, indexHash, StringComparison.Ordinal),
                // Finding 8's rule for a board: a load error recovers on an
                // unchanged Refresh.
                CanvasLoadState.ParseError or CanvasLoadState.Failed => true,
                _ => false,
            };
            if (stale)
            {
                _ = changed.Add(path);
                _ = reloaded.Add(path);
                work.Add(RunKindReload("canvas", path, () =>
                {
                    Task reload = canvas.ReloadAsync(cancellation);
                    TouchRescanScheduler(canvas);
                    return reload;
                }));
            }
        }

        foreach (BaseDocumentViewModel document in FileBackedBaseDocuments())
        {
            string path = NormalizeWorkspacePath(document.Path);
            if (reseated.Contains(document)
                || !indexed.TryGetValue(path, out IndexedPath entry)
                || entry.Hash is not string indexHash
                || string.Equals(document.LoadedDefinitionHash, indexHash, StringComparison.Ordinal))
            {
                continue;
            }

            _ = changed.Add(path);
            _ = reloaded.Add(path);
            _ = reopened.Add(document);
            Task reopen = RunKindReload("base", path, () =>
            {
                Task load = document.LoadAsync(cancellation);
                TouchRescanScheduler(document);
                return load;
            });
            baseReopens.Add(reopen);
            work.Add(reopen);
        }

        failed += await CountRescanFailuresAsync(work, cancellation);
        // WB-10 (#1293): a base whose reopen failed is the Bases surface's to
        // retry — its definition hash may already read as current.
        bool basesFailed = failedSurfaces.Contains(RescanSurface.Bases)
            || baseReopens.Any(reopen => !reopen.IsCompletedSuccessfully);
        return new RescanDocumentsOutcome(
            failed,
            changed,
            reopened,
            reloaded,
            basesFailed,
            failedSurfaces.Contains(RescanSurface.Reading));
    }

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9; codex AR-18 review round 2, finding 1): the
    /// re-sync's re-seat of missing tabs (#1077). Every core call — the
    /// stored spelling, the index's hash of it, the read of it — runs on
    /// the rescan worker with the run's token; back on the dispatcher, in
    /// ONE turn, a tab re-seats only on its ticket (the same tab, item and
    /// still missing): a dirty tab takes the stored spelling as its
    /// identity and keeps its buffer (contract I8); a clean Markdown tab,
    /// unedited since the probe, re-seats onto the worker's bytes only when
    /// their hash is the index's hash of the stored spelling — a tab never
    /// shows bytes the index does not vouch for; any other clean Markdown
    /// tab stays missing and counts one error (the next rescan re-seats
    /// it); a tab of another kind re-seats as before. A failed probe keeps
    /// the tab missing and counts one error. Returns the errors; a re-seated
    /// base whose load failed, or a note whose projection did, puts its
    /// surface in <paramref name="failedSurfaces"/>.
    /// </summary>
    private async Task<ulong> ReseatMissingTabsAsync(
        Func<IReadOnlyList<(string Path, bool Markdown)>, Task<IReadOnlyDictionary<string, ReseatProbe>>> probeOnWorker,
        ISet<object> reseated,
        ISet<RescanSurface> failedSurfaces,
        CancellationToken cancellation)
    {
        TabTicket[] tickets =
        [
            .. Groups.SelectMany(group => group.Tabs)
                .Where(tab => tab.IsMissingFromDisk && !string.IsNullOrEmpty(tab.Path))
                .Select(TabTicket.Capture),
        ];
        if (tickets.Length == 0)
        {
            return 0;
        }

        (string Path, bool Markdown)[] paths =
        [
            .. tickets
                .GroupBy(ticket => ticket.Tab.Path, StringComparer.Ordinal)
                .Select(group => (group.Key, group.Any(ticket => ticket.Tab.IsMarkdown))),
        ];
        IReadOnlyDictionary<string, ReseatProbe> probes;
        try
        {
            probes = await probeOnWorker(paths);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Codex PR 7 round 3, finding 4: the re-seat's worker failed (its
            // index-hash read, say). Contained: one failed operation, the
            // tabs stay missing, and the rest of the re-sync still runs.
            if (cancellation.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellation);
            }

            HostLog.Write(HostDiagnosticEvent.VaultRescanFailed, exception);
            return 1;
        }

        cancellation.ThrowIfCancellationRequested();

        // Back on the dispatcher: the apply turn.
        HashSet<WorkspaceTabViewModel> live =
            new(Groups.SelectMany(group => group.Tabs), ReferenceEqualityComparer.Instance);
        var failedPaths = new HashSet<string>(StringComparer.Ordinal);
        // The re-seated documents' publications (a board's or base's load, a
        // reading-mode note's projection), each counted; the bases' and the
        // projections' also kept apart, for their surfaces' retries.
        var documents = new List<Task>();
        var baseLoads = new List<Task>();
        var projections = new List<Task>();
        foreach (TabTicket ticket in tickets)
        {
            WorkspaceTabViewModel tab = ticket.Tab;
            if (!live.Contains(tab)
                || tab.Id != ticket.Id
                || tab.Item != ticket.Item
                || !tab.IsMissingFromDisk
                || !probes.TryGetValue(tab.Path, out ReseatProbe probe))
            {
                continue;
            }

            if (probe.Failed)
            {
                // An identity we cannot read is left as it is (fail
                // closed, contract I7): the tab stays missing.
                _ = failedPaths.Add(tab.Path);
                continue;
            }

            if (probe.Stored is not string stored)
            {
                continue;
            }

            // The merge with follow-up B (#1280), and codex's final
            // merge-delta check (finding 1): the event path's rule, the one
            // helper both re-seats call — every Markdown tab on a file with
            // an admitted save, and every dirty tab, keeps its buffer and its
            // document, so the save publishes to the tab it was admitted for.
            if (KeepsBufferOnReseat(tab, stored))
            {
                continue;
            }

            bool respelled = !string.Equals(stored, tab.Path, StringComparison.Ordinal);

            if (!tab.IsMarkdown)
            {
                // The merge with PR 4 (#1247, R-5): the board the reader is
                // on, before the re-seat retires it. A case-only rename is a
                // rename, not a close — the retired board's selection, marks
                // and projection seed the board at the stored spelling, as a
                // rename's retarget does (CD-32), so the outline's landing
                // puts the keys back on the reader's card, not the first.
                // Codex's merge-delta check (finding 2): a base's reader row
                // rides across the same way — its identity, PR 3's row key —
                // so the list's landing, and the grid's, find the reader's
                // row in the document's first publication.
                CanvasSelection? seat = tab.Canvas?.Selection;
                uniffi.slate_uniffi.BasesRow? baseSeat = tab.Base?.SelectedRow;
                // Plan 47 CB-35b (#2070), the lead's ruling (i): the reader's column
                // rides with the row, seeded with it so the attach's own landing and
                // the base's first publication read it (the lead's ruling on R4-1).
                (string Header, int Index)? baseColumn = tab.Base?.ReadersColumn;
                if (respelled)
                {
                    RetargetForReseat(tab, stored);
                }
                else
                {
                    FollowReseatInTheLeaves(tab, stored, stored);
                }

                // Codex PR 7 round 4, finding 1: through the workspace's
                // replace — the attach funnel gives the tab its board or base
                // on the stored spelling, the release sweep retires the old
                // one — and that document's load is the rescan's, awaited.
                // Round 5, fix 3: a document the registry does not hold at
                // the stored spelling is constructed WITHOUT a load of its
                // own (the RetargetCanvasDocuments precedent), so the run's
                // load below is its one load.
                ReplaceTabItem(tab, tab.Item, load: false, canvasSeed: seat, baseSeed: baseSeat, baseColumnSeed: baseColumn);
                if (tab.Canvas is { } board)
                {
                    if (!reseated.Add(board))
                    {
                        continue;
                    }

                    documents.Add(RunKindReload("canvas", tab.Path, () =>
                    {
                        Task reload = board.ReloadAsync(cancellation);
                        TouchRescanScheduler(board);
                        return reload;
                    }));
                }
                else if (tab.Base is { } document && reseated.Add(document))
                {
                    Task load = RunKindReload("base", tab.Path, () =>
                    {
                        Task reopen = document.LoadAsync(cancellation);
                        TouchRescanScheduler(document);
                        return reopen;
                    });
                    documents.Add(load);
                    baseLoads.Add(load);
                }

                continue;
            }

            if (tab.ContentGeneration == ticket.Generation && probe.IndexHash is null)
            {
                // The index does not track the stored spelling (an
                // unindexed folder): nothing can vouch for its bytes, so
                // the tab stays missing.
                continue;
            }

            bool vouched = tab.ContentGeneration == ticket.Generation
                && probe.Read is { } read
                && string.Equals(read.Hash, probe.IndexHash, StringComparison.Ordinal);
            if (!vouched)
            {
                _ = failedPaths.Add(tab.Path);
                continue;
            }

            if (respelled)
            {
                RetargetForReseat(tab, stored);
            }
            else
            {
                FollowReseatInTheLeaves(tab, stored, stored);
            }

            tab.ReplaceItemWithReadText(
                tab.Item,
                probe.Read!.Value.Text,
                cancellation,
                probe.Read!.Value.FileIdentity);
            documents.Add(tab.RescanReadingPublication);
            projections.Add(tab.RescanReadingPublication);
            TrackTabRescanWork(tab);
        }

        ulong documentsFailed = await CountRescanFailuresAsync(documents, cancellation);
        if (baseLoads.Any(load => !load.IsCompletedSuccessfully))
        {
            _ = failedSurfaces.Add(RescanSurface.Bases);
        }

        if (projections.Any(projection => !projection.IsCompletedSuccessfully))
        {
            _ = failedSurfaces.Add(RescanSurface.Reading);
        }

        return (ulong)failedPaths.Count + documentsFailed;
    }

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9; v2 §1, F3): one Markdown path's reload. The
    /// worker reads the text once and hashes it; back on the dispatcher, in
    /// ONE turn, every tab's decision is taken before any is applied:
    /// <list type="bullet">
    /// <item>a tab that is no longer the item that was read — closed,
    /// retargeted, a transient tab reused in place for another note (even
    /// one with the same bytes: the ticket carries the item and the tab's
    /// generation) — is left alone;</item>
    /// <item>a tab re-baselined since the read (its own save, a reload, a
    /// peer's mirror: the ticket carries the baseline hash) is current —
    /// neither reloaded nor marked;</item>
    /// <item>a FULL ticket — the same tab, item and generation, clean, no
    /// Slate-owned save in flight on the path — reloads, but only bytes whose
    /// hash is the index hash read for the path: a tab never shows bytes the
    /// index does not vouch for;</item>
    /// <item>any other — dirty, a save in flight, edited since the read —
    /// keeps its buffer and is marked stale against the index hash
    /// (staleness keyed by path, separate from the reload).</item>
    /// </list>
    /// A clean, current tab whose bytes could not be vouched for (the read
    /// failed, or the disk moved past the index) is marked stale too, and
    /// the path counts one failure: the next rescan reloads it.
    /// </summary>
    /// <returns>The path's failed operations: one when a clean, current
    /// tab's bytes could not be vouched for, plus one per reloaded
    /// reading-mode tab whose projection failed (codex PR 7 round 4,
    /// finding 3: the projection is the rescan's — silent, under the run's
    /// token, and awaited here). A failed projection also puts Reading in
    /// <paramref name="failedSurfaces"/> (WB-10, codex round 2): the reloaded
    /// tab reads as current on the next run, so only the Reading retry
    /// re-checks it.</returns>
    private async Task<ulong> ReloadMarkdownPathAsync(
        string path,
        string indexHash,
        IReadOnlyList<TabTicket> tickets,
        Func<string, Task<RescanRead?>> readOnWorker,
        ISet<string> reloadedPaths,
        ISet<RescanSurface> failedSurfaces,
        CancellationToken cancellation)
    {
        RescanRead? read = await readOnWorker(path);
        cancellation.ThrowIfCancellationRequested();

        // Back on the dispatcher: the apply turn.
        HashSet<WorkspaceTabViewModel> live =
            new(Groups.SelectMany(group => group.Tabs), ReferenceEqualityComparer.Instance);
        // The merge with follow-up B (#1280): a note's save now writes off
        // the dispatcher, so one can be admitted — writing, or queued behind
        // another save of the file — across this apply turn. A tab of the
        // path with an admitted save is never reloaded under it, even one
        // the reader has taken back to its baseline while the write runs:
        // the save's publication owns the tab's next baseline. Plan 47 CB-9a
        // (#1889): the same holds for any operation admitted into the file's
        // chain (a History restore, a recover, a write from a surface with no
        // tab on the note). This reload is unadmitted, so it asks the chain;
        // the tab is marked stale below and the next rescan reloads it.
        bool saveInFlight = PropertyWriteInFlightFor(path)
            || _saves.HasAdmittedSaveFor(path)
            || live.Any(tab => IsMarkdownTabAt(tab, path) && (tab.IsTaskToggleInFlight || tab.HasPendingSaves));
        var reload = new List<WorkspaceTabViewModel>();
        var stale = new List<WorkspaceTabViewModel>();
        bool unvouched = false;
        foreach (TabTicket ticket in tickets)
        {
            WorkspaceTabViewModel tab = ticket.Tab;
            if (!live.Contains(tab)
                || tab.Id != ticket.Id
                || tab.Item != ticket.Item
                || tab.IsMissingFromDisk)
            {
                continue;
            }

            if (!string.Equals(tab.SavedContentHash, ticket.Baseline, StringComparison.Ordinal))
            {
                continue;
            }

            bool fullTicket = !tab.IsDirty
                && !saveInFlight
                && tab.ContentGeneration == ticket.Generation;
            if (fullTicket && read is { } bytes && string.Equals(bytes.Hash, indexHash, StringComparison.Ordinal))
            {
                reload.Add(tab);
                continue;
            }

            unvouched |= fullTicket;
            stale.Add(tab);
        }

        foreach (WorkspaceTabViewModel tab in stale)
        {
            tab.InvalidateExternalState();
            tab.ApplyExternalStaleness(indexHash);
            TrackTabRescanWork(tab);
        }

        var projections = new List<Task>();
        foreach (WorkspaceTabViewModel tab in reload)
        {
            tab.ReloadKeepingCaretLine(read!.Value.Text, cancellation, read!.Value.FileIdentity);
            projections.Add(tab.RescanReadingPublication);
            TrackTabRescanWork(tab);
        }

        if (reload.Count > 0)
        {
            _ = reloadedPaths.Add(path);
            // The whole-document refresh a clean re-baseline owes its
            // panels (the MirrorSamePathDocumentState precedent): the
            // outline, tasks and citations re-read the new bytes.
            NotePersisted(path);
            TasksReview.NoteRefreshed(path);
            TouchRescanScheduler(Panels);
            TouchRescanScheduler(Citations);
            TouchRescanScheduler(History);
            TouchRescanScheduler(TasksReview);
        }

        ulong failed = 0;
        if (unvouched)
        {
            HostLog.Write(HostDiagnosticEvent.VaultRescanFailed, new RescanReadNotVouchedException());
            failed++;
        }

        ulong projectionsFailed = await CountRescanFailuresAsync(projections, cancellation);
        if (projectionsFailed > 0)
        {
            _ = failedSurfaces.Add(RescanSurface.Reading);
        }

        return failed + projectionsFailed;
    }

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9; AR-18's fallback): the dependents, once per
    /// rescan, each awaited to its publication — a published failure state
    /// is a publication (round 29; F6: a dashboard's D-12 line speaks from
    /// its load as always). The editor interaction caches drop; every
    /// reading model that depends on other files re-projects (a memo hit
    /// when unchanged; the re-sync has no per-path delta); the history
    /// panel reloads when its note changed, unless it holds a missing
    /// note's rows (<see cref="HistoryHoldsAMissingNotesRows"/>); every open base re-runs (one
    /// reopened above is not re-run twice) and every dashboard reloads; the
    /// graph probes (a STALE or Error graph recovers on an unchanged
    /// Refresh — finding 8). Returns how many publications failed.
    /// </summary>
    /// <remarks>WB-10 (#1293, design §4.3): with a change-feed window's
    /// <paramref name="touch"/> the pass is narrowed to the window's paths —
    /// a reading model re-projects when a record names a dependency, the
    /// window has a record and an embed is unresolved or a base card's
    /// membership may have moved, or its own tab reloaded; the history panel
    /// reloads when its note's tab reloaded or a record names the note; the
    /// Bases re-run and the graph probe run when the window has any record —
    /// and each also runs for its retry entry or, on an explicit Refresh,
    /// when it shows a failure state (the owner's decision Q8: a reading model
    /// whose last refresh failed re-projects even with no dependency on other
    /// files). On an explicit Refresh the Bases re-run and the graph probe
    /// always run: a STALE or Error graph recovers there, and dashboards and
    /// saved queries live in the cache, outside the feed, so another session's
    /// change to one has no record. The editor caches drop on every run, as
    /// R-9's re-sync always dropped them: the shell gate's citation popover
    /// opens only after a run's drop, which an empty foreground window
    /// withheld when this was narrowed. A null <paramref name="touch"/> or an
    /// <see cref="RescanTouch.Ungated"/> one is R-9's full pass, the latter
    /// with the run's retries and recovery set. A dependent that fails puts
    /// its surface in <paramref name="failedSurfaces"/>.</remarks>
    internal async Task<ulong> ReSyncDependentsAsync(
        RescanDocumentsOutcome documents,
        IReadOnlyDictionary<string, IndexedPath> indexed,
        CancellationToken cancellation,
        RescanTouch? touch = null,
        ISet<RescanSurface>? failedSurfaces = null)
    {
        InvalidateAllInteractionStates();
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            TrackTabRescanWork(tab);
        }

        var work = new List<(RescanSurface Surface, Task Task)>();
        var notified = new HashSet<ReadingContentViewModel>(ReferenceEqualityComparer.Instance);
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (tab.Reading is not ReadingContentViewModel reading
                || notified.Contains(reading)
                || !ReadingFollowsRescan(reading, tab, documents, touch))
            {
                continue;
            }

            // Finding 5: the re-projection is the rescan's — silent, and
            // its failure faults this Task for the count.
            _ = notified.Add(reading);
            bool recheckFailure = touch is not null && (touch.Recover || touch.Retry.Contains(RescanSurface.Reading));
            work.Add((RescanSurface.Reading, RunKindReload("reading", string.Empty, () =>
            {
                Task projection = reading.NotifyRescanAsync(cancellation, recheckFailure);
                TouchRescanReading(reading);
                return projection;
            })));
        }

        if (History.Path is string historyPath
            && NormalizeWorkspacePath(historyPath) is { Length: > 0 } shown
            && !HistoryHoldsAMissingNotesRows(shown)
            && ((touch is null || touch.Ungated
                    ? HistoryNoteChanged(shown, documents, indexed)
                    : documents.ReloadedOpenPaths.Contains(shown) || touch.Touches(shown))
                || (touch is not null
                    && (touch.Retry.Contains(RescanSurface.History)
                        || (touch.Recover && History.LoadError is not null)))))
        {
            work.Add((RescanSurface.History, RunKindReload("history", shown, () =>
            {
                Task reload = History.NoteSavedAsync(historyPath);
                TouchRescanScheduler(History);
                return reload;
            })));
        }

        if (touch is null || touch.AnyRecord || touch.Retry.Contains(RescanSurface.Bases) || touch.Recover)
        {
            bool refreshQueries = touch is null
                || touch.Ungated
                || touch.Recover
                || touch.Retry.Contains(RescanSurface.Bases)
                || NamesABaseFile(touch);
            work.Add((RescanSurface.Bases, RunCountedReload("bases", string.Empty, () => ReSyncBasesAsync(documents.ReopenedBases, refreshQueries, cancellation))));
        }

        if (touch is null || touch.AnyRecord || touch.Retry.Contains(RescanSurface.Graph) || touch.Recover)
        {
            work.Add((RescanSurface.Graph, RunCountedReload("graph", string.Empty, () => NotifyGraphOfRescanAsync(cancellation))));
        }

        ulong failed = await CountRescanFailuresAsync([.. work.Select(entry => entry.Task)], cancellation);
        if (failedSurfaces is not null)
        {
            foreach ((RescanSurface surface, Task task) in work)
            {
                if (task is Task<ulong> { IsCompletedSuccessfully: true } counted
                    ? counted.Result > 0
                    : !task.IsCompletedSuccessfully)
                {
                    _ = failedSurfaces.Add(surface);
                }
            }
        }

        return failed;
    }

    /// <summary>WB-10 (#1293): whether a reading model re-projects in this
    /// dependents pass — always on R-9's ungated pass, else by the window's
    /// paths, its own tab's reload, its retry entry or, on an explicit
    /// Refresh, its failure state.</summary>
    private static bool ReadingFollowsRescan(
        ReadingContentViewModel reading,
        WorkspaceTabViewModel tab,
        RescanDocumentsOutcome documents,
        RescanTouch? touch) =>
        touch is null
        || touch.Ungated
        || reading.DependsOnRescanTouch(touch.Touches, touch.AnyRecord)
        || documents.ReloadedOpenPaths.Contains(NormalizeWorkspacePath(tab.Path))
        || touch.Retry.Contains(RescanSurface.Reading)
        || (touch.Recover && reading.LastRefreshFailed);

    /// <summary>Whether the history panel's note changed: an open note's
    /// tab baseline differed from the index (the document re-sync saw it);
    /// a note that is not open compares the index with the head of the
    /// version list the panel loaded.</summary>
    private bool HistoryNoteChanged(
        string path,
        RescanDocumentsOutcome documents,
        IReadOnlyDictionary<string, IndexedPath> indexed)
    {
        if (documents.ChangedOpenPaths.Contains(path))
        {
            return true;
        }

        bool open = Groups.SelectMany(group => group.Tabs)
            .Any(tab => IsPathBacked(tab.Item)
                && string.Equals(NormalizeWorkspacePath(tab.Path), path, StringComparison.Ordinal));
        if (open)
        {
            return false;
        }

        return !indexed.TryGetValue(path, out IndexedPath entry)
            || !string.Equals(entry.Hash, History.HeadContentHash, StringComparison.Ordinal);
    }

    /// <summary>Plan 47 CB-46 (#1989): whether the history panel shows rows
    /// of a note that is missing: open, and marked missing from disk in every
    /// tab on it. The list keeps the rows it shows while the note is gone
    /// (<c>History.NoteLeftDisk</c>), and core keeps no version list for a
    /// path that left the index, so the dependents do not reload it: the
    /// reload would publish the list empty. A list whose load failed shows
    /// its error in place of any rows, so it has none to keep: its reload
    /// runs, and an explicit Refresh clears the error. The hold ends when a
    /// tab holds the note on disk again, by a re-seat, a reopen that finds
    /// the file or a save, or when the panel moves to another note. A reveal
    /// of the leaf holds the same way
    /// (<see cref="RefreshRevealedHistory"/>).</summary>
    private bool HistoryHoldsAMissingNotesRows(string path)
    {
        if (History.DayGroups.Count == 0 || History.LoadError is not null)
        {
            return false;
        }

        bool open = false;
        foreach (WorkspaceTabViewModel tab in Groups.SelectMany(group => group.Tabs))
        {
            if (!IsPathBacked(tab.Item)
                || !string.Equals(NormalizeWorkspacePath(tab.Path), path, StringComparison.Ordinal))
            {
                continue;
            }

            if (!tab.IsMissingFromDisk)
            {
                return false;
            }

            open = true;
        }

        return open;
    }

    /// <summary>The Bases dependent: every open base document re-runs its
    /// view (keeping its quick filter and transient sort) and every
    /// dashboard reloads — any file may have changed their rows. A base the
    /// document re-sync reopened is not re-run twice. Each is its OWN
    /// operation (codex PR 7 round 4, finding 6): the returned count is how
    /// many of them failed.</summary>
    /// <remarks>Plan 47 CB-46 (#1955, 7067654739.1): the Queries leaf's
    /// registry lists are refreshed too when <paramref name="refreshQueries"/>
    /// is set. A base file renamed or deleted outside Slate reaches the
    /// workspace only through a rescan, and the lists kept its old name, so
    /// Open offered a base that no longer loads. Its window re-seats each
    /// list's selection by identity and the refresh says nothing on success.
    /// Red team F2: the caller sets it only for a window that can change the
    /// registry, and the refresh rebuilds only a list whose listing changed,
    /// so the row under the keys stays the same element otherwise. Red team
    /// F3: the refresh is one of this step's counted operations, so a failed
    /// read keeps the lists and is an error in the run's sentence, never a
    /// line of its own after it.</remarks>
    private Task<ulong> ReSyncBasesAsync(
        IReadOnlySet<BaseDocumentViewModel> reopened,
        bool refreshQueries,
        CancellationToken cancellation)
    {
        var publications = new List<Task>();
        if (refreshQueries)
        {
            publications.Add(RefreshBaseQueriesForRescanAsync(cancellation));
        }

        var seen = new HashSet<BaseDocumentViewModel>(ReferenceEqualityComparer.Instance);
        IEnumerable<BaseDocumentViewModel> documents = BasesDockDocument is { } dock
            ? _baseDocuments.Values.Append(dock)
            : _baseDocuments.Values;
        foreach (BaseDocumentViewModel document in documents)
        {
            if (seen.Add(document) && !reopened.Contains(document))
            {
                publications.Add(RunKindReload("base-refresh", document.Path, () =>
                {
                    Task refresh = document.RefreshAsync(cancellation);
                    TouchRescanScheduler(document);
                    return refresh;
                }));
            }
        }

        foreach (DashboardViewModel dashboard in BasesDockDashboard is { } dockDashboard
            ? _dashboardDocuments.Values.Append(dockDashboard).Distinct()
            : _dashboardDocuments.Values)
        {
            publications.Add(RunKindReload("dashboard", string.Empty, () =>
            {
                Task load = dashboard.LoadAsync(cancellation);
                TouchRescanScheduler(dashboard);
                return load;
            }));
        }

        return CountRescanFailuresAsync(publications, cancellation);
    }

    /// <summary>Plan 47 CB-46 (#1955, red team F2): whether a record of the
    /// window names a base file, the one kind of file the Queries leaf's
    /// base files list holds. Saved queries and dashboards live in the
    /// cache, outside the feed, so the recovery set and the full pass carry
    /// them instead.</summary>
    private static bool NamesABaseFile(RescanTouch touch) =>
        touch.Paths.Any(path => path.EndsWith(".base", StringComparison.OrdinalIgnoreCase));

    /// <summary>The graph dependent (round 29): the SAME probes a
    /// Slate-owned event sends — through
    /// <see cref="NotifyGraphOfVaultChange"/>, the probes' one owner
    /// (rule C) — then awaited to their publications: each document's
    /// fixed-point drain and owner-context barrier covers the generation
    /// read and any reload it issued.</summary>
    /// <remarks>Codex PR 7 round 4: the run's token rides the probes into
    /// the native graph queries of the loads they issue (finding 5), and the
    /// graph document's publication and the Connections leaf's are two
    /// operations, each counted (finding 6).</remarks>
    private Task<ulong> NotifyGraphOfRescanAsync(CancellationToken cancellation)
    {
        NotifyGraphOfVaultChange(cancellation);
        var probes = new List<Task>
        {
            RunKindReload("connections", string.Empty, () =>
            {
                TouchRescanScheduler(Connections);
                return Connections.WhenPublishedAsync();
            }),
        };
        if (_graphDocument is { IsRetired: false } document)
        {
            probes.Add(RunKindReload("graph-document", string.Empty, () =>
            {
                TouchRescanScheduler(document);
                return document.WhenPublishedAsync();
            }));
        }

        return CountRescanFailuresAsync(probes, cancellation);
    }

    /// <summary>Await every re-sync operation; each that faults counts one
    /// failure (logged by type only). A cancelled run stops awaiting AT
    /// ONCE (codex AR-18 review round 2, finding 4) — a publication parked
    /// behind a close never holds it — and unwinds; the work it started is
    /// the close's to drain (<see cref="DrainRescanWork"/>).</summary>
    private static async Task<ulong> CountRescanFailuresAsync(
        IReadOnlyList<Task> work,
        CancellationToken cancellation)
    {
        Task all = Task.WhenAll(work);
        if (!all.IsCompleted)
        {
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellation.Register(() => cancelled.TrySetResult()))
            {
                _ = await Task.WhenAny(all, cancelled.Task);
            }
        }

        if (cancellation.IsCancellationRequested)
        {
            // Abandoned: observed, so a later fault is never unobserved.
            _ = all.ContinueWith(
                abandoned => _ = abandoned.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw new OperationCanceledException(cancellation);
        }

        ulong failed = 0;
        foreach (Task task in work)
        {
            // A counted operation reports its own children's failures
            // (codex PR 7 round 4, finding 6).
            if (task is Task<ulong> { IsCompletedSuccessfully: true } counted)
            {
                failed += counted.Result;
                continue;
            }

            if (task.IsCompletedSuccessfully)
            {
                continue;
            }

            Exception failure = task.Exception?.InnerException
                ?? new OperationCanceledException("A re-sync operation was cancelled outside the run.");
            HostLog.Write(HostDiagnosticEvent.VaultRescanFailed, failure);
            failed++;
        }

        return failed;
    }

    // W7-7 PR 7 (codex AR-18 review round 2, finding 4; codex PR 7 round 3,
    // finding 6): the owners of the work a run started outside the rescan
    // seam — its reloads' and dependents' worker bodies, the SUCCESSORS
    // their publications start (a graph or Connections probe's apply issues
    // a reload after the probe itself completed), the reading fetches and
    // editor-cache loads it triggered. Each is registered as its FIXED-POINT
    // drain, evaluated when waited on, so work started after the
    // registration is drained too.
    private readonly List<Func<Task>> _rescanTouched = [];
    private readonly HashSet<object> _rescanTouchedOwners = new(ReferenceEqualityComparer.Instance);

    // A completed run's fixed-point drains, started when it completed; the
    // close waits for those still running.
    private readonly List<Task> _rescanTails = [];

    // Codex's final merge-delta check (note 3): the editor coordinators a run
    // touched stay registered until their background work is idle — a
    // load's worker, its dispatcher publication and the rerun that
    // publication starts (EditorInteractionCoordinator.IsBackgroundIdle). A
    // snapshot of the workers alone reads empty between a worker's end and
    // its publication, and forgot the rerun. Pruned when idle, across runs;
    // the close joins the workers of every one still registered.
    private readonly HashSet<EditorInteractionCoordinator> _rescanCoordinators =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>A scheduler the run started work on — drained to its fixed
    /// point (<see cref="PanelWorkScheduler.WhenAllWorkDrained"/>).</summary>
    private void TouchRescanScheduler(PanelWorkScheduler scheduler)
    {
        if (_rescanTouchedOwners.Add(scheduler))
        {
            _rescanTouched.Add(scheduler.WhenAllWorkDrained);
        }
    }

    /// <summary>A reading model the run re-projected — its fetches drained
    /// until none is left.</summary>
    private void TouchRescanReading(ReadingContentViewModel reading)
    {
        if (_rescanTouchedOwners.Add(reading))
        {
            _rescanTouched.Add(() => DrainToEmptyAsync(reading.WhenRefreshWorkDrained));
        }
    }

    /// <summary>A tab's workers a run started — its editor coordinator's
    /// cache loads, kept registered until the coordinator is idle (a rerun a
    /// load's publication starts included), and its reading model's fetch,
    /// drained until none is left, so a retry they issue later is drained
    /// too.</summary>
    private void TrackTabRescanWork(WorkspaceTabViewModel tab)
    {
        if (tab.EditorInteractions is { } coordinator)
        {
            _ = _rescanCoordinators.Add(coordinator);
        }

        if (tab.Reading is { } reading)
        {
            TouchRescanReading(reading);
        }
    }

    /// <summary>Wait on a snapshot drain until a snapshot finds nothing
    /// running — off the calling thread's context.</summary>
    private static async Task DrainToEmptyAsync(Func<Task> snapshot)
    {
        while (true)
        {
            Task pending = snapshot();
            if (pending.IsCompleted)
            {
                return;
            }

            try
            {
                await pending.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A worker that ended by failing has ended.
            }
        }
    }

    /// <summary>
    /// A run whose re-sync ended without being cancelled (and, defensively,
    /// the next run's start): its owners' fixed-point drains start now and
    /// are kept until they end — work the run started can outlive it (a
    /// successor reload, a cache load), and the close waits for it.
    /// </summary>
    internal void CompleteRescanWork()
    {
        foreach (Func<Task> drain in _rescanTouched)
        {
            Task tail = drain();
            if (!tail.IsCompleted)
            {
                _rescanTails.Add(tail);
            }
        }

        _rescanTouched.Clear();
        _rescanTouchedOwners.Clear();
        _ = _rescanTails.RemoveAll(tail => tail.IsCompleted);
        _ = _rescanCoordinators.RemoveWhere(coordinator => coordinator.IsBackgroundIdle);
    }

    /// <summary>
    /// W7-7 PR 7 (codex AR-18 review round 2, finding 4): teardown — after
    /// every scheduler has shut down (their posted applies settled, so no
    /// drain below waits on this thread) — waits, WITHOUT a bound, until
    /// none of the work the last rescan started is still inside a core
    /// call: no session disposal ever races a rescan-originated native
    /// call. Each such call is bounded (a single-note query) or takes the
    /// run's token, which the close has cancelled.
    /// </summary>
    private void DrainRescanWork()
    {
        while (true)
        {
            // A registered coordinator's workers only: its queued
            // publications need this thread, and a coordinator is disposed
            // before any of them runs, so none starts a rerun.
            Task[] pending =
            [
                .. _rescanTouched.Select(drain => drain())
                    .Concat(_rescanTails)
                    .Concat(_rescanCoordinators.Select(coordinator => coordinator.WhenBackgroundWorkDrained()))
                    .Where(task => !task.IsCompleted),
            ];
            if (pending.Length == 0)
            {
                break;
            }

            try
            {
                Task.WaitAll(pending);
            }
            catch (AggregateException)
            {
                // Tracked bodies never fault by contract; a fault is still
                // an ended call.
            }
        }

        _rescanTouched.Clear();
        _rescanTouchedOwners.Clear();
        _rescanTails.Clear();
        _rescanCoordinators.Clear();
    }

    private IEnumerable<BaseDocumentViewModel> FileBackedBaseDocuments()
    {
        var seen = new HashSet<BaseDocumentViewModel>(ReferenceEqualityComparer.Instance);
        foreach (BaseDocumentViewModel document in _baseDocuments.Values)
        {
            if (!document.IsSavedQuery && seen.Add(document))
            {
                yield return document;
            }
        }

        if (BasesDockDocument is { IsSavedQuery: false } dock && seen.Add(dock))
        {
            yield return dock;
        }
    }

    private static bool IsMarkdownTabAt(WorkspaceTabViewModel tab, string path) =>
        tab.IsMarkdown && string.Equals(NormalizeWorkspacePath(tab.Path), path, StringComparison.Ordinal);

    /// <summary>
    /// The re-sync's batch form of <see cref="InvalidatePath(string)"/> for
    /// the documents it found missing: the same per-path operations — open
    /// tabs marked missing (their buffers kept), closed-tab history and the
    /// Connections stack pruned — with ONE command-state refresh and ONE
    /// workspace persist for the batch. Silent by contract: only a
    /// reconciliation scope may call it.
    /// </summary>
    internal void InvalidatePaths(IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0)
        {
            return;
        }

        if (!IsReconcilingSilently)
        {
            throw new InvalidOperationException(
                "Batch invalidation belongs to a rescan's silent reconciliation.");
        }

        foreach (string path in paths)
        {
            string invalidated = NormalizeWorkspacePath(path);
            if (invalidated.Length > 0)
            {
                InvalidatePath(invalidated, persist: false);
            }
        }

        RaiseCommandStates();
        Persist();
    }

    /// <summary>A tab as the re-sync's worker read found it (v2 §1): the
    /// reference, its identity and item, its content generation and its
    /// baseline hash — all compared in the apply turn.</summary>
    private readonly record struct TabTicket(
        WorkspaceTabViewModel Tab,
        Guid Id,
        WorkspaceItemState Item,
        long Generation,
        string? Baseline)
    {
        internal static TabTicket Capture(WorkspaceTabViewModel tab) =>
            new(tab, tab.Id, tab.Item, tab.ContentGeneration, tab.SavedContentHash);
    }

    /// <summary>A clean, current tab whose bytes the index could not vouch
    /// for: counted as one failed re-sync operation.</summary>
    private sealed class RescanReadNotVouchedException()
        : Exception("A clean tab's re-read did not match the index hash read for it.");

    private sealed class SilentReconciliationScope(WorkspaceViewModel owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            owner._silentReconciliationDepth--;
        }
    }
}

internal sealed partial class WorkspaceTabViewModel
{
    /// <summary>
    /// W7-7 PR 7 (R-9, round 28): replace the tab in place from the text a
    /// worker read — the template and history reloads' replace — so the new
    /// saved hash becomes the
    /// baseline (<see cref="IsDirty"/> stays false), a fresh editor session
    /// means no undo restores the pre-rescan bytes, a reading-mode tab
    /// re-projects — and keep the caret's LINE where the new text allows,
    /// clamping line and column otherwise. The caret lands through the
    /// bound offset, never a caret-navigation request, which would take
    /// keyboard focus into the editor from wherever the user is.
    /// </summary>
    internal void ReloadKeepingCaretLine(
        string text,
        CancellationToken rescan = default,
        string? fileIdentity = null)
    {
        TextDocument? before = EditorDocument;
        TextLocation caret = before is null
            ? new TextLocation(1, 1)
            : before.GetLocation(Math.Clamp(EditorCaretOffset, 0, before.TextLength));
        ReplaceItemWithReadText(Item, text, rescan, fileIdentity);
        if (EditorDocument is TextDocument after)
        {
            int line = Math.Clamp(caret.Line, 1, after.LineCount);
            DocumentLine target = after.GetLineByNumber(line);
            int column = Math.Clamp(caret.Column, 1, target.Length + 1);
            EditorCaretOffset = target.Offset + column - 1;
        }
    }

    /// <summary>W7-7 PR 7 (round 28): <see cref="RefreshExternalStaleness"/>
    /// with the index hash already read on a worker, so no core read runs
    /// on the dispatcher.</summary>
    internal void ApplyExternalStaleness(string indexedHash)
    {
        if (!IsMarkdown || _disposed)
        {
            return;
        }

        IsExternallyStale = indexedHash.Length > 0
            && !string.Equals(SavedContentHash, indexedHash, StringComparison.Ordinal);
        _staleAgainstHash = indexedHash;
    }

    // WB-10 (#1293): the index hash this tab was last marked stale against.
    private string? _staleAgainstHash;

    /// <summary>WB-10 (#1293): while the tab is marked stale, the index hash
    /// it was marked against — the file's content as this session last saw
    /// it, which a later change-feed rename names as its <c>from_hash</c>
    /// (a dirty tab keeps its older baseline).</summary>
    internal string? StaleAgainstHash => IsExternallyStale ? _staleAgainstHash : null;
}
