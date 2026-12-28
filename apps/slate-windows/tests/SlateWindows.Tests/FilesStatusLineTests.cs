// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Threading.Channels;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-16 (#1791; Call 3, W9): the Files status line. "Loading
/// files…" and "Filtering files…" are transient lines: when the work that
/// wrote one ends with nothing of its own to say, the line says what it said
/// before, unless the tree wrote that line (its count, its overflow line, the
/// settings notice or a tree failure), which is stale by then and leaves the
/// line empty. A line written while the work ran wins, and a plain refresh
/// never writes a count. The facts use the shapes of step 0's probes P2a to
/// P2e, P3a and P3b.
/// </summary>
public sealed class FilesStatusLineTests
{
    private const string Loading = "Loading files…";
    private const string Filtering = "Filtering files…";
    private const string SortedZToA = "Sorted by name, Z to A.";
    private const string NotApplied = "Filter could not be applied.";
    private const string MalformedSettings = "{\"version\":1,\"sort\":\"bogus\"}";
    private const string MalformedReason = "Sidebar settings are malformed and are read-only.";

    /// <summary>Fact 19 (P2c, the issue's repro): New Canvas through the
    /// sidebar, its publication, then the change feed's plain refresh through
    /// the lifecycle's real listener. The line ends on the create's sentence,
    /// not on "Loading files…".</summary>
    [Fact]
    public void APlainRefreshPutsBackAMutationsLine() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree("files-line-canvas", ("alpha.md", "# Alpha\n"));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        int handled = h.Lifecycle.FileChangesHandledForTests;
        string created = SlateUniffiMethods.A11yRender(
            new A11yEvent.Canvas(new CanvasA11yEvent.CanvasFileCreated("Untitled Canvas"))).Text;

        h.Sidebar.CreateCanvasCommand.Execute(null);
        h.Context.RunUntil(
            () => h.Sidebar.RootNodes.Any(node => node.Path.EndsWith(".canvas", StringComparison.Ordinal))
                && h.Lifecycle.FileChangesHandledForTests > handled
                && !h.Lifecycle.DebouncedSidebarRefreshPendingForTests
                && !h.Sidebar.IsRefreshingTree,
            "the create's publication and the feed's refresh");

        Assert.Equal(created, h.Sidebar.Status);
    });

    /// <summary>Fact 20: a line the tree wrote is stale once the tree moves,
    /// so a plain refresh leaves the line empty rather than put it back. The
    /// open's count, then a file added through Slate and the feed's refresh;
    /// and a failed refresh's "Could not load files.", then a refresh that
    /// succeeds. Both lines are read before either is asserted, so each half
    /// shows on its own.</summary>
    [Fact]
    public void ARefreshNeverPutsBackALineTheTreeWrote() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree("files-line-tree-wrote", ("alpha.md", "# Alpha\n"));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        Assert.Equal("1 top-level items.", h.Sidebar.Status);

        int handled = h.Lifecycle.FileChangesHandledForTests;
        h.CreateInCore("feed.md", "# Feed\n");
        h.Context.RunUntil(
            () => h.Sidebar.RootNodes.Any(node => node.Path == "feed.md")
                && h.Lifecycle.FileChangesHandledForTests > handled
                && !h.Lifecycle.DebouncedSidebarRefreshPendingForTests
                && !h.Sidebar.IsRefreshingTree,
            "the feed's refresh");
        string afterTheFeed = h.Sidebar.Status;

        bool fail = true;
        h.TreeWorker = (work, token) => Volatile.Read(ref fail)
            ? Task.FromException(new IOException("injected tree refresh failure"))
            : Task.Run(work, token);
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the failed refresh");
        Assert.Equal("Could not load files.", h.Sidebar.Status);
        Volatile.Write(ref fail, false);
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the refresh after it");
        h.TreeWorker = null;
        string afterTheRetry = h.Sidebar.Status;

        Assert.Equal((string.Empty, string.Empty), (afterTheFeed, afterTheRetry));
    });

    /// <summary>The diff red team's finding 1: a tag tree's failure on a plain
    /// refresh is a line the tree wrote, so a later refresh whose tags load
    /// leaves the line empty rather than put the failure back.</summary>
    [Fact]
    public void ARefreshNeverPutsBackATagTreesFailure() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree("files-line-tag-failure", ("alpha.md", "# Alpha\n\n#topic\n"));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        h.Sidebar.AfterTagTreeForTests = () => throw new VaultException.Io("injected tag tree failure");
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the refresh whose tags fail");
        string failed = h.Sidebar.Status;
        Assert.False(string.IsNullOrEmpty(failed) || failed == Loading, $"premise: the tag tree's failure left the line \"{failed}\"");

        h.Sidebar.AfterTagTreeForTests = null;
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the refresh whose tags load");

        Assert.Equal(string.Empty, h.Sidebar.Status);
    });

    /// <summary>The diff red team's finding 2: a folder expansion's overflow
    /// line is the tree's own, stale once the folder closes, so a plain refresh
    /// leaves the line empty rather than put it back.</summary>
    [Fact]
    [Trait("census", "moderate")]
    public void ARefreshNeverPutsBackAnExpansionsOverflowLine() => RunSta(() =>
    {
        var files = new List<(string Path, string Text)> { ("alpha.md", "# Alpha\n") };
        for (int index = 0; index < FilesSidebarViewModel.MaxMaterializedDirectoryItems + 1; index++)
        {
            files.Add(($"folder/note-{index:D5}.md", string.Empty));
        }

        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree("files-line-overflow", [.. files]);
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        FileTreeNodeViewModel folder = Assert.Single(h.Sidebar.RootNodes, node => node.Path == "folder");
        folder.IsExpanded = true;
        h.Context.Await(h.Sidebar.ChildExpansionCompletion, "the folder's expansion");
        Assert.Contains("Showing the first 5,000 items in folder", h.Sidebar.Status, StringComparison.Ordinal);

        folder.IsExpanded = false;
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the plain refresh");

        Assert.Equal(string.Empty, h.Sidebar.Status);
    });

    /// <summary>Codex round 1: a folder whose children fail to load says so, and that line is
    /// the tree's own: once the folder is closed and a plain refresh succeeds, the line is
    /// empty, not the old failure.</summary>
    [Fact]
    public void ARefreshNeverPutsBackAFolderExpansionsFailure() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree(
            "files-line-expansion-failure",
            ("alpha.md", "# Alpha\n"),
            ("folder/inner.md", "# Inner\n"));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        int reads = 0;
        h.TreeWorker = (work, token) => Interlocked.Increment(ref reads) == 1
            ? Task.FromException(new IOException("injected folder read failure"))
            : Task.Run(work, token);
        FileTreeNodeViewModel folder = Assert.Single(h.Sidebar.RootNodes, node => node.Path == "folder");
        folder.IsExpanded = true;
        h.Context.Await(h.Sidebar.ChildExpansionCompletion, "the folder's failed expansion");
        h.Settle();
        string failed = h.Sidebar.Status;
        Assert.False(string.IsNullOrEmpty(failed) || failed == Loading, $"premise: the failed expansion left the line \"{failed}\"");

        folder.IsExpanded = false;
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the plain refresh");
        h.TreeWorker = null;

        Assert.Equal(string.Empty, h.Sidebar.Status);
    });

    /// <summary>Codex round 1: the dual pane's failed read of a folder is the tree's own line:
    /// after a healthy folder is chosen and a plain refresh succeeds, the line is empty, not
    /// the old failure.</summary>
    [Fact]
    public void ARefreshNeverPutsBackTheDualPanesFailure() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree(
            "files-line-dual-pane-failure",
            ("alpha.md", "# Alpha\n"),
            ("kept/inner.md", "# Inner\n"));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        FileTreeNodeViewModel kept = Assert.Single(h.Sidebar.RootNodes, node => node.Path == "kept");
        // A folder row whose path core refuses to read, so the dual pane's read fails.
        var unreadable = new FileTreeNodeViewModel(h.Sidebar, "../outside", "outside", isDirectory: true, level: 1, hasChildren: false);
        h.Sidebar.SelectedNode = unreadable;
        h.Sidebar.IsDualPaneEnabled = true;
        h.Settle();
        string failed = h.Sidebar.Status;
        Assert.StartsWith("Could not load folder files", failed, StringComparison.Ordinal);

        h.Sidebar.SelectedNode = kept;
        h.Settle();
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the plain refresh");

        Assert.Equal(string.Empty, h.Sidebar.Status);
    });

    /// <summary>Codex round 2: the dual pane's read fails while a refresh is still to
    /// publish, so its line is held for that publication; the reassertion keeps it the
    /// tree's own, and a later plain refresh leaves the line empty, not the old failure.
    /// </summary>
    [Fact]
    public void AHeldReadFailureStaysTheTreesOwn() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree(
            "files-line-held-read-failure",
            ("alpha.md", "# Alpha\n"),
            ("kept/inner.md", "# Inner\n"));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        FileTreeNodeViewModel kept = Assert.Single(h.Sidebar.RootNodes, node => node.Path == "kept");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var parked = new ManualResetEventSlim(false);
        h.TreeWorker = async (work, token) =>
        {
            parked.Set();
            // Bounded and off the fact's thread: the fact asserts on its own
            // thread once RunUntil sees the publication.
            await release.Task.WaitAsync(Parks.Bound, token).ConfigureAwait(false);
            work();
        };
        try
        {
            h.Sidebar.Refresh();
            h.Context.RunUntil(() => parked.IsSet, "the refresh parking");

            var unreadable = new FileTreeNodeViewModel(h.Sidebar, "../outside", "outside", isDirectory: true, level: 1, hasChildren: false);
            h.Sidebar.SelectedNode = unreadable;
            h.Sidebar.IsDualPaneEnabled = true;
            Assert.StartsWith("Could not load folder files", h.Sidebar.Status, StringComparison.Ordinal);
            release.SetResult();
            h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the held refresh's publication");
        }
        finally
        {
            _ = release.TrySetResult();
        }
        h.TreeWorker = null;
        Assert.StartsWith("Could not load folder files", h.Sidebar.Status, StringComparison.Ordinal);

        h.Sidebar.SelectedNode = kept;
        h.Settle();
        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the plain refresh");

        Assert.Equal(string.Empty, h.Sidebar.Status);
    });

    /// <summary>Fact 21 (P2e): a refresh cancelled with no successor (the
    /// close's path) puts back the line it replaced.</summary>
    [Fact]
    public void ACancelledRefreshPutsBackTheLine() => RunSta(() =>
    {
        using RescanTests.Harness h = SortedHarness("files-line-cancelled");
        using var parked = new ManualResetEventSlim(false);
        // Only the refresh's cancel ends the worker's wait; the finally ends
        // it for a fact that stops first.
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.TreeWorker = async (work, token) =>
        {
            parked.Set();
            // Bounded and off the fact's thread: the fact asserts on its own
            // thread once RunUntil sees the cancel.
            await held.Task.WaitAsync(Parks.Bound, token).ConfigureAwait(false);
            work();
        };
        try
        {
            h.Sidebar.Refresh();
            h.Context.RunUntil(() => parked.IsSet, "the refresh parking");
            Assert.Equal(Loading, h.Sidebar.Status);

            Assert.True(h.Sidebar.CancelTreeRefresh());
            h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the cancel");
        }
        finally
        {
            _ = held.TrySetCanceled();
        }
        h.TreeWorker = null;

        Assert.Equal(SortedZToA, h.Sidebar.Status);
    });

    /// <summary>Fact 21: the second of two refreshes in a row finds the line
    /// showing the first's "Loading files…" and keeps the first's memory, so
    /// its publication puts back the line from before the first.</summary>
    [Fact]
    public void TwoRefreshesInARowPutBackTheLineBeforeTheFirst() => RunSta(() =>
    {
        using RescanTests.Harness h = SortedHarness("files-line-two-refreshes");

        h.Sidebar.Refresh();
        h.Sidebar.Refresh();
        Assert.Equal(Loading, h.Sidebar.Status);
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the second refresh's publication");

        Assert.Equal(SortedZToA, h.Sidebar.Status);
    });

    /// <summary>Fact 22, a guard: a failure detail written between the
    /// refresh's request and its publication stays. A put-back acts only while
    /// the line still shows "Loading files…". Nothing before the refresh is
    /// asserted, so an end that ignored the line fails here and not in the
    /// setup.</summary>
    [Fact]
    public void ALineWrittenWhileTheRefreshRanWins() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree("files-line-written-while", ("alpha.md", "# Alpha\n"));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var parked = new ManualResetEventSlim(false);
        h.TreeWorker = async (work, token) =>
        {
            parked.Set();
            // Bounded and off the fact's thread: the fact asserts on its own
            // thread once RunUntil sees the publication.
            await release.Task.WaitAsync(Parks.Bound, token).ConfigureAwait(false);
            work();
        };
        A11yEvent failure;
        try
        {
            h.Sidebar.Refresh();
            h.Context.RunUntil(() => parked.IsSet, "the refresh parking");
            Assert.Equal(Loading, h.Sidebar.Status);

            // The canvas create's failure route, while the refresh is parked.
            failure = FilesSidebarViewModel.CanvasCreateFailure("Untitled Canvas.canvas: no free name");
            h.Sidebar.ReportFailure(failure);
            release.SetResult();
            h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the publication");
        }
        finally
        {
            _ = release.TrySetResult();
        }
        h.TreeWorker = null;

        Assert.Equal(SlateUniffiMethods.A11yRender(failure).Text, h.Sidebar.Status);
    });

    /// <summary>Fact 24 (drift 5): with the settings notice up, a refresh that
    /// counts writes the count with the notice, and a plain refresh writes the
    /// notice alone.</summary>
    [Fact]
    public void APlainRefreshWithASettingsNoticeWritesNoCount() => RunSta(() =>
    {
        using RescanTests.Harness h = RescanTests.Harness.WithAsyncTree(
            "files-line-notice",
            ("alpha.md", "# Alpha\n"),
            (".slate/sidebar.json", MalformedSettings));
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
        Assert.Equal(MalformedReason, h.Sidebar.SettingsNotice);
        Assert.Equal($"1 top-level items. {MalformedReason}", h.Sidebar.Status);

        h.Sidebar.Refresh();
        h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the plain refresh");

        Assert.Equal(MalformedReason, h.Sidebar.Status);
    });

    /// <summary>Fact 25 (P3a): the close's admission cancels a filter run and
    /// is refused, whether the run it cancelled is the user's or a
    /// publication's automatic run that superseded the user's. The filter is
    /// not run again, and the field keeps its text, so the line says the
    /// filter could not be applied rather than put back what "Filtering
    /// files…" replaced. The tree here is synchronous, as P3a's is, so a plain
    /// publication writes no "Loading files…" of its own.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFilterTheCloseCancelledSaysItCouldNotBeApplied(bool anAutomaticRunSupersededIt)
    {
        using FixtureVault fixture = FixtureVault.Create(2, "files-line-filter-close");
        var workerCalls = Channel.CreateUnbounded<bool>();
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task HeldFilterWorker(Action work, CancellationToken token)
        {
            Assert.True(workerCalls.Writer.TryWrite(true));
            // Held until the run is cancelled: the query never runs. Bounded;
            // the fact awaits the run's end for at most 10 s and asserts after it.
            return held.Task.WaitAsync(Parks.Bound, token);
        }

        try
        {
            using var lifecycle = new VaultLifecycleViewModel(
                pickVault: () => Task.FromResult<string?>(fixture.Root),
                enqueueUi: action => action(),
                recentVaultsStore: new RecentVaultsStore(Path.Combine(fixture.Root + "-device", "recent-vaults.json")),
                filterUiContext: new ThreadPoolContext(),
                filterWorker: HeldFilterWorker);
            await lifecycle.OpenVaultAsync(fixture.Root);
            FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);
            sidebar.SortMode = SidebarSortMode.NameDescending;
            Assert.Equal(SortedZToA, sidebar.Status);

            sidebar.FilterText = "note";
            _ = await workerCalls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (anAutomaticRunSupersededIt)
            {
                // A plain publication refilters: its automatic run cancels the
                // user's and takes its place.
                sidebar.Refresh();
                _ = await workerCalls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.Equal(Filtering, sidebar.Status);

            Assert.False(lifecycle.PrepareForApplicationClose());
            Assert.Equal(
                "File filter cancellation requested. Close the vault again after the current query finishes.",
                lifecycle.StatusText);
            await sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(sidebar.IsFilterActive);
            Assert.Equal(NotApplied, sidebar.Status);
        }
        finally
        {
            _ = held.TrySetCanceled();
            DeleteQuietly(fixture.Root + "-device");
        }
    }

    /// <summary>A refused close cancels a filter run still waiting, and the
    /// field keeps its text. The rows on the list are an earlier run's, the
    /// answer to another query, so they go; nothing runs the filter again.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefusedCloseClearsTheResultsOfTheFilterItCancelled(bool anAutomaticRunSupersededIt)
    {
        using FixtureVault fixture = FixtureVault.Create(2, "files-line-filter-close-rows");
        var workerCalls = Channel.CreateUnbounded<bool>();
        int calls = 0;
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task FirstRunsThenHeld(Action work, CancellationToken token)
        {
            Assert.True(workerCalls.Writer.TryWrite(true));
            if (Interlocked.Increment(ref calls) == 1)
            {
                work();
                return Task.CompletedTask;
            }

            // Held until the run is cancelled: the query never runs. Bounded;
            // the fact awaits the run's end for at most 10 s and asserts after it.
            return held.Task.WaitAsync(Parks.Bound, token);
        }

        try
        {
            using var lifecycle = new VaultLifecycleViewModel(
                pickVault: () => Task.FromResult<string?>(fixture.Root),
                enqueueUi: action => action(),
                recentVaultsStore: new RecentVaultsStore(Path.Combine(fixture.Root + "-device", "recent-vaults.json")),
                filterUiContext: new ThreadPoolContext(),
                filterWorker: FirstRunsThenHeld);
            await lifecycle.OpenVaultAsync(fixture.Root);
            FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);

            sidebar.FilterText = "note";
            _ = await workerCalls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            await sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(sidebar.FilterResults.Count > 0, "premise: the finished run listed nothing");

            sidebar.FilterText = "note1";
            _ = await workerCalls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (anAutomaticRunSupersededIt)
            {
                sidebar.Refresh();
                _ = await workerCalls.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            }

            Assert.False(lifecycle.PrepareForApplicationClose());
            await sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(sidebar.IsFilterActive);
            Assert.True(
                sidebar.FilterResults.Count == 0,
                $"the list still shows {string.Join(", ", sidebar.FilterResults.Select(row => row.Path))} under \"{sidebar.FilterText}\"");
        }
        finally
        {
            _ = held.TrySetCanceled();
            DeleteQuietly(fixture.Root + "-device");
        }
    }

    /// <summary>The close's cancel (<see cref="FilesSidebarViewModel.CancelFilter"/>,
    /// which refuses the close when it answers true) of a run waiting under a
    /// finished filter. The Files line says the filter could not be applied,
    /// and the sidebar says nothing: the close's own refusal is what is
    /// spoken. The finished run's summary, a count for another query, does
    /// not come back.</summary>
    [Fact]
    public async Task ARefusedCloseSaysTheFilterCouldNotBeAppliedSilently()
    {
        using FixtureVault fixture = FixtureVault.Create(2, "files-line-filter-close-line");
        using VaultSession session = OpenScanned(fixture.Root);
        HeldFilter filter = await AFinishedFilter(session);
        await AWaitingRun(filter, "note1");

        filter.Said.Clear();
        Assert.True(filter.Sidebar.CancelFilter());
        await filter.Sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(NotApplied, filter.Sidebar.Status);
        Assert.Empty(filter.Said);
    }

    /// <summary>The guard: the line and the empty list end with the next run.
    /// An edit, or a publication's automatic run of the same text, lists the
    /// field's results and writes the run's own line.</summary>
    [Theory]
    [InlineData("edit")]
    [InlineData("publication")]
    public async Task TheNextRunAfterARefusedCloseListsTheResultsAgain(string next)
    {
        using FixtureVault fixture = FixtureVault.Create(2, $"files-line-filter-close-next-{next}");
        using VaultSession session = OpenScanned(fixture.Root);
        HeldFilter filter = await AFinishedFilter(session);
        await AWaitingRun(filter, "note1");
        Assert.True(filter.Sidebar.CancelFilter());
        await filter.Sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

        if (next == "edit")
        {
            filter.Sidebar.FilterText = "note0";
        }
        else
        {
            // The sidebar's tree is synchronous here: the publication runs in
            // this call and schedules the filter's automatic run.
            filter.Sidebar.Refresh();
        }

        await ReleaseNextRun(filter);

        Assert.NotEmpty(filter.Sidebar.FilterResults);
        Assert.NotEqual(NotApplied, filter.Sidebar.Status);
    }

    /// <summary>The guard: a close refused with no filter run pending finds
    /// nothing to cancel, and the finished filter's rows and line stay.</summary>
    [Fact]
    public async Task ACloseThatCancelsNoFilterRunKeepsItsResults()
    {
        using FixtureVault fixture = FixtureVault.Create(2, "files-line-filter-close-idle");
        using VaultSession session = OpenScanned(fixture.Root);
        HeldFilter filter = await AFinishedFilter(session);
        FileTreeNodeViewModel[] rows = [.. filter.Sidebar.FilterResults];
        string line = filter.Sidebar.Status;

        Assert.False(filter.Sidebar.CancelFilter());

        Assert.Equal(rows, filter.Sidebar.FilterResults);
        Assert.Equal(line, filter.Sidebar.Status);
    }

    /// <summary>A result the reader picked, on the list when the close cancels
    /// the run waiting behind it, leaves the list as a failed run leaves it:
    /// still the selection, detached, for the next run that decides, and a
    /// run that lists the note again makes its new row the selection.</summary>
    [Fact]
    public async Task ARefusedCloseLeavesAPickedResultDetachedAsAFailedRunDoes()
    {
        using FixtureVault fixture = FixtureVault.Create(2, "files-line-filter-close-pick");
        using VaultSession session = OpenScanned(fixture.Root);
        HeldFilter filter = await AFinishedFilter(session);
        FileTreeNodeViewModel picked = filter.Sidebar.FilterResults.Single(row => row.Path == "note0.md");
        filter.Sidebar.SelectedNode = picked;
        await AWaitingRun(filter, "note1");

        Assert.True(filter.Sidebar.CancelFilter());
        await filter.Sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Same(picked, filter.Sidebar.DetachedResultForTests);
        Assert.Same(picked, filter.Sidebar.SelectedNode);

        filter.Sidebar.FilterText = "note0";
        await ReleaseNextRun(filter);

        FileTreeNodeViewModel selected = Assert.IsType<FileTreeNodeViewModel>(filter.Sidebar.SelectedNode);
        Assert.Equal("note0.md", selected.Path);
        Assert.Contains(selected, filter.Sidebar.FilterResults);
    }

    /// <summary>A sidebar whose filter's runs wait for the fact
    /// (<see cref="HeldFilter.Delays"/>), sorted so its line is a sort's
    /// sentence, with a finished filter of "note" listing both notes.</summary>
    private static async Task<HeldFilter> AFinishedFilter(VaultSession session)
    {
        var delays = Channel.CreateUnbounded<TaskCompletionSource>();
        Task Delay(CancellationToken token)
        {
            var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(delays.Writer.TryWrite(delay));
            return delay.Task.WaitAsync(token);
        }

        var said = new List<A11yEvent>();
        var sidebar = new FilesSidebarViewModel(
            session,
            said.Add,
            localAppDataRoot: DeviceStateForTests.FreshFileRecentsRoot(),
            filterUiContext: new ThreadPoolContext(),
            filterDelay: Delay,
            filterWorker: (work, token) =>
            {
                token.ThrowIfCancellationRequested();
                work();
                return Task.CompletedTask;
            });
        sidebar.SortMode = SidebarSortMode.NameDescending;
        Assert.Equal(SortedZToA, sidebar.Status);
        var filter = new HeldFilter(sidebar, said, delays);
        sidebar.FilterText = "note";
        await ReleaseNextRun(filter);
        Assert.True(sidebar.FilterResults.Count == 2, $"premise: the finished run listed {sidebar.FilterResults.Count} notes");
        return filter;
    }

    /// <summary>The field set to <paramref name="query"/>, its run waiting in
    /// its debounce.</summary>
    private static async Task AWaitingRun(HeldFilter filter, string query)
    {
        filter.Sidebar.FilterText = query;
        _ = await filter.Delays.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Filtering, filter.Sidebar.Status);
    }

    /// <summary>The filter's next run passes its debounce, and its outcome is
    /// applied.</summary>
    private static async Task ReleaseNextRun(HeldFilter filter)
    {
        TaskCompletionSource delay = await filter.Delays.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        delay.SetResult();
        await filter.Sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed record HeldFilter(
        FilesSidebarViewModel Sidebar,
        List<A11yEvent> Said,
        Channel<TaskCompletionSource> Delays);

    /// <summary>Fact 25 (P3b): a field set to spaces while a filter run waits
    /// ends the filter. The line goes back to what it said before the run, and
    /// nothing is spoken: a field that starts with a space is typing (the
    /// FilterText setter's own rule).</summary>
    [Fact]
    public async Task AFieldOfSpacesEndsTheFilterLineSilently()
    {
        using FixtureVault fixture = FixtureVault.Create(2, "files-line-filter-space");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        var delays = Channel.CreateUnbounded<TaskCompletionSource>();
        Task Delay(CancellationToken token)
        {
            var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(delays.Writer.TryWrite(delay));
            return delay.Task.WaitAsync(token);
        }

        var said = new List<A11yEvent>();
        var sidebar = new FilesSidebarViewModel(
            session,
            said.Add,
            localAppDataRoot: DeviceStateForTests.FreshFileRecentsRoot(),
            filterUiContext: new ThreadPoolContext(),
            filterDelay: Delay,
            filterWorker: (work, token) =>
            {
                token.ThrowIfCancellationRequested();
                work();
                return Task.CompletedTask;
            });
        sidebar.SortMode = SidebarSortMode.NameDescending;
        Assert.Equal(SortedZToA, sidebar.Status);
        said.Clear();

        sidebar.FilterText = "note";
        _ = await delays.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Filtering, sidebar.Status);

        sidebar.FilterText = " ";
        await sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(sidebar.IsFilterActive);
        Assert.Equal(SortedZToA, sidebar.Status);
        Assert.Empty(said);
    }

    /// <summary>Plan 47 CB-46 (#1955, 7167250354.3; the lead's call (g)):
    /// fact 25's twin whose run finishes first. A field set to spaces after
    /// a finished filter ends it, and the run's summary, the line the filter
    /// wrote, is stale with it: the line is left empty, and nothing is
    /// spoken, since a field that starts with a space is typing. With a
    /// second run waiting, its "Filtering files…" would put that summary
    /// back, so the line is left empty there too. Before, the summary stayed
    /// on the Files line until another line was written.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFieldOfSpacesAfterAFinishedFilterLeavesTheLineEmptySilently(bool aSecondRunWaits)
    {
        using FixtureVault fixture = FixtureVault.Create(2, "files-line-filter-space-done");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        var delays = Channel.CreateUnbounded<TaskCompletionSource>();
        Task Delay(CancellationToken token)
        {
            var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(delays.Writer.TryWrite(delay));
            return delay.Task.WaitAsync(token);
        }

        var said = new List<A11yEvent>();
        var sidebar = new FilesSidebarViewModel(
            session,
            said.Add,
            localAppDataRoot: DeviceStateForTests.FreshFileRecentsRoot(),
            filterUiContext: new ThreadPoolContext(),
            filterDelay: Delay,
            filterWorker: (work, token) =>
            {
                token.ThrowIfCancellationRequested();
                work();
                return Task.CompletedTask;
            });
        sidebar.SortMode = SidebarSortMode.NameDescending;
        Assert.Equal(SortedZToA, sidebar.Status);

        sidebar.FilterText = "note";
        TaskCompletionSource first = await delays.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        first.SetResult();
        await sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));
        string summary = sidebar.Status;
        Assert.False(
            string.IsNullOrEmpty(summary) || summary == Filtering || summary == SortedZToA,
            $"premise: the finished run left the line \"{summary}\", not its summary");
        if (aSecondRunWaits)
        {
            sidebar.FilterText = "notes";
            _ = await delays.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(Filtering, sidebar.Status);
        }

        said.Clear();
        sidebar.FilterText = " ";
        await sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(sidebar.IsFilterActive);
        Assert.True(sidebar.Status.Length == 0, $"the line still says \"{sidebar.Status}\" after the filter ended (its summary was \"{summary}\")");
        Assert.Empty(said);
    }

    /// <summary>Plan 47 CB-46 (#1955, 7167250354.3; the round-2 red team's
    /// N2): the filter's own failure lines are the filter's line too. A run
    /// that fails, refused by the grammar ("Filter could not be applied.")
    /// or faulting in its worker ("Could not filter files."), leaves its
    /// failure on the line; the field set to spaces ends the filter, and the
    /// failure is stale with it: the line is left empty, and nothing is
    /// spoken. Before, only a run's summary was marked, so the failure stayed
    /// on the Files line until another line was written.</summary>
    [Theory]
    [InlineData("refused")]
    [InlineData("worker")]
    public async Task AFieldOfSpacesAfterAFailedFilterLeavesTheLineEmptySilently(string failure)
    {
        using FixtureVault fixture = FixtureVault.Create(2, $"files-line-filter-failed-{failure}");
        using VaultSession session = OpenScanned(fixture.Root);
        FailingFilter filter = await AFailedFilter(session, failure);

        filter.Said.Clear();
        filter.Sidebar.FilterText = " ";
        await filter.Sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(filter.Sidebar.IsFilterActive);
        Assert.True(filter.Sidebar.Status.Length == 0, $"{failure}: the line still says \"{filter.Sidebar.Status}\" after the filter ended");
        Assert.Empty(filter.Said);
    }

    /// <summary>The round-2 red team's N2, the guard (the lead's rule): a
    /// failure line goes only when the filter ends. While the failing text
    /// still stands in the field, a publication (whose automatic run fails
    /// again) or the reader's own run of the same text (a trailing space
    /// typed) leaves the failure on the line.</summary>
    [Theory]
    [InlineData("refused", "publication")]
    [InlineData("refused", "re-run")]
    [InlineData("worker", "publication")]
    [InlineData("worker", "re-run")]
    public async Task AFailedFiltersLineStaysWhileItsTextStands(string failure, string next)
    {
        using FixtureVault fixture = FixtureVault.Create(2, $"files-line-filter-stands-{failure}-{next}");
        using VaultSession session = OpenScanned(fixture.Root);
        FailingFilter filter = await AFailedFilter(session, failure);

        if (next == "publication")
        {
            // The sidebar's tree is synchronous here: the publication runs in
            // this call and schedules the filter's automatic run.
            filter.Sidebar.Refresh();
        }
        else
        {
            filter.Sidebar.FilterText = filter.Query + " ";
        }

        Assert.True(filter.Sidebar.IsFilterActive);
        await ReleaseNextRun(filter);

        Assert.True(filter.Sidebar.IsFilterActive);
        Assert.Equal(filter.Line, filter.Sidebar.Status);
    }

    /// <summary>A sidebar whose filter's runs wait for the fact
    /// (<see cref="FailingFilter.Delays"/>), sorted so its line is a sort's
    /// sentence, and then a filter that failed as <paramref name="failure"/>
    /// says: refused by the grammar, or faulting in its worker.</summary>
    private static async Task<FailingFilter> AFailedFilter(VaultSession session, string failure)
    {
        var delays = Channel.CreateUnbounded<TaskCompletionSource>();
        Task Delay(CancellationToken token)
        {
            var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Assert.True(delays.Writer.TryWrite(delay));
            return delay.Task.WaitAsync(token);
        }

        bool workerFails = failure == "worker";
        var said = new List<A11yEvent>();
        var sidebar = new FilesSidebarViewModel(
            session,
            said.Add,
            localAppDataRoot: DeviceStateForTests.FreshFileRecentsRoot(),
            filterUiContext: new ThreadPoolContext(),
            filterDelay: Delay,
            filterWorker: (work, token) =>
            {
                token.ThrowIfCancellationRequested();
                if (workerFails)
                {
                    return Task.FromException(new IOException("injected filter worker failure"));
                }

                work();
                return Task.CompletedTask;
            });
        sidebar.SortMode = SidebarSortMode.NameDescending;
        Assert.Equal(SortedZToA, sidebar.Status);
        var filter = new FailingFilter(
            sidebar,
            said,
            delays,
            workerFails ? "note" : "note #",
            workerFails ? "Could not filter files." : "Filter could not be applied.");
        sidebar.FilterText = filter.Query;
        await ReleaseNextRun(filter);
        Assert.True(filter.Line == sidebar.Status, $"premise: the {failure} run left the line \"{sidebar.Status}\", not \"{filter.Line}\"");
        return filter;
    }

    /// <summary>The filter's next run passes its debounce, and its outcome or
    /// failure is applied.</summary>
    private static async Task ReleaseNextRun(FailingFilter filter)
    {
        TaskCompletionSource delay = await filter.Delays.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        delay.SetResult();
        await filter.Sidebar.FilterCompletion.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static VaultSession OpenScanned(string root)
    {
        VaultSession session = VaultSession.OpenFilesystem(root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        return session;
    }

    private sealed record FailingFilter(
        FilesSidebarViewModel Sidebar,
        List<A11yEvent> Said,
        Channel<TaskCompletionSource> Delays,
        string Query,
        string Line);

    /// <summary>Plan 47 CB-46 (#1955, 7167250354.3; the round-2 red team's
    /// L1): the same field of spaces while a tree refresh owns the line. A
    /// finished filter's summary is on the line; a refresh's "Loading files…"
    /// replaces it and remembers it, with a user's run's "Filtering files…"
    /// between them in the second arm. The field set to spaces ends the
    /// filter before the refresh publishes, or before the close's cancel
    /// ends it in the third arm. The refresh's end must not put the stale
    /// summary back: the line is left empty, and nothing is spoken. Before,
    /// the filter's end saw only "Loading files…" on the line, and the
    /// refresh's end put the summary back.</summary>
    [Theory]
    [InlineData("published")]
    [InlineData("published over a run")]
    [InlineData("cancelled")]
    public void AFieldOfSpacesUnderARefreshLeavesTheLineEmptySilently(string arm) => RunSta(() =>
    {
        using RescanTests.Harness h = SortedHarness($"files-line-space-under-refresh-{arm.Replace(' ', '-')}");
        h.Sidebar.FilterText = "alpha";
        h.Context.RunUntil(() => !h.Sidebar.IsFiltering && h.Sidebar.FilterResults.Count == 1, "the filter's run");
        string summary = h.Sidebar.Status;
        Assert.False(
            string.IsNullOrEmpty(summary) || summary == Filtering || summary == SortedZToA,
            $"premise: the finished run left the line \"{summary}\", not its summary");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.TreeWorker = async (work, token) =>
        {
            // Bounded and off the fact's thread: the fact asserts on its own
            // thread once RunUntil sees the refresh's end.
            await release.Task.WaitAsync(Parks.Bound, token).ConfigureAwait(false);
            work();
        };
        try
        {
            if (arm == "published over a run")
            {
                h.Sidebar.FilterText = "alph";
                Assert.Equal(Filtering, h.Sidebar.Status);
            }

            // Every step below runs in this turn, so neither the refresh nor a
            // run publishes before the field of spaces.
            h.Sidebar.Refresh();
            Assert.Equal(Loading, h.Sidebar.Status);
            h.Events.Clear();
            h.Sidebar.FilterText = " ";
            Assert.False(h.Sidebar.IsFilterActive);
            if (arm == "cancelled")
            {
                Assert.True(h.Sidebar.CancelTreeRefresh());
            }
            else
            {
                release.SetResult();
            }

            h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the refresh's end");
        }
        finally
        {
            _ = release.TrySetResult();
        }
        h.TreeWorker = null;

        Assert.True(h.Sidebar.Status.Length == 0, $"{arm}: the line says \"{h.Sidebar.Status}\" after the filter ended (its summary was \"{summary}\")");
        Assert.True(h.Events.Count == 0, $"{arm}: said {string.Join(" | ", h.Spoken)}");
    });

    /// <summary>A harness on the asynchronous tree whose line is a mutation's
    /// own sentence (a sort's), settled: the line a transient puts back.</summary>
    private static RescanTests.Harness SortedHarness(string label)
    {
        RescanTests.Harness h = RescanTests.Harness.WithAsyncTree(
            label,
            ("alpha.md", "# Alpha\n"),
            ("beta.md", "# Beta\n"));
        try
        {
            h.Context.RunUntil(() => !h.Sidebar.IsRefreshingTree, "the open's tree");
            h.Sidebar.SortMode = SidebarSortMode.NameDescending;
            h.Context.RunUntil(
                () => !h.Sidebar.IsRefreshingTree && !h.Lifecycle.DebouncedSidebarRefreshPendingForTests,
                "the sort's refresh");
            Assert.Equal(SortedZToA, h.Sidebar.Status);
            return h;
        }
        catch
        {
            h.Dispose();
            throw;
        }
    }

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void RunSta(Action body) =>
        StaThread.Run(body, TimeSpan.FromSeconds(120), "STA test body timed out.");

    /// <summary>The filter's publication context for a headless sidebar, as
    /// P3a and P3b ran it: each post on the thread pool.</summary>
    private sealed class ThreadPoolContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) =>
            ThreadPool.QueueUserWorkItem(_ => d(state));
    }
}
