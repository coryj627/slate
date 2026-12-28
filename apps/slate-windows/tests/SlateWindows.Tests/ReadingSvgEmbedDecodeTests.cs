// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Documents;
using SlateWindows.Reading;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// #1634: an SVG embed is decoded with its resolution, on the reading
/// refresh's worker, never while the document is built on the dispatcher.
/// The decode can run up to its 5 s budget (#1581); a dispatcher blocked
/// that long when the reading view takes focus leaves NVDA on its
/// IAccessible fallback, and Down says nothing until focus moves.
/// </summary>
public sealed class ReadingSvgEmbedDecodeTests
{
    private const string Svg =
        "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'>"
        + "<rect width='8' height='8' fill='red'/></svg>";

    [Fact]
    public void AnSvgEmbedIsDecodedOffTheDispatcherBeforeTheDocumentIsBuilt()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-thread");
        File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), Svg);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "Before.\n\n![[pic.svg]]\n\nAfter.\n");
        var fetched = new List<int>();
        var built = new List<string>();
        ReadingContentViewModel.EmbedSvgDecodeProbeForTests = _ =>
        {
            lock (fetched)
            {
                fetched.Add(Environment.CurrentManagedThreadId);
            }
        };
        ReadingDocumentBuilder.EmbedImageDecodeProbeForTests = built.Add;
        try
        {
            StaThread.RunPumped(() =>
            {
                int dispatcher = Environment.CurrentManagedThreadId;
                using VaultSession session = Scanned(fixture.Root);
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: true);
                tab.ToggleViewMode();
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                // A slow decode is waited out too (Codex on #1949).
                Assert.True(
                    PumpedDispatcher.PumpUntil(
                        () => !reading.IsLoading && reading.Document is not null,
                        UnhurriedSvgDecodes.LandingWait()),
                    "the projection never landed");

                Assert.Empty(built);
                lock (fetched)
                {
                    Assert.NotEmpty(fetched);
                    Assert.DoesNotContain(dispatcher, fetched);
                }

                FlowDocument document = reading.Document!;
                Assert.True(
                    BlocksOf(document.Blocks).Any(
                        PlacesADecodedImage),
                    "the decoded image was not placed: "
                    + new TextRange(document.ContentStart, document.ContentEnd).Text
                    + " / " + reading.LastTerminalFailureForTests);
            });
        }
        finally
        {
            ReadingContentViewModel.EmbedSvgDecodeProbeForTests = null;
            ReadingDocumentBuilder.EmbedImageDecodeProbeForTests = null;
        }
    }

    private const string TookLonger = "Image not shown: decoding took longer than 5 seconds.";

    private const string ProjectionSpent =
        "Image not shown: this note's images used their 20-second decoding budget.";

    private const string Busy =
        "Image not shown: earlier images are still decoding past their 5-second budget.";

    /// <summary>The builder's notice for an image past the projection's
    /// decoded-pixel pool, as much of it as names it.</summary>
    private const string PoolNotice = "over this note's embedded-image budget";

    private const string TooLongToDecode = "Image not shown: it would take too long to decode.";

    /// <summary>#1581's first row, reproduced by CB-29's step 0 (40.5 s to
    /// decode): far past the decode limit at any pick.</summary>
    private static string CostlySvg() => SlowSvgDocuments.Generate("A_star_g R=3000 E=13000");

    /// <summary>#1610 (CB-29): in the reading view an SVG refused for its cost
    /// says core's sentence in its card, and the SVG after it still shows its
    /// image. Only the small one reaches the decoder: the body, which hands
    /// back a one-pixel PNG for it, runs once.</summary>
    [Fact]
    public void AnSvgRefusedForItsCostSaysSoInItsCard()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-cost");
        string small = FilledSvg("teal");
        File.WriteAllText(Path.Combine(fixture.Root, "slow.svg"), CostlySvg());
        File.WriteAllText(Path.Combine(fixture.Root, "ok.svg"), small);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[slow.svg]]\n\n![[ok.svg]]\n");
        var bodies = new System.Collections.Concurrent.ConcurrentQueue<string>();
        StaThread.Run(() =>
        {
            using VaultSession session = Scanned(fixture.Root);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBodyForTests = (bytes, _) =>
            {
                string svg = System.Text.Encoding.UTF8.GetString(bytes);
                bodies.Enqueue(svg);
                return svg == small ? TinyPng : null;
            };
            try
            {
                using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
                FlowDocument document = Assert.IsType<ReadingContentViewModel>(tab.Reading).Document!;

                ParkedSvgDecodes.AssertSaid(CardSentences(document, "slow.svg", "ok.svg"), TooLongToDecode, string.Empty);
                Assert.Single(
                    BlocksOf(document.Blocks),
                    PlacesADecodedImage);
                Assert.Equal(new[] { small }, bodies);
            }
            finally
            {
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                Assert.True(
                    SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                    "a decoder never ended");
            }
        });
    }

    /// <summary>#1610 (CB-29): once the projection's pixel pool is spent, an
    /// SVG refused for its cost still says the cost sentence, not the pool
    /// notice, and never reaches the decoder. The first SVG's body spends the
    /// whole pool.</summary>
    [Fact]
    public void AnSvgRefusedForItsCostAfterThePoolIsSpentStillSaysTheCostSentence()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-cost-past-pool");
        string first = FilledSvg("navy");
        File.WriteAllText(Path.Combine(fixture.Root, "a.svg"), first);
        File.WriteAllText(Path.Combine(fixture.Root, "slow.svg"), CostlySvg());
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[a.svg]]\n\n![[slow.svg]]\n");
        var bodies = new System.Collections.Concurrent.ConcurrentQueue<string>();
        try
        {
            StaThread.Run(() =>
            {
                using VaultSession session = Scanned(fixture.Root);
                var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
                // An 8x8 SVG rasterises to 64 pixels: a.svg spends the pool.
                ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = 64;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = (bytes, reserve) =>
                {
                    bodies.Enqueue(System.Text.Encoding.UTF8.GetString(bytes));
                    return reserve(64 * 4) ? TinyPng : null;
                };
                try
                {
                    using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
                    FlowDocument document = Assert.IsType<ReadingContentViewModel>(tab.Reading).Document!;

                    ParkedSvgDecodes.AssertSaid(CardSentences(document, "a.svg", "slow.svg"), string.Empty, TooLongToDecode);
                    Assert.Equal(new[] { first }, bodies);
                }
                finally
                {
                    EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                    EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                    Assert.True(
                        SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                        "a decoder never ended");
                }
            });
        }
        finally
        {
            ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = null;
        }
    }

    /// <summary>#1610 (the merge judge's minor 2): an SVG refused for its cost
    /// is remembered by its bytes, as a timeout is (#1635), so a refresh after
    /// the first runs no guard over it and its card still says the cost
    /// sentence. The small SVG beside it is checked and decoded on every
    /// refresh.</summary>
    [Fact]
    public void ASecondRefreshNeverRunsTheGuardOverAnSvgRefusedForItsCost()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-cost-remembered");
        string small = FilledSvg("teal");
        File.WriteAllText(Path.Combine(fixture.Root, "slow.svg"), CostlySvg());
        File.WriteAllText(Path.Combine(fixture.Root, "ok.svg"), small);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[slow.svg]]\n\n![[ok.svg]]\n");
        StaThread.Run(() =>
        {
            using VaultSession session = Scanned(fixture.Root);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            var decodes = new ParkedSvgDecodes();
            int checks = 0;
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBodyForTests = (bytes, reserve) =>
            {
                decodes.Ending(bytes, reserve);
                return TinyPng;
            };
            SvgPreviewGuard.CheckProbeForTests = () => checks++;
            try
            {
                using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                ParkedSvgDecodes.AssertSaid(CardSentences(reading.Document!, "slow.svg", "ok.svg"), TooLongToDecode, string.Empty);
                Assert.Equal(2, checks);

                for (int refresh = 1; refresh <= 2; refresh++)
                {
                    reading.Refresh();
                    ParkedSvgDecodes.AssertSaid(
                        CardSentences(reading.Document!, "slow.svg", "ok.svg"), TooLongToDecode, string.Empty);
                    Assert.Equal(2 + refresh, checks);
                    Assert.Equal(1 + refresh, decodes.RunsOf(small));
                }
            }
            finally
            {
                SvgPreviewGuard.CheckProbeForTests = null;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                Assert.True(
                    SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                    "a decoder never ended");
            }
        });
    }

    /// <summary>#1635 (Codex round 2): once the projection's pixel pool is
    /// spent a later SVG never enters the decoder, but one its decoder slots
    /// remember as timed out still says so, not the pool notice. The real
    /// <c>a.svg</c> spends the pool; <c>b.svg</c>, remembered from an earlier
    /// open, meets it spent.</summary>
    [Fact]
    public void ARememberedSvgPastTheSpentPixelPoolStillSaysItTimedOut()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-remembered-past-pool");
        string b = FilledSvg("maroon");
        File.WriteAllText(Path.Combine(fixture.Root, "a.svg"), FilledSvg("navy"));
        File.WriteAllText(Path.Combine(fixture.Root, "b.svg"), b);
        File.WriteAllText(Path.Combine(fixture.Root, "first.md"), "![[b.svg]]\n");
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[a.svg]]\n\n![[b.svg]]\n");
        var probed = new List<string>();
        try
        {
            StaThread.Run(() =>
            {
                using VaultSession session = Scanned(fixture.Root);
                var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
                var decodes = new ParkedSvgDecodes();
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
                try
                {
                    // The first open times b.svg out at its whole budget, so
                    // these slots remember it.
                    EditorInteractionCoordinator.SvgDecodeBodyForTests = decodes.Parked;
                    EditorInteractionCoordinator.SvgDecodeWaitForTests = decodes.TimeoutOnceEntered;
                    try
                    {
                        using WorkspaceTabViewModel first = ReadingTab(session, "first.md");
                        Assert.Equal(
                            new[] { TookLonger },
                            CardSentences(Assert.IsType<ReadingContentViewModel>(first.Reading).Document!, "b.svg"));
                    }
                    finally
                    {
                        EditorInteractionCoordinator.SvgDecodeWaitForTests = null;
                        EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                        decodes.Release();
                        Assert.True(
                            SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                            "the parked decode never ended");
                    }
                    decodes.AssertNoneRanOut();

                    // An 8x8 SVG rasterises to 64 pixels: the real a.svg spends
                    // the whole pool.
                    ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = 64;
                    ReadingContentViewModel.EmbedSvgDecodeProbeForTests = probed.Add;
                    using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
                    FlowDocument document = Assert.IsType<ReadingContentViewModel>(tab.Reading).Document!;

                    ParkedSvgDecodes.AssertSaid(CardSentences(document, "a.svg", "b.svg"), string.Empty, TookLonger);
                    Assert.Equal(["a.svg"], probed);
                    Assert.Equal(1, decodes.RunsOf(b));
                    Assert.Single(
                        BlocksOf(document.Blocks),
                        PlacesADecodedImage);
                }
                finally
                {
                    EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                }
            });
        }
        finally
        {
            ReadingContentViewModel.EmbedSvgDecodeProbeForTests = null;
            ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = null;
        }
    }

    /// <summary>#1635 (Codex round 2): an SVG met once the projection's pixel
    /// pool and its decode deadline are both spent says the deadline's
    /// sentence, not the pool notice, and never enters the decoder. The first
    /// decode spends both: it reserves the whole pool, then runs out a 100 ms
    /// budget that is the whole 100 ms deadline.</summary>
    [Fact]
    public void AnSvgPastTheSpentPixelPoolAndDeadlineSaysTheDeadline()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-deadline-past-pool");
        string[] svgs = [FilledSvg("olive"), FilledSvg("orange")];
        File.WriteAllText(Path.Combine(fixture.Root, "a.svg"), svgs[0]);
        File.WriteAllText(Path.Combine(fixture.Root, "b.svg"), svgs[1]);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[a.svg]]\n\n![[b.svg]]\n");
        try
        {
            StaThread.Run(() =>
            {
                using VaultSession session = Scanned(fixture.Root);
                var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
                var decodes = new ParkedSvgDecodes();
                ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = 64;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
                EditorInteractionCoordinator.SvgDecodeBudgetMillisecondsForTests = 100;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = decodes.ParkedAfterReserving(64 * 4);
                EditorInteractionCoordinator.SvgDecodeWaitForTests = decodes.TimeoutOnceEntered;
                EditorInteractionCoordinator.SvgProjectionDecodeDeadlineMillisecondsForTests = 100;
                try
                {
                    using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
                    FlowDocument document = Assert.IsType<ReadingContentViewModel>(tab.Reading).Document!;

                    ParkedSvgDecodes.AssertSaid(
                        CardSentences(document, "a.svg", "b.svg"), TookLonger, ProjectionSpent);
                    Assert.Equal(new[] { 1, 0 }, svgs.Select(svg => decodes.RunsOf(svg)));
                    Assert.Equal(new uint[] { 100 }, decodes.Waits);
                }
                finally
                {
                    EditorInteractionCoordinator.SvgProjectionDecodeDeadlineMillisecondsForTests = null;
                    EditorInteractionCoordinator.SvgDecodeWaitForTests = null;
                    EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                    EditorInteractionCoordinator.SvgDecodeBudgetMillisecondsForTests = null;
                    EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                    decodes.Release();
                    Assert.True(
                        SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                        "the parked decode never ended");
                }
                decodes.AssertNoneRanOut();
            });
        }
        finally
        {
            ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = null;
        }
    }

    /// <summary>A tab on <paramref name="path"/>, switched to reading, its
    /// projection built on this thread.</summary>
    private static WorkspaceTabViewModel ReadingTab(VaultSession session, string path)
    {
        var tab = new WorkspaceTabViewModel(
            session,
            new WorkspaceTabState(
                Guid.NewGuid(),
                new WorkspaceItemState(WorkspaceItemKind.Markdown, path)),
            startInteractionBackgroundWork: false);
        tab.ToggleViewMode();
        return tab;
    }

    /// <summary>#1635 (CD19): a refresh never decodes again an SVG whose
    /// decode ran out its budget. It says the sentence it said the first time,
    /// and the projection is a memo hit, so its card does not flip to the busy
    /// sentence while the abandoned decode runs on. A decode that reserved
    /// pixels before its budget ended rebuilds once, with the same sentence:
    /// the remembered refusal reserves none.</summary>
    [Fact]
    public void ASecondRefreshNeverReDecodesAnSvgThatRanPastItsBudget()
    {
        // The field document's shape (step 0's P6): its reservation comes
        // after 5 seconds, so a decode abandoned at its budget reserved none.
        RefreshTwiceOverATimedOutDecode("reading-svg-embed-remembered", reservesFirst: false);
        RefreshTwiceOverATimedOutDecode("reading-svg-embed-remembered-reserving", reservesFirst: true);
    }

    private static void RefreshTwiceOverATimedOutDecode(string name, bool reservesFirst)
    {
        using FixtureVault fixture = FixtureVault.Create(0, name);
        File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), Svg);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[pic.svg]]\n");
        StaThread.Run(() =>
        {
            using VaultSession session = Scanned(fixture.Root);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            var decodes = new ParkedSvgDecodes();
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBodyForTests =
                reservesFirst ? decodes.ParkedAfterReserving(256) : decodes.Parked;
            EditorInteractionCoordinator.SvgDecodeWaitForTests = decodes.TimeoutOnceEntered;
            try
            {
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                FlowDocument opened = reading.Document!;
                Assert.Equal(1, decodes.Runs);
                Assert.Equal(new[] { TookLonger }, CardSentences(opened, "pic.svg"));

                reading.Refresh();
                Assert.Equal(1, decodes.Runs);
                Assert.Equal(new[] { TookLonger }, CardSentences(reading.Document!, "pic.svg"));
                FlowDocument settled = reading.Document!;
                if (!reservesFirst)
                {
                    Assert.Same(opened, settled);
                }

                reading.Refresh();
                Assert.Equal(1, decodes.Runs);
                Assert.Same(settled, reading.Document);
                Assert.Equal(new[] { TookLonger }, CardSentences(reading.Document!, "pic.svg"));
            }
            finally
            {
                EditorInteractionCoordinator.SvgDecodeWaitForTests = null;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                decodes.Release();
                Assert.True(
                    SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                    "the parked decodes never ended");
            }
            decodes.AssertNoneRanOut();
        });
    }

    /// <summary>What #1908's fact pinned that still holds: a decode refused
    /// as busy never started, so the next refresh decodes it, and the
    /// decode's outcome is part of the projection's identity, so that refresh
    /// rebuilds the card with the image where an unchanged note alone would
    /// keep the busy sentence.</summary>
    [Fact]
    public void ARefreshAfterABusyRefusalShowsTheImage()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-busy-retry");
        File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), Svg);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[pic.svg]]\n");
        StaThread.Run(() =>
        {
            using VaultSession session = Scanned(fixture.Root);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots
            {
                Abandoned = EditorInteractionCoordinator.MaxAbandonedSvgDecodes,
            };
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            try
            {
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                FlowDocument opened = reading.Document!;
                Assert.Equal(new[] { Busy }, CardSentences(opened, "pic.svg"));

                // The body reserves nothing, so the two projections differ in
                // the decode's outcome alone.
                Volatile.Write(ref slots.Abandoned, 0);
                EditorInteractionCoordinator.SvgDecodeBodyForTests = (_, _) => TinyPng;
                reading.Refresh();

                FlowDocument document = reading.Document!;
                Assert.NotSame(opened, document);
                Assert.Equal(new[] { string.Empty }, CardSentences(document, "pic.svg"));
                Assert.Single(
                    BlocksOf(document.Blocks),
                    PlacesADecodedImage);
            }
            finally
            {
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
            }
        });
    }

    /// <summary>#1635: a projection whose refresh runs on a worker reads the
    /// process's own deadline there, where no fact's per-thread seam
    /// reaches: with it spent, the card says the projection's sentence and
    /// the SVG never enters the decoder.</summary>
    [Fact]
    public void ABackgroundRefreshReadsTheProcessDeadline()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-process-deadline");
        File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), Svg);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[pic.svg]]\n");
        EditorInteractionCoordinator.SvgProjectionDecodeDeadlineDefaultMillisecondsForTests = 0;
        try
        {
            StaThread.RunPumped(() =>
            {
                using VaultSession session = Scanned(fixture.Root);
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: true);
                tab.ToggleViewMode();
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                Assert.True(
                    PumpedDispatcher.PumpUntil(
                        () => !reading.IsLoading && reading.Document is not null,
                        UnhurriedSvgDecodes.LandingWait()),
                    "the projection never landed");

                Assert.Equal(new[] { ProjectionSpent }, CardSentences(reading.Document!, "pic.svg"));
            });
        }
        finally
        {
            UnhurriedSvgDecodes.LetEveryRealDecodeFinish();
        }
    }

    /// <summary>#1635 (CD19): a reading projection's SVG decodes share a
    /// deadline. Each waits for its own budget or what is left of the
    /// deadline, whichever is shorter; once the deadline is spent the rest
    /// say the projection's sentence without entering the decoder. The next
    /// refresh refuses the remembered one at once and charges it nothing, so
    /// the next image gets its turn.</summary>
    [Fact]
    public void SvgsPastTheProjectionsDecodeDeadlineNeverEnterTheDecoder()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-deadline");
        string[] files = ["a.svg", "b.svg", "c.svg"];
        string[] svgs = [FilledSvg("navy"), FilledSvg("maroon"), FilledSvg("purple")];
        for (int index = 0; index < files.Length; index++)
        {
            File.WriteAllText(Path.Combine(fixture.Root, files[index]), svgs[index]);
        }
        File.WriteAllText(
            Path.Combine(fixture.Root, "host.md"), "![[a.svg]]\n\n![[b.svg]]\n\n![[c.svg]]\n");
        StaThread.Run(() =>
        {
            using VaultSession session = Scanned(fixture.Root);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            var decodes = new ParkedSvgDecodes();
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBudgetMillisecondsForTests = 100;
            EditorInteractionCoordinator.SvgDecodeBodyForTests = decodes.Parked;
            EditorInteractionCoordinator.SvgDecodeWaitForTests = decodes.TimeoutOnceEntered;
            EditorInteractionCoordinator.SvgProjectionDecodeDeadlineMillisecondsForTests = 150;
            try
            {
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                FlowDocument opened = reading.Document!;
                ParkedSvgDecodes.AssertSaid(
                    CardSentences(opened, files), TookLonger, ProjectionSpent, ProjectionSpent);
                Assert.Equal(new[] { 1, 1, 0 }, svgs.Select(svg => decodes.RunsOf(svg)));
                Assert.Equal(new uint[] { 100, 50 }, decodes.Waits);

                decodes.Repark();
                Assert.True(
                    SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                    "the parked decodes never ended");
                reading.Refresh();

                ParkedSvgDecodes.AssertSaid(
                    CardSentences(reading.Document!, files), TookLonger, TookLonger, ProjectionSpent);
                Assert.Equal(new[] { 1, 2, 1 }, svgs.Select(svg => decodes.RunsOf(svg)));
                Assert.Equal(new uint[] { 100, 50, 100, 50 }, decodes.Waits);
                Assert.NotSame(opened, reading.Document);
            }
            finally
            {
                EditorInteractionCoordinator.SvgProjectionDecodeDeadlineMillisecondsForTests = null;
                EditorInteractionCoordinator.SvgDecodeWaitForTests = null;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeBudgetMillisecondsForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                decodes.Release();
                Assert.True(
                    SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                    "the parked decodes never ended");
            }
            decodes.AssertNoneRanOut();
        });
    }

    /// <summary>#1955 (46-71): a second open of an unchanged note places its
    /// SVG embed's image without decoding it again, since the reading view
    /// keeps a decode by its bytes. The second tab's card shows the image and
    /// says no sentence.</summary>
    [Fact]
    public void ASecondOpenOfAnUnchangedNoteDoesNotDecodeItsSvgAgain()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-kept-reopen");
        string svg = FilledSvg("teal");
        File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), svg);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[pic.svg]]\n");
        WithAKeptDecodeCache(fixture.Root, (session, bodies, cache) =>
        {
            using (WorkspaceTabViewModel first = ReadingTab(session, "host.md"))
            {
                Assert.Single(
                    BlocksOf(Assert.IsType<ReadingContentViewModel>(first.Reading).Document!.Blocks),
                    PlacesADecodedImage);
            }
            using WorkspaceTabViewModel second = ReadingTab(session, "host.md");
            FlowDocument document = Assert.IsType<ReadingContentViewModel>(second.Reading).Document!;

            Assert.Equal(new[] { svg }, bodies);
            Assert.Equal(new[] { string.Empty }, CardSentences(document, "pic.svg"));
            Assert.Single(BlocksOf(document.Blocks), PlacesADecodedImage);
            Assert.Equal(1, cache.Count);
        });
    }

    /// <summary>#1955 (46-71): an SVG whose file changes is decoded again. The
    /// cache keys a decode by its bytes, never by the embed's path, so the
    /// new bytes miss it, reach the decoder, and the card places an
    /// image.</summary>
    [Fact]
    public void AChangedSvgIsDecodedAgain()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-kept-changed");
        string before = FilledSvg("navy");
        string after = FilledSvg("maroon");
        File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), before);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[pic.svg]]\n");
        WithAKeptDecodeCache(fixture.Root, (session, bodies, cache) =>
        {
            using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
            ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
            Assert.Equal(new[] { before }, bodies);

            File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), after);
            reading.Refresh();

            Assert.Equal(new[] { before, after }, bodies);
            Assert.Equal(new[] { string.Empty }, CardSentences(reading.Document!, "pic.svg"));
            Assert.Single(BlocksOf(reading.Document!.Blocks), PlacesADecodedImage);
            Assert.Equal(2, cache.Count);
        });
    }

    /// <summary>#1955 (46-71, the slow note of 6996638109.1): a kept decode
    /// costs its projection no decoding time, so it shows even once the
    /// projection's deadline is spent, where a decode would say the deadline's
    /// sentence. The refresh is a memo hit: the kept image takes the pixels
    /// the first decode took.</summary>
    [Fact]
    public void AKeptSvgShowsPastASpentDecodeDeadline()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-kept-deadline");
        string svg = FilledSvg("olive");
        File.WriteAllText(Path.Combine(fixture.Root, "pic.svg"), svg);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[pic.svg]]\n");
        WithAKeptDecodeCache(fixture.Root, (session, bodies, _) =>
        {
            using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
            ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
            FlowDocument opened = reading.Document!;
            Assert.Single(BlocksOf(opened.Blocks), PlacesADecodedImage);

            EditorInteractionCoordinator.SvgProjectionDecodeDeadlineMillisecondsForTests = 0;
            try
            {
                reading.Refresh();
            }
            finally
            {
                EditorInteractionCoordinator.SvgProjectionDecodeDeadlineMillisecondsForTests = null;
            }

            Assert.Equal(new[] { svg }, bodies);
            Assert.Equal(new[] { string.Empty }, CardSentences(reading.Document!, "pic.svg"));
            Assert.Same(opened, reading.Document);
        });
    }

    /// <summary>#1955 (46-71): the cache holds no more entries than its bound.
    /// One more drops the least recently used. A hit makes an entry the most
    /// recently used; an entry whose pixels do not fit the room asked for is
    /// no hit and stays where it was.</summary>
    [Fact]
    public void TheDecodeCacheDropsItsLeastRecentlyUsedEntryPastItsEntryBound()
    {
        StaThread.Run(() =>
        {
            System.Windows.Media.ImageSource image = EditorInteractionCoordinator.DecodeImage(TinyPng)!;
            var cache = new ReadingSvgDecodeCache(maximumEntries: 2, maximumPixels: 1_000);
            cache.Add("a", image, 1, cache.Generation);
            cache.Add("b", image, 1, cache.Generation);
            Assert.True(cache.TryGet("a", long.MaxValue, out _, out _));
            Assert.False(cache.TryGet("b", 0, out _, out _));
            cache.Add("c", image, 1, cache.Generation);

            Assert.Equal(2, cache.Count);
            Assert.False(cache.TryGet("b", long.MaxValue, out _, out _));
            Assert.True(cache.TryGet("a", long.MaxValue, out _, out _));
            Assert.True(cache.TryGet("c", long.MaxValue, out _, out _));
        });
    }

    /// <summary>#1955 (46-71): the cache holds no more pixels than its bound,
    /// the app's being 8,000,000. Past it the least
    /// recently used go, and an image larger than the whole bound is not
    /// kept.</summary>
    [Fact]
    public void TheDecodeCacheHoldsNoMorePixelsThanItsBound()
    {
        Assert.Equal(8_000_000, ReadingSvgDecodeCache.MaximumPixels);
        StaThread.Run(() =>
        {
            System.Windows.Media.ImageSource image = EditorInteractionCoordinator.DecodeImage(TinyPng)!;
            var cache = new ReadingSvgDecodeCache(maximumEntries: 10, maximumPixels: 100);
            cache.Add("a", image, 60, cache.Generation);
            cache.Add("b", image, 30, cache.Generation);
            cache.Add("c", image, 40, cache.Generation);

            Assert.False(cache.TryGet("a", long.MaxValue, out _, out _));
            Assert.Equal(70, cache.Pixels);

            cache.Add("d", image, 101, cache.Generation);
            Assert.False(cache.TryGet("d", long.MaxValue, out _, out _));
            Assert.Equal(2, cache.Count);
            Assert.Equal(70, cache.Pixels);
        });
    }

    /// <summary>#1955 (46-71): the decoder's image holds the PNG it was read
    /// from; the cache keeps a frozen copy of its pixels alone, so its bound
    /// counts all an entry holds.</summary>
    [Fact]
    public void AKeptImageHoldsItsPixelsWithoutThePngItWasReadFrom()
    {
        StaThread.Run(() =>
        {
            var decoded = Assert.IsType<System.Windows.Media.Imaging.BitmapImage>(
                EditorInteractionCoordinator.DecodeImage(TinyPng));
            Assert.NotNull(decoded.StreamSource);
            var cache = new ReadingSvgDecodeCache();
            cache.Add("a", decoded, 1, cache.Generation);

            Assert.True(cache.TryGet("a", long.MaxValue, out System.Windows.Media.ImageSource? kept, out _));
            Assert.False(kept is System.Windows.Media.Imaging.BitmapImage { StreamSource: not null });
            var pixels = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(kept);
            Assert.True(pixels.IsFrozen);
            Assert.Equal((decoded.PixelWidth, decoded.PixelHeight), (pixels.PixelWidth, pixels.PixelHeight));
        });
    }

    /// <summary>#1955 (46-71): a clear advances the
    /// cache's generation. An add read before it keeps nothing; one read
    /// after it is kept.</summary>
    [Fact]
    public void TheDecodeCacheKeepsNothingReadBeforeItsLastClear()
    {
        StaThread.Run(() =>
        {
            System.Windows.Media.ImageSource image = EditorInteractionCoordinator.DecodeImage(TinyPng)!;
            var cache = new ReadingSvgDecodeCache();
            long before = cache.Generation;
            cache.Clear();
            cache.Add("a", image, 1, before);

            Assert.Equal(0, cache.Count);

            cache.Add("a", image, 1, cache.Generation);
            Assert.True(cache.TryGet("a", long.MaxValue, out _, out _));
        });
    }

    /// <summary>The facts that turn the process's own cache on or close a
    /// vault. Any vault close in the process empties that cache, and a
    /// parallel fact that disposes a <see cref="VaultLifecycleViewModel"/>
    /// closes one; while the cache is on, a parallel fact's projection would
    /// use it. So these run alone
    /// (<see cref="ReadingSvgProcessCacheCollection"/>).</summary>
    [Collection(nameof(ReadingSvgProcessCacheCollection))]
    public sealed class TheProcessCache
    {
        /// <summary>#1955 (46-71): the app's own route. A projection that sets no
        /// cache of its own, on a background refresh, uses the process's cache,
        /// so a second open of the note places the SVG the first decoded. The
        /// SVG's bytes are this fact's alone, since the process cache outlives
        /// it.</summary>
        [Fact]
        public void ABackgroundRefreshPlacesAnSvgTheProcessCacheKept()
        {
            using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-process-cache");
            File.WriteAllText(
                Path.Combine(fixture.Root, "pic.svg"),
                "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'>"
                + "<!-- ReadingSvgEmbedDecodeTests.ABackgroundRefreshPlacesAnSvgTheProcessCacheKept -->"
                + "<rect width='8' height='8' fill='teal'/></svg>");
            File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[pic.svg]]\n");
            var decoded = new System.Collections.Concurrent.ConcurrentQueue<string>();
            ReadingContentViewModel.EmbedSvgDecodeProbeForTests = decoded.Enqueue;
            ReadingSvgDecodeCache.ProcessCacheOffForTests = false;
            try
            {
                StaThread.RunPumped(() =>
                {
                    using VaultSession session = Scanned(fixture.Root);
                    for (int open = 1; open <= 2; open++)
                    {
                        using var tab = new WorkspaceTabViewModel(
                            session,
                            new WorkspaceTabState(
                                Guid.NewGuid(),
                                new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                            startInteractionBackgroundWork: true);
                        tab.ToggleViewMode();
                        ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                        Assert.True(
                            PumpedDispatcher.PumpUntil(
                                () => !reading.IsLoading && reading.Document is not null,
                                UnhurriedSvgDecodes.LandingWait()),
                            "the projection never landed");
                        Assert.Single(BlocksOf(reading.Document!.Blocks), PlacesADecodedImage);
                    }
                });

                Assert.Equal(new[] { "pic.svg" }, decoded);
            }
            finally
            {
                ReadingContentViewModel.EmbedSvgDecodeProbeForTests = null;
                ReadingSvgDecodeCache.EmptyForVaultClose();
                UnhurriedSvgDecodes.LetEveryRealDecodeFinish();
            }
        }

        /// <summary>#1955 (46-71): closing the vault empties
        /// the process's cache, so no kept image outlives the vault it was read
        /// from.</summary>
        [Fact]
        public async Task AVaultCloseEmptiesTheProcessCache()
        {
            using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-cache-vault-close");
            string vault = Path.Combine(fixture.Root, "vault");
            Directory.CreateDirectory(vault);
            ReadingSvgDecodeCache process = ReadingSvgDecodeCache.ProcessForTests;
            using VaultLifecycleViewModel lifecycle = Lifecycle(fixture.Root);
            try
            {
                await lifecycle.OpenVaultAsync(vault);
                StaThread.Run(() => process.Add(
                    nameof(AVaultCloseEmptiesTheProcessCache),
                    EditorInteractionCoordinator.DecodeImage(TinyPng)!,
                    1,
                    process.Generation));
                Assert.True(process.TryGet(nameof(AVaultCloseEmptiesTheProcessCache), long.MaxValue, out _, out _));

                lifecycle.CloseVault();

                Assert.Equal(0, process.Count);
            }
            finally
            {
                ReadingSvgDecodeCache.EmptyForVaultClose();
            }
        }

        /// <summary>#1955 (46-71): a decode still running
        /// when the vault closes is not kept. The close empties the process's
        /// cache while the decode is parked; released, the decode still places
        /// its image, and the cache stays empty. A second open decodes again
        /// and that decode is kept, so the fact does not pass for a cache that
        /// keeps nothing. The note is read through a session of its own and a
        /// second vault is the one closed: a close empties the process's cache
        /// whichever vault it closes.</summary>
        [Fact]
        public async Task ADecodeStillRunningWhenTheVaultClosesIsNotKept()
        {
            using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-cache-close-mid-decode");
            string notes = Path.Combine(fixture.Root, "notes");
            string vault = Path.Combine(fixture.Root, "vault");
            Directory.CreateDirectory(notes);
            Directory.CreateDirectory(vault);
            string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'>"
                + "<!-- ReadingSvgEmbedDecodeTests.ADecodeStillRunningWhenTheVaultClosesIsNotKept -->"
                + "<rect width='8' height='8' fill='teal'/></svg>";
            File.WriteAllText(Path.Combine(notes, "pic.svg"), svg);
            File.WriteAllText(Path.Combine(notes, "host.md"), "![[pic.svg]]\n");
            string key = ReadingSvgDecodeCache.KeyOf(System.Text.Encoding.UTF8.GetBytes(svg));
            ReadingSvgDecodeCache process = ReadingSvgDecodeCache.ProcessForTests;
            var bodies = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            bool ranOut = false;
            using VaultLifecycleViewModel lifecycle = Lifecycle(fixture.Root);
            ReadingSvgDecodeCache.ProcessCacheOffForTests = false;
            try
            {
                await lifecycle.OpenVaultAsync(vault);
                Task opened = Task.Run(() => StaThread.Run(() =>
                {
                    using VaultSession session = Scanned(notes);
                    var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
                    EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
                    // The wait outlasts the park, so the decode ends only
                    // once the fact releases it.
                    EditorInteractionCoordinator.SvgDecodeBudgetMillisecondsForTests =
                        (int)Parks.Bound.TotalMilliseconds;
                    EditorInteractionCoordinator.SvgDecodeBodyForTests = (bytes, reserve) =>
                    {
                        bodies.Enqueue(System.Text.Encoding.UTF8.GetString(bytes));
                        entered.Set();
                        if (!release.Wait(Parks.Bound))
                        {
                            Volatile.Write(ref ranOut, true);
                        }

                        return reserve(64 * 4) ? TinyPng : null;
                    };
                    try
                    {
                        using (WorkspaceTabViewModel held = ReadingTab(session, "host.md"))
                        {
                            Assert.Single(
                                BlocksOf(Assert.IsType<ReadingContentViewModel>(held.Reading).Document!.Blocks),
                                PlacesADecodedImage);
                        }
                        Assert.False(
                            process.TryGet(key, long.MaxValue, out _, out _),
                            "the decode that ended after the vault closed was kept");

                        using WorkspaceTabViewModel again = ReadingTab(session, "host.md");
                        Assert.Single(
                            BlocksOf(Assert.IsType<ReadingContentViewModel>(again.Reading).Document!.Blocks),
                            PlacesADecodedImage);
                        Assert.Equal(new[] { svg, svg }, bodies);
                        Assert.True(
                            process.TryGet(key, long.MaxValue, out _, out _),
                            "the decode made after the vault closed was not kept");
                    }
                    finally
                    {
                        EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                        EditorInteractionCoordinator.SvgDecodeBudgetMillisecondsForTests = null;
                        EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                        Assert.True(
                            SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                            "a decoder never ended");
                    }
                }));
                Assert.True(entered.Wait(UnhurriedSvgDecodes.LandingWait()), "the decode never started");

                lifecycle.CloseVault();
                release.Set();

                await opened;
                Assert.False(Volatile.Read(ref ranOut), "the held decode ran out before its release");
            }
            finally
            {
                release.Set();
                ReadingSvgDecodeCache.EmptyForVaultClose();
                UnhurriedSvgDecodes.LetEveryRealDecodeFinish();
            }
        }

        /// <summary>#1955 (46-71): a refresh that began before
        /// the vault closed keeps nothing it decodes after the close. The
        /// refresh is held in its embed stage, before the SVG resolves and
        /// is decoded, while a vault closes; released, it decodes the SVG's
        /// new bytes and places the image, and the cache does not hold them.
        /// A refresh after the close decodes them again and keeps them, so
        /// the fact does not pass for a cache that keeps nothing.</summary>
        [Fact]
        public async Task ARefreshThatBeganBeforeTheVaultClosedKeepsNothing()
        {
            using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-cache-refresh-across-close");
            string notes = Path.Combine(fixture.Root, "notes");
            string vault = Path.Combine(fixture.Root, "vault");
            Directory.CreateDirectory(notes);
            Directory.CreateDirectory(vault);
            string before = "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'>"
                + "<!-- ReadingSvgEmbedDecodeTests.ARefreshThatBeganBeforeTheVaultClosedKeepsNothing -->"
                + "<rect width='8' height='8' fill='navy'/></svg>";
            string after = before.Replace("navy", "maroon", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(notes, "pic.svg"), before);
            File.WriteAllText(Path.Combine(notes, "host.md"), "![[pic.svg]]\n");
            string key = ReadingSvgDecodeCache.KeyOf(System.Text.Encoding.UTF8.GetBytes(after));
            ReadingSvgDecodeCache process = ReadingSvgDecodeCache.ProcessForTests;
            var bodies = new System.Collections.Concurrent.ConcurrentQueue<string>();
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            bool ranOut = false;
            using VaultLifecycleViewModel lifecycle = Lifecycle(fixture.Root);
            ReadingSvgDecodeCache.ProcessCacheOffForTests = false;
            try
            {
                await lifecycle.OpenVaultAsync(vault);
                Task refreshed = Task.Run(() => StaThread.Run(() =>
                {
                    using VaultSession session = Scanned(notes);
                    var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
                    EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
                    EditorInteractionCoordinator.SvgDecodeBodyForTests = (bytes, reserve) =>
                    {
                        bodies.Enqueue(System.Text.Encoding.UTF8.GetString(bytes));
                        return reserve(64 * 4) ? TinyPng : null;
                    };
                    try
                    {
                        using WorkspaceTabViewModel tab = ReadingTab(session, "host.md");
                        ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                        File.WriteAllText(Path.Combine(notes, "pic.svg"), after);
                        reading.EmbedFaultForTests = () =>
                        {
                            entered.Set();
                            if (!release.Wait(Parks.Bound))
                            {
                                Volatile.Write(ref ranOut, true);
                            }

                            return null;
                        };

                        reading.Refresh();

                        reading.EmbedFaultForTests = null;
                        Assert.Single(BlocksOf(reading.Document!.Blocks), PlacesADecodedImage);
                        Assert.False(
                            process.TryGet(key, long.MaxValue, out _, out _),
                            "the refresh that began before the vault closed kept its decode");

                        reading.Refresh();

                        Assert.Equal(new[] { before, after, after }, bodies);
                        Assert.True(
                            process.TryGet(key, long.MaxValue, out _, out _),
                            "the refresh after the vault closed did not keep its decode");
                    }
                    finally
                    {
                        EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                        EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                        Assert.True(
                            SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                            "a decoder never ended");
                    }
                }));
                Assert.True(entered.Wait(UnhurriedSvgDecodes.LandingWait()), "the refresh never reached its embeds");

                lifecycle.CloseVault();
                release.Set();

                await refreshed;
                Assert.False(Volatile.Read(ref ranOut), "the held refresh ran out before its release");
            }
            finally
            {
                release.Set();
                ReadingSvgDecodeCache.EmptyForVaultClose();
                UnhurriedSvgDecodes.LetEveryRealDecodeFinish();
            }
        }

        /// <summary>A vault lifecycle that asks nothing and says nothing, with
        /// its recent-vaults store under <paramref name="root"/>.</summary>
        private static VaultLifecycleViewModel Lifecycle(string root) =>
            new(
                pickVault: () => Task.FromResult<string?>(null),
                enqueueUi: action => action(),
                confirmRemoveMissingRecent: path => Task.FromResult(true),
                recentVaultsStore: new RecentVaultsStore(Path.Combine(root, "device-state", "recent-vaults.json")),
                announce: spoken => { });
    }

    /// <summary>Runs <paramref name="body"/> on an STA thread with its own
    /// decoder slots and its own decode cache. Each decode's body is counted
    /// by its document and hands back a one-pixel PNG for the 64 pixels an
    /// 8x8 SVG reserves.</summary>
    private static void WithAKeptDecodeCache(
        string root,
        Action<VaultSession, System.Collections.Concurrent.ConcurrentQueue<string>, ReadingSvgDecodeCache> body)
    {
        var bodies = new System.Collections.Concurrent.ConcurrentQueue<string>();
        StaThread.Run(() =>
        {
            using VaultSession session = Scanned(root);
            var slots = new EditorInteractionCoordinator.SvgDecodeSlots();
            var cache = new ReadingSvgDecodeCache();
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = slots;
            EditorInteractionCoordinator.SvgDecodeBodyForTests = (bytes, reserve) =>
            {
                bodies.Enqueue(System.Text.Encoding.UTF8.GetString(bytes));
                return reserve(64 * 4) ? TinyPng : null;
            };
            ReadingSvgDecodeCache.ForTests = cache;
            try
            {
                body(session, bodies, cache);
            }
            finally
            {
                ReadingSvgDecodeCache.ForTests = null;
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                Assert.True(
                    SpinWait.SpinUntil(() => Volatile.Read(ref slots.Live) == 0, TimeSpan.FromSeconds(10)),
                    "a decoder never ended");
            }
        });
    }

    /// <summary>The 8x8 test SVG in a fill of its own, so its bytes are its
    /// own (#1635 remembers a decode by its bytes).</summary>
    private static string FilledSvg(string fill) =>
        "<svg xmlns='http://www.w3.org/2000/svg' width='8' height='8'>"
        + $"<rect width='8' height='8' fill='{fill}'/></svg>";

    /// <summary>What each card says of the decode sentences, in the order of
    /// <paramref name="files"/>, which is the cards' order: a card runs from
    /// its file's name to the next card's.</summary>
    private static string[] CardSentences(FlowDocument document, params string[] files)
    {
        string text = TextOf(document);
        string[] sentences = [TookLonger, ProjectionSpent, Busy, PoolNotice, TooLongToDecode];
        var said = new string[files.Length];
        int start = 0;
        for (int index = 0; index < files.Length; index++)
        {
            start = text.IndexOf(files[index], start, StringComparison.Ordinal);
            Assert.True(start >= 0, $"no card names {files[index]}: {text}");
            int end = index + 1 < files.Length
                ? text.IndexOf(files[index + 1], start, StringComparison.Ordinal)
                : text.Length;
            Assert.True(end > start, $"the cards are out of order: {text}");
            string card = text[start..end];
            said[index] = string.Join(
                " | ", sentences.Where(sentence => card.Contains(sentence, StringComparison.Ordinal)));
        }
        return said;
    }

    /// <summary>The decoded-pixel pool bounds the worker's SVG decodes, as it
    /// bounded the builder's (W3-5 round 5): each decode reserves its pixels
    /// before its raster is allocated, and once the pool is spent a later
    /// distinct SVG never enters the decoder and keeps its header with the
    /// budget notice (Codex on #1634: decoding every SVG up front let a note
    /// of many small SVGs hold ten times the pool).</summary>
    [Fact]
    public void DistinctSvgsPastThePixelPoolNeverEnterTheDecoder()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-pool");
        foreach (string name in (string[])["a", "b", "c"])
        {
            File.WriteAllText(Path.Combine(fixture.Root, $"{name}.svg"), Svg);
        }
        File.WriteAllText(
            Path.Combine(fixture.Root, "host.md"), "![[a.svg]]\n\n![[b.svg]]\n\n![[c.svg]]\n");
        var decoded = new List<string>();
        ReadingContentViewModel.EmbedSvgDecodeProbeForTests = decoded.Add;
        // An 8x8 SVG rasterises to 64 pixels: the pool admits the first only.
        ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = 64;
        try
        {
            StaThread.Run(() =>
            {
                using VaultSession session = Scanned(fixture.Root);
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                FlowDocument document = reading.Document!;

                Assert.Equal(["a.svg"], decoded);
                Assert.Single(
                    BlocksOf(document.Blocks),
                    PlacesADecodedImage);
                Assert.Equal(
                    2,
                    System.Text.RegularExpressions.Regex.Matches(
                        TextOf(document), "over this note's embedded-image budget").Count);
            });
        }
        finally
        {
            ReadingContentViewModel.EmbedSvgDecodeProbeForTests = null;
            ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = null;
        }
    }

    /// <summary>SVGs and rasters share one decoded-pixel budget (Codex round
    /// 2 on #1634): what the worker's SVG decodes reserved is spent before
    /// the build decodes a raster, so a raster past the shared pool never
    /// enters the decoder, where two pools let a mixed note hold twice the
    /// budget.</summary>
    [Fact]
    public void SvgsAndRastersShareOneDecodedPixelPool()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-shared-pool");
        File.WriteAllText(Path.Combine(fixture.Root, "a.svg"), Svg);
        File.WriteAllBytes(Path.Combine(fixture.Root, "b.png"), TinyPng);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[a.svg]]\n\n![[b.png]]\n");
        var rasters = new List<string>();
        ReadingDocumentBuilder.EmbedImageDecodeProbeForTests = rasters.Add;
        // The 8x8 SVG spends the whole 64-pixel pool on the worker.
        ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = 64;
        try
        {
            StaThread.Run(() =>
            {
                using VaultSession session = Scanned(fixture.Root);
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                FlowDocument document = Assert.IsType<ReadingContentViewModel>(tab.Reading).Document!;

                Assert.Empty(rasters);
                Assert.Single(
                    BlocksOf(document.Blocks),
                    PlacesADecodedImage);
                Assert.Contains("over this note's embedded-image budget", TextOf(document), StringComparison.Ordinal);
            });
        }
        finally
        {
            ReadingDocumentBuilder.EmbedImageDecodeProbeForTests = null;
            ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = null;
        }
    }

    /// <summary>Only an SVG the publish will render decodes on the worker
    /// (Codex round 3 on #1634): one past the block ceiling neither decodes
    /// nor spends the pool, so a shown raster before it keeps its image.</summary>
    [Fact]
    public void AnSvgPastTheRenderCeilingNeitherDecodesNorSpendsThePool()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-ceiling");
        File.WriteAllText(Path.Combine(fixture.Root, "a.svg"), Svg);
        File.WriteAllBytes(Path.Combine(fixture.Root, "b.png"), TinyPng);
        var note = new System.Text.StringBuilder("![[b.png]]\n\n");
        for (int index = 0; index < ReadingContentViewModel.MaximumRenderedBlocks + 50; index++)
        {
            note.Append("Line ").Append(index).Append(".\n\n");
        }
        note.Append("![[a.svg]]\n");
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), note.ToString());
        var decoded = new List<string>();
        ReadingContentViewModel.EmbedSvgDecodeProbeForTests = decoded.Add;
        // The SVG would spend this whole pool; the 1x1 PNG needs one pixel.
        ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = 64;
        try
        {
            StaThread.Run(() =>
            {
                using VaultSession session = Scanned(fixture.Root);
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                FlowDocument document = Assert.IsType<ReadingContentViewModel>(tab.Reading).Document!;

                Assert.Empty(decoded);
                Assert.Single(
                    BlocksOf(document.Blocks),
                    PlacesADecodedImage);
            });
        }
        finally
        {
            ReadingContentViewModel.EmbedSvgDecodeProbeForTests = null;
            ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = null;
        }
    }

    /// <summary>What an SVG decode reserved is part of the projection's
    /// identity (Codex round 3 on #1634): the same failed decode, once after
    /// its reservation and once before, leaves the rasters different pools,
    /// so the refresh rebuilds and the raster the second pool admits shows.</summary>
    [Fact]
    public void ARefreshWhoseSvgReservedLessShowsTheRasterItNowAdmits()
    {
        using FixtureVault fixture = FixtureVault.Create(0, "reading-svg-embed-reserved");
        File.WriteAllText(Path.Combine(fixture.Root, "a.svg"), Svg);
        File.WriteAllBytes(Path.Combine(fixture.Root, "b.png"), TinyPng);
        File.WriteAllText(Path.Combine(fixture.Root, "host.md"), "![[a.svg]]\n\n![[b.png]]\n");
        ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = 64;
        bool reserveFirst = true;
        StaThread.Run(() =>
        {
            // Both decodes fail; the first after reserving the whole pool.
            EditorInteractionCoordinator.SvgDecodeSlotsForTests = new EditorInteractionCoordinator.SvgDecodeSlots();
            EditorInteractionCoordinator.SvgDecodeBodyForTests = (bytes, reserve) =>
            {
                if (reserveFirst)
                {
                    bool admitted = reserve(64 * 4);
                    Assert.True(admitted, "the first decode's reservation was refused");
                }
                return null;
            };
            try
            {
                using VaultSession session = Scanned(fixture.Root);
                using var tab = new WorkspaceTabViewModel(
                    session,
                    new WorkspaceTabState(
                        Guid.NewGuid(),
                        new WorkspaceItemState(WorkspaceItemKind.Markdown, "host.md")),
                    startInteractionBackgroundWork: false);
                tab.ToggleViewMode();
                ReadingContentViewModel reading = Assert.IsType<ReadingContentViewModel>(tab.Reading);
                Assert.DoesNotContain(
                    BlocksOf(reading.Document!.Blocks),
                    PlacesADecodedImage);

                reserveFirst = false;
                reading.Refresh();

                Assert.Single(
                    BlocksOf(reading.Document!.Blocks),
                    PlacesADecodedImage);
            }
            finally
            {
                EditorInteractionCoordinator.SvgDecodeBodyForTests = null;
                EditorInteractionCoordinator.SvgDecodeSlotsForTests = null;
                ReadingDocumentBuilder.ProjectionEmbedDecodedPixelBudgetOverrideForTests = null;
            }
        });
    }

    private static readonly byte[] TinyPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8"
        + "z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static string TextOf(FlowDocument document) =>
        new TextRange(document.ContentStart, document.ContentEnd).Text;

    private static IEnumerable<Block> BlocksOf(BlockCollection blocks)
    {
        foreach (Block block in blocks)
        {
            yield return block;
            if (block is Section section)
            {
                foreach (Block inner in BlocksOf(section.Blocks))
                {
                    yield return inner;
                }
            }
        }
    }

    /// <summary>A block that places a decoded embed image, in whatever
    /// container: since #1708 (CB-20) a paragraph of the image's name as a
    /// hidden run and the image, before it a block of its own. Either shape
    /// counts, so a check that no image was placed stays a real one.</summary>
    private static bool PlacesADecodedImage(Block block) => block switch
    {
        BlockUIContainer { Child: ReadingDiagramImage { Source: not null } } => true,
        Paragraph paragraph => paragraph.Inlines.OfType<InlineUIContainer>()
            .Any(container => container.Child is ReadingDiagramImage { Source: not null }),
        _ => false,
    };

    private static VaultSession Scanned(string root)
    {
        VaultSession session = VaultSession.OpenFilesystem(root);
        using var cancel = new CancelToken();
        session.ScanInitial(cancel);
        return session;
    }
}

/// <summary>#1955 (46-71): the facts on the reading view's process-wide SVG
/// decode cache run alone. A vault close anywhere in the process empties it,
/// so a parallel fact's close could empty it between two of a fact's opens;
/// and while a fact has it on, a parallel fact's projection would use
/// it.</summary>
[CollectionDefinition(nameof(ReadingSvgProcessCacheCollection), DisableParallelization = true)]
public sealed class ReadingSvgProcessCacheCollection;
