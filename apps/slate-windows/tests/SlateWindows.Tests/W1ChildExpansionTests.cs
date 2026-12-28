// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using SlateWindows;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

public sealed class W1ChildExpansionTests
{
    [Fact]
    [Trait("census", "moderate")]
    public async Task OrdinaryExpansionReturnsBeforeBlockedProviderAndPublishesOneBoundedCollection()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-budget");
        string folderPath = Path.Combine(fixture.Root, "folder");
        Directory.CreateDirectory(folderPath);
        for (int index = 0; index < FilesSidebarViewModel.MaxMaterializedDirectoryItems + 1; index++)
        {
            File.WriteAllText(Path.Combine(folderPath, $"note-{index:D5}.md"), string.Empty);
        }

        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var childStarted = new ManualResetEventSlim();
        using var releaseChild = new ManualResetEventSlim();
        bool childRanOut = false;
        int workerInvocation = 0;
        int providerThread = 0;
        int uiThread = Environment.CurrentManagedThreadId;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                int invocation = Interlocked.Increment(ref workerInvocation);
                if (invocation == 2)
                {
                    providerThread = Environment.CurrentManagedThreadId;
                    childStarted.Set();
                    if (!Parks.Hold(releaseChild, fact))
                    {
                        Volatile.Write(ref childRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel folder = Assert.Single(sidebar.RootNodes, node => node.Path == "folder");
            var originalChildren = folder.Children;
            int collectionMutations = 0;
            int childrenReplacements = 0;
            int publicationThread = 0;
            originalChildren.CollectionChanged += (_, _) => collectionMutations++;
            folder.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(FileTreeNodeViewModel.Children))
                {
                    childrenReplacements++;
                    publicationThread = Environment.CurrentManagedThreadId;
                }
            };

            folder.IsExpanded = true;
            Task completion = sidebar.ChildExpansionCompletion;

            Assert.True(childStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotEqual(uiThread, providerThread);
            Assert.True(folder.IsExpanded);
            Assert.Equal(FileTreeChildLoadState.Loading, folder.ChildLoadState);
            Assert.Single(folder.Children, node => node.IsPlaceholder && node.Name == "Loading…");
            Assert.Equal(0, childrenReplacements);
            Assert.Equal(0, collectionMutations);

            releaseChild.Set();
            await DrainUntilComplete(completion, context, TimeSpan.FromSeconds(15));

            Assert.Equal(FileTreeChildLoadState.Loaded, folder.ChildLoadState);
            Assert.Equal(
                FilesSidebarViewModel.MaxMaterializedDirectoryItems,
                folder.Children.Count(node => !node.IsPlaceholder));
            Assert.Single(folder.Children, node => node.IsPlaceholder);
            Assert.Equal(1, childrenReplacements);
            Assert.Equal(uiThread, publicationThread);
            Assert.Equal(0, collectionMutations);
            Assert.Equal(2, Volatile.Read(ref workerInvocation));
            Assert.Contains("Showing the first 5,000 items", sidebar.Status, StringComparison.Ordinal);
        }
        finally
        {
            releaseChild.Set();
        }

        Assert.False(Volatile.Read(ref childRanOut), "the child provider's park ran out before the fact released it");
    }

    /// <summary>Plan 44 WB-6 (the red team's L3): the selection on the
    /// root's overflow row — a placeholder, never a kept row — survives a
    /// refresh that lists the root again: the fresh overflow row is the
    /// sidebar's selection and holds its node's IsSelected (headless; a
    /// container needs the hosted tree). Placeholders are keyed by the folder
    /// they are in and their text, so a selected one is re-seated, never
    /// resolved as gone (which moved the keys to the row before it on every
    /// run).</summary>
    [Fact]
    [Trait("census", "moderate")]
    public async Task ASelectedOverflowRowStaysSelectedThroughARefresh()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "overflow-selection");
        for (int index = 0; index < FilesSidebarViewModel.MaxMaterializedDirectoryItems + 1; index++)
        {
            File.WriteAllText(Path.Combine(fixture.Root, $"note-{index:D5}.md"), string.Empty);
        }

        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        var sidebar = CreateSidebar(session, fixture.Root, context, (work, cancellationToken) => Task.Run(work, cancellationToken));
        await DrainUntilComplete(sidebar.TreeRefreshCompletion, context, TimeSpan.FromSeconds(30));
        FileTreeNodeViewModel overflow = Assert.Single(sidebar.RootNodes, node => node.IsPlaceholder);
        sidebar.SelectedNode = overflow;
        overflow.IsSelected = true;

        sidebar.Refresh();
        await DrainUntilComplete(sidebar.TreeRefreshCompletion, context, TimeSpan.FromSeconds(30));

        FileTreeNodeViewModel fresh = Assert.Single(sidebar.RootNodes, node => node.IsPlaceholder);
        Assert.Equal(overflow.Name, fresh.Name);
        Assert.Same(fresh, sidebar.SelectedNode);
        Assert.True(fresh.IsSelected, "the fresh overflow row's node does not hold the selection");
    }

    [Fact]
    public async Task CollapseAndReExpandAllowOnlyTheNewestRequestToPublish()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-supersession");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        bool firstRanOut = false;
        using var secondStarted = new ManualResetEventSlim();
        int workerInvocation = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                int invocation = Interlocked.Increment(ref workerInvocation);
                if (invocation == 2)
                {
                    firstStarted.Set();
                    if (!Parks.Hold(releaseFirst, fact))
                    {
                        Volatile.Write(ref firstRanOut, true);
                    }
                }
                else if (invocation == 3)
                {
                    secondStarted.Set();
                }

                work();
            }, cancellationToken));
        try
        {
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel folder = Assert.Single(sidebar.RootNodes, node => node.Path == "folder");
            int replacements = 0;
            folder.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(FileTreeNodeViewModel.Children))
                {
                    replacements++;
                }
            };

            folder.IsExpanded = true;
            Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));
            folder.IsExpanded = false;
            Assert.Equal(FileTreeChildLoadState.Unloaded, folder.ChildLoadState);
            folder.IsExpanded = true;
            Task completion = sidebar.ChildExpansionCompletion;
            Assert.Equal(FileTreeChildLoadState.Loading, folder.ChildLoadState);

            releaseFirst.Set();
            Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(5)));
            await DrainUntilComplete(completion, context);

            Assert.Equal(3, Volatile.Read(ref workerInvocation));
            Assert.Equal(1, replacements);
            Assert.Equal(FileTreeChildLoadState.Loaded, folder.ChildLoadState);
            Assert.Single(folder.Children, node => node.Path == "folder/child.md");
        }
        finally
        {
            releaseFirst.Set();
        }

        Assert.False(Volatile.Read(ref firstRanOut), "the first expansion's park ran out before the fact released it");
    }

    [Fact]
    public async Task SharedProviderLaneSerializesSiblingExpansionAndSkipsCanceledQueuedWork()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-lane");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "first"));
        Directory.CreateDirectory(Path.Combine(fixture.Root, "second"));
        File.WriteAllText(Path.Combine(fixture.Root, "first", "one.md"), string.Empty);
        File.WriteAllText(Path.Combine(fixture.Root, "second", "two.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        bool firstRanOut = false;
        using var secondStarted = new ManualResetEventSlim();
        int workerInvocations = 0;
        int activeProviders = 0;
        int maximumProviders = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, _) => Task.Run(() =>
            {
                int invocation = Interlocked.Increment(ref workerInvocations);
                int active = Interlocked.Increment(ref activeProviders);
                UpdateMaximum(ref maximumProviders, active);
                try
                {
                    if (invocation == 2)
                    {
                        firstStarted.Set();
                        if (!Parks.Hold(releaseFirst, fact))
                        {
                            Volatile.Write(ref firstRanOut, true);
                        }
                    }
                    else if (invocation == 3)
                    {
                        secondStarted.Set();
                    }

                    work();
                }
                finally
                {
                    Interlocked.Decrement(ref activeProviders);
                }
            }));
        try
        {
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel first = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == "first");
            FileTreeNodeViewModel second = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == "second");

            first.IsExpanded = true;
            Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));
            second.IsExpanded = true;
            Task completion = sidebar.ChildExpansionCompletion;

            Assert.Equal(1, Volatile.Read(ref maximumProviders));
            second.IsExpanded = false;
            releaseFirst.Set();
            await DrainUntilComplete(completion, context);

            Assert.Equal(2, Volatile.Read(ref workerInvocations));
            Assert.Equal(1, Volatile.Read(ref maximumProviders));
            Assert.False(secondStarted.IsSet);
            Assert.Single(first.Children, node => node.Path == "first/one.md");
            Assert.Equal(FileTreeChildLoadState.Unloaded, second.ChildLoadState);
            Assert.Single(second.Children, node => node.IsPlaceholder && node.Name == "Loading…");
        }
        finally
        {
            releaseFirst.Set();
        }

        Assert.False(Volatile.Read(ref firstRanOut), "the first expansion's park ran out before the fact released it");
    }

    /// <summary>Plan 47 CB-46 (#1955): a semaphore can still hand the lane to
    /// a waiter whose wait was just canceled. The canceled load gives the lane
    /// back and never reaches the worker. Each round cancels a queued folder and
    /// frees the lane at once, with a pair of folders of its own, since one
    /// round alone could cancel before the folder waits.</summary>
    [Fact]
    public async Task AQueuedExpansionCanceledAsTheLaneFreesNeverReachesTheWorker()
    {
        const int Rounds = 10;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-lane-handoff");
        for (int round = 0; round < Rounds; round++)
        {
            Directory.CreateDirectory(Path.Combine(fixture.Root, $"held{round}"));
            File.WriteAllText(Path.Combine(fixture.Root, $"held{round}", "one.md"), string.Empty);
            Directory.CreateDirectory(Path.Combine(fixture.Root, $"queued{round}"));
            File.WriteAllText(Path.Combine(fixture.Root, $"queued{round}", "two.md"), string.Empty);
        }

        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var laneTaken = new ManualResetEventSlim();
        using var poolTurned = new ManualResetEventSlim();
        TaskCompletionSource? hold = null;
        int canceledStarts = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, token) =>
            {
                if (token.IsCancellationRequested)
                {
                    _ = Interlocked.Increment(ref canceledStarts);
                }

                TaskCompletionSource? held = Interlocked.Exchange(ref hold, null);
                if (held is null)
                {
                    return Task.Run(work);
                }

                // The held folder's rows are read, and the lane stays taken
                // until the fact completes this task.
                work();
                laneTaken.Set();
                return held.Task;
            });
        await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
        for (int round = 0; round < Rounds; round++)
        {
            FileTreeNodeViewModel first = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == $"held{round}");
            FileTreeNodeViewModel queued = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == $"queued{round}");
            var release = new TaskCompletionSource();
            try
            {
                laneTaken.Reset();
                poolTurned.Reset();
                Volatile.Write(ref hold, release);
                first.IsExpanded = true;
                Assert.True(laneTaken.Wait(TimeSpan.FromSeconds(5)));
                queued.IsExpanded = true;
                _ = Task.Run(poolTurned.Set);
                Assert.True(poolTurned.Wait(TimeSpan.FromSeconds(5)));
                Task completion = sidebar.ChildExpansionCompletion;

                // With no context the lane frees inside SetResult, on this
                // thread, before the canceled wait has let go of its place.
                SynchronizationContext? own = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(null);
                try
                {
                    queued.IsExpanded = false;
                    release.SetResult();
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(own);
                }

                await DrainUntilComplete(completion, context);
            }
            finally
            {
                _ = release.TrySetResult();
            }

            Assert.Single(first.Children, node => node.Path == $"held{round}/one.md");
            Assert.Equal(FileTreeChildLoadState.Unloaded, queued.ChildLoadState);
        }

        Assert.Equal(0, Volatile.Read(ref canceledStarts));
    }

    /// <summary>A refresh that lets go of an expanded folder's row — the
    /// folder renamed meanwhile, so the published tree no longer has it —
    /// cancels the expansion still in flight on that row, which shows the
    /// cancel and is never published into; the renamed folder is a fresh row.
    /// Plan 44 WB-6: a refresh keeps every row it did not change, so only a
    /// changed row is let go of (the kept one is
    /// <see cref="ARefreshListsAKeptOpenFolderWhoseExpansionItCanceled"/>).</summary>
    [Fact]
    public async Task RefreshRejectsPublicationIntoTheDetachedExpandedNode()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-refresh");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        // An unchanged root row, so the refresh keeps the published tree
        // and lets go of the renamed folder's row alone.
        File.WriteAllText(Path.Combine(fixture.Root, "anchor.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var childStarted = new ManualResetEventSlim();
        using var releaseChild = new ManualResetEventSlim();
        bool childRanOut = false;
        int workerInvocation = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocation) == 2)
                {
                    childStarted.Set();
                    if (!Parks.Hold(releaseChild, fact))
                    {
                        Volatile.Write(ref childRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel detached = Assert.Single(sidebar.RootNodes, node => node.Path == "folder");

            detached.IsExpanded = true;
            Task childCompletion = sidebar.ChildExpansionCompletion;
            Assert.True(childStarted.Wait(TimeSpan.FromSeconds(5)));
            ObservableCollection<FileTreeNodeViewModel> published = sidebar.RootNodes;
            _ = session.RenameFolderWithNote("folder", "moved");
            sidebar.Refresh();
            Task refreshCompletion = sidebar.TreeRefreshCompletion;
            releaseChild.Set();
            await DrainUntilComplete(Task.WhenAll(childCompletion, refreshCompletion), context);

            Assert.Same(published, sidebar.RootNodes);
            Assert.Equal(FileTreeChildLoadState.Failed, detached.ChildLoadState);
            Assert.Single(
                detached.Children,
                node => node.IsPlaceholder
                    && node.Name == "Folder loading was canceled. Collapse and expand to retry.");
            Assert.DoesNotContain(sidebar.RootNodes, node => ReferenceEquals(node, detached));
            FileTreeNodeViewModel current = Assert.Single(sidebar.RootNodes, node => node.Path == "moved");
            Assert.NotSame(detached, current);
        }
        finally
        {
            releaseChild.Set();
        }

        Assert.False(Volatile.Read(ref childRanOut), "the child provider's park ran out before the fact released it");
    }

    /// <summary>Plan 44 WB-6: a refresh keeps an open folder it did not
    /// change though the folder's own expansion was in flight. The refresh
    /// cancels the expansion — the row shows the cancel, and the in-flight
    /// listing is never published — and then lists the kept row's rows
    /// itself: the same node, open and loaded, with its note.</summary>
    [Fact]
    public async Task ARefreshListsAKeptOpenFolderWhoseExpansionItCanceled()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-refresh-kept");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var childStarted = new ManualResetEventSlim();
        using var releaseChild = new ManualResetEventSlim();
        bool childRanOut = false;
        int workerInvocation = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocation) == 2)
                {
                    childStarted.Set();
                    if (!Parks.Hold(releaseChild, fact))
                    {
                        Volatile.Write(ref childRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel folder = Assert.Single(sidebar.RootNodes, node => node.Path == "folder");
            var shown = new List<string>();
            folder.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(FileTreeNodeViewModel.Children))
                {
                    shown.Add(string.Join(" | ", folder.Children.Select(node => node.Name)));
                }
            };

            folder.IsExpanded = true;
            Task childCompletion = sidebar.ChildExpansionCompletion;
            Assert.True(childStarted.Wait(TimeSpan.FromSeconds(5)));
            sidebar.Refresh();
            Task refreshCompletion = sidebar.TreeRefreshCompletion;
            releaseChild.Set();
            await DrainUntilComplete(Task.WhenAll(childCompletion, refreshCompletion), context);

            Assert.Same(folder, Assert.Single(sidebar.RootNodes, node => node.Path == "folder"));
            Assert.Contains("Folder loading was canceled. Collapse and expand to retry.", shown);
            Assert.True(folder.IsExpanded);
            Assert.Equal(FileTreeChildLoadState.Loaded, folder.ChildLoadState);
            Assert.Single(folder.Children, node => node.Path == "folder/child.md");
        }
        finally
        {
            releaseChild.Set();
        }

        Assert.False(Volatile.Read(ref childRanOut), "the child provider's park ran out before the fact released it");
    }

    /// <summary>A row a refresh let go of — its folder renamed, so the
    /// published tree no longer has it (WB-6: an unchanged row is kept) —
    /// expanded by whoever still holds it never starts a child load.</summary>
    [Fact]
    public async Task RetainedNodeExpandedAfterRefreshNeverEntersTheProviderLane()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-detached");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        File.WriteAllText(Path.Combine(fixture.Root, "anchor.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        int workerInvocations = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) =>
            {
                Interlocked.Increment(ref workerInvocations);
                return Task.Run(work, cancellationToken);
            });
        await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
        FileTreeNodeViewModel detached = Assert.Single(
            sidebar.RootNodes,
            node => node.Path == "folder");

        ObservableCollection<FileTreeNodeViewModel> published = sidebar.RootNodes;
        _ = session.RenameFolderWithNote("folder", "moved");
        sidebar.Refresh();
        await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
        Assert.Same(published, sidebar.RootNodes);
        Assert.DoesNotContain(sidebar.RootNodes, node => ReferenceEquals(node, detached));

        detached.IsExpanded = true;

        Assert.True(sidebar.ChildExpansionCompletion.IsCompleted);
        Assert.Equal(2, Volatile.Read(ref workerInvocations));
        Assert.Equal(FileTreeChildLoadState.Unloaded, detached.ChildLoadState);
        Assert.Single(
            detached.Children,
            node => node.IsPlaceholder && node.Name == "Loading…");
    }

    [Fact]
    public async Task ExpansionStartedDuringRefreshWaitsAndRejectsTheReplacedNodeBeforeProviderWork()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-refresh-precedence");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var refreshStarted = new ManualResetEventSlim();
        using var releaseRefresh = new ManualResetEventSlim();
        bool refreshRanOut = false;
        int workerInvocations = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocations) == 2)
                {
                    refreshStarted.Set();
                    if (!Parks.Hold(releaseRefresh, fact))
                    {
                        Volatile.Write(ref refreshRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel detached = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == "folder");

            sidebar.Refresh();
            Task refresh = sidebar.TreeRefreshCompletion;
            Assert.True(refreshStarted.Wait(TimeSpan.FromSeconds(5)));
            detached.IsExpanded = true;
            Task expansion = sidebar.ChildExpansionCompletion;

            Assert.Equal(2, Volatile.Read(ref workerInvocations));
            releaseRefresh.Set();
            await DrainUntilComplete(Task.WhenAll(refresh, expansion), context);

            Assert.Equal(2, Volatile.Read(ref workerInvocations));
            Assert.NotSame(
                detached,
                Assert.Single(sidebar.RootNodes, node => node.Path == "folder"));
        }
        finally
        {
            releaseRefresh.Set();
        }

        Assert.False(Volatile.Read(ref refreshRanOut), "the refresh's park ran out before the fact released it");
    }

    /// <summary>Expand Loaded pressed while a refresh is in flight waits for
    /// its publication and opens only the published tree's rows — never a row
    /// the refresh let go of (its folder renamed meanwhile; WB-6 keeps an
    /// unchanged row).</summary>
    [Fact]
    public async Task BulkExpansionStartedDuringRefreshUsesOnlyThePublishedReplacementTree()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "bulk-expansion-refresh-precedence");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        File.WriteAllText(Path.Combine(fixture.Root, "anchor.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        using var refreshStarted = new ManualResetEventSlim();
        using var releaseRefresh = new ManualResetEventSlim();
        bool refreshRanOut = false;
        int workerInvocations = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocations) == 2)
                {
                    refreshStarted.Set();
                    if (!Parks.Hold(releaseRefresh, fact))
                    {
                        Volatile.Write(ref refreshRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel detached = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == "folder");

            ObservableCollection<FileTreeNodeViewModel> published = sidebar.RootNodes;
            _ = session.RenameFolderWithNote("folder", "moved");
            sidebar.Refresh();
            Task refresh = sidebar.TreeRefreshCompletion;
            Assert.True(refreshStarted.Wait(TimeSpan.FromSeconds(5)));
            sidebar.ExpandLoadedCommand.Execute(null);
            Task expansion = sidebar.ExpandLoadedCompletion;

            Assert.Equal(2, Volatile.Read(ref workerInvocations));
            releaseRefresh.Set();
            await DrainUntilComplete(Task.WhenAll(refresh, expansion), context);

            Assert.Same(published, sidebar.RootNodes);
            FileTreeNodeViewModel current = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == "moved");
            Assert.NotSame(detached, current);
            Assert.False(detached.IsExpanded);
            Assert.True(current.IsExpanded);
            Assert.Single(current.Children, node => node.Path == "moved/child.md");
            Assert.Equal(3, Volatile.Read(ref workerInvocations));
        }
        finally
        {
            releaseRefresh.Set();
        }

        Assert.False(Volatile.Read(ref refreshRanOut), "the refresh's park ran out before the fact released it");
    }

    [Fact]
    public async Task CloseDuringRefreshCancelsDeferredOrdinaryExpansion()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "close-refresh-child-cascade");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        var context = new PumpSynchronizationContext();
        using var refreshStarted = new ManualResetEventSlim();
        using var releaseRefresh = new ManualResetEventSlim();
        bool refreshRanOut = false;
        int workerInvocations = 0;
        using var lifecycle = CreateLifecycle(
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocations) == 2)
                {
                    refreshStarted.Set();
                    if (!Parks.Hold(releaseRefresh, fact))
                    {
                        Volatile.Write(ref refreshRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await OpenDrainingAsync(lifecycle, fixture.Root, context);
            FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(
                lifecycle.FileSidebar);
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel folder = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == "folder");

            sidebar.Refresh();
            Task refresh = sidebar.TreeRefreshCompletion;
            Assert.True(refreshStarted.Wait(TimeSpan.FromSeconds(5)));
            folder.IsExpanded = true;
            Task expansion = sidebar.ChildExpansionCompletion;

            Assert.False(lifecycle.PrepareForApplicationClose());
            releaseRefresh.Set();
            await DrainUntilComplete(Task.WhenAll(refresh, expansion), context);

            Assert.Equal(2, Volatile.Read(ref workerInvocations));
            Assert.Equal(FileTreeChildLoadState.Failed, folder.ChildLoadState);
            Assert.Single(
                folder.Children,
                node => node.IsPlaceholder
                    && node.Name == "Folder loading was canceled. Collapse and expand to retry.");
            Assert.True(lifecycle.PrepareForApplicationClose());
        }
        finally
        {
            releaseRefresh.Set();
        }

        Assert.False(Volatile.Read(ref refreshRanOut), "the refresh's park ran out before the fact released it");
    }

    [Fact]
    public async Task CloseDuringRefreshCancelsDeferredBulkExpansion()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "close-refresh-bulk-cascade");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        var context = new PumpSynchronizationContext();
        using var refreshStarted = new ManualResetEventSlim();
        using var releaseRefresh = new ManualResetEventSlim();
        bool refreshRanOut = false;
        int workerInvocations = 0;
        using var lifecycle = CreateLifecycle(
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocations) == 2)
                {
                    refreshStarted.Set();
                    if (!Parks.Hold(releaseRefresh, fact))
                    {
                        Volatile.Write(ref refreshRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await OpenDrainingAsync(lifecycle, fixture.Root, context);
            FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(
                lifecycle.FileSidebar);
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel folder = Assert.Single(
                sidebar.RootNodes,
                node => node.Path == "folder");

            sidebar.Refresh();
            Task refresh = sidebar.TreeRefreshCompletion;
            Assert.True(refreshStarted.Wait(TimeSpan.FromSeconds(5)));
            sidebar.ExpandLoadedCommand.Execute(null);
            Task expansion = sidebar.ExpandLoadedCompletion;

            Assert.False(lifecycle.PrepareForApplicationClose());
            releaseRefresh.Set();
            await DrainUntilComplete(Task.WhenAll(refresh, expansion), context);

            Assert.Equal(2, Volatile.Read(ref workerInvocations));
            Assert.False(folder.IsExpanded);
            Assert.False(sidebar.IsExpandingLoaded);
            Assert.True(lifecycle.PrepareForApplicationClose());
        }
        finally
        {
            releaseRefresh.Set();
        }

        Assert.False(Volatile.Read(ref refreshRanOut), "the refresh's park ran out before the fact released it");
    }

    [Fact]
    public async Task ExpansionFailureIsGenericAccessibleAndRetryable()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-failure");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        var announcements = new List<A11yEvent>();
        int workerInvocation = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) =>
            {
                int invocation = Interlocked.Increment(ref workerInvocation);
                if (invocation == 2)
                {
                    return Task.FromException(
                        new ApplicationException(@"C:\Private\medical.md authored detail"));
                }

                return Task.Run(work, cancellationToken);
            },
            announcements.Add);
        await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
        announcements.Clear();
        FileTreeNodeViewModel folder = Assert.Single(sidebar.RootNodes, node => node.Path == "folder");

        folder.IsExpanded = true;
        await DrainUntilComplete(sidebar.ChildExpansionCompletion, context);

        const string expected = "Could not load folder. Collapse and expand to retry.";
        Assert.Equal(FileTreeChildLoadState.Failed, folder.ChildLoadState);
        Assert.Single(folder.Children, node => node.IsPlaceholder && node.Name == expected);
        Assert.Equal(expected, sidebar.Status);
        A11yEvent.HostComposed failure = Assert.Single(
            announcements.OfType<A11yEvent.HostComposed>());
        Assert.Equal(expected, failure.Text);
        Assert.DoesNotContain("Private", failure.Text, StringComparison.Ordinal);

        folder.IsExpanded = false;
        folder.IsExpanded = true;
        await DrainUntilComplete(sidebar.ChildExpansionCompletion, context);

        Assert.Equal(FileTreeChildLoadState.Loaded, folder.ChildLoadState);
        Assert.Single(folder.Children, node => node.Path == "folder/child.md");
    }

    [Fact]
    public async Task OrdinaryExpansionRestoresPersistedDescendantsOnTheWorker()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-restored");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "A", "B", "C"));
        File.WriteAllText(Path.Combine(fixture.Root, "A", "B", "C", "note.md"), string.Empty);
        using VaultSession session = OpenScanned(fixture.Root);
        var context = new PumpSynchronizationContext();
        int uiThread = Environment.CurrentManagedThreadId;
        int childWorkerThread = 0;
        int workerInvocation = 0;
        var sidebar = CreateSidebar(
            session,
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocation) == 2)
                {
                    childWorkerThread = Environment.CurrentManagedThreadId;
                }

                work();
            }, cancellationToken),
            restoredExpandedPaths: ["A/B"]);
        await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
        FileTreeNodeViewModel a = Assert.Single(sidebar.RootNodes, node => node.Path == "A");

        a.IsExpanded = true;
        await DrainUntilComplete(sidebar.ChildExpansionCompletion, context);

        Assert.NotEqual(uiThread, childWorkerThread);
        FileTreeNodeViewModel b = Assert.Single(a.Children, node => node.Path == "A/B");
        Assert.True(b.IsExpanded);
        Assert.Single(b.Children, node => node.Path == "A/B/C");
    }

    [Fact]
    public async Task InteractiveCloseCancelsOrdinaryExpansionAndDefersUntilItDrains()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-close");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        var context = new PumpSynchronizationContext();
        using var childStarted = new ManualResetEventSlim();
        using var releaseChild = new ManualResetEventSlim();
        bool childRanOut = false;
        int workerInvocation = 0;
        using var lifecycle = CreateLifecycle(
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocation) == 2)
                {
                    childStarted.Set();
                    if (!Parks.Hold(releaseChild, fact))
                    {
                        Volatile.Write(ref childRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await OpenDrainingAsync(lifecycle, fixture.Root, context);
            FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel folder = Assert.Single(sidebar.RootNodes, node => node.Path == "folder");

            folder.IsExpanded = true;
            Task completion = sidebar.ChildExpansionCompletion;
            Assert.True(childStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(lifecycle.PrepareForApplicationClose());

            Assert.False(releaseChild.IsSet);
            Assert.Contains("Folder expansion cancellation requested", lifecycle.StatusText);
            releaseChild.Set();
            await completion.WaitAsync(TimeSpan.FromSeconds(5));
            context.Drain();

            const string canceled = "Folder loading was canceled. Collapse and expand to retry.";
            Assert.Equal(FileTreeChildLoadState.Failed, folder.ChildLoadState);
            Assert.Single(folder.Children, node => node.IsPlaceholder && node.Name == canceled);
            folder.IsExpanded = false;
            folder.IsExpanded = true;
            await DrainUntilComplete(sidebar.ChildExpansionCompletion, context);

            Assert.Equal(FileTreeChildLoadState.Loaded, folder.ChildLoadState);
            Assert.Single(folder.Children, node => node.Path == "folder/child.md");
            Assert.True(lifecycle.PrepareForApplicationClose());
        }
        finally
        {
            releaseChild.Set();
        }

        Assert.False(Volatile.Read(ref childRanOut), "the child provider's park ran out before the fact released it");
    }

    [Fact]
    public async Task DirectDisposalWaitsForAdmittedChildProviderWithoutUiPumping()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(0, "child-expansion-dispose");
        Directory.CreateDirectory(Path.Combine(fixture.Root, "folder"));
        File.WriteAllText(Path.Combine(fixture.Root, "folder", "child.md"), string.Empty);
        var context = new PumpSynchronizationContext();
        using var childStarted = new ManualResetEventSlim();
        using var releaseChild = new ManualResetEventSlim();
        bool childRanOut = false;
        int workerInvocation = 0;
        var lifecycle = CreateLifecycle(
            fixture.Root,
            context,
            (work, cancellationToken) => Task.Run(() =>
            {
                if (Interlocked.Increment(ref workerInvocation) == 2)
                {
                    childStarted.Set();
                    if (!Parks.Hold(releaseChild, fact))
                    {
                        Volatile.Write(ref childRanOut, true);
                    }
                }

                work();
            }, cancellationToken));
        try
        {
            await OpenDrainingAsync(lifecycle, fixture.Root, context);
            FilesSidebarViewModel sidebar = Assert.IsType<FilesSidebarViewModel>(lifecycle.FileSidebar);
            await DrainUntilComplete(sidebar.TreeRefreshCompletion, context);
            FileTreeNodeViewModel folder = Assert.Single(sidebar.RootNodes, node => node.Path == "folder");
            folder.IsExpanded = true;
            Assert.True(childStarted.Wait(TimeSpan.FromSeconds(5)));

            Task dispose = Task.Run(lifecycle.Dispose);
            Assert.True(SpinWait.SpinUntil(
                () => sidebar.SessionShutdownStarted,
                TimeSpan.FromSeconds(5)));
            Assert.False(dispose.IsCompleted);
            releaseChild.Set();
            await dispose.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            releaseChild.Set();
        }

        Assert.False(Volatile.Read(ref childRanOut), "the child provider's park ran out before the fact released it");
    }

    private static VaultLifecycleViewModel CreateLifecycle(
        string root,
        SynchronizationContext treeUiContext,
        Func<Action, CancellationToken, Task> treeWorker) => new(
        pickVault: () => Task.FromResult<string?>(root),
        enqueueUi: action => action(),
        recentVaultsStore: new RecentVaultsStore(
            Path.Combine(root, "device-state", "recent-vaults.json")),
        treeUiContext: treeUiContext,
        treeWorker: treeWorker);

    private static FilesSidebarViewModel CreateSidebar(
        VaultSession session,
        string root,
        SynchronizationContext treeUiContext,
        Func<Action, CancellationToken, Task> treeWorker,
        Action<A11yEvent>? announce = null,
        IEnumerable<string>? restoredExpandedPaths = null) => new(
        session,
        announce ?? (_ => { }),
        restoredExpandedPaths: restoredExpandedPaths,
        vaultRoot: root,
        localAppDataRoot: Path.Combine(root, "device-state"),
        treeUiContext: treeUiContext,
        treeWorker: treeWorker);

    private static VaultSession OpenScanned(string root)
    {
        VaultSession session = VaultSession.OpenFilesystem(root);
        using var cancellation = new CancelToken();
        session.ScanInitial(cancellation);
        return session;
    }

    /// <summary>#1684: the open publishes its workspace once the Files tree's
    /// first rows have arrived, and this queued context delivers them, so it
    /// is drained while the open runs.</summary>
    private static Task OpenDrainingAsync(
        VaultLifecycleViewModel lifecycle,
        string root,
        PumpSynchronizationContext context) =>
        DrainUntilComplete(lifecycle.OpenVaultAsync(root), context, TimeSpan.FromSeconds(30));

    private static async Task DrainUntilComplete(
        Task completion,
        PumpSynchronizationContext context,
        TimeSpan? timeout = null)
    {
        Assert.True(
            SpinWait.SpinUntil(
                () =>
                {
                    context.Drain();
                    return completion.IsCompleted;
                },
                timeout ?? TimeSpan.FromSeconds(5)),
            "The queued UI publication did not complete within the test deadline.");
        await completion;
        context.Drain();
    }

    private static void UpdateMaximum(ref int maximum, int candidate)
    {
        int observed;
        do
        {
            observed = Volatile.Read(ref maximum);
            if (candidate <= observed)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref maximum, candidate, observed) != observed);
    }

    private sealed class PumpSynchronizationContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = [];

        public override void Post(SendOrPostCallback callback, object? state) =>
            _queue.Enqueue((callback, state));

        public void Drain()
        {
            while (_queue.TryDequeue(out var work))
            {
                work.Callback(work.State);
            }
        }
    }
}
