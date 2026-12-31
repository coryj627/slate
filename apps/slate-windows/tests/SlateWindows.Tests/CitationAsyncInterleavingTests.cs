// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W4-5 (#737): the citation suite under PRODUCTION scheduling
/// (startInteractionBackgroundWork: true). Every other citation test
/// runs the synchronous test mode, which orders seeding, citation
/// loads and bibliography loads deterministically and therefore cannot
/// observe the interleavings the app actually ships.
/// </summary>
public sealed class CitationAsyncInterleavingTests : IDisposable
{
    private readonly FixtureVault _fixture;

    public CitationAsyncInterleavingTests()
    {
        _fixture = FixtureVault.Create(0, "citation-async");
        // A REALISTICALLY sized bibliography. The interleaving under
        // test is "did the key lookup run before the entries landed",
        // and with a toy 1-entry file the worker finishes inside the
        // two statements between EnsureLoaded and the lookup — the
        // race resolves the lucky way and hides the defect. Thousands
        // of entries put the load orders of magnitude beyond that gap.
        var bib = new System.Text.StringBuilder(
            "@article{knuth1984,\n  title = {Literate Programming},\n"
                + "  author = {Knuth, Donald E.},\n  year = {1984}\n}\n");
        for (int i = 0; i < 5000; i++)
        {
            _ = bib.Append($"@article{{filler{i},\n  title = {{Filler Study Number {i}}},\n")
                .Append($"  author = {{Author, Some {i}}},\n  year = {{20{i % 100:D2}}}\n}}\n");
        }
        File.WriteAllText(Path.Combine(_fixture.Root, "library.bib"), bib.ToString());
        File.WriteAllText(
            Path.Combine(_fixture.Root, "cited.md"),
            "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
        // A SECOND cited note, so "the answer arrived for a different
        // note" is expressible at all.
        File.WriteAllText(
            Path.Combine(_fixture.Root, "other.md"),
            "# Other\n\nOnly one citation [@filler7] here.\n");
        File.Copy(
            Path.Combine(RepoRoot, "demo-vault", "csl", "ieee.csl"),
            Path.Combine(_fixture.Root, "ieee.csl"));
        File.WriteAllText(
            Path.Combine(_fixture.Root, "slate.json"),
            "{\"citations\":{\"bibliography\":\"library.bib\",\"cite_style\":\"ieee\"}}");
    }

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "demo-vault")))
            {
                dir = dir.Parent;
            }
            return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
        }
    }

    public void Dispose() => _fixture.Dispose();

    private VaultSession OpenScanned()
    {
        var session = VaultSession.OpenFilesystem(_fixture.Root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        return session;
    }

    /// <summary>The shipping configuration: background work ON.</summary>
    private WorkspaceViewModel MakeAsyncWorkspace(
        VaultSession session, List<A11yEvent> announced) =>
        new(session, _fixture.Root, () => [], announced.Add,
            startInteractionBackgroundWork: true);

    /// <summary>Run the citation panels to a fixed point: drain tracked
    /// worker tasks, then let the publishes they POSTED actually run.
    /// Repeats because a drained worker can post a publish that queues
    /// further work. Task.Delay, not Task.Yield: a worker's publish is
    /// handed to the SynchronizationContext captured at construction,
    /// and yielding does not give that callback a chance to run — a
    /// drained worker is NOT the same as an applied publish.</summary>
    private static async Task QuiesceAsync(WorkspaceViewModel workspace)
    {
        for (int round = 0; round < 40; round++)
        {
            // The SEED is not a panel scheduler and the drains below do
            // not cover it, so without this await the barrier is really
            // 40 x 2ms of wall clock — enough on a quiet dev box, not
            // enough on a loaded CI runner, where the very next line's
            // "the seed has settled" assertion failed intermittently.
            // Awaiting the seam the suite already exposes makes the
            // wait an actual wait.
            await workspace.SeedWorkForTests;
            await Task.WhenAll(
                workspace.Citations.DrainForTests(),
                workspace.Bibliography.DrainForTests());
            await Task.Delay(2);
        }
    }

    /// <summary>Drains until <paramref name="reached"/> holds: a wait on
    /// the state the next assertion reads, where a counted loop of drains
    /// waited a fixed while. Ten seconds bound it.</summary>
    private static async Task DrainUntilAsync(Func<Task> drain, Func<bool> reached, string what)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!reached())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), what);
            await drain();
            await Task.Delay(2);
        }
    }

    /// <summary>The workspace constructor starts the first note's
    /// citation load (SyncPanels) and the vault's source seeding
    /// (SetBibliographySources) as two independent background
    /// operations. A citation render that wins that race sees no
    /// sources and marks every key unresolved — and because a
    /// same-path NoteChanged is a no-op and ApplySeedOutcome does not
    /// re-query, nothing ever repairs those rows.</summary>
    [Fact]
    public async Task CitationsResolveWhenSourceSeedingCompletesAfterTheFirstLoad()
    {
        var announced = new List<A11yEvent>();
        using VaultSession session = OpenScanned();
        using var workspace = MakeAsyncWorkspace(session, announced);
        workspace.OpenPath("cited.md");
        await QuiesceAsync(workspace);

        Assert.Equal(2, workspace.Citations.Rows.Count);
        Assert.Null(workspace.Citations.LoadError);
        // knuth1984 IS in the bibliography; only ghostkey is not.
        Assert.Single(workspace.Citations.Rows, row => !row.IsUnresolved);
    }

    /// <summary>Ctrl+J on the FIRST use, before the bibliography rail
    /// has ever been revealed: EnsureLoaded only STARTS the entries
    /// load, so the key lookup must not be answered from the empty
    /// pre-load list. The user pressed a key that means "take me to
    /// this entry" and the entry exists.</summary>
    [Fact]
    public async Task JumpToBibliographyLandsOnAKeyWhoseEntriesLoadAsynchronously()
    {
        var announced = new List<A11yEvent>();
        using VaultSession session = OpenScanned();
        using var workspace = MakeAsyncWorkspace(session, announced);
        workspace.OpenPath("cited.md");
        await QuiesceAsync(workspace);

        workspace.OpenCitationDetails(
            workspace.Citations.Rows.First(row => !row.IsUnresolved));

        // The bibliography has never been revealed, so this is the
        // first EnsureLoaded: the entries load STARTS here.
        Assert.Empty(workspace.Bibliography.Entries);

        workspace.JumpToBibliography();
        // NOTE: no "the load has not published yet" assertion here.
        // That is a claim about SCHEDULING, and without a controllable
        // seam it is a coin flip — a cold run can stall the test thread
        // long enough for the worker to finish, which failed this suite
        // once in three. The interleaving assertion can return through a
        // HeldWork hold on the bibliography's own seam (the WB-4 pattern);
        // until then these tests pin the END STATE only.
        await QuiesceAsync(workspace);

        Assert.Equal("knuth1984", workspace.Bibliography.ConsumeKeyFocusRequest());
        Assert.Contains(
            announced.OfType<A11yEvent.HostComposed>(),
            e => e.Text == "Jumped to bibliography entry: knuth1984.");
        Assert.DoesNotContain(
            announced.OfType<A11yEvent.HostComposed>(),
            e => e.Text == "Searching bibliography for: knuth1984.");
    }

    /// <summary>The focus request is now settled ASYNCHRONOUSLY on the
    /// first press, so a view cannot invoke the command and read a
    /// property straight afterwards — it has to be told. This is the
    /// contract the W4-5 XAML will bind against.</summary>
    [Fact]
    public async Task ADeferredJumpNotifiesTheViewAndIsConsumableExactlyOnce()
    {
        var announced = new List<A11yEvent>();
        using VaultSession session = OpenScanned();
        using var workspace = MakeAsyncWorkspace(session, announced);
        workspace.OpenPath("cited.md");
        await QuiesceAsync(workspace);
        workspace.OpenCitationDetails(
            workspace.Citations.Rows.First(row => !row.IsUnresolved));

        int notifications = 0;
        workspace.Bibliography.KeyFocusRequested += (_, _) => notifications++;

        workspace.JumpToBibliography();
        // See the sibling test: no pre-quiescence scheduling assertion.
        await QuiesceAsync(workspace);

        Assert.Equal(1, notifications);
        Assert.Equal("knuth1984", workspace.Bibliography.ConsumeKeyFocusRequest());
        // Consumed exactly once: a stale value must never steal focus
        // from a later interaction.
        Assert.Null(workspace.Bibliography.ConsumeKeyFocusRequest());
    }

    /// <summary>A jump that never resolves must not leave a live focus
    /// request behind for whatever binds next.</summary>
    [Fact]
    public async Task ShutdownDropsAnUnconsumedFocusRequest()
    {
        var announced = new List<A11yEvent>();
        using VaultSession session = OpenScanned();
        using var workspace = MakeAsyncWorkspace(session, announced);
        workspace.OpenPath("cited.md");
        await QuiesceAsync(workspace);
        workspace.OpenCitationDetails(
            workspace.Citations.Rows.First(row => !row.IsUnresolved));

        workspace.JumpToBibliography();
        await QuiesceAsync(workspace);
        workspace.Bibliography.Shutdown();

        Assert.Null(workspace.Bibliography.ConsumeKeyFocusRequest());
    }

    /// <summary>
    /// Ctrl+J semantics (design decision 5): a parked press must never
    /// be discarded into SILENCE. The latest press wins and exactly one
    /// announcement is heard — a superseded press is quiet only because
    /// its successor speaks. A reload mid-jump has no successor, so it
    /// RE-TARGETS the parked request at the reloaded set instead of
    /// dropping it; a keypress that produces no speech at all reads as
    /// a dead key in a screen-reader-first app.
    ///
    /// The seed is the release seam: holding it unsettled keeps the
    /// entries load parked, so the jump genuinely parks too. The
    /// synchronous test mode CANNOT express this — it runs the load
    /// inline, so RequestKeyFocus always resolves immediately and the
    /// parked path is never entered. (A first version of this test
    /// lived there and passed against a deliberately broken
    /// implementation.)
    /// </summary>
    [Fact]
    public async Task AReloadMidJumpRetargetsTheParkedPressInsteadOfSilencingIt()
    {
        using VaultSession session = OpenScanned();
        var leaf = new BibliographyViewModel(
            session, synchronousForTests: false);
        var seed = new BibliographySeed();
        leaf.AttachSeed(seed);
        var answered = new List<(string Key, bool Present)>();

        // Parked: the gate is unsettled, so the entries load cannot
        // finish and the key is not yet answerable.
        leaf.EnsureLoaded();
        leaf.RequestKeyFocus("knuth1984", (key, present) => answered.Add((key, present)));
        Assert.Empty(answered);

        // A reload lands while the press is still parked.
        leaf.ForceReload();
        // Seed for real before releasing, exactly as the workspace
        // does — otherwise core answers empty and "present" would be
        // false for reasons that have nothing to do with the retarget.
        _ = session.SetBibliographySources(session.CitationsPrefs().Sources);
        seed.Complete(new BibliographySeedOutcome(BibliographySeedStatus.Seeded, []));

        await DrainUntilAsync(leaf.DrainForTests, () => answered.Count > 0, "the parked press was never answered");
        // Exactly one answer is promised, so the count is read at the leaf's
        // fixed point, not on the first answer: every tracked body ended and
        // untracked, and every publication they posted to the owner run. A
        // second answer posted behind the first is in the list by then.
        await leaf.WhenPublishedAsync();
        await DrainUntilAsync(
            leaf.WhenPublishedAsync, () => leaf.PendingWorkForTests == 0, "the leaf never reached its fixed point");

        (string Key, bool Present) only = Assert.Single(answered);
        Assert.Equal("knuth1984", only.Key);
        Assert.True(only.Present);
    }

    /// <summary>
    /// After a FAILED seed the two citation surfaces must AGREE.
    ///
    /// Core's set_bibliography_sources is all-or-nothing and returns
    /// before replacing anything, so the previous session's entries and
    /// BibIndex survive a failed load. The bibliography leaf refuses to
    /// show them (D-13). The citations leaf must not turn around and
    /// render the same keys as resolved from that same stale index —
    /// two surfaces in one window disagreeing about whether an entry
    /// exists is the dishonesty contract 5 exists to prevent.
    ///
    /// The fixture session IS seeded, so core really would answer:
    /// without the refusal this publishes a resolved row.
    /// </summary>
    [Fact]
    public async Task AFailedSeedStopsBothLeavesReadingCoreNotJustTheBibliography()
    {
        using VaultSession session = OpenScanned();
        _ = session.SetBibliographySources(session.CitationsPrefs().Sources);
        Assert.NotEmpty(session.GetBibliographyEntries());

        var seed = new BibliographySeed();
        var citations = new CitationsPanelViewModel(
            session, _ => { }, synchronousForTests: false);
        citations.AttachSeed(seed);
        seed.Complete(new BibliographySeedOutcome(
            BibliographySeedStatus.Failed, ["library.bib: permission denied"]));

        // The publish is posted to the context the leaf captured, which
        // need not run it in order with a drain's barrier, so the wait is
        // on the publish itself.
        int published = 0;
        citations.RowsPublished += (_, _) => Interlocked.Increment(ref published);
        citations.NoteChanged("cited.md");
        await DrainUntilAsync(
            citations.DrainForTests, () => Volatile.Read(ref published) > 0, "the citation rows were never published");

        // The rows exist — the note really does cite two keys — but not
        // one of them claims to have been resolved.
        Assert.Equal(2, citations.Rows.Count);
        Assert.All(citations.Rows, row => Assert.Null(row.Rendered));
    }

    /// <summary>
    /// The files-citing sheet appears only once its answer has landed.
    ///
    /// A dialog's name is read on APPEAR and never re-read, so showing
    /// the sheet first and loading after meant the count was never
    /// spoken: the name carried no number, and the corrected one
    /// arrived with nobody listening. mac has no loading state here at
    /// all — the sheet is bound to `filesCitingResult != nil`
    /// (MainSplitView), so it does not exist until the lookup
    /// completes and its label already carries the count.
    /// </summary>
    [Fact]
    public async Task TheFilesCitingSheetAppearsWithItsCountAlreadyKnown()
    {
        var announced = new List<A11yEvent>();
        using VaultSession session = OpenScanned();
        using var workspace = MakeAsyncWorkspace(session, announced);
        workspace.OpenPath("cited.md");
        await QuiesceAsync(workspace);

        using var held = new HeldWork(hook => workspace.FilesCitingInterleaveForTests = hook);
        try
        {
            workspace.OpenFilesCiting("knuth1984");
            held.WaitUntilEntered();

            // Not yet: the lookup is held, and a sheet shown now would
            // speak a count nothing has counted.
            Assert.Null(workspace.FilesCiting);
        }
        finally
        {
            held.Release();
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        // Past the hold's own 10 s bound, so a hold that ran out is reported
        // as one rather than as a missing sheet.
        while (workspace.FilesCiting is null && clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            await workspace.Citations.DrainForTests();
            await Task.Delay(5);
        }
        held.AssertHeldUntilReleased();

        Assert.NotNull(workspace.FilesCiting);
        Assert.False(workspace.FilesCiting!.IsLoading);
        // The name read on appear carries the real count.
        Assert.Equal(
            CitationPhrase.FilesCitingContainerLabel(workspace.FilesCiting.Paths.Count),
            workspace.FilesCiting.AutomationName);
        Assert.Contains("1 file", workspace.FilesCiting.AutomationName, StringComparison.Ordinal);
    }

    /// <summary>
    /// WB-4: the Files Citing seam sits after the lookup, whichever way the
    /// lookup ended, so a failed lookup is held exactly as an answered one
    /// is — here every lookup fails, the session already disposed — and,
    /// released, it publishes the empty answer (mac parity: empty, not an
    /// error).
    /// </summary>
    [Fact]
    public async Task TheFilesCitingSeamHoldsAFailedLookupToo()
    {
        VaultSession session = OpenScanned();
        session.Dispose();
        var sheet = new FilesCitingViewModel(session, "knuth1984", synchronousForTests: false);
        using var held = new HeldWork(hook => sheet.InterleaveForTests = hook);
        try
        {
            sheet.Load();
            held.WaitUntilEntered();
            Assert.True(sheet.IsLoading, "a held lookup published before its release");
        }
        finally
        {
            held.Release();
        }

        await sheet.DrainForTests();
        held.AssertHeldUntilReleased();
        Assert.False(sheet.IsLoading);
        Assert.Empty(sheet.Paths);
    }

    /// <summary>
    /// The leaf must not say "no citations" while it is still loading.
    ///
    /// NoteChanged raises the empty state while IsLoading is still
    /// false, then Refresh flips IsLoading without re-raising it — so
    /// the binding latches "This note has no citations." and the
    /// loading line renders on top of it. Both are on screen, both
    /// reachable by AT, and they contradict each other for the whole
    /// duration of the seed gate, which at startup is the ordinary
    /// case.
    ///
    /// The property VALUE is already right; it is the notification
    /// that is missing, so this asserts what the view was TOLD, not
    /// what the object holds. The sibling class one file over
    /// (FilesCitingViewModel) had this fixed in round 3 and this one
    /// was left.
    /// </summary>
    [Fact]
    public async Task TheCitationsLeafDoesNotClaimEmptinessWhileLoading()
    {
        using VaultSession session = OpenScanned();
        var leaf = new CitationsPanelViewModel(
            session, _ => { }, synchronousForTests: false);

        bool? lastToldShowEmpty = null;
        leaf.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CitationsPanelViewModel.ShowEmptyState))
            {
                lastToldShowEmpty = leaf.ShowEmptyState;
            }
        };

        using var held = new HeldWork(hook => leaf.InterleaveForTests = hook);
        try
        {
            leaf.NoteChanged("cited.md");
            held.WaitUntilEntered();

            // A held publish cannot land: this is the loading state.
            Assert.True(leaf.IsLoading);
            Assert.False(leaf.ShowEmptyState);
            Assert.False(lastToldShowEmpty ?? true);
        }
        finally
        {
            held.Release();
        }

        await leaf.DrainForTests();
        held.AssertHeldUntilReleased();
    }

    /// <summary>
    /// A deferred Ctrl+Shift+J answers the note it was asked about, or
    /// nothing at all.
    ///
    /// The press is parked when the leaf is still loading — an ordinary
    /// state at startup, because citation loads are gated on the seed.
    /// The parked handler carried no note identity, so it fired on the
    /// next publish of WHATEVER note was current by then: the summary
    /// opened describing note B, having been asked about note A, and
    /// its dialog name — read on appear — spoke B's counts as the
    /// answer. Worse, a superseded publish is discarded before the
    /// event is raised, so the answer is guaranteed to come from a
    /// LATER, unrelated load.
    ///
    /// cited.md's load is HELD — read, and parked before its publish —
    /// until the user has moved on. In the fact's earlier unpumped shape
    /// "the answer has not arrived yet" was a bet on scheduling: when
    /// cited.md published before the move (3 runs in 9 on a busy
    /// machine) the summary rightly answered the note it was asked about,
    /// and the last assertion failed on cited.md's own counts. The pumped
    /// context now also orders the publish behind this turn; the hold
    /// makes the pre-move assertions true on its own, without leaning on
    /// that ordering.
    /// </summary>
    [Fact]
    public void ADeferredSummaryDoesNotAnswerForADifferentNote()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                // Deterministic: a held load cannot publish.
                Assert.True(workspace.Citations.IsLoading);

                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                // The user moves on before the answer arrives.
                workspace.OpenPath("other.md");
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            // No sheet, because the question was about cited.md and the
            // only answer available is about other.md.
            Assert.Null(workspace.CitationSummary);
            Assert.Equal("other.md", workspace.Citations.Path);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>
    /// WB-23 (#1314): a press parked while cited.md's citations load is
    /// dropped when the note closes. Nothing publishes for "no note", so a
    /// park left armed was answered by the reopen's first publish — minutes
    /// later, with nobody having pressed anything — opening a modal and
    /// speaking its counts.
    /// </summary>
    [Fact]
    public void ADeferredSummaryIsDroppedWhenItsNoteCloses() =>
        RunParkedAndMovedAway(workspace => workspace.CloseActiveTabCommand.Execute(null));

    /// <summary>WB-23: the same when the reader switches to a board in a tab
    /// of its own (a canvas has no citations leaf note) and activates the
    /// note's tab again.</summary>
    [Fact]
    public void ADeferredSummaryIsDroppedWhenTheReaderSwitchesToABoardAndBack() =>
        RunParkedAndMovedAway(workspace => workspace.OpenPath("board.canvas", WorkspaceOpenTarget.NewTab));

    /// <summary>WB-23 red team: a close inside one workspace action that
    /// leaves the leaf on the note asked about — the note's second pane
    /// closed, its first pane taking over — keeps the press. The drop is
    /// judged at the action's boundary, never at the transient "no note" in
    /// between.</summary>
    [Fact]
    public void ClosingASplitPaneThatLeavesTheNoteKeepsThePress()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.SplitRightCommand.Execute(null);
                Assert.Equal("cited.md", workspace.Citations.Path);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                // The split's own pane closes; the first pane, on the same
                // note, takes over.
                workspace.CloseActiveTabCommand.Execute(null);
                Assert.Equal("cited.md", workspace.Citations.Path);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>WB-23 (WD10, answered as recommended: drop at B): a quick
    /// A→B→A before any publish drops the press at B, so A's later publish
    /// opens nothing — today that outcome depended on which publish landed
    /// first.</summary>
    [Fact]
    public void ADeferredSummaryIsDroppedOnAQuickSwitchAwayAndBack()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                workspace.OpenPath("other.md");
                workspace.OpenPath("cited.md");
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("cited.md", workspace.Citations.Path);
            Assert.Null(workspace.CitationSummary);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>WB-23: the drop unsubscribes the handler it added — the
    /// panel holds as many handlers as before the press — and the reopen's
    /// publish never runs it. Not provable from the parked flag alone.</summary>
    [Fact]
    public void ADroppedParkLeavesNoHandlerSubscribed()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);
            int before;

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                before = workspace.Citations.RowsPublishedSubscriberCountForTests;
                workspace.OpenCitationSummary();
                Assert.Equal(before + 1, workspace.Citations.RowsPublishedSubscriberCountForTests);

                workspace.CloseActiveTabCommand.Execute(null);
                Assert.Equal(before, workspace.Citations.RowsPublishedSubscriberCountForTests);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            workspace.OpenPath("cited.md");
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Equal("cited.md", workspace.Citations.Path);
            Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.Null(workspace.CitationSummary);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>Park a press on cited.md behind its held load, move away
    /// with <paramref name="moveAway"/>, release, then reopen cited.md: the
    /// reopen's publish opens no sheet and says nothing.</summary>
    private void RunParkedAndMovedAway(Action<WorkspaceViewModel> moveAway)
    {
        File.WriteAllText(Path.Combine(_fixture.Root, "board.canvas"), "{\"nodes\":[],\"edges\":[]}");
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                moveAway(workspace);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();
            Assert.Null(workspace.Citations.Path);
            Assert.Null(workspace.CitationSummary);

            // The note is opened again, long after the press.
            workspace.OpenPath("cited.md");
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));

            Assert.Equal("cited.md", workspace.Citations.Path);
            Assert.Null(workspace.CitationSummary);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>The defer must still DELIVER for the note it was asked
    /// about — a fix that simply stopped opening the sheet would pass
    /// the wrong-note test and reintroduce the dead keypress the defer
    /// exists to prevent. Held like its sibling, so the press is parked
    /// behind a load that is really in flight, never answered on the spot
    /// by one that has already landed.</summary>
    [Fact]
    public void ADeferredSummaryStillAnswersForTheNoteItWasAskedAbout()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.NotNull(workspace.CitationSummary);
            // cited.md's own counts, not some other note's.
            Assert.Equal(2, workspace.CitationSummary!.Total);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1988): a press parked on cited.md is
    /// answered while the unsaved-changes prompt is up, and the reader
    /// chooses No. The prompt pumps the dispatcher, so the held load lands
    /// inside it with the leaf still on cited.md. The summary neither opens
    /// nor speaks there, and once the open has replaced the tab the press
    /// is dropped, as a press whose note was left is dropped (WB-23).</summary>
    [Fact]
    public void ACitationSummaryAnsweredInsideTheDirtyNavigationPromptIsNotLeftOverTheNextNote() =>
        RunAnsweredInsideThePrompt(
            WorkspaceDirtyNavigationDecision.Discard,
            closeTheTab: false,
            (workspace, announced) => AssertThePressWasDropped(workspace, announced, "other.md"));

    /// <summary>Plan 47 CB-46 (#1988): the same, and the reader chooses
    /// Cancel. The reader stays on cited.md, so the summary opens once the
    /// prompt is gone, with cited.md's counts, and says them once.</summary>
    [Fact]
    public void ACitationSummaryAnsweredInsideTheDirtyNavigationPromptOpensWhenTheReaderStays() =>
        RunAnsweredInsideThePrompt(
            WorkspaceDirtyNavigationDecision.Cancel,
            closeTheTab: false,
            (workspace, announced) =>
            {
                Assert.Equal("cited.md", workspace.ActiveGroup.ActiveTab!.Path);
                Assert.Equal("cited.md", workspace.Citations.Path);
                Assert.NotNull(workspace.CitationSummary);
                Assert.Equal(2, workspace.CitationSummary!.Total);
                Assert.Equal(
                    new A11yEvent.CitationSummaryShown(2, 2),
                    Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown));
            });

    /// <summary>Plan 47 CB-46 (#1988): the same, and the reader chooses
    /// Yes. The save pumps too; the open goes ahead once cited.md is saved,
    /// and the press is dropped.</summary>
    [Fact]
    public void ACitationSummaryAnsweredInsideTheDirtyNavigationPromptIsNotLeftOverTheNextNoteWhenTheReaderSaves() =>
        RunAnsweredInsideThePrompt(
            WorkspaceDirtyNavigationDecision.Save,
            closeTheTab: false,
            (workspace, announced) => AssertThePressWasDropped(workspace, announced, "other.md"));

    /// <summary>Plan 47 CB-46 (#1988): the close's prompt is the same kind
    /// of frame. The reader closes cited.md's tab and chooses No; the tab
    /// that follows shows other.md, and the press is dropped.</summary>
    [Fact]
    public void ACitationSummaryAnsweredInsideTheDirtyClosePromptIsNotLeftOverTheNextTab() =>
        RunAnsweredInsideThePrompt(
            WorkspaceDirtyNavigationDecision.Discard,
            closeTheTab: true,
            (workspace, announced) => AssertThePressWasDropped(workspace, announced, "other.md"));

    /// <summary>Plan 47 CB-46 (#1988, red team finding 2): the same press,
    /// its load landed inside the unsaved-changes prompt of an open, a tab
    /// close or a pane close. When the reader chooses Yes and the save fails
    /// (another program changed cited.md), "Save blocked" is said and the
    /// open or close is refused. A summary opened at the action's end would
    /// cut that line with its own, so the press is dropped, silently, and the
    /// reader presses again after hearing the failure. When the reader
    /// chooses Cancel nothing was said, and the summary opens.</summary>
    [Theory]
    [InlineData("the open's save fails")]
    [InlineData("the tab close's save fails")]
    [InlineData("the pane close's save fails")]
    [InlineData("cancel")]
    public void AParkedSummaryAnsweredInsideAnUnsavedChangesPromptGivesWayToAFailedSave(string answer) =>
        RunAnsweredInsideThePrompt(
            answer == "cancel" ? WorkspaceDirtyNavigationDecision.Cancel : WorkspaceDirtyNavigationDecision.Save,
            closeTheTab: answer == "the tab close's save fails",
            (workspace, announced) =>
            {
                Assert.Equal(answer == "the pane close's save fails" ? 2 : 1, workspace.Groups.Count);
                Assert.Equal("cited.md", workspace.ActiveGroup.ActiveTab!.Path);
                Assert.Equal("cited.md", workspace.Citations.Path);
                if (answer == "cancel")
                {
                    Assert.DoesNotContain(announced, item => item is A11yEvent.NoteSaveConflict);
                    Assert.NotNull(workspace.CitationSummary);
                    Assert.Equal(
                        new A11yEvent.CitationSummaryShown(2, 2),
                        Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown));
                    return;
                }

                _ = Assert.Single(announced, item => item is A11yEvent.NoteSaveConflict);
                Assert.True(workspace.ActiveGroup.ActiveTab!.IsDirty, "premise: the failed save left cited.md saved");
                Assert.Null(workspace.CitationSummary);
                Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);

                // Dropped, not waiting: the leaf's next publish of cited.md
                // opens nothing.
                workspace.Citations.Refresh();
                PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
                Assert.False(workspace.Citations.IsLoading);
                Assert.Null(workspace.CitationSummary);
                Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
            },
            beforeTheAnswer: answer == "cancel"
                ? null
                : () => File.WriteAllText(
                    Path.Combine(_fixture.Root, "cited.md"),
                    "# Cited\n\nChanged by another program.\n"),
            closeThePane: answer == "the pane close's save fails");

    /// <summary>Plan 47 CB-46 (#1988, red team finding 3): cited.md's
    /// citations have loaded and it has unsaved changes. The reader opens
    /// other.md and chooses Yes, and while the save writes, with the window
    /// enabled, presses Ctrl+Shift+J. The summary does not open inside the
    /// save: the open that follows would put other.md under it. The press
    /// waits for the open's end, which drops it, as it drops a press whose
    /// note was left.</summary>
    [Fact]
    public void ACitationSummaryPressedWhileTheDirtyNavigationPromptsSaveWritesIsNotLeftOverTheNextNote()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The save's citation summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            System.Windows.Threading.Dispatcher window = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            int asked = 0;
            using var workspace = new WorkspaceViewModel(
                session, _fixture.Root, () => [], announced.Add,
                dirtyNavigationDecision: (_, _) =>
                {
                    asked++;
                    return WorkspaceDirtyNavigationDecision.Save;
                },
                startInteractionBackgroundWork: true);
            workspace.OpenPath("cited.md");
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Equal("cited.md", workspace.Citations.Path);
            Assert.False(workspace.Citations.IsLoading);
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            bool pressed = false;
            bool sheetInsideTheSave = false;
            // Runs on the save worker before its write; the press runs on the
            // window's thread, in the frame the save pumps.
            tab.SaveWriteHookForTests = () => window.Invoke(() =>
            {
                workspace.OpenCitationSummary();
                pressed = true;
                sheetInsideTheSave = workspace.CitationSummary is not null;
            });
            try
            {
                tab.Text = "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey], edited.\n";
                workspace.OpenPath("other.md");
            }
            finally
            {
                tab.SaveWriteHookForTests = null;
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));

            Assert.Equal(1, asked);
            Assert.True(pressed, "premise: the save never reached its write");
            Assert.False(sheetInsideTheSave, "the citation summary opened inside the save");
            Assert.Equal("other.md", workspace.ActiveGroup.ActiveTab!.Path);
            AssertThePressWasDropped(workspace, announced, "other.md");
        }, TimeSpan.FromSeconds(60), "The save's citation summary fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1955, comment 6958267786): a parked press
    /// was answered in the same call as the publish that posts the leaf's
    /// count, and NVDA cancels speech for the sheet's ImportantMostRecent
    /// line, so the count was cut. The sheet's sentence carries the count,
    /// so the leaf's is not posted for the publish the sheet answers, nor
    /// later for the same note.</summary>
    [Fact]
    public void AParkedSummaryAnsweredOutsideAnyActionIsSaidOnceInTheSheetsSentence()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(
                new A11yEvent.CitationSummaryShown(2, 2),
                Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown));
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationsCount);

            // A later publish for the same note, a save's re-read, says no
            // count either: the note's count has been said.
            workspace.Citations.NoteSaved("cited.md");
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.False(workspace.Citations.IsLoading);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationsCount);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>Plan 47 CB-46: the leaf's count is left out only when the
    /// sheet really opened. A press admitted when it was made and refused
    /// when its answer lands (another sheet came up meanwhile) opens
    /// nothing, so the leaf's count is said as before.</summary>
    [Fact]
    public void AParkedSummaryRefusedByTheAdmissionKeepsTheLeafsCount()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);
            bool admit = true;
            workspace.CitationSummaryOpenAdmission = () => admit;

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);
                admit = false;
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Null(workspace.CitationSummary);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
            Assert.Equal(
                new A11yEvent.CitationsCount(2),
                Assert.Single(announced, item => item is A11yEvent.CitationsCount));
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1988): a press parked on cited.md behind its
    /// held load meets an unsaved-changes prompt. The note is edited, then
    /// the reader opens other.md, or closes cited.md's tab when
    /// <paramref name="closeTheTab"/>, and the prompt is answered with
    /// <paramref name="answer"/> after the held load is let go and the
    /// dispatcher pumped, as a message box pumps it while it is up. The
    /// summary neither opens nor speaks inside the prompt; what follows is
    /// <paramref name="assertAfter"/>'s to check. <paramref name="beforeTheAnswer"/>,
    /// when given, runs inside the prompt after the load has landed.
    /// <paramref name="closeThePane"/> opens cited.md into a second pane and
    /// closes that pane instead.</summary>
    private void RunAnsweredInsideThePrompt(
        WorkspaceDirtyNavigationDecision answer,
        bool closeTheTab,
        Action<WorkspaceViewModel, List<A11yEvent>> assertAfter,
        Action? beforeTheAnswer = null,
        bool closeThePane = false)
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The prompt's citation summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            HeldWork? held = null;
            WorkspaceViewModel? workspace = null;
            int asked = 0;
            bool sheetInsidePrompt = false;
            bool saidInsidePrompt = false;
            WorkspaceDirtyNavigationDecision AnswerThePrompt()
            {
                asked++;
                held!.Release();
                PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace!));
                sheetInsidePrompt |= workspace!.CitationSummary is not null;
                saidInsidePrompt |= announced.Any(item => item is A11yEvent.CitationSummaryShown);
                beforeTheAnswer?.Invoke();
                return answer;
            }
            workspace = new WorkspaceViewModel(
                session, _fixture.Root, () => [], announced.Add,
                dirtyNavigationDecision: (_, _) => AnswerThePrompt(),
                dirtyCloseDecision: _ => AnswerThePrompt(),
                startInteractionBackgroundWork: true);
            using (workspace)
            {
                if (closeTheTab)
                {
                    // The note whose tab follows cited.md's when it closes.
                    workspace.OpenPath("other.md");
                    PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
                }
                else if (closeThePane)
                {
                    // A second pane, on other.md until cited.md opens in it.
                    workspace.OpenPath("other.md");
                    PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
                    workspace.SplitRightCommand.Execute(null);
                    PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
                    Assert.Equal(2, workspace.Groups.Count);
                }
                held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);
                try
                {
                    workspace.OpenPath(
                        "cited.md",
                        closeTheTab ? WorkspaceOpenTarget.NewTab : WorkspaceOpenTarget.CurrentTab);
                    held.WaitUntilEntered();
                    Assert.True(workspace.Citations.IsLoading);
                    workspace.OpenCitationSummary();
                    Assert.Null(workspace.CitationSummary);
                    workspace.ActiveGroup.ActiveTab!.Text =
                        "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey], edited.\n";
                    if (closeTheTab)
                    {
                        workspace.CloseActiveTabCommand.Execute(null);
                    }
                    else if (closeThePane)
                    {
                        workspace.ClosePaneCommand.Execute(null);
                    }
                    else
                    {
                        workspace.OpenPath("other.md");
                    }
                }
                finally
                {
                    held.Release();
                }
                PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
                held.AssertHeldUntilReleased();

                Assert.Equal(1, asked);
                Assert.False(sheetInsidePrompt, "the citation summary opened inside the prompt");
                Assert.False(saidInsidePrompt, "the citation summary spoke inside the prompt");
                assertAfter(workspace, announced);
            }
        }, TimeSpan.FromSeconds(60), "The prompt's citation summary fixture timed out.");
    }

    /// <summary>The press is gone: the leaf is on <paramref name="leafPath"/>
    /// with no summary and nothing said for it, and cited.md opened again
    /// answers nothing.</summary>
    private static void AssertThePressWasDropped(
        WorkspaceViewModel workspace, List<A11yEvent> announced, string leafPath)
    {
        Assert.Equal(leafPath, workspace.Citations.Path);
        Assert.Null(workspace.CitationSummary);
        Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);

        workspace.OpenPath("cited.md");
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
        Assert.Equal("cited.md", workspace.Citations.Path);
        Assert.Null(workspace.CitationSummary);
        Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
    }

    /// <summary>Plan 47 CB-11 (#1714): a press parked while cited.md's
    /// citations load follows the note through Slate's own rename (the
    /// Files tree's: core moves the file, then the workspace is retargeted).
    /// The leaf moves to the new path and loads it again; that load's
    /// publish answers the press with the renamed note's counts.</summary>
    [Fact]
    public void ADeferredSummaryFollowsItsNoteThroughARename()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                _ = session.RenameFile("cited.md", "renamed.md");
                workspace.RetargetPath("cited.md", "renamed.md");
                Assert.Equal("renamed.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("renamed.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714): the same for a note under a folder that
    /// moves. The workspace is retargeted with the folder's pair, as a batch
    /// move of a folder passes it, and every note under the folder moves by
    /// it. The press takes its tab's own new path, never the pair's
    /// destination.</summary>
    [Fact]
    public void ADeferredSummaryFollowsItsNoteWhenItsFolderMoves()
    {
        _ = Directory.CreateDirectory(Path.Combine(_fixture.Root, "notes"));
        File.WriteAllText(
            Path.Combine(_fixture.Root, "notes", "deep.md"),
            "# Deep\n\nTwo citations, [@filler3] and [@filler4].\n");
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("notes/deep.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                _ = session.RenameFolder("notes", "papers");
                workspace.RetargetPath("notes", "papers");
                Assert.Equal("papers/deep.md", workspace.ActiveGroup.ActiveTab!.Path);
                Assert.Equal("papers/deep.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("papers/deep.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714): the same through another session's rename,
    /// which reaches this window as a change-feed record and moves the tab
    /// by the feed's own plan.</summary>
    [Fact]
    public void ADeferredSummaryFollowsItsNoteThroughAnotherSessionsRename()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
                string baseline = tab.SavedContentHash!;
                using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                {
                    _ = other.RenameFile("cited.md", "renamed.md");
                }
                WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                    [new WorkspaceViewModel.FeedRename("cited.md", "renamed.md", baseline, OldIsGone: true, ToHash: baseline)]);
                Assert.Equal([0], moved.MovedTabs);
                Assert.Equal("renamed.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("renamed.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714): the press stays with the leaf's own tab. Two
    /// tabs can name one path and be different notes for a while: another
    /// session moved other.md away, and this window renamed the cited note
    /// into the freed name before its rescan. The feed then moves the first
    /// tab only. The press was parked on the cited note, whose tab stays, so
    /// the press stays and is answered with the cited note's counts.</summary>
    [Fact]
    public void ADeferredSummaryStaysWithTheLeafsNoteWhenAnotherTabAtItsPathMoves()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("other.md");
            WorkspaceTabViewModel first = workspace.ActiveGroup.ActiveTab!;
            string firstBaseline = first.SavedContentHash!;
            // other.md's own load lands before the hold goes on the seam, so
            // the load the hold catches is cited.md's.
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.False(workspace.Citations.IsLoading);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
                WorkspaceTabViewModel cited = workspace.ActiveGroup.ActiveTab!;
                Assert.NotSame(first, cited);
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                {
                    _ = other.RenameFile("other.md", "moved.md");
                }
                _ = session.RenameFile("cited.md", "other.md");
                workspace.RetargetPath("cited.md", "other.md");
                Assert.Equal("other.md", first.Path);
                Assert.Equal("other.md", cited.Path);
                Assert.Equal("other.md", workspace.Citations.Path);

                // The feed's record for the other session's rename: only the
                // tab whose baseline is the moved note's goes.
                WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                    [new WorkspaceViewModel.FeedRename("other.md", "moved.md", firstBaseline, OldIsGone: false, ToHash: firstBaseline)]);
                Assert.Equal([0], moved.MovedTabs);
                Assert.Equal("moved.md", first.Path);
                Assert.Equal("other.md", cited.Path);
                Assert.Same(cited, workspace.ActiveGroup.ActiveTab);
                Assert.Equal("other.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("other.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            // The cited note's counts; the note that left had one citation.
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's review: the same two tabs on one
    /// path, and the reader activates the first one, another note, before
    /// the feed moves it. The leaf stays on the path, so the press is not
    /// dropped by the activation; when the feed then moves the active tab,
    /// the press must not go with it, or it is answered with the other
    /// note's counts. A tab that shares its path with another note's tab
    /// moves no press, and the sync drops it, as before CB-11.</summary>
    [Fact]
    public void ADeferredSummaryIsDroppedWhenTheReaderActivatesAnotherNoteAtItsPathBeforeTheFeedMovesIt()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("other.md");
            WorkspaceTabViewModel first = workspace.ActiveGroup.ActiveTab!;
            string firstBaseline = first.SavedContentHash!;
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.False(workspace.Citations.IsLoading);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
                WorkspaceTabViewModel cited = workspace.ActiveGroup.ActiveTab!;
                Assert.NotSame(first, cited);
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                {
                    _ = other.RenameFile("other.md", "moved.md");
                }
                _ = session.RenameFile("cited.md", "other.md");
                workspace.RetargetPath("cited.md", "other.md");
                Assert.Equal("other.md", first.Path);
                Assert.Equal("other.md", cited.Path);

                // The reader activates the first tab, the other note. The
                // leaf's path does not change, so nothing reloads.
                workspace.ActiveGroup.ActiveTab = first;
                Assert.Same(first, workspace.ActiveGroup.ActiveTab);
                Assert.Equal("other.md", workspace.Citations.Path);

                WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                    [new WorkspaceViewModel.FeedRename("other.md", "moved.md", firstBaseline, OldIsGone: false, ToHash: firstBaseline)]);
                Assert.Equal([0], moved.MovedTabs);
                Assert.Equal("moved.md", first.Path);
                Assert.Equal("other.md", cited.Path);
                Assert.Equal("moved.md", workspace.Citations.Path);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("moved.md", workspace.Citations.Path);
            Assert.True(
                workspace.CitationSummary is null,
                $"the sheet opened with {workspace.CitationSummary?.Total} citations, the other note's");
            Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's second round: another session
    /// swaps two notes' names, and the feed moves both tabs, one after the
    /// other. The press's own tab moves second, after the first tab has
    /// moved onto that tab's old path. The press follows its tab all the
    /// same, and is answered with its own note's counts.</summary>
    [Fact]
    public void ADeferredSummaryFollowsItsNoteWhenAnotherSessionSwapsItWithAnotherNote()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("other.md");
            WorkspaceTabViewModel first = workspace.ActiveGroup.ActiveTab!;
            string otherBaseline = first.SavedContentHash!;
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
                WorkspaceTabViewModel cited = workspace.ActiveGroup.ActiveTab!;
                string citedBaseline = cited.SavedContentHash!;
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                {
                    _ = other.RenameFile("cited.md", "swap.md");
                    _ = other.RenameFile("other.md", "cited.md");
                    _ = other.RenameFile("swap.md", "other.md");
                }

                // The first tab's move is applied first, onto cited.md, while
                // the press's tab still names it.
                WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                [
                    new WorkspaceViewModel.FeedRename("other.md", "cited.md", otherBaseline, OldIsGone: false, ToHash: otherBaseline),
                    new WorkspaceViewModel.FeedRename("cited.md", "other.md", citedBaseline, OldIsGone: false, ToHash: citedBaseline),
                ]);
                Assert.Equal([0, 1], moved.MovedTabs);
                Assert.Equal("cited.md", first.Path);
                Assert.Equal("other.md", cited.Path);
                Assert.Same(cited, workspace.ActiveGroup.ActiveTab);
                Assert.Equal("other.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("other.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's second round: the note open in
    /// two panes, the press parked in either one, and a rename that moves
    /// both tabs, the press's own tab first or second. The press follows its
    /// tab either way.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeferredSummaryOnANoteOpenInTwoPanesFollowsARename(bool pressInTheFirstPane)
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.SplitRightCommand.Execute(null);
                Assert.Equal(2, workspace.Groups.Count);
                if (pressInTheFirstPane)
                {
                    workspace.Activate(workspace.Groups[0], workspace.Groups[0].ActiveTab);
                    Assert.Same(workspace.Groups[0], workspace.ActiveGroup);
                }
                Assert.Equal("cited.md", workspace.Citations.Path);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                _ = session.RenameFile("cited.md", "renamed.md");
                workspace.RetargetPath("cited.md", "renamed.md");
                Assert.All(
                    workspace.Groups.SelectMany(group => group.Tabs),
                    tab => Assert.Equal("renamed.md", tab.Path));
                Assert.Equal("renamed.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("renamed.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's third round: the press is parked
    /// in a split pane, that pane closes and the first pane, on the same
    /// note, takes the leaf over (WB-23 keeps the press), and then the note
    /// is renamed, by this window or through another session's feed. The
    /// press passes to the tab that took the leaf over and follows the
    /// rename with it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeferredSummaryKeptThroughASplitPaneCloseFollowsALaterRename(bool throughTheFeed)
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                WorkspaceTabViewModel firstPane = workspace.ActiveGroup.ActiveTab!;
                string baseline = firstPane.SavedContentHash!;
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.SplitRightCommand.Execute(null);
                Assert.NotSame(firstPane, workspace.ActiveGroup.ActiveTab);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                // The split's own pane closes; the first pane, on the same
                // note, takes over, and the press is kept.
                workspace.CloseActiveTabCommand.Execute(null);
                Assert.Same(firstPane, workspace.ActiveGroup.ActiveTab);
                Assert.Equal("cited.md", workspace.Citations.Path);

                if (throughTheFeed)
                {
                    using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                    {
                        _ = other.RenameFile("cited.md", "renamed.md");
                    }
                    WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                        [new WorkspaceViewModel.FeedRename("cited.md", "renamed.md", baseline, OldIsGone: true, ToHash: baseline)]);
                    Assert.Equal([0], moved.MovedTabs);
                }
                else
                {
                    _ = session.RenameFile("cited.md", "renamed.md");
                    workspace.RetargetPath("cited.md", "renamed.md");
                }
                Assert.Equal("renamed.md", firstPane.Path);
                Assert.Equal("renamed.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("renamed.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's fourth round: two tabs name one
    /// path and are different notes (another session moved other.md away,
    /// this window renamed cited.md into the freed name), and the press is
    /// parked on the cited note's tab after that rename. The reader closes
    /// that tab, so the other note's tab, on the same path, takes the leaf
    /// over. That tab is not the same note, so it does not take the press
    /// over: when the feed then moves it, the press stays behind and the
    /// sync drops it, as on main.</summary>
    [Fact]
    public void ADeferredSummaryIsNotTakenOverByAnotherNotesTabWhenItsOwnTabCloses()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("other.md");
            WorkspaceTabViewModel first = workspace.ActiveGroup.ActiveTab!;
            string firstBaseline = first.SavedContentHash!;
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                {
                    _ = other.RenameFile("other.md", "moved.md");
                }
                workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
                WorkspaceTabViewModel cited = workspace.ActiveGroup.ActiveTab!;
                held.WaitUntilEntered();
                _ = session.RenameFile("cited.md", "other.md");
                workspace.RetargetPath("cited.md", "other.md");
                Assert.Equal("other.md", first.Path);
                Assert.Equal("other.md", cited.Path);
                Assert.True(workspace.Citations.IsLoading);

                // The press is parked on the cited note's tab, after the rename.
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                // That tab closes; the other note's tab takes the leaf over
                // on the same path, and WB-23 keeps the press.
                workspace.CloseActiveTabCommand.Execute(null);
                Assert.Same(first, workspace.ActiveGroup.ActiveTab);
                Assert.Equal("other.md", workspace.Citations.Path);

                WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                    [new WorkspaceViewModel.FeedRename("other.md", "moved.md", firstBaseline, OldIsGone: true, ToHash: firstBaseline)]);
                Assert.Equal([0], moved.MovedTabs);
                Assert.Equal("moved.md", first.Path);
                Assert.Equal("moved.md", workspace.Citations.Path);
                Assert.Equal(0, workspace.Citations.RowsPublishedSubscriberCountForTests);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("moved.md", workspace.Citations.Path);
            Assert.True(
                workspace.CitationSummary is null,
                $"the sheet opened with {workspace.CitationSummary?.Total} citations, the other note's");
            Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's fifth round: a handoff needs the
    /// same saved version proved, file identity included. Here the tab that
    /// takes the leaf over holds the same bytes but no file identity (as a
    /// tab restored from a hot-exit entry without one does, or any tab on a
    /// volume that gives none), so it does not take the press over, and the
    /// later rename drops the press, as on main.</summary>
    [Fact]
    public void ADeferredSummaryIsNotHandedToATabWhoseFileIdentityIsUnknown()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                WorkspaceTabViewModel firstPane = workspace.ActiveGroup.ActiveTab!;
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                Assert.NotNull(firstPane.FileIdentity);
                workspace.SplitRightCommand.Execute(null);
                Assert.NotSame(firstPane, workspace.ActiveGroup.ActiveTab);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                // The first pane keeps the same bytes and baseline, and loses
                // its file identity.
                firstPane.AdoptHotExitEntry(
                    firstPane.Text, firstPane.SavedContentHash, baselineFileIdentity: null, externallyStale: false);
                Assert.Null(firstPane.FileIdentity);

                workspace.CloseActiveTabCommand.Execute(null);
                Assert.Same(firstPane, workspace.ActiveGroup.ActiveTab);
                Assert.Equal("cited.md", workspace.Citations.Path);

                _ = session.RenameFile("cited.md", "renamed.md");
                workspace.RetargetPath("cited.md", "renamed.md");
                Assert.Equal("renamed.md", workspace.Citations.Path);
                Assert.Equal(0, workspace.Citations.RowsPublishedSubscriberCountForTests);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Null(workspace.CitationSummary);
            Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1955, red team F4): the note is saved while the
    /// citations leaf loads, and the save's bytes land while its index commit
    /// fails. Core reports that save without the file's identity, the tab kept
    /// none, and the split pane opened on the note took the same state, so
    /// CB-11's same-note proof failed: the press parked in the split pane was
    /// not handed to the first pane when the split closed, and the later rename
    /// dropped it. The landed save keeps the identity of the bytes it wrote, so
    /// the press passes to the first pane and follows the rename, as after any
    /// save.</summary>
    [Fact]
    public void ADeferredSummaryKeptThroughASplitPaneCloseAfterASaveThatLandedUnindexedFollowsALaterRename()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            using IDisposable envLock = EnvFaultLock.Acquire();
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                WorkspaceTabViewModel firstPane = workspace.ActiveGroup.ActiveTab!;
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);

                // The save lands and the index rolls back.
                firstPane.Text += "\nEdited while the citations load.\n";
                Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", "cited.md");
                try
                {
                    Assert.True(firstPane.Save(), "the landed save reported a failure");
                }
                finally
                {
                    Environment.SetEnvironmentVariable("SLATE_TEST_FAULT_AFTER_WRITE", null);
                }
                Assert.False(firstPane.IsDirty, "the landed save left the tab dirty");

                workspace.SplitRightCommand.Execute(null);
                Assert.NotSame(firstPane, workspace.ActiveGroup.ActiveTab);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                // The split's own pane closes; the first pane, on the same
                // note, takes over, and the press is kept.
                workspace.CloseActiveTabCommand.Execute(null);
                Assert.Same(firstPane, workspace.ActiveGroup.ActiveTab);
                Assert.Equal("cited.md", workspace.Citations.Path);

                _ = session.RenameFile("cited.md", "renamed.md");
                workspace.RetargetPath("cited.md", "renamed.md");
                Assert.Equal("renamed.md", firstPane.Path);
                Assert.Equal("renamed.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("renamed.md", workspace.Citations.Path);
            Assert.True(
                workspace.CitationSummary is not null,
                "the press was dropped: the first pane was not proved to hold the split's note");
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's fifth round: another session
    /// moves the open note away and moves a different note into its path,
    /// and before this window's rescan the reader renames that path here.
    /// The rename moves the other note's file, and the open tab is moved
    /// with it, as on main. The press does not follow: the file the rename
    /// moved is not the version the press's tab holds, so the sync drops
    /// the press, as on main.</summary>
    [Fact]
    public void ADeferredSummaryDoesNotFollowItsTabOntoAnotherNotesFile()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                {
                    _ = other.RenameFile("cited.md", "away.md");
                    _ = other.RenameFile("other.md", "cited.md");
                }
                _ = session.RenameFile("cited.md", "renamed.md");
                workspace.RetargetPath("cited.md", "renamed.md");
                Assert.Equal("renamed.md", tab.Path);
                Assert.Equal("renamed.md", workspace.Citations.Path);
                Assert.Equal(0, workspace.Citations.RowsPublishedSubscriberCountForTests);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.True(
                workspace.CitationSummary is null,
                $"the sheet opened with {workspace.CitationSummary?.Total} citations, the other note's");
            Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714), from Codex's sixth round: the change feed
    /// moves a tab whose saved baseline is the record's hash, or whose stale
    /// mark is. Here another session replaced the open note's file with a
    /// different note at the same path, the tab was marked stale against
    /// that note, and the other session then renamed it: the feed moves the
    /// tab by its stale mark, as on main. The press does not go with it,
    /// because the moved file is not the version the press's tab holds, and
    /// the sync drops it, as on main.</summary>
    [Fact]
    public void ADeferredSummaryDoesNotFollowATabTheFeedMovesByItsStaleMark()
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
                string baseline = tab.SavedContentHash!;
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                string replacement;
                using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                {
                    other.DeleteFile("cited.md");
                    _ = other.CreateExclusive("cited.md", "# Other\n\nOnly one citation [@filler7] here.\n");
                    using var cancel = new CancelToken();
                    replacement = other.IndexedContentHashes(["cited.md"], cancel)[0]!;
                    Assert.NotEqual(baseline, replacement);

                    // This window learns the file changed and marks the tab
                    // stale against it.
                    tab.RefreshExternalStaleness();
                    Assert.Equal(replacement, tab.StaleAgainstHash);

                    _ = other.RenameFile("cited.md", "c.md");
                }
                WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                    [new WorkspaceViewModel.FeedRename("cited.md", "c.md", replacement, OldIsGone: true, ToHash: replacement)]);
                Assert.Equal([0], moved.MovedTabs);
                Assert.Equal("c.md", tab.Path);
                Assert.Equal("c.md", workspace.Citations.Path);
                Assert.Equal(0, workspace.Citations.RowsPublishedSubscriberCountForTests);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.True(
                workspace.CitationSummary is null,
                $"the sheet opened with {workspace.CitationSummary?.Total} citations, the other note's");
            Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>CB-11 (#1714): a press parked on a re-seated note (a missing
    /// Ghost.md whose file is back as ghost.md) still follows a rename of its
    /// tab. Plan 47 CB-46 (#1989): the re-seat moves the leaf with the tab,
    /// so the press is parked under the new spelling. Volume-probed, as the
    /// re-seat's own facts are: the two spellings are one file only where
    /// the volume folds case.</summary>
    [Fact]
    public void ADeferredSummaryOnAReseatedNoteStillFollowsARename()
    {
        File.WriteAllText(Path.Combine(_fixture.Root, "Probe.md"), "p");
        bool aliasing = File.Exists(Path.Combine(_fixture.Root, "probe.md"));
        File.Delete(Path.Combine(_fixture.Root, "Probe.md"));
        if (!aliasing)
        {
            return;
        }

        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                // A tab on a note that is gone, its citations still loading.
                workspace.OpenPath("Ghost.md");
                WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
                workspace.InvalidatePath("Ghost.md");
                Assert.True(tab.IsMissingFromDisk);
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);

                // The note comes back under another spelling, and the re-seat
                // moves the tab and the leaf to it.
                _ = session.CreateExclusive(
                    "ghost.md", "# Ghost\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
                workspace.ReseatMissingTabs();
                Assert.Equal("ghost.md", tab.Path);
                Assert.False(tab.IsMissingFromDisk);
                Assert.Equal("ghost.md", workspace.Citations.Path);

                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                _ = session.RenameFile("ghost.md", "g2.md");
                workspace.RetargetPath("ghost.md", "g2.md");
                Assert.Equal("g2.md", tab.Path);
                Assert.Equal("g2.md", workspace.Citations.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal("g2.md", workspace.Citations.Path);
            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989): whether the fixture's volume folds
    /// case, so Ghost.md and ghost.md are one file. The re-seat's facts run
    /// only there.</summary>
    private bool VolumeFoldsCase()
    {
        File.WriteAllText(Path.Combine(_fixture.Root, "Probe.md"), "p");
        bool aliasing = File.Exists(Path.Combine(_fixture.Root, "probe.md"));
        File.Delete(Path.Combine(_fixture.Root, "Probe.md"));
        return aliasing;
    }

    /// <summary>Plan 47 CB-46 (#1989): a re-seat that respells the active
    /// tab moves the side leaves with it: the right pane's, the citations
    /// leaf, the Connections leaf's root and the history list. It says
    /// nothing, and the sync after it is the same-path no-op, which says
    /// nothing either. The note's counts were never said under the old
    /// spelling, which the index never held, so the next load that
    /// announces one says each: the citations leaf's next refresh, the
    /// outline's next note change onto the note. Volume-probed, as the
    /// re-seat's own facts are.</summary>
    [Fact]
    public void AReseatThatRespellsTheActiveTabMovesThePanels()
    {
        if (!VolumeFoldsCase())
        {
            return;
        }

        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("Ghost.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            workspace.InvalidatePath("Ghost.md");
            Assert.True(tab.IsMissingFromDisk);
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            _ = session.CreateExclusive(
                "ghost.md", "# Ghost\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
            announced.Clear();

            workspace.ReseatMissingTabs();
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            PumpedDispatcher.PumpUntilDrained(workspace.Panels.DrainForTests());

            Assert.Equal("ghost.md", tab.Path);
            Assert.Equal("ghost.md", workspace.Panels.NotePath);
            Assert.Equal("ghost.md", workspace.Citations.Path);
            Assert.Equal("ghost.md", workspace.Connections.Root);
            Assert.Equal("ghost.md", workspace.History.Path);
            Assert.Equal(2, workspace.Citations.Rows.Count);
            Assert.Empty(announced.OfType<A11yEvent.CitationsCount>());
            Assert.Empty(announced.OfType<A11yEvent.OutlineCount>());

            workspace.SyncPanels();
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            PumpedDispatcher.PumpUntilDrained(workspace.Panels.DrainForTests());
            Assert.Empty(announced.OfType<A11yEvent.CitationsCount>());
            Assert.Empty(announced.OfType<A11yEvent.OutlineCount>());

            workspace.Citations.Refresh();
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Equal(2u, Assert.Single(announced.OfType<A11yEvent.CitationsCount>()).Count);

            // The outline count was never said either: it is said when the
            // reader comes back to the note through no note.
            workspace.Panels.NoteChanged(null);
            workspace.Panels.NoteChanged("ghost.md");
            PumpedDispatcher.PumpUntilDrained(workspace.Panels.DrainForTests());
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Single(announced.OfType<A11yEvent.OutlineCount>());
        }, TimeSpan.FromSeconds(60), "The re-seat panels fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989): reborn.md as it is first written: two
    /// headings, an open task, a link and a citation.</summary>
    private const string FirstLife =
        "# First life\n\n## Old part\n\n- [ ] Old task\n\nSee [[other]] and [@knuth1984].\n";

    /// <summary>Plan 47 CB-46 (#1989): reborn.md as it comes back with other
    /// content: one heading, two open tasks, another link and another
    /// citation.</summary>
    private const string SecondLife =
        "# Second life\n\n- [ ] Fresh task\n- [ ] Second fresh task\n\nSee [[cited]] and [@filler7].\n";

    /// <summary>Plan 47 CB-46 (#1989): reborn.md, written as
    /// <see cref="FirstLife"/>, is opened, its side lists load, and
    /// <paramref name="beforeTheDelete"/> runs; then it is deleted, its tab is
    /// marked missing, and it is created again under the same spelling as
    /// <paramref name="text"/>. Returns the tab, missing with its file
    /// back.</summary>
    private static WorkspaceTabViewModel OpenThenCreateAgain(
        VaultSession session, WorkspaceViewModel workspace, string text, Action? beforeTheDelete = null)
    {
        _ = session.CreateExclusive("reborn.md", FirstLife);
        workspace.OpenPath("reborn.md");
        WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => workspace.Panels.Outline.Count == 2
                    && workspace.Panels.OpenTasks.Count == 1
                    && workspace.Panels.OutgoingLinks.Count == 1
                    && workspace.Citations.Rows.Count == 1
                    && !workspace.Panels.IsLoadingOutline
                    && !workspace.Panels.IsLoadingLinks
                    && !workspace.Citations.IsLoading
                    && !workspace.History.IsLoading),
            "premise: the note's side lists never loaded");
        beforeTheDelete?.Invoke();
        session.DeleteFile("reborn.md");
        workspace.InvalidatePath("reborn.md");
        Assert.True(tab.IsMissingFromDisk);
        _ = session.CreateExclusive("reborn.md", text);
        return tab;
    }

    /// <summary>Plan 47 CB-46 (#1989): a note deleted and created again under
    /// its own spelling with other content. The re-seat finds the file back
    /// and the side leaves read the note again in place. The citations read
    /// is held before its query, and while it is held the leaf keeps the old
    /// row; once the reads land, the outline, the tasks, the citations and
    /// the links show the note as it came back, the history list loads once,
    /// and no count is said.</summary>
    [Fact]
    public void AReseatThatFindsANoteBackWithOtherContentReadsItsSideLeavesAgain()
    {
        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            WorkspaceTabViewModel tab = OpenThenCreateAgain(session, workspace, SecondLife);
            RightPanePanelsViewModel panels = workspace.Panels;
            int loads = 0;
            workspace.History.LoadInterleaveForTests = () => Interlocked.Increment(ref loads);
            announced.Clear();
            using var held = new HeldWork(hook => workspace.Citations.ReadHookForTests = hook, Parks.Bound);
            try
            {
                workspace.ReseatMissingTabs();
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the re-seat's citations read never reached its hold");
                Assert.False(tab.IsMissingFromDisk);
                Assert.True(workspace.Citations.IsLoading);
                Assert.Single(workspace.Citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "knuth1984"));
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            PumpedDispatcher.PumpUntilDrained(panels.WhenPublishedAsync());
            PumpedDispatcher.PumpUntilDrained(workspace.History.WhenPublishedAsync());
            held.AssertHeldUntilReleased();

            Assert.Equal("Second life", Assert.Single(panels.Outline).Text);
            Assert.Equal(2, panels.OpenTasks.Count);
            Assert.StartsWith("Fresh task", panels.OpenTasks[0].Task.Text, StringComparison.Ordinal);
            Assert.Equal("cited", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
            Assert.Single(workspace.Citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "filler7"));
            Assert.Single(workspace.Citations.Rows);
            Assert.Equal(1, Volatile.Read(ref loads));
            Assert.Empty(announced.OfType<A11yEvent.OutlineCount>());
            Assert.Empty(announced.OfType<A11yEvent.CitationsCount>());
        }, TimeSpan.FromSeconds(60), "The same-spelling re-seat fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989): a note deleted and created again under
    /// its own spelling with the same content, with one of its versions
    /// picked for a compare before the delete. The re-seat's follow reads the
    /// note again over the rows the leaves show. The outline read is held
    /// before its query, and while it is held the outline keeps its rows;
    /// once the reads land, the reader's outline row and citation row are the
    /// same rows, so keys on them stay, the version stays picked, every list
    /// holds what it held, and nothing is said.</summary>
    [Fact]
    public void AReseatThatFindsANoteBackUnchangedKeepsTheReadersRowAndSaysNothing()
    {
        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            HistoryViewModel history = workspace.History;
            uint picked = uint.MaxValue;
            WorkspaceTabViewModel tab = OpenThenCreateAgain(session, workspace, FirstLife, () =>
            {
                picked = history.DayGroups.SelectMany(group => group.Rows).First().PositionFromTail;
                history.ToggleCompareSelection(picked);
            });
            RightPanePanelsViewModel panels = workspace.Panels;
            OutlineRowViewModel reader = panels.Outline[1];
            CitationRowViewModel citationRow = Assert.Single(workspace.Citations.Rows);
            Assert.Equal(picked, Assert.Single(history.CompareSelectionForTests));
            announced.Clear();
            using var held = new HeldWork(hook => panels.OutlineReadHookForTests = hook, Parks.Bound);
            try
            {
                workspace.ReseatMissingTabs();
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the re-seat's outline read never reached its hold");
                Assert.False(tab.IsMissingFromDisk);
                Assert.True(panels.IsLoadingOutline);
                Assert.Same(reader, panels.Outline[1]);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            PumpedDispatcher.PumpUntilDrained(panels.WhenPublishedAsync());
            PumpedDispatcher.PumpUntilDrained(history.WhenPublishedAsync());
            held.AssertHeldUntilReleased();

            Assert.False(panels.IsLoadingOutline);
            Assert.Equal(2, panels.Outline.Count);
            Assert.Same(reader, panels.Outline[1]);
            Assert.Single(panels.OpenTasks);
            Assert.Single(panels.OutgoingLinks);
            Assert.Same(citationRow, Assert.Single(workspace.Citations.Rows));
            Assert.Equal(picked, Assert.Single(history.CompareSelectionForTests));
            Assert.Empty(announced);
        }, TimeSpan.FromSeconds(60), "The unchanged re-seat fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989), the press half: a Ctrl+Shift+J
    /// parked while the leaf loads a missing note goes with its tab
    /// through the re-seat that respells it, the sync after the re-seat
    /// keeps it, and the leaf's load under the new spelling answers it
    /// once, with the note's counts in the sheet's sentence.
    /// Volume-probed.</summary>
    [Fact]
    public void ADeferredSummaryParkedBeforeAReseatIsAnsweredUnderTheNewSpelling()
    {
        if (!VolumeFoldsCase())
        {
            return;
        }

        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook, Parks.Bound);

            try
            {
                // A tab on a note that is gone, its citations still loading,
                // and the press parked under the leaf's spelling.
                workspace.OpenPath("Ghost.md");
                WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
                workspace.InvalidatePath("Ghost.md");
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);
                int parked = workspace.Citations.RowsPublishedSubscriberCountForTests;

                // The note comes back under another spelling; the re-seat
                // moves the tab, and a sync follows it.
                _ = session.CreateExclusive(
                    "ghost.md", "# Ghost\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
                workspace.ReseatMissingTabs();
                workspace.SyncPanels();
                Assert.Equal("ghost.md", tab.Path);
                Assert.Equal("ghost.md", workspace.Citations.Path);
                Assert.Equal(parked, workspace.Citations.RowsPublishedSubscriberCountForTests);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.NotNull(workspace.CitationSummary);
            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989): the citation count is said once per
    /// note, and a re-seat does not make it twice. The note leaves under its
    /// spelling and comes back as Cited.md; the re-seat moves the tab and
    /// the leaf, which keeps its rows until the new spelling's publish
    /// replaces them, and neither the sync after it nor a refresh says the
    /// count the open said. Core renames move the file out and back, so the
    /// index holds the note under the new spelling. Volume-probed.</summary>
    [Fact]
    public void AReseatDoesNotSayTheCitationCountAgain()
    {
        if (!VolumeFoldsCase())
        {
            return;
        }

        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            workspace.OpenPath("cited.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Single(announced.OfType<A11yEvent.CitationsCount>());
            _ = session.RenameFile("cited.md", "parked.md");
            workspace.InvalidatePath("cited.md");
            _ = session.RenameFile("parked.md", "Cited.md");
            var rowsAtPublishing = new List<int>();
            workspace.Citations.RowsPublishing += (_, _) => rowsAtPublishing.Add(workspace.Citations.Rows.Count);

            workspace.ReseatMissingTabs();
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            workspace.SyncPanels();
            workspace.Citations.Refresh();
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));

            Assert.Single(announced.OfType<A11yEvent.CitationsCount>());
            Assert.Equal(2, rowsAtPublishing[0]);
            Assert.Equal("Cited.md", tab.Path);
            Assert.Equal("Cited.md", workspace.Citations.Path);
            Assert.Equal(2, workspace.Citations.Rows.Count);
        }, TimeSpan.FromSeconds(60), "The re-seat count fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989): a note that leaves the disk keeps
    /// its citation rows until a re-seat follows it, with a save's read
    /// still out. The read is held before its query; the note is deleted
    /// and its tab marked missing; then the read goes on and meets no
    /// note, and nothing of it is published: the rows stay, the reader's
    /// row is the same row, the leaf is not left loading, and the count
    /// the open said is not said again.</summary>
    [Fact]
    public void ACitationsReadOutWhenTheNoteLeavesTheDiskKeepsTheRows()
    {
        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("cited.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Equal(2, workspace.Citations.Rows.Count);
            CitationRowViewModel reader = workspace.Citations.Rows[1];
            using var held = new HeldWork(hook => workspace.Citations.ReadHookForTests = hook, Parks.Bound);
            try
            {
                tab.Text += "\nMore.\n";
                workspace.SaveActiveCommand.Execute(null);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the save's citations read never reached its hold");
                Assert.True(workspace.Citations.IsLoading);
                session.DeleteFile("cited.md");
                workspace.InvalidatePath("cited.md");
                Assert.True(tab.IsMissingFromDisk);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal(2, workspace.Citations.Rows.Count);
            Assert.Same(reader, workspace.Citations.Rows[1]);
            Assert.False(workspace.Citations.IsLoading);
            Assert.Null(workspace.Citations.LoadError);
            Assert.Single(announced.OfType<A11yEvent.CitationsCount>());
        }, TimeSpan.FromSeconds(60), "The citations read fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989), the press half: a Ctrl+Shift+J
    /// parked on a save's citations read, held before its query, while
    /// the note leaves the disk. The read is retired, so the press is
    /// answered from the rows the leaf keeps, once, after the missing
    /// line, and the read that goes on afterwards answers nothing.</summary>
    [Fact]
    public void ASummaryPressParkedOnAReadOutWhenTheNoteLeavesTheDiskIsAnsweredFromTheKeptRows()
    {
        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("cited.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Equal(2, workspace.Citations.Rows.Count);
            using var held = new HeldWork(hook => workspace.Citations.ReadHookForTests = hook, Parks.Bound);
            try
            {
                tab.Text += "\nMore.\n";
                workspace.SaveActiveCommand.Execute(null);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the save's citations read never reached its hold");
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);
                announced.Clear();

                session.DeleteFile("cited.md");
                workspace.InvalidatePath("cited.md");
                Assert.True(tab.IsMissingFromDisk);
                Assert.NotNull(workspace.CitationSummary);
                Assert.Equal(2, workspace.CitationSummary!.Total);
                int missing = announced.FindIndex(item => item is A11yEvent.HostComposed);
                int sheet = announced.FindIndex(item => item is A11yEvent.CitationSummaryShown);
                Assert.True(missing >= 0 && sheet > missing, string.Join("\n", announced));
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal(2, workspace.CitationSummary!.Total);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.Equal(0, workspace.Citations.RowsPublishedSubscriberCountForTests);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The parked press fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989), the rescan's route: a Ctrl+Shift+J
    /// parked on a save's citations read, held before its query, while
    /// the note is deleted outside Slate and a rescan finds it gone. The
    /// rescan's invalidation retires the read and answers the press from
    /// the rows the leaf keeps, once, so nothing is left armed: a sync on
    /// the same note after the sheet is closed opens nothing.</summary>
    [Fact]
    public void ASummaryPressParkedOnAReadOutWhenARescanFindsTheNoteGoneIsAnsweredOnce()
    {
        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("cited.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Equal(2, workspace.Citations.Rows.Count);
            using var held = new HeldWork(hook => workspace.Citations.ReadHookForTests = hook, Parks.Bound);
            Task<WorkspaceViewModel.RescanDocumentsOutcome> resync;
            try
            {
                tab.Text += "\nMore.\n";
                workspace.SaveActiveCommand.Execute(null);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the save's citations read never reached its hold");
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);
                announced.Clear();

                // Deleted outside Slate: the rescan's index has no row for
                // the note and the disk no file.
                File.Delete(Path.Combine(_fixture.Root, "cited.md"));
                resync = workspace.ReSyncOpenDocumentsAsync(
                    new Dictionary<string, WorkspaceViewModel.IndexedPath>(StringComparer.Ordinal)
                    {
                        ["cited.md"] = new(null, OnDisk: false),
                    },
                    _ => Task.FromResult<WorkspaceViewModel.RescanRead?>(null),
                    _ => Task.FromResult<IReadOnlyDictionary<string, WorkspaceViewModel.ReseatProbe>>(
                        new Dictionary<string, WorkspaceViewModel.ReseatProbe>(StringComparer.Ordinal)),
                    CancellationToken.None);
                Assert.True(tab.IsMissingFromDisk);
                Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
                Assert.NotNull(workspace.CitationSummary);
                Assert.Equal(2, workspace.CitationSummary!.Total);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(resync);
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            workspace.CloseCitationSummaryCommand.Execute(null);
            workspace.SyncPanels();
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));

            Assert.Null(workspace.CitationSummary);
            Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.Equal(0, workspace.Citations.RowsPublishedSubscriberCountForTests);
            Assert.Equal(2, workspace.Citations.Rows.Count);
            _ = Assert.Single(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The rescan press fixture timed out.");
    }

    /// <summary>Plan 47 CB-46 (#1989), the reopen's route: a note open in
    /// one tab, its second tab closed, and a save's citations read held
    /// before its query while the note is deleted. Reopening the closed
    /// tab finds the note gone and marks both tabs missing; the read is
    /// retired, so when it goes on nothing of it is published: the rows
    /// stay, the reader's row is the same row, and the leaf is not left
    /// loading.</summary>
    [Fact]
    public void ACitationsReadOutWhenAReopenFindsTheNoteGoneKeepsTheRows()
    {
        StaThread.RunPumped(() =>
        {
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            workspace.OpenPath("cited.md");
            WorkspaceTabViewModel tab = workspace.ActiveGroup.ActiveTab!;
            workspace.DuplicateTabCommand.Execute(null);
            WorkspaceTabViewModel second = workspace.ActiveGroup.ActiveTab!;
            Assert.NotSame(tab, second);
            workspace.CloseTabCommand.Execute(second);
            Assert.Same(tab, workspace.ActiveGroup.ActiveTab);
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            Assert.Equal(2, workspace.Citations.Rows.Count);
            CitationRowViewModel reader = workspace.Citations.Rows[1];
            using var held = new HeldWork(hook => workspace.Citations.ReadHookForTests = hook, Parks.Bound);
            try
            {
                tab.Text += "\nMore.\n";
                workspace.SaveActiveCommand.Execute(null);
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => held.Entered),
                    "the save's citations read never reached its hold");
                Assert.True(workspace.Citations.IsLoading);
                session.DeleteFile("cited.md");
                workspace.ReopenClosedTabCommand.Execute(null);
                Assert.True(tab.IsMissingFromDisk);
                Assert.Equal("cited.md", workspace.Citations.Path);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Equal(2, workspace.Citations.Rows.Count);
            Assert.Same(reader, workspace.Citations.Rows[1]);
            Assert.False(workspace.Citations.IsLoading);
            Assert.Null(workspace.Citations.LoadError);
        }, TimeSpan.FromSeconds(60), "The reopen fixture timed out.");
    }

    /// <summary>CB-11 (#1714), the route the reader takes: a vault opened
    /// through the lifecycle, its listener attached, and the Files tree's
    /// own rename of the note whose citations are still loading. The
    /// sidebar retargets the workspace from core's report, the listener's
    /// Renamed event retargets it a second time and runs the re-seat and
    /// the dependents, and the tree's refresh selects the renamed row. The
    /// press outlives all of it and is answered once, with the renamed
    /// note's counts in the sheet's sentence, which says the leaf's count
    /// for it (CB-46).</summary>
    [Fact]
    public void ADeferredSummaryFollowsItsNoteThroughTheFilesTreesRename()
    {
        using var host = new PumpedSaveReentrancyTests.Host();
        WorkspaceViewModel workspace = host.Workspace;
        _ = host.Lifecycle.SessionForTests!.CreateExclusive(
            "cited.md", "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
        host.Settle();
        FilesSidebarViewModel sidebar = host.Lifecycle.FileSidebar!;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => sidebar.RootNodes.Any(node => node.Path == "cited.md")),
            "the Files tree never listed the new note");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !workspace.Citations.IsLoading),
            "the fixture's own citation loads never landed");

        // The hold spans the rename, the listener and two settles, so it
        // takes a bound wider than the default ten seconds.
        // Its worker arrives only after the note's first open in a new tab, so it gets 60 s to arrive.
        using var held = new HeldWork(
            hook => workspace.Citations.InterleaveForTests = hook,
            TimeSpan.FromSeconds(60),
            arrival: TimeSpan.FromSeconds(60));
        int renameSaid;
        try
        {
            // A tab of its own: the fixture's active tab is dirty.
            workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
            WorkspaceTabViewModel cited = workspace.ActiveGroup.ActiveTab!;
            held.WaitUntilEntered();
            Assert.True(workspace.Citations.IsLoading);
            workspace.OpenCitationSummary();
            Assert.Null(workspace.CitationSummary);

            sidebar.SelectedNode = sidebar.RootNodes.Single(node => node.Path == "cited.md");
            Assert.Same(cited, workspace.ActiveGroup.ActiveTab);
            sidebar.MutationName = "renamed.md";
            int changesBefore = host.Lifecycle.FileChangesHandledForTests;
            renameSaid = host.Announced.Count;
            Assert.True(sidebar.TryRenameSelected(), sidebar.Status);
            Assert.Equal("renamed.md", cited.Path);

            // The listener's Renamed event runs its effects, and the tree's
            // refresh lands, while the load is still held.
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.Lifecycle.FileChangesHandledForTests > changesBefore),
                "the listener never handled the rename");
            host.Settle();
            Assert.Same(cited, workspace.ActiveGroup.ActiveTab);
            Assert.Equal("renamed.md", workspace.Citations.Path);
            Assert.True(workspace.Citations.IsLoading);
            Assert.Null(workspace.CitationSummary);
        }
        finally
        {
            held.Release();
        }
        host.Settle();
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
        held.AssertHeldUntilReleased();

        Assert.True(host.Faults.Count == 0, string.Join("\n---\n", host.Faults));
        Assert.Equal("renamed.md", workspace.Citations.Path);
        Assert.NotNull(workspace.CitationSummary);
        Assert.Equal(2, workspace.CitationSummary!.Total);
        Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);

        // What the reader hears from the rename on: its own sentence, then
        // the leaves' counts for the new path, the citations leaf's left to
        // the sheet's sentence, which carries it, said once (CB-46: NVDA cut
        // the leaf's count under the sheet's High line).
        A11yEvent[] said = [.. host.Announced.Skip(renameSaid).Select(item => item.Event)];
        string heard = string.Join("\n", said.Select(item => item.ToString()));
        Assert.True(said.Length > 0, "nothing was said after the rename");
        Assert.Equal(new A11yEvent.HostComposed("Renamed cited.md to renamed.md.", A11yPriority.Medium), said[0]);
        Assert.False(said.Any(item => item is A11yEvent.CitationsCount), heard);
        Assert.Equal(
            new A11yEvent.CitationSummaryShown(2, 2),
            Assert.Single(said, item => item is A11yEvent.CitationSummaryShown));
    }

    /// <summary>CB-11 (#1714), the Files tree's undo: the press is parked on
    /// a note the tree renamed, and the tree's undo puts the note back under
    /// its first name. The undo retargets the workspace through the same
    /// hook as the rename, so the press follows the note back.</summary>
    [Fact]
    public void ADeferredSummaryFollowsItsNoteThroughTheFilesTreesUndo()
    {
        using var host = new PumpedSaveReentrancyTests.Host();
        WorkspaceViewModel workspace = host.Workspace;
        _ = host.Lifecycle.SessionForTests!.CreateExclusive(
            "cited.md", "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
        host.Settle();
        FilesSidebarViewModel sidebar = host.Lifecycle.FileSidebar!;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => sidebar.RootNodes.Any(node => node.Path == "cited.md")),
            "the Files tree never listed the new note");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !workspace.Citations.IsLoading),
            "the fixture's own citation loads never landed");

        // The rename the undo will take back, made and settled before the
        // load is held.
        workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
        WorkspaceTabViewModel cited = workspace.ActiveGroup.ActiveTab!;
        sidebar.SelectedNode = sidebar.RootNodes.Single(node => node.Path == "cited.md");
        sidebar.MutationName = "renamed.md";
        int changesBefore = host.Lifecycle.FileChangesHandledForTests;
        Assert.True(sidebar.TryRenameSelected(), sidebar.Status);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Lifecycle.FileChangesHandledForTests > changesBefore),
            "the listener never handled the rename");
        host.Settle();
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
        workspace.ActiveGroup.ActiveTab = host.S;
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));

        // Its worker arrives on a switch back to a tab already open and settled, so the default arrival limit covers it.
        using var held = new HeldWork(
            hook => workspace.Citations.InterleaveForTests = hook, TimeSpan.FromSeconds(60));
        int undoSaid;
        try
        {
            // Back on the renamed note, its citations loading again.
            workspace.ActiveGroup.ActiveTab = cited;
            held.WaitUntilEntered();
            Assert.Equal("renamed.md", workspace.Citations.Path);
            workspace.OpenCitationSummary();
            Assert.Null(workspace.CitationSummary);

            changesBefore = host.Lifecycle.FileChangesHandledForTests;
            undoSaid = host.Announced.Count;
            sidebar.UndoStructural();
            Assert.Equal("cited.md", cited.Path);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.Lifecycle.FileChangesHandledForTests > changesBefore),
                "the listener never handled the undo");
            host.Settle();
            Assert.Same(cited, workspace.ActiveGroup.ActiveTab);
            Assert.Equal("cited.md", workspace.Citations.Path);
            Assert.Null(workspace.CitationSummary);
        }
        finally
        {
            held.Release();
        }
        host.Settle();
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
        held.AssertHeldUntilReleased();

        Assert.True(host.Faults.Count == 0, string.Join("\n---\n", host.Faults));
        Assert.Equal("cited.md", workspace.Citations.Path);
        Assert.NotNull(workspace.CitationSummary);
        Assert.Equal(2, workspace.CitationSummary!.Total);
        Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);
        // The sheet's sentence carries the leaf's count, so the leaf's is not
        // said with it (CB-46).
        A11yEvent[] said = [.. host.Announced.Skip(undoSaid).Select(item => item.Event)];
        string heard = string.Join("\n", said.Select(item => item.ToString()));
        Assert.False(said.Any(item => item is A11yEvent.CitationsCount), heard);
        Assert.Equal(
            new A11yEvent.CitationSummaryShown(2, 2),
            Assert.Single(said, item => item is A11yEvent.CitationSummaryShown));
    }

    /// <summary>CB-11 (#1714), another session's rename through the
    /// lifecycle: another Slate session renames the note while its press is
    /// parked, and an explicit Refresh applies the change feed, which moves
    /// the tab. The press follows it, and is answered after the refresh's
    /// own sentence, in the sheet's sentence, which carries the leaf's
    /// count (CB-46).</summary>
    [Fact]
    public void ADeferredSummaryFollowsItsNoteThroughAnotherSessionsRenameAppliedByARefresh()
    {
        using var host = new PumpedSaveReentrancyTests.Host();
        WorkspaceViewModel workspace = host.Workspace;
        _ = host.Lifecycle.SessionForTests!.CreateExclusive(
            "cited.md", "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
        host.Settle();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !workspace.Citations.IsLoading),
            "the fixture's own citation loads never landed");

        // Its worker arrives only after the note's first open in a new tab, so it gets 60 s to arrive.
        using var held = new HeldWork(
            hook => workspace.Citations.InterleaveForTests = hook,
            TimeSpan.FromSeconds(60),
            arrival: TimeSpan.FromSeconds(60));
        int refreshSaid;
        try
        {
            workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
            WorkspaceTabViewModel cited = workspace.ActiveGroup.ActiveTab!;
            held.WaitUntilEntered();
            Assert.True(workspace.Citations.IsLoading);
            workspace.OpenCitationSummary();
            Assert.Null(workspace.CitationSummary);

            using (VaultSession other = VaultSession.OpenFilesystem(host.Root))
            {
                _ = other.RenameFile("cited.md", "renamed.md");
            }
            refreshSaid = host.Announced.Count;
            Task refresh = host.Lifecycle.RescanAsync(RescanReason.Explicit);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => refresh.IsCompleted),
                "the refresh never finished");
            Assert.Equal("renamed.md", cited.Path);
            Assert.Same(cited, workspace.ActiveGroup.ActiveTab);
            Assert.Equal("renamed.md", workspace.Citations.Path);
            Assert.Null(workspace.CitationSummary);
        }
        finally
        {
            held.Release();
        }
        host.Settle();
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
        held.AssertHeldUntilReleased();

        Assert.True(host.Faults.Count == 0, string.Join("\n---\n", host.Faults));
        Assert.Equal("renamed.md", workspace.Citations.Path);
        Assert.NotNull(workspace.CitationSummary);
        Assert.Equal(2, workspace.CitationSummary!.Total);
        Assert.Equal(1, workspace.OpenSummaryWhenPublishedInvokedForTests);

        // The refresh's own sentence before the sheet's, each said once, and
        // the citations leaf's count left to the sheet's sentence (CB-46).
        A11yEvent[] said = [.. host.Announced.Skip(refreshSaid).Select(item => item.Event)];
        string heard = string.Join("\n", said.Select(item => item.ToString()));
        Assert.True(said.Length > 0, "nothing was said after the refresh");
        int finished = Array.FindIndex(said, item => item is A11yEvent.VaultRescanFinished);
        int sheet = Array.FindIndex(said, item => item is A11yEvent.CitationSummaryShown);
        Assert.True(finished >= 0 && finished < sheet, heard);
        _ = Assert.Single(said, item => item is A11yEvent.VaultRescanFinished);
        Assert.Equal(new A11yEvent.CitationSummaryShown(2, 2), said[sheet]);
        _ = Assert.Single(said, item => item is A11yEvent.CitationSummaryShown);
        Assert.False(said.Any(item => item is A11yEvent.CitationsCount), heard);
    }

    /// <summary>CB-11 (#1714), from Codex's seventh round, through the
    /// lifecycle and its change feed: another session deletes the open note,
    /// creates a different note at its path and renames that one. The
    /// window's rename record carries the hash this window was shown, the
    /// first note's, so the feed moves the open tab onto the second note's
    /// file, as on main. The press does not go with it: the window's present
    /// record for the destination holds the second note's hash, not the
    /// tab's, so the sync drops the press, as on main.</summary>
    [Fact]
    public void ADeferredSummaryDoesNotFollowAFeedRenameOfAnotherNoteAtItsPath()
    {
        using var host = new PumpedSaveReentrancyTests.Host();
        WorkspaceViewModel workspace = host.Workspace;
        _ = host.Lifecycle.SessionForTests!.CreateExclusive(
            "cited.md", "# Cited\n\nA citation [@knuth1984] and a ghost [@ghostkey].\n");
        host.Settle();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => !workspace.Citations.IsLoading),
            "the fixture's own citation loads never landed");

        // Its worker arrives only after the note's first open in a new tab, so it gets 60 s to arrive.
        using var held = new HeldWork(
            hook => workspace.Citations.InterleaveForTests = hook,
            TimeSpan.FromSeconds(60),
            arrival: TimeSpan.FromSeconds(60));
        int refreshSaid;
        WorkspaceTabViewModel cited;
        try
        {
            workspace.OpenPath("cited.md", WorkspaceOpenTarget.NewTab);
            cited = workspace.ActiveGroup.ActiveTab!;
            held.WaitUntilEntered();
            Assert.True(workspace.Citations.IsLoading);
            workspace.OpenCitationSummary();
            Assert.Null(workspace.CitationSummary);

            using (VaultSession other = VaultSession.OpenFilesystem(host.Root))
            {
                StaThread.Run(() => other.DeleteFile("cited.md"));
                _ = other.CreateExclusive("cited.md", "# Other\n\nOnly one citation [@filler7] here.\n");
                _ = other.RenameFile("cited.md", "c.md");
            }
            refreshSaid = host.Announced.Count;
            Task refresh = host.Lifecycle.RescanAsync(RescanReason.Explicit);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => refresh.IsCompleted),
                "the refresh never finished");

            // The feed moved the open tab onto the other note's file.
            Assert.Equal("c.md", cited.Path);
            Assert.Same(cited, workspace.ActiveGroup.ActiveTab);
            Assert.Equal("c.md", workspace.Citations.Path);
            Assert.Equal(0, workspace.Citations.RowsPublishedSubscriberCountForTests);
        }
        finally
        {
            held.Release();
        }
        host.Settle();
        PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
        held.AssertHeldUntilReleased();

        Assert.True(host.Faults.Count == 0, string.Join("\n---\n", host.Faults));
        Assert.True(
            workspace.CitationSummary is null,
            $"the sheet opened with {workspace.CitationSummary?.Total} citations, the other note's");
        Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
        Assert.DoesNotContain(
            host.Announced.Skip(refreshSaid), item => item.Event is A11yEvent.CitationSummaryShown);
    }

    /// <summary>CB-11 (#1714): a press follows its note only while the note
    /// stays a note. A rename to a path that is not a note (cited.md to
    /// cited.txt) leaves the tab where the leaf follows it, and the index has
    /// no note row there, so a load at the new path would answer the press
    /// with no citations for a file that holds two. The press is dropped
    /// instead, as it was before it could follow a rename, and nothing is
    /// said for it. The same through another session's rename, which the
    /// feed applies.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeferredSummaryIsDroppedWhenItsNoteIsRenamedOutOfTheNoteKind(bool throughTheFeed)
    {
        StaThread.RunPumped(() =>
        {
            Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(),
                "The deferred summary fixture must own a serialized dispatcher context.");
            var announced = new List<A11yEvent>();
            using VaultSession session = OpenScanned();
            using var workspace = MakeAsyncWorkspace(session, announced);
            using var held = new HeldWork(hook => workspace.Citations.InterleaveForTests = hook);

            try
            {
                workspace.OpenPath("cited.md");
                string baseline = workspace.ActiveGroup.ActiveTab!.SavedContentHash!;
                held.WaitUntilEntered();
                Assert.True(workspace.Citations.IsLoading);
                workspace.OpenCitationSummary();
                Assert.Null(workspace.CitationSummary);

                if (throughTheFeed)
                {
                    using (VaultSession other = VaultSession.OpenFilesystem(_fixture.Root))
                    {
                        _ = other.RenameFile("cited.md", "cited.txt");
                    }
                    WorkspaceViewModel.FeedRetarget moved = workspace.RetargetPathsForFeedRenames(
                        [new WorkspaceViewModel.FeedRename("cited.md", "cited.txt", baseline, OldIsGone: true, ToHash: baseline)]);
                    Assert.Equal([0], moved.MovedTabs);
                }
                else
                {
                    _ = session.RenameFile("cited.md", "cited.txt");
                    workspace.RetargetPath("cited.md", "cited.txt");
                }
                Assert.Equal("cited.txt", workspace.ActiveGroup.ActiveTab!.Path);
                Assert.Null(workspace.CitationSummary);
            }
            finally
            {
                held.Release();
            }
            PumpedDispatcher.PumpUntilDrained(QuiesceAsync(workspace));
            held.AssertHeldUntilReleased();

            Assert.Null(workspace.CitationSummary);
            Assert.Equal(0, workspace.OpenSummaryWhenPublishedInvokedForTests);
            Assert.DoesNotContain(announced, item => item is A11yEvent.CitationSummaryShown);
        }, TimeSpan.FromSeconds(60), "The deferred citation summary fixture timed out.");
    }

    /// <summary>
    /// Reload Bibliography must not run the vault's only write on the
    /// dispatcher.
    ///
    /// ReadAndSeedSources parses every .bib source and rewrites the
    /// whole bibliography table under core's connection mutex. The
    /// constructor deliberately schedules that off-thread; the retry
    /// command called it inline, so one menu click froze the window —
    /// and a frozen dispatcher cannot service UIA, so the screen reader
    /// goes silent for the duration too.
    /// </summary>
    [Fact]
    public async Task ReloadBibliographyRunsTheSeedOffTheCallersThread()
    {
        var announced = new List<A11yEvent>();
        using VaultSession session = OpenScanned();
        using var workspace = MakeAsyncWorkspace(session, announced);
        await QuiesceAsync(workspace);

        // Inline means on the caller's thread while ReloadBibliography is
        // still on its stack. A thread id alone cannot say that: once the
        // caller awaits, the pool may run the scheduled seed on that same
        // thread (xunit v3 runs facts on pool threads).
        int callerThread = Environment.CurrentManagedThreadId;
        int reloading = 1;
        int ranInline = -1;
        workspace.SeedInterleaveForTests = () => Volatile.Write(
            ref ranInline,
            Volatile.Read(ref reloading) == 1 && Environment.CurrentManagedThreadId == callerThread ? 1 : 0);

        workspace.ReloadBibliography();
        Volatile.Write(ref reloading, 0);
        await DrainUntilAsync(
            () => workspace.SeedWorkForTests, () => Volatile.Read(ref ranInline) != -1, "the reload's seed never ran");

        Assert.NotEqual(-1, Volatile.Read(ref ranInline));
        Assert.Equal(0, Volatile.Read(ref ranInline));
    }

    /// <summary>
    /// A reload cannot start while the initial seed is still in flight.
    /// Two concurrent SetBibliographySources calls commit their DB write
    /// and their index rebuild under separate locks, so they can land in
    /// opposite orders — leaving core's table describing one attempt and
    /// its in-memory index the other, which is the two-surfaces-disagree
    /// failure in a form no leaf can repair.
    /// </summary>
    [Fact]
    public async Task ASecondReloadIsRefusedWhileTheFirstIsStillRunning()
    {
        var announced = new List<A11yEvent>();
        using VaultSession session = OpenScanned();
        using var workspace = MakeAsyncWorkspace(session, announced);
        await QuiesceAsync(workspace);
        // The seed has settled, so the command is available.
        Assert.True(workspace.ReloadBibliographyCommand.CanExecute(null));

        using var held = new HeldWork(hook => workspace.SeedInterleaveForTests = hook);
        try
        {
            workspace.ReloadBibliography();
            held.WaitUntilEntered();

            // A held reload cannot complete: the first is still running.
            Assert.False(workspace.ReloadBibliographyCommand.CanExecute(null));
        }
        finally
        {
            held.Release();
        }

        await DrainUntilAsync(
            () => workspace.SeedWorkForTests,
            () => workspace.ReloadBibliographyCommand.CanExecute(null),
            "the released reload never finished");
        held.AssertHeldUntilReleased();
        Assert.True(workspace.ReloadBibliographyCommand.CanExecute(null));
    }

    /// <summary>
    /// A reload must publish its CLEAR, not just its eventual result.
    ///
    /// Contract 3: "clears rows synchronously, so no stale row is ever
    /// actionable while a newer read is in flight." That held while the
    /// window rebound from CollectionChanged — `Entries.Clear()` itself
    /// rebound the grid to empty. Replacing that with an explicit
    /// publish event moved the rebind to the END of the load, so
    /// between the clear and the publish the grid keeps the PREVIOUS
    /// rows bound and live: Enter opens a details sheet for a discarded
    /// entry, and the row action queries a stale key.
    ///
    /// The gate is held so the window between clear and publish is
    /// observable at all; in synchronous mode the load completes inline
    /// and there is no gap to see.
    /// </summary>
    [Fact]
    public async Task AReloadPublishesTheClearBeforeTheNewReadLands()
    {
        using VaultSession session = OpenScanned();
        _ = session.SetBibliographySources(session.CitationsPrefs().Sources);
        var leaf = new BibliographyViewModel(
            session, synchronousForTests: false);
        var seed = new BibliographySeed();
        leaf.AttachSeed(seed);
        seed.Complete(new BibliographySeedOutcome(BibliographySeedStatus.Seeded, []));
        // The counters are subscribed before the first load, so the wait
        // below ends on the first load's own publish, which is posted to
        // the context the leaf captured.
        int entriesPublished = 0;
        int unresolvedPublished = 0;
        leaf.EntriesPublished += (_, _) => Interlocked.Increment(ref entriesPublished);
        leaf.UnresolvedPublished += (_, _) => Interlocked.Increment(ref unresolvedPublished);
        leaf.EnsureLoaded();
        await DrainUntilAsync(
            leaf.DrainForTests,
            () => Volatile.Read(ref entriesPublished) > 0 && leaf.Entries.Count > 0,
            "the first load's entries were never published");
        Assert.NotEmpty(leaf.Entries);

        // Re-gate so the reload's read cannot land immediately.
        var held = new BibliographySeed();
        leaf.AttachSeed(held);
        Volatile.Write(ref entriesPublished, 0);
        Volatile.Write(ref unresolvedPublished, 0);

        leaf.ForceReload();

        // The clear is announced to the view immediately, so nothing
        // stale stays bound while the new read is in flight.
        Assert.Empty(leaf.Entries);
        Assert.Equal(1, Volatile.Read(ref entriesPublished));
        Assert.Equal(1, Volatile.Read(ref unresolvedPublished));
    }

    /// <summary>
    /// Gated bodies must never run on the caller's thread.
    ///
    /// The subtle case is an ALREADY-SETTLED gate: awaiting a completed
    /// task does not yield, so a naive `await gate; body();` runs the
    /// body straight through on the caller. In production the caller is
    /// always the UI thread and the seed is settled for the entire life
    /// of the workspace after startup, so that one line would put every
    /// citation FFI call — including the whole-vault unresolved query —
    /// on the dispatcher. Settle the seed FIRST here, which is exactly
    /// the steady state the app spends its life in.
    /// </summary>
    [Fact]
    public async Task AGatedBodyRunsOffTheCallersThreadEvenWhenTheSeedAlreadySettled()
    {
        using VaultSession session = OpenScanned();
        _ = session.SetBibliographySources(session.CitationsPrefs().Sources);
        var leaf = new BibliographyViewModel(
            session, synchronousForTests: false);
        var seed = new BibliographySeed();
        leaf.AttachSeed(seed);
        // Settled BEFORE any work is queued: the gate is complete, so
        // the await cannot suspend.
        seed.Complete(new BibliographySeedOutcome(BibliographySeedStatus.Seeded, []));

        // Inline means on the caller's thread while EnsureLoaded is still on
        // its stack. A thread id alone cannot say that (#1785): once the caller
        // awaits, the pool may run the body on that same thread.
        int callerThread = Environment.CurrentManagedThreadId;
        int ensuring = 1;
        int ranInline = -1;
        leaf.InterleaveForTests = () => Volatile.Write(
            ref ranInline,
            Volatile.Read(ref ensuring) == 1 && Environment.CurrentManagedThreadId == callerThread ? 1 : 0);

        leaf.EnsureLoaded();
        Volatile.Write(ref ensuring, 0);

        await DrainUntilAsync(leaf.DrainForTests, () => Volatile.Read(ref ranInline) != -1, "the gated body never ran");

        Assert.NotEqual(-1, Volatile.Read(ref ranInline));
        Assert.Equal(0, Volatile.Read(ref ranInline));
    }

    /// <summary>
    /// Teardown must RELEASE parked bodies, and they must not run.
    ///
    /// Asserting "nothing published" would prove nothing here — the
    /// publish paths already check IsShutDown themselves, so that
    /// assertion passes with the scheduler's post-wait recheck deleted.
    /// What the recheck actually buys is that the BODY never executes:
    /// the vault lifecycle disposes the shared session immediately
    /// after the workspace, so a body waking up post-shutdown would
    /// call across FFI into a session that is going away.
    /// </summary>
    [Fact]
    public async Task ShutdownReleasesParkedBodiesWithoutRunningThem()
    {
        using VaultSession session = OpenScanned();
        _ = session.SetBibliographySources(session.CitationsPrefs().Sources);
        var leaf = new BibliographyViewModel(
            session, synchronousForTests: false);
        var seed = new BibliographySeed();
        leaf.AttachSeed(seed);
        int bodyRuns = 0;
        // Fires inside the body, after the core query — so a non-zero
        // count means a body ran against a session already torn down.
        leaf.InterleaveForTests = () => Interlocked.Increment(ref bodyRuns);
        leaf.EnsureLoaded();

        leaf.Shutdown();
        seed.Cancel();

        // The parked work completes rather than hanging forever...
        Task drained = leaf.DrainForTests();
        Assert.Same(drained, await Task.WhenAny(drained, Task.Delay(5_000)));
        // ...without ever touching the session.
        Assert.Equal(0, Volatile.Read(ref bodyRuns));
    }
}
