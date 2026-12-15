// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// WB-25 stage 2 (#1290; locked decision 05 §9.3.1): Quick Open ranks
/// against core's index. The host holds and marshals no file list: a
/// keystroke hands core its query, the recents and a token, and a
/// superseded keystroke's token stops its query inside core.
/// </summary>
public sealed class QuickSwitcherViewModelTests
{
    /// <summary>The rank seam receives only the query, the recents and a
    /// token — there is no file list to pass (the switcher's old
    /// <c>FilePathsForTests</c> list is gone, which the compiler holds) —
    /// and the default seam ranks the vault's index: a scanned note is a
    /// result though nothing listed it to the host.</summary>
    [Fact]
    public void AKeystrokeRanksThroughCoreWithNoHostFileList()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "quick-open-indexed");
        File.WriteAllText(Path.Combine(fixture.Root, "alpha.md"), "alpha\n");
        File.WriteAllText(Path.Combine(fixture.Root, "beta.md"), "beta\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        var calls = new List<(string Query, string[] Recents, CancelToken Token)>();
        using var seamed = new QuickSwitcherViewModel(
            session,
            fixture.Root,
            _ => { },
            Path.Combine(fixture.Root, "device-state-seam"),
            debounceRanking: false,
            rankTop: (query, recents, token) =>
            {
                calls.Add((query, recents, token));
                return session.SwitcherRankTopIndexed(query, recents, QuickSwitcherViewModel.DisplayCap, token);
            });
        seamed.RecordOpen("beta.md");

        seamed.Open();
        seamed.Query = "alp";

        Assert.Equal(["", "alp"], calls.Select(call => call.Query));
        Assert.All(calls, call => Assert.Equal(["beta.md"], call.Recents));
        Assert.All(calls, call => Assert.NotNull(call.Token));
        Assert.Equal("alpha.md", Assert.Single(seamed.Results).Path);

        using var indexed = new QuickSwitcherViewModel(
            session,
            fixture.Root,
            _ => { },
            Path.Combine(fixture.Root, "device-state-index"),
            debounceRanking: false);
        indexed.Open();
        Assert.Equal(["alpha.md", "beta.md"], indexed.Results.Select(row => row.Path).Order(StringComparer.Ordinal));
        Assert.Equal(2, indexed.TotalResults);
    }

    /// <summary>#1705 (plan 47 CB-32): a name whose capital sigma lowers to
    /// the final form in one spelling and to the medial form in another is
    /// found whichever sigma the reader typed, through core's one fold.</summary>
    [Fact]
    public void AFinalSigmaNameIsFoundWhicheverSigmaWasTyped()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "quick-open-final-sigma");
        File.WriteAllText(Path.Combine(fixture.Root, "ΚΟΣΜΟΣ.md"), "kosmos\n");
        File.WriteAllText(Path.Combine(fixture.Root, "other.md"), "other\n");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        using var switcher = new QuickSwitcherViewModel(
            session,
            fixture.Root,
            _ => { },
            Path.Combine(fixture.Root, "device-state"),
            debounceRanking: false);
        switcher.Open();
        foreach (string typed in new[] { "κοσμος", "Κοσμος", "κοσμοσ" })
        {
            switcher.Query = typed;
            Assert.True(
                switcher.Results.Any(row => row.Path == "ΚΟΣΜΟΣ.md"),
                $"'{typed}' did not find ΚΟΣΜΟΣ.md: {string.Join(", ", switcher.Results.Select(row => row.Path))}");
        }
    }

    /// <summary>A keystroke that supersedes a rank still running in core
    /// cancels that rank's core token, so the stale query stops inside core
    /// rather than running to its end.</summary>
    [Fact]
    public async Task ASupersededKeystrokeCancelsTheCoreQuery()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "quick-open-supersede-core");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using var firstInCore = new ManualResetEventSlim();
        var context = new PumpSynchronizationContext();
        bool firstSawCancel = false;
        bool secondCancelled = true;

        SwitcherRankPage Rank(string query, string[] _, CancelToken token)
        {
            if (query == "first")
            {
                firstInCore.Set();
                // Core polls its token per row: here, until it is cancelled.
                firstSawCancel = SpinWait.SpinUntil(token.IsCancelled, TimeSpan.FromSeconds(10));
            }

            else if (query == "second")
            {
                secondCancelled = token.IsCancelled();
            }

            return new SwitcherRankPage([], 0);
        }

        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        QuickSwitcherViewModel quick;
        try
        {
            quick = new QuickSwitcherViewModel(
                session,
                fixture.Root,
                _ => { },
                Path.Combine(fixture.Root, "device-state"),
                rankCoordinator: new QuickSwitcherRankCoordinator(),
                rankTop: Rank,
                rankDelay: _ => Task.CompletedTask);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        using (quick)
        {
            quick.Open();
            await quick.RankCompletion.WaitAsync(TimeSpan.FromSeconds(5));
            context.Drain();

            quick.Query = "first";
            Task first = quick.RankCompletion;
            Assert.True(firstInCore.Wait(TimeSpan.FromSeconds(5)), "the first rank never reached core");

            quick.Query = "second";
            Task second = quick.RankCompletion;
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(15));
            context.Drain();

            Assert.True(firstSawCancel, "the superseded keystroke's core query was never cancelled");
            Assert.False(secondCancelled, "the current keystroke's core query was cancelled");
        }
    }

    /// <summary>A change-feed page's records are already in the index, so a
    /// page that names a file re-ranks an open switcher silently, awaited to
    /// that publication; a folder-only page, or a closed switcher, ranks
    /// nothing.</summary>
    [Fact]
    public async Task AChangeFeedPageNamingAFileReRanksAnOpenSwitcher()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "quick-open-feed-page");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        int ranks = 0;
        using var quick = new QuickSwitcherViewModel(
            session,
            fixture.Root,
            _ => { },
            Path.Combine(fixture.Root, "device-state"),
            debounceRanking: false,
            rankTop: (_, _, _) =>
            {
                ranks++;
                return new SwitcherRankPage([], 0);
            });
        ChangeRecord File(
            ChangeEntry entry,
            ChangeEffect effect = ChangeEffect.Present,
            ChangeCount counted = ChangeCount.Created,
            string path = "made.md",
            string? renamedFrom = null) => new(
            path, entry, effect, renamedFrom, null, counted, null, null,
            CoreDocumentClassification.IsOpenable(path), 1);

        await quick.ApplyRecordsAsync([File(ChangeEntry.File)], CancellationToken.None);
        Assert.Equal(0, ranks);

        quick.Open();
        Assert.Equal(1, ranks);
        await quick.ApplyRecordsAsync([File(ChangeEntry.Directory)], CancellationToken.None);
        Assert.Equal(1, ranks);
        // An edit to a file already ranked changes no path or name.
        await quick.ApplyRecordsAsync([File(ChangeEntry.File, counted: ChangeCount.Modified)], CancellationToken.None);
        Assert.Equal(1, ranks);
        await quick.ApplyRecordsAsync([File(ChangeEntry.File)], CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, ranks);
        await quick.ApplyRecordsAsync([File(ChangeEntry.File, ChangeEffect.Removed, ChangeCount.Removed)], CancellationToken.None);
        Assert.Equal(3, ranks);

        // Attachments are never ranked: creating, removing or renaming one
        // between attachment paths changes no row.
        await quick.ApplyRecordsAsync(
            [
                File(ChangeEntry.File, path: "image.png"),
                File(ChangeEntry.File, ChangeEffect.Removed, ChangeCount.Removed, path: "old.png"),
                File(ChangeEntry.File, ChangeEffect.Renamed, ChangeCount.Uncounted, path: "b.png", renamedFrom: "a.png"),
            ],
            CancellationToken.None);
        Assert.Equal(3, ranks);
        // A rename across the boundary removes a row, so it re-ranks.
        await quick.ApplyRecordsAsync(
            [File(ChangeEntry.File, ChangeEffect.Renamed, ChangeCount.Uncounted, path: "note.png", renamedFrom: "note.md")],
            CancellationToken.None);
        Assert.Equal(4, ranks);
    }

    /// <summary>The funnel's Slate-owned batch re-ranks an open switcher
    /// against the index, once a batch; an empty batch or a closed switcher
    /// ranks nothing.</summary>
    [Fact]
    public void ASlateOwnedBatchReRanksAnOpenSwitcher()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "quick-open-funnel");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        int ranks = 0;
        using var quick = new QuickSwitcherViewModel(
            session,
            fixture.Root,
            _ => { },
            Path.Combine(fixture.Root, "device-state"),
            debounceRanking: false,
            rankTop: (_, _, _) =>
            {
                ranks++;
                return new SwitcherRankPage([], 0);
            });
        (FileChangeEvent, bool) Created(string path) => (new FileChangeEvent(FileChangeKind.Created, path, null), true);

        quick.ApplyFileChanges([Created("closed.md")]);
        Assert.Equal(0, ranks);
        quick.Open();
        Assert.Equal(1, ranks);
        quick.ApplyFileChanges([]);
        Assert.Equal(1, ranks);
        quick.ApplyFileChanges([Created("a.md"), Created("b.md")]);
        Assert.Equal(2, ranks);
    }

    /// <summary>A silent re-rank (a rescan's, a feed page's) that supersedes
    /// a keystroke's rank still pending runs as that keystroke's, so the
    /// reader still hears the count for what they typed.</summary>
    [Fact]
    public async Task ASilentReRankKeepsAPendingKeystrokesCount()
    {
        using FixtureVault fixture = FixtureVault.Create(1, "quick-open-silent-supersede");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        var context = new PumpSynchronizationContext();
        var announcements = new List<A11yEvent>();
        var delays = new List<TaskCompletionSource>();
        Task Delay(CancellationToken token)
        {
            var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            delays.Add(delay);
            return delay.Task.WaitAsync(token);
        }

        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        QuickSwitcherViewModel quick;
        try
        {
            quick = new QuickSwitcherViewModel(
                session,
                fixture.Root,
                announcements.Add,
                Path.Combine(fixture.Root, "device-state"),
                rankCoordinator: new QuickSwitcherRankCoordinator(),
                rankTop: (query, _, _) => new SwitcherRankPage(
                    [new SwitcherRow("note0.md", "note0.md", "note0", 1, [])], 1),
                rankDelay: Delay);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        using (quick)
        {
            quick.Open();
            delays[^1].SetResult();
            await quick.RankCompletion.WaitAsync(TimeSpan.FromSeconds(5));
            context.Drain();
            announcements.Clear();

            quick.Query = "no";
            Task created = quick.ApplyRecordsAsync(
                [new ChangeRecord("made.md", ChangeEntry.File, ChangeEffect.Present, null, null, ChangeCount.Created, null, null, true, 1)],
                CancellationToken.None);
            delays[^1].SetResult();
            await quick.RankCompletion.WaitAsync(TimeSpan.FromSeconds(5));
            context.Drain();
            await created.WaitAsync(TimeSpan.FromSeconds(5));

            A11yEvent.QuickSwitcherCount count = Assert.IsType<A11yEvent.QuickSwitcherCount>(
                Assert.Single(announcements));
            Assert.Equal("no", count.Query);
        }
    }

    // ---------------------------------------------------------------------
    // Plan 47 CB-45b (#1718; the owner's answer to CB-45's Call 9, "Speak new
    // selection", the lead's rulings on CB-45b's Calls A and E, and doc 40's
    // R-9 addendum): a re-rank the reader did not start keeps a selected row
    // that survives it, and names the new selection when the reader's row is
    // gone. A keystroke's rank is unchanged.
    // ---------------------------------------------------------------------

    /// <summary>A silent re-rank (a rescan's) whose rows lack the row the
    /// reader arrowed to selects the first row and names it with the sentence
    /// an arrow move speaks; no count.</summary>
    [Fact]
    public async Task ASilentReRankThatLosesTheSelectedRowSpeaksTheNewSelection()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(1);
        Assert.Equal("b.md", quick.Selected);
        quick.Rows = ["a.md", "c.md"];

        await quick.Publish(() => quick.Switcher.ReRankForRescanAsync(CancellationToken.None));

        Assert.Equal("a.md", quick.Selected);
        Assert.Equal(["Selected: a"], quick.Heard);
    }

    /// <summary>The same with no row left: nothing is selected and nothing
    /// is said.</summary>
    [Fact]
    public async Task ASilentReRankThatLeavesNoRowsSelectsAndSaysNothing()
    {
        using var quick = await Ranked.Open(["a.md", "b.md"]);
        quick.Arrow(1);
        quick.Rows = [];

        await quick.Publish(() => quick.Switcher.ReRankForRescanAsync(CancellationToken.None));

        Assert.Null(quick.Selected);
        Assert.Empty(quick.Heard);
    }

    /// <summary>A Slate-owned write's re-rank whose rows still hold the row
    /// the reader arrowed to keeps it selected, wherever it now sits, and
    /// speaks its count alone.</summary>
    [Fact]
    public async Task AFileChangeReRankKeepsASurvivingSelection()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(2);
        quick.Rows = ["new.md", "a.md", "b.md", "c.md"];

        await quick.Publish(quick.Write);

        Assert.Equal("c.md", quick.Selected);
        Assert.Equal(["4 recent files"], quick.Heard);
    }

    /// <summary>A write's re-rank whose rows lack the reader's row speaks its
    /// count, then names the new selection.</summary>
    [Fact]
    public async Task AFileChangeReRankThatLosesTheSelectedRowNamesTheNewOne()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(2);
        quick.Rows = ["a.md", "b.md"];

        await quick.Publish(quick.Write);

        Assert.Equal("a.md", quick.Selected);
        Assert.Equal(["2 recent files", "Selected: a"], quick.Heard);
    }

    /// <summary>A write's event that arrives while the open's rank is still
    /// pending, so nothing is selected: the count is spoken and no row is
    /// named.</summary>
    [Fact]
    public async Task AFileChangeReRankWithNoSelectionNamesNothing()
    {
        using var quick = new Ranked(["a.md", "b.md"]) { Holding = true };
        quick.Switcher.Open();
        quick.Switcher.ApplyFileChanges([Ranked.Created("b.md")]);

        await quick.ReleaseAndSettle();

        Assert.Equal("a.md", quick.Selected);
        Assert.Equal(["2 recent files"], quick.Heard);
    }

    /// <summary>No arrow move, so the first row is selected by default; a
    /// silent re-rank whose rows lack it selects the new first row and says
    /// nothing: a default selection is not the reader's (the owner's
    /// confirmation on reading CB-45's design).</summary>
    [Fact]
    public async Task AReRankThatDropsTheDefaultFirstRowNamesNothing()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        Assert.Equal("a.md", quick.Selected);
        quick.Rows = ["b.md", "c.md"];

        await quick.Publish(() => quick.Switcher.ReRankForRescanAsync(CancellationToken.None));

        Assert.Equal("b.md", quick.Selected);
        Assert.Empty(quick.Heard);
    }

    /// <summary>A silent re-rank that supersedes a write's pending re-rank runs
    /// as the write's: the reader's row the write captured stays selected
    /// and its count is spoken once.</summary>
    [Fact]
    public async Task ASilentReRankThatSupersedesAPendingWriteReRankKeepsTheReadersSelection()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(2);
        quick.Holding = true;
        quick.Switcher.ApplyFileChanges([Ranked.Created("new.md")]);
        Task replaced = quick.Switcher.ReRankForRescanAsync(CancellationToken.None);
        quick.Rows = ["new.md", "a.md", "b.md", "c.md"];

        await quick.ReleaseAndSettle();
        await replaced.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("c.md", quick.Selected);
        Assert.Equal(["4 recent files"], quick.Heard);
    }

    /// <summary>A keystroke's rank after an arrow move: the first row is
    /// selected by default and only the count is spoken, as before.</summary>
    [Fact]
    public async Task AKeystrokeRankStillSelectsTheFirstRowAndSpeaksOnlyTheCount()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(2);
        quick.Rows = ["a.md", "b.md"];

        await quick.Publish(() => quick.Switcher.Query = "x");

        Assert.Equal("a.md", quick.Selected);
        Assert.Equal(["2 files matching \"x\""], quick.Heard);
    }

    /// <summary>A write's re-rank that supersedes a pending silent re-rank
    /// captures the live selection before it clears the rows: the reader's
    /// row stays selected and the count is spoken once.</summary>
    [Fact]
    public async Task AFileChangeReRankThatSupersedesAPendingSilentReRankKeepsTheReadersSelection()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(2);
        quick.Holding = true;
        Task replaced = quick.Switcher.ReRankForRescanAsync(CancellationToken.None);
        quick.Switcher.ApplyFileChanges([Ranked.Created("new.md")]);
        quick.Rows = ["new.md", "a.md", "b.md", "c.md"];

        await quick.ReleaseAndSettle();
        await replaced.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("c.md", quick.Selected);
        Assert.Equal(["4 recent files"], quick.Heard);
    }

    /// <summary>A write's re-rank that supersedes a pending write's re-rank
    /// (an import's second created file, say) takes over the first one's
    /// capture, because the first already cleared the rows: the reader's row
    /// stays selected and one count is spoken.</summary>
    [Fact]
    public async Task AFileChangeReRankThatSupersedesAPendingFileChangeReRankKeepsTheReadersSelection()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(2);
        quick.Holding = true;
        quick.Switcher.ApplyFileChanges([Ranked.Created("new.md")]);
        quick.Switcher.ApplyFileChanges([Ranked.Created("newer.md")]);
        quick.Rows = ["new.md", "newer.md", "a.md", "b.md", "c.md"];

        await quick.ReleaseAndSettle();

        Assert.Equal("c.md", quick.Selected);
        Assert.Equal(["5 recent files"], quick.Heard);
    }

    /// <summary>No arrow move; a silent re-rank ranks a new note ahead of the
    /// default row: that row stays selected, as it always has, and nothing is
    /// said.</summary>
    [Fact]
    public async Task ASilentReRankKeepsASurvivingDefaultSelectionAndNamesNothing()
    {
        using var quick = await Ranked.Open(["a.md", "b.md"]);
        quick.Rows = ["new.md", "a.md", "b.md"];

        await quick.Publish(() => quick.Switcher.ReRankForRescanAsync(CancellationToken.None));

        Assert.Equal("a.md", quick.Selected);
        Assert.Empty(quick.Heard);
    }

    /// <summary>A change-feed page re-ranks as R-9's rescan does: a page whose
    /// rows lack the reader's row names the new selection, with no count.</summary>
    [Fact]
    public async Task AChangeFeedPageReRankThatLosesTheSelectedRowSpeaksTheNewSelection()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(1);
        quick.Rows = ["a.md", "c.md"];

        await quick.Publish(() => quick.Switcher.ApplyRecordsAsync(
            [new ChangeRecord("b.md", ChangeEntry.File, ChangeEffect.Removed, null, null, ChangeCount.Removed, null, null, true, 1)],
            CancellationToken.None));

        Assert.Equal("a.md", quick.Selected);
        Assert.Equal(["Selected: a"], quick.Heard);
    }

    /// <summary>A row Quick Open named after a re-rank is the reader's (the
    /// lead's ruling on CB-45b's Call A): a second re-rank that loses it names
    /// the next one too.</summary>
    [Fact]
    public async Task ASecondReRankThatLosesANamedRowNamesTheNextOne()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(1);
        quick.Rows = ["a.md", "c.md"];
        await quick.Publish(() => quick.Switcher.ReRankForRescanAsync(CancellationToken.None));
        Assert.Equal(["Selected: a"], quick.Heard);
        quick.Heard.Clear();
        quick.Rows = ["c.md"];

        await quick.Publish(() => quick.Switcher.ReRankForRescanAsync(CancellationToken.None));

        Assert.Equal("c.md", quick.Selected);
        Assert.Equal(["Selected: c"], quick.Heard);
    }

    /// <summary>No arrow move; a write's re-rank ranks a new note ahead of the
    /// default row: that row stays selected and only the count is spoken (the
    /// lead's ruling on CB-45b's Call E: one rule for both re-ranks the reader
    /// did not start).</summary>
    [Fact]
    public async Task AFileChangeReRankKeepsASurvivingDefaultSelection()
    {
        using var quick = await Ranked.Open(["a.md", "b.md"]);
        quick.Rows = ["new.md", "a.md", "b.md"];

        await quick.Publish(quick.Write);

        Assert.Equal("a.md", quick.Selected);
        Assert.Equal(["3 recent files"], quick.Heard);
    }

    /// <summary>Call 10's two counts, which the owner accepted: a keystroke's
    /// count, then a write's re-rank's count.</summary>
    [Fact]
    public async Task AKeystrokeCountThenAFileChangeReRankSpeaksBothCounts()
    {
        using var quick = await Ranked.Open(["note.md", "other.md"]);
        quick.Rows = ["note.md"];
        await quick.Publish(() => quick.Switcher.Query = "note");
        Assert.Equal(["1 file matching \"note\""], quick.Heard);
        quick.Rows = ["note.md", "notes.md"];

        await quick.Publish(quick.Write);

        Assert.Equal(["2 files matching \"note\""], quick.Heard);
    }

    /// <summary>The reader's query matched nothing, so nothing is selected; a
    /// write's re-rank whose rows now hold a match selects it and speaks only
    /// its count: no selection was moved, so none is named.</summary>
    [Fact]
    public async Task AFileChangeReRankAfterAnEmptyResultNamesNothing()
    {
        using var quick = await Ranked.Open(["a.md"]);
        quick.Rows = [];
        await quick.Publish(() => quick.Switcher.Query = "zz");
        Assert.Null(quick.Selected);
        quick.Rows = ["zz.md"];

        await quick.Publish(quick.Write);

        Assert.Equal("zz.md", quick.Selected);
        Assert.Equal(["1 file matching \"zz\""], quick.Heard);
    }

    /// <summary>A row a write's re-rank kept stays the reader's, though the
    /// write cleared the selection as it started: a later silent re-rank that
    /// loses it names the new selection.</summary>
    [Fact]
    public async Task AFileChangeReRankLeavesTheReadersKeptRowTheirs()
    {
        using var quick = await Ranked.Open(["a.md", "b.md", "c.md"]);
        quick.Arrow(2);
        quick.Rows = ["new.md", "a.md", "b.md", "c.md"];
        await quick.Publish(quick.Write);
        Assert.Equal("c.md", quick.Selected);
        quick.Rows = ["new.md", "a.md", "b.md"];

        await quick.Publish(() => quick.Switcher.ReRankForRescanAsync(CancellationToken.None));

        Assert.Equal("new.md", quick.Selected);
        Assert.Equal(["Selected: new"], quick.Heard);
    }

    /// <summary>Plan 47 CB-45b's Windows twin of core's fact: a real rescan
    /// held inside its first <c>FileIndexed</c> callback (core calls it on the
    /// scan's thread with the session's connection held and the scan's
    /// transaction open; the listener's contract says not to block, and this
    /// one blocks on purpose); a keystroke's rows and count publish while it
    /// is held, from the index as it stood before the scan.</summary>
    [Fact]
    public async Task AQuickOpenRankAnswersWhileAScanHoldsTheWriter()
    {
        using FixtureVault fixture = FixtureVault.Create(50, "quick-open-held-scan");
        using VaultSession session = VaultSession.OpenFilesystem(fixture.Root);
        using (var cancel = new CancelToken())
        {
            session.ScanInitial(cancel);
        }

        for (int index = 0; index < 10; index++)
        {
            // Matched by the query, so the scan's result counts 60.
            File.WriteAllText(Path.Combine(fixture.Root, $"note-outside{index}.md"), "outside\n");
        }

        var context = new PumpSynchronizationContext();
        var announcements = new System.Collections.Concurrent.ConcurrentQueue<A11yEvent>();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(context);
        QuickSwitcherViewModel quick;
        try
        {
            quick = new QuickSwitcherViewModel(
                session,
                fixture.Root,
                announcements.Enqueue,
                Path.Combine(fixture.Root, "device-state"),
                rankCoordinator: new QuickSwitcherRankCoordinator());
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        using (quick)
        {
            quick.Open();
            Assert.True(CountWithin(context, announcements, null, TimeSpan.FromSeconds(10)), "the open never published");
            var hold = new HoldingListener();
            using var scanCancel = new CancelToken();
            Task scan = Task.Run(() => session.RescanWithProgress(scanCancel, hold));
            try
            {
                Assert.True(hold.Held.Wait(TimeSpan.FromSeconds(30)), "the rescan never reached its first file");
                announcements.Clear();
                quick.Query = "note";

                bool published = CountWithin(context, announcements, "note", TimeSpan.FromSeconds(2));

                Assert.True(published, "the keystroke's count did not publish within 2 s while the scan held the writer");
                Assert.Equal(50, quick.TotalResults);
            }
            finally
            {
                hold.Release.Set();
                await scan.WaitAsync(TimeSpan.FromSeconds(60));
            }
            Assert.False(hold.RanOut, "the held scan was to be held across the keystroke's rank, and its 60 s bound ran out before the release");
        }
    }

    /// <summary>Drains the pump until a <c>QuickSwitcherCount</c> for
    /// <paramref name="query"/> (null: the empty query) is announced, or the
    /// bound passes.</summary>
    private static bool CountWithin(
        PumpSynchronizationContext context,
        System.Collections.Concurrent.ConcurrentQueue<A11yEvent> announced,
        string? query,
        TimeSpan bound)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < bound)
        {
            context.Drain();
            if (announced.Any(e => e is A11yEvent.QuickSwitcherCount count && count.Query == query))
            {
                return true;
            }

            Thread.Sleep(1);
        }

        return false;
    }

    /// <summary>Holds a scan inside its first <c>FileIndexed</c> callback.</summary>
    private sealed class HoldingListener : ScanProgressListener
    {
        private int _first;
        private bool _ranOut;
        public ManualResetEventSlim Held { get; } = new();
        public ManualResetEventSlim Release { get; } = new();

        /// <summary>Whether the hold ran out before the fact released it.</summary>
        public bool RanOut => Volatile.Read(ref _ranOut);

        public void OnProgress(ScanProgress @event)
        {
            if (@event is ScanProgress.FileIndexed && Interlocked.Exchange(ref _first, 1) == 0)
            {
                Held.Set();
                if (!Release.Wait(TimeSpan.FromSeconds(60)))
                {
                    Volatile.Write(ref _ranOut, true);
                }
            }
        }
    }

    /// <summary>Quick Open over a fake rank whose rows a fact sets, with the
    /// real coordinator, a pumped context in place of the dispatcher, and the
    /// debounce held when <see cref="Holding"/> is set, so a fact can
    /// supersede a pending rank. What it heard is core's rendering of each
    /// announcement.</summary>
    private sealed class Ranked : IDisposable
    {
        private readonly FixtureVault _fixture = FixtureVault.Create(1, "quick-open-selection");
        private readonly VaultSession _session;
        private readonly PumpSynchronizationContext _context = new();
        private readonly List<TaskCompletionSource> _delays = [];

        public Ranked(string[] rows)
        {
            Rows = rows;
            _session = VaultSession.OpenFilesystem(_fixture.Root);
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(_context);
            try
            {
                Switcher = new QuickSwitcherViewModel(
                    _session,
                    _fixture.Root,
                    announced => Heard.Add(SlateUniffiMethods.A11yRender(announced).Text),
                    Path.Combine(_fixture.Root, "device-state"),
                    rankCoordinator: new QuickSwitcherRankCoordinator(),
                    rankTop: (_, _, _) => Page(Rows),
                    rankDelay: Delay);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        public QuickSwitcherViewModel Switcher { get; }

        /// <summary>The paths the next rank answers, in rank order.</summary>
        public string[] Rows { get; set; }

        /// <summary>Whether a rank's debounce waits for
        /// <see cref="ReleaseAndSettle"/>.</summary>
        public bool Holding { get; set; }

        public List<string> Heard { get; } = [];

        public string? Selected => Switcher.SelectedRow?.Path;

        public static async Task<Ranked> Open(string[] rows)
        {
            var quick = new Ranked(rows);
            await quick.Publish(quick.Switcher.Open);
            return quick;
        }

        public static (FileChangeEvent, bool) Created(string path) =>
            (new FileChangeEvent(FileChangeKind.Created, path, null), true);

        public void Write() => Switcher.ApplyFileChanges([Created("written.md")]);

        /// <summary>The reader's arrow moves, as the window's Down does; what
        /// they said is not part of what a fact hears next.</summary>
        public void Arrow(int moves)
        {
            for (int move = 0; move < moves; move++)
            {
                Switcher.MoveSelection(1);
            }

            Heard.Clear();
        }

        /// <summary>Starts a rank with <paramref name="start"/>, then lets it
        /// publish.</summary>
        public async Task Publish(Action start)
        {
            Heard.Clear();
            start();
            await ReleaseAndSettle();
        }

        public async Task Publish(Func<Task> start)
        {
            Heard.Clear();
            Task started = start();
            await ReleaseAndSettle();
            await started.WaitAsync(TimeSpan.FromSeconds(5));
        }

        /// <summary>Releases every held debounce and drains until the newest
        /// rank has published.</summary>
        public async Task ReleaseAndSettle()
        {
            Holding = false;
            foreach (TaskCompletionSource delay in _delays)
            {
                delay.TrySetResult();
            }

            await Switcher.RankCompletion.WaitAsync(TimeSpan.FromSeconds(5));
            _context.Drain();
        }

        public void Dispose()
        {
            Switcher.Dispose();
            _session.Dispose();
            _fixture.Dispose();
        }

        private Task Delay(CancellationToken token)
        {
            if (!Holding)
            {
                return Task.CompletedTask;
            }

            var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _delays.Add(delay);
            return delay.Task.WaitAsync(token);
        }

        private static SwitcherRankPage Page(string[] paths) => new(
            [.. paths.Select(path => new SwitcherRow(path, path, Path.GetFileNameWithoutExtension(path), 1, []))],
            (ulong)paths.Length);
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
