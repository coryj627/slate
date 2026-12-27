// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

public sealed class QuickSwitcherRankCoordinatorTests
{
    [Fact]
    public async Task RankingWindowCollapsesKeystrokesAndPublishesTheInitialCountOnce()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "quick-count-window");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        var context = new PumpSynchronizationContext();
        var delays = new List<TaskCompletionSource>();
        var rankedQueries = new List<string>();
        var announcements = new List<A11yEvent>();
        Task Delay(CancellationToken token)
        {
            var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            delays.Add(delay);
            return delay.Task.WaitAsync(token);
        }
        using QuickSwitcherViewModel quick = CreateQuick(session, fixture.Root, context,
            announcements.Add, new QuickSwitcherRankCoordinator(), (query, _, _) =>
            {
                rankedQueries.Add(query);
                return Page("note.md");
            }, Delay);

        quick.Open();
        Assert.Empty(announcements);
        Assert.Empty(rankedQueries);
        Assert.Single(delays).SetResult();
        await quick.RankCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        context.Drain();
        Assert.Null(Assert.Single(announcements.OfType<A11yEvent.QuickSwitcherCount>()).Query);
        context.Drain();
        Assert.Single(announcements);

        var pending = new List<Task>();
        foreach (string query in new[] { "n", "no", "not", "note" })
        {
            quick.Query = query;
            pending.Add(quick.RankCompletion);
        }
        Assert.Equal([string.Empty], rankedQueries);
        Assert.Single(announcements);
        delays[^1].SetResult();
        await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5));
        context.Drain();
        Assert.Equal([string.Empty, "note"], rankedQueries);
        Assert.Equal([null, "note"], announcements.OfType<A11yEvent.QuickSwitcherCount>().Select(e => e.Query));
    }

    [Fact]
    public async Task SupersededQueriesSerializeAndPublishOnlyTheNewestResult()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(1, "quick-rank-supersede");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        bool firstRanOut = false;
        using var secondStarted = new ManualResetEventSlim();
        var context = new PumpSynchronizationContext();
        var coordinator = new QuickSwitcherRankCoordinator();
        var announcements = new List<A11yEvent>();
        var enteredQueries = new ConcurrentQueue<string>();
        int active = 0;
        int maximum = 0;

        SwitcherRankPage Rank(string query, string[] _, CancelToken __)
        {
            enteredQueries.Enqueue(query);
            int current = Interlocked.Increment(ref active);
            UpdateMaximum(ref maximum, current);
            try
            {
                if (query.Length == 0)
                {
                    firstStarted.Set();
                    if (!Parks.Hold(releaseFirst, fact))
                    {
                        Volatile.Write(ref firstRanOut, true);
                    }
                    throw new InvalidOperationException("sensitive stale rank failure");
                }

                secondStarted.Set();
                return Page("latest.md");
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        using QuickSwitcherViewModel quick = CreateQuick(
            session,
            fixture.Root,
            context,
            announcements.Add,
            coordinator,
            Rank);
        try
        {
            quick.Open();
            Task first = quick.RankCompletion;
            Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));
            Assert.True(quick.IsRanking);
            Assert.Empty(quick.Results);

            var completions = new List<Task> { first };
            for (int index = 0; index < 20; index++)
            {
                quick.Query = $"obsolete-{index}";
                completions.Add(quick.RankCompletion);
            }
            quick.Query = "latest";
            Task second = quick.RankCompletion;
            completions.Add(second);
            Assert.False(secondStarted.Wait(TimeSpan.FromMilliseconds(200)));
            Assert.Equal(1, Volatile.Read(ref maximum));

            releaseFirst.Set();
            await Task.WhenAll(completions).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(secondStarted.IsSet);
            context.Drain();

            Assert.Equal(1, Volatile.Read(ref maximum));
            Assert.Equal([string.Empty, "latest"], enteredQueries.ToArray());
            Assert.Equal("latest.md", Assert.Single(quick.Results).Path);
            Assert.False(quick.IsRanking);
            A11yEvent.QuickSwitcherCount count = Assert.IsType<A11yEvent.QuickSwitcherCount>(
                Assert.Single(announcements));
            Assert.Equal("latest", count.Query);
        }
        finally
        {
            releaseFirst.Set();
        }

        Assert.False(Volatile.Read(ref firstRanOut), "the first rank's park ran out before the fact released it");
    }

    [Fact]
    public async Task DefaultCoordinatorSerializesAcrossDisposedViewModelLifetimes()
    {
        CancellationToken fact = StaThread.Current;
        using FixtureVault fixture = FixtureVault.Create(1, "quick-rank-lifetimes");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        bool firstRanOut = false;
        using var secondStarted = new ManualResetEventSlim();
        var context = new PumpSynchronizationContext();
        var firstAnnouncements = new List<A11yEvent>();
        var secondAnnouncements = new List<A11yEvent>();
        int active = 0;
        int maximum = 0;

        SwitcherRankPage FirstRank(string _, string[] __, CancelToken ___)
        {
            int current = Interlocked.Increment(ref active);
            UpdateMaximum(ref maximum, current);
            try
            {
                firstStarted.Set();
                if (!Parks.Hold(releaseFirst, fact))
                {
                    Volatile.Write(ref firstRanOut, true);
                }
                return Page("first.md");
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        SwitcherRankPage SecondRank(string _, string[] __, CancelToken ___)
        {
            int current = Interlocked.Increment(ref active);
            UpdateMaximum(ref maximum, current);
            try
            {
                secondStarted.Set();
                return Page("second.md");
            }
            finally
            {
                Interlocked.Decrement(ref active);
            }
        }

        QuickSwitcherViewModel first = CreateQuick(
            session,
            fixture.Root,
            context,
            firstAnnouncements.Add,
            rankTop: FirstRank);
        using QuickSwitcherViewModel second = CreateQuick(
            session,
            fixture.Root,
            context,
            secondAnnouncements.Add,
            rankTop: SecondRank);
        try
        {
            first.Open();
            Task firstCompletion = first.RankCompletion;
            Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));

            // W7-7 PR 7 (codex PR 7 round 3, finding 5): disposing the first
            // switcher WAITS for its admitted native rank to return and release
            // the process-wide lane — nothing a closed vault started outlives it.
            var clock = System.Diagnostics.Stopwatch.StartNew();
            long releasedAt = 0;
            _ = Task.Run(async () =>
            {
                await Task.Delay(300);
                Volatile.Write(ref releasedAt, clock.ElapsedMilliseconds);
                releaseFirst.Set();
            });
            first.Dispose();
            long disposedAt = clock.ElapsedMilliseconds;
            long released = Volatile.Read(ref releasedAt);
            Assert.True(
                released > 0 && disposedAt >= released,
                $"dispose returned at {disposedAt} ms, before the admitted rank returned at {released} ms");

            // The lane is free: the next switcher ranks at once — still one
            // native rank at a time.
            second.Open();
            Task secondCompletion = second.RankCompletion;
            Assert.True(secondStarted.Wait(TimeSpan.FromSeconds(5)));
            await Task.WhenAll(firstCompletion, secondCompletion)
                .WaitAsync(TimeSpan.FromSeconds(5));
            context.Drain();

            Assert.True(secondStarted.IsSet);
            Assert.Equal(1, Volatile.Read(ref maximum));
            Assert.Empty(first.Results);
            Assert.False(first.IsRanking);
            Assert.Equal("No matching files", first.ResultSummary);
            Assert.Empty(firstAnnouncements);
            Assert.Equal("second.md", Assert.Single(second.Results).Path);
            Assert.Single(secondAnnouncements);
        }
        finally
        {
            releaseFirst.Set();
            first.Dispose();
        }

        Assert.False(Volatile.Read(ref firstRanOut), "the first rank's park ran out before the fact released it");
    }

    [Fact]
    public async Task CancelledQueuedRankNeverEntersNativeWork()
    {
        CancellationToken fact = StaThread.Current;
        var coordinator = new QuickSwitcherRankCoordinator();
        using var firstStarted = new ManualResetEventSlim();
        using var releaseFirst = new ManualResetEventSlim();
        bool firstRanOut = false;
        int queuedEntries = 0;

        Task<SwitcherRankPage> first = coordinator.RankAsync(
            () =>
            {
                firstStarted.Set();
                if (!Parks.Hold(releaseFirst, fact))
                {
                    Volatile.Write(ref firstRanOut, true);
                }
                return Page("first.md");
            },
            CancellationToken.None);

        try
        {
            Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(5)));
            using var cancellation = new CancellationTokenSource();
            Task<SwitcherRankPage> queued = coordinator.RankAsync(
                () =>
                {
                    Interlocked.Increment(ref queuedEntries);
                    return Page("cancelled.md");
                },
                cancellation.Token);
            Assert.False(queued.IsCompleted);

            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await queued.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally
        {
            releaseFirst.Set();
            await first.WaitAsync(TimeSpan.FromSeconds(5));
        }

        Assert.Equal(0, Volatile.Read(ref queuedEntries));

        Assert.False(Volatile.Read(ref firstRanOut), "the first rank's park ran out before the fact released it");
    }

    [Fact]
    public async Task RankFailureReleasesTheProcessLane()
    {
        var coordinator = new QuickSwitcherRankCoordinator();

        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await coordinator.RankAsync(
                () => throw new InvalidOperationException("simulated rank failure"),
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)));

        SwitcherRankPage recovered = await coordinator.RankAsync(
            () => Page("recovered.md"),
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("recovered.md", Assert.Single(recovered.Rows).Path);
    }

    [Fact]
    public async Task ActiveRankFailurePublishesGenericTerminalError()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "quick-rank-failure");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        var context = new PumpSynchronizationContext();
        var announcements = new List<A11yEvent>();
        using QuickSwitcherViewModel quick = CreateQuick(
            session,
            fixture.Root,
            context,
            announcements.Add,
            new QuickSwitcherRankCoordinator(),
            (_, _, _) => throw new InvalidOperationException("sensitive rank detail"));

        quick.Open();
        await quick.RankCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        context.Drain();

        const string expected = "Quick Open could not rank files.";
        Assert.False(quick.IsRanking);
        Assert.Empty(quick.Results);
        Assert.Equal(expected, quick.ResultSummary);
        Assert.DoesNotContain("sensitive rank detail", quick.ResultSummary, StringComparison.Ordinal);
        A11yEvent.HostComposed failure = Assert.IsType<A11yEvent.HostComposed>(
            Assert.Single(announcements));
        Assert.Equal(expected, failure.Text);
        Assert.Equal(A11yPriority.High, failure.Priority);
        Assert.DoesNotContain("sensitive rank detail", failure.Text, StringComparison.Ordinal);
    }

    private static QuickSwitcherViewModel CreateQuick(
        VaultSession session,
        string vaultRoot,
        SynchronizationContext context,
        Action<A11yEvent> announce,
        QuickSwitcherRankCoordinator? coordinator = null,
        Func<string, string[], CancelToken, SwitcherRankPage>? rankTop = null,
        Func<CancellationToken, Task>? rankDelay = null)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            return new QuickSwitcherViewModel(
                session,
                vaultRoot,
                announce,
                Path.Combine(vaultRoot, $"device-state-{Guid.NewGuid():N}"),
                rankCoordinator: coordinator,
                rankTop: rankTop,
                rankDelay: rankDelay);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static SwitcherRankPage Page(string path) =>
        new(
            [new SwitcherRow(path, path, Path.GetFileNameWithoutExtension(path), 0, [])],
            1);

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
