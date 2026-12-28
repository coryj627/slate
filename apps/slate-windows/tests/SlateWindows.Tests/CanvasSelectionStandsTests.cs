// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Canvas;
using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-37 (#1724, CD25): the selection a reader makes stands against
/// the publications already on their way, and only a load falls back to the
/// first row. The worker scheduler's facts build the document on an STA
/// thread under WPF's dispatcher context, so its bodies run on the pool and
/// its applies are posted back: a selection change can land after a worker
/// has published and before its posted apply runs (Design 2), or while a
/// mutation's refresh is between building its rows and republishing them
/// (Design 3). The change rule's unit cases (Design 4) drive every kind that
/// keeps or clears the selection through its own verb, and the load guards
/// hold the first-row seat a load keeps. The board's halves are in
/// <see cref="CanvasRendererPeerTests"/>.
/// </summary>
public sealed class CanvasSelectionStandsTests : IDisposable
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

    private readonly FixtureVault _fixture;
    private readonly VaultSession _session;

    public CanvasSelectionStandsTests()
    {
        _fixture = FixtureVault.Create(0, "canvas-selection-stands");
        _session = VaultSession.OpenFilesystem(_fixture.Root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    /// <summary>Design 2: a worker has published an edit's refresh, or a
    /// reload, with its seat resolved against Alpha; the reader deselects or
    /// moves to Beta before the posted apply runs. The apply seats what the
    /// reader chose, and the applied intent says the same, except that a
    /// load keeps the first-row seat (CD25, the diff red team's F2): a
    /// deselect made before a reload's apply seats the first row, as one
    /// made before the reload's worker published does.</summary>
    [Theory]
    [InlineData("edit", null)]
    [InlineData("edit", "b")]
    [InlineData("reload", null)]
    [InlineData("reload", "b")]
    public void ASelectionChangeBeforeAWorkersApplyStands(string change, string? newer) => StaThread.RunPumped(() =>
    {
        WriteNewestCanvas();
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas");
        try
        {
            LoadAndSettle(document);
            document.SeatSelectionSilently("a");
            Assert.Equal("a", document.AppliedPublication!.SelectedIntent);
            if (change == "edit")
            {
                _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
            }
            else
            {
                Rewrite("newest.canvas", "Beta", "Beta outside");
                document.Load();
            }
            CanvasPopulation? applied = document.AppliedPopulation;
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the worker finished.");
            Assert.Same(applied, document.AppliedPopulation);

            document.SelectNode(newer, announce: false);
            PumpedDispatcher.Drain();

            Assert.NotSame(applied, document.AppliedPopulation);
            string? expected = change == "reload" && newer is null ? document.Outline[0].NodeId : newer;
            Assert.NotEqual("a", expected);
            Assert.True(
                document.Selection.Selected == expected,
                $"the {change}'s apply seated {document.Selection.Selected ?? "nothing"} where {expected ?? "nothing"} was owed after the reader's {newer ?? "deselect"}.");
            Assert.Equal(expected, document.AppliedPublication!.SelectedIntent);
        }
        finally
        {
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>Design 2's load arm: a reload removes Beta, and the reader
    /// moves to Beta (still a row they can see) before its posted apply runs.
    /// The newest intent no longer resolves, so the load seats the first
    /// row, as CD25 keeps for a load, and never the Alpha it resolved
    /// before.</summary>
    [Fact]
    public void AReloadWhoseNewestIntentIsGoneSeatsTheFirstRow() => StaThread.RunPumped(() =>
    {
        WriteNewestCanvas();
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas");
        try
        {
            LoadAndSettle(document);
            document.SeatSelectionSilently("a");
            WriteCanvas(
                "newest.canvas",
                [Card("near", "Near", 40, 40), Card("a", "Alpha", 20_000, 40)],
                [Edge("e2", "near", "near", "loops")]);
            document.Load();
            CanvasPopulation? applied = document.AppliedPopulation;
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the worker finished.");
            Assert.Same(applied, document.AppliedPopulation);

            document.SelectNode("b", announce: false);
            PumpedDispatcher.Drain();

            Assert.DoesNotContain(document.Outline, row => row.NodeId == "b");
            string first = document.Outline[0].NodeId;
            Assert.NotEqual("a", first);
            Assert.Equal(first, document.Selection.Selected);
        }
        finally
        {
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>Design 3: the probe point holds an edit's refresh after its
    /// rows are built and before it republishes; the reader deselects; the
    /// refresh goes on. The KeepSelection seat is read inside the publish, so
    /// it keeps the deselect, and the applied intent is null.</summary>
    [Fact]
    public void ADeselectBetweenTheSeatReadAndTheStampStands() => StaThread.RunPumped(() =>
    {
        CancellationToken fact = StaThread.Current;
        WriteNewestCanvas();
        var reached = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var probe = new CanvasLoadProbeForTests
        {
            OnPoint = point =>
            {
                if (point == CanvasLoadPoint.RefreshBuilt)
                {
                    reached.Set();
                    _ = Parks.Hold(release, fact);
                }
            },
        };
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas", probe);
        try
        {
            LoadAndSettle(document);
            document.SeatSelectionSilently("a");
            CanvasPopulation? applied = document.AppliedPopulation;
            _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
            Assert.True(reached.Wait(Bound), "premise: the refresh reached its probe point.");

            document.SelectNode(null, announce: false);
            Assert.Null(document.AppliedPublication!.SelectedIntent);
            release.Set();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the worker finished.");
            Assert.True(PumpedDispatcher.PumpUntil(() => !ReferenceEquals(applied, document.AppliedPopulation)));

            Assert.True(
                document.Selection.Selected is null,
                $"the refresh stamped {document.Selection.Selected} over the deselect.");
            Assert.Null(document.AppliedPublication!.SelectedIntent);
        }
        finally
        {
            release.Set();
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>Codex round 1 (I1): a selection the reader makes while a
    /// Delete's or a New Card's refresh runs stands over the effect the verb
    /// declared. The probe point holds the refresh after its rows are built;
    /// the reader moves to Beta or deselects; the refresh goes on. The verb's
    /// clear or its created seat applies only when the reader has not chosen
    /// since the gesture. A return to the gesture's own selection (Alpha,
    /// Beta, Alpha; nothing, Beta, nothing) is a choice too, told by the
    /// publication's intent revision rather than its value (the lead's
    /// ruling on Codex round 2). Delete has no return row: the card it
    /// removes is the gesture's selection, so a return to it resolves to
    /// nothing, the clear's own outcome.</summary>
    /// <param name="start">The selection at the gesture, "-" for nothing.</param>
    /// <param name="moves">The reader's changes while the refresh is held,
    /// comma separated, "-" for a deselect; the last one is owed.</param>
    [Theory]
    [InlineData("delete", "a", "b")]
    [InlineData("new card", "a", "b")]
    [InlineData("new card", "a", "-")]
    [InlineData("new card", "a", "b,a")]
    [InlineData("new card", "-", "b,-")]
    public void ASelectionChangeWhileAClearOrCreateRefreshRunsStands(string verb, string start, string moves) => StaThread.RunPumped(() =>
    {
        CancellationToken fact = StaThread.Current;
        string?[] changes = [.. moves.Split(',').Select(static move => move == "-" ? null : move)];
        string? newer = changes[^1];
        WriteNewestCanvas();
        var reached = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var probe = new CanvasLoadProbeForTests
        {
            OnPoint = point =>
            {
                if (point == CanvasLoadPoint.RefreshBuilt)
                {
                    reached.Set();
                    _ = Parks.Hold(release, fact);
                }
            },
        };
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas", probe);
        try
        {
            LoadAndSettle(document);
            document.SeatSelectionSilently(start == "-" ? null : start);
            CanvasPopulation? applied = document.AppliedPopulation;
            if (verb == "delete")
            {
                document.CanvasDeleteSelection();
            }
            else
            {
                document.CanvasNewCard();
            }
            Assert.True(reached.Wait(Bound), "premise: the refresh reached its probe point.");

            foreach (string? change in changes)
            {
                document.SelectNode(change, announce: false);
                Assert.Equal(change, document.AppliedPublication!.SelectedIntent);
            }
            release.Set();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the worker finished.");
            Assert.True(PumpedDispatcher.PumpUntil(() => !ReferenceEquals(applied, document.AppliedPopulation)));
            PumpedDispatcher.Drain();

            Assert.True(
                document.Selection.Selected == newer,
                $"the {verb}'s effect seated {document.Selection.Selected ?? "nothing"} over the reader's {newer ?? "deselect"}.");
            Assert.Equal(newer, document.AppliedPublication!.SelectedIntent);
        }
        finally
        {
            release.Set();
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>A landing is not a choice the reader made. Nothing is
    /// selected; New Card's refresh is held after its rows are built; the
    /// table or the outline takes the keys, as the palette's restore lands
    /// them, and seats its first shown row silently; the refresh goes on. The
    /// card the verb created is seated, as it is when nothing lands, and the
    /// applied intent says the same. Neither projection is hosted, so no row
    /// can take the keys: the table's landing seats its first shown row by
    /// its fallback, and the outline's delivery seats its first row before
    /// it looks for the row's container.</summary>
    [Theory]
    [InlineData("table")]
    [InlineData("outline")]
    public void ALandingWhileANewCardsRefreshRunsLeavesTheNewCardSeated(string projection) => StaThread.RunPumped(() =>
    {
        CancellationToken fact = StaThread.Current;
        WriteNewestCanvas();
        var reached = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var probe = new CanvasLoadProbeForTests
        {
            OnPoint = point =>
            {
                if (point == CanvasLoadPoint.RefreshBuilt)
                {
                    reached.Set();
                    _ = Parks.Hold(release, fact, Parks.Bound);
                }
            },
        };
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas", probe);
        try
        {
            LoadAndSettle(document);
            CanvasTableView? table = projection == "table" ? new CanvasTableView { Model = document } : null;
            CanvasOutlineView? outline = projection == "outline" ? new CanvasOutlineView { Model = document } : null;
            document.SelectNode(null, announce: false);
            Assert.Null(document.AppliedPublication!.SelectedIntent);
            string firstShown = table is not null
                ? Assert.IsType<CanvasTableRow>(table.GridForTests.Grid.Items[0]).NodeId
                : outline!.RootsForTests[0].Id;
            string[] before = [.. document.Outline.Select(static row => row.NodeId)];
            CanvasPopulation? applied = document.AppliedPopulation;
            document.CanvasNewCard();
            Assert.True(reached.Wait(Bound), "premise: the refresh reached its probe point.");

            _ = table is not null ? table.FocusGrid() : outline!.FocusTree();
            Assert.Equal(firstShown, document.Selection.Selected);
            Assert.Equal(firstShown, document.AppliedPublication!.SelectedIntent);
            release.Set();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the worker finished.");
            Assert.True(PumpedDispatcher.PumpUntil(() => !ReferenceEquals(applied, document.AppliedPopulation)));
            PumpedDispatcher.Drain();

            string created = Assert.Single(document.Outline.Select(static row => row.NodeId), id => !before.Contains(id));
            Assert.True(
                document.Selection.Selected == created,
                $"the {projection}'s landing on {firstShown} took the seat from the new card; {document.Selection.Selected ?? "nothing"} is seated.");
            Assert.Equal(created, document.AppliedPublication!.SelectedIntent);
        }
        finally
        {
            release.Set();
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>The apply's own seat is not a choice the reader made either.
    /// Beta is seated and its outline row holds the keys; Delete's worker
    /// publishes, and its apply waits on the dispatcher; New Card is admitted
    /// then, and its refresh is held after its rows are built. Delete's apply
    /// runs: the outline gives the keys to Alpha, the row before Beta's
    /// place, and seats it there, and the apply publishes that seat once it
    /// ends. The refresh goes on. The card New Card created is seated, as it
    /// is when nothing lands, and the applied intent says the same.</summary>
    [Fact]
    public void AnApplysOwnSeatBeforeANewCardsRefreshLeavesTheNewCardSeated() => StaThread.RunPumped(() =>
    {
        CancellationToken fact = StaThread.Current;
        WriteNewestCanvas();
        var armed = new ManualResetEventSlim();
        var reached = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var probe = new CanvasLoadProbeForTests
        {
            OnPoint = point =>
            {
                // New Card's refresh only: Delete's runs through.
                if (point == CanvasLoadPoint.RefreshBuilt && armed.IsSet)
                {
                    reached.Set();
                    _ = Parks.Hold(release, fact, Parks.Bound);
                }
            },
        };
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas", probe);
        System.Windows.Window? window = null;
        try
        {
            LoadAndSettle(document);
            var surface = new CanvasSurfaceView { Model = document };
            window = new System.Windows.Window
            {
                Content = surface,
                Width = 900,
                Height = 700,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            Assert.Equal(CanvasSurfaceKind.Outline, document.Selection.ActiveSurface);
            document.SeatSelectionSilently("b");
            PumpedDispatcher.Drain();
            Assert.NotNull(surface.OutlineForTests.DeliverFocus("b"));
            Assert.True(surface.OutlineForTests.HasKeyboardFocus, "premise: Beta's row took the keys.");
            string[] before = [.. document.Outline.Select(static row => row.NodeId)];
            CanvasPopulation? applied = document.AppliedPopulation;

            document.CanvasDeleteSelection();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: Delete's worker finished.");
            Assert.Same(applied, document.AppliedPopulation);
            armed.Set();
            document.CanvasNewCard();
            Assert.True(reached.Wait(Bound), "premise: New Card's refresh reached its probe point.");

            PumpedDispatcher.Drain();
            Assert.DoesNotContain(document.Outline, row => row.NodeId == "b");
            Assert.Equal("a", document.Selection.Selected);
            Assert.Equal("a", document.AppliedPublication!.SelectedIntent);
            CanvasPopulation? deleted = document.AppliedPopulation;
            release.Set();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the worker finished.");
            Assert.True(PumpedDispatcher.PumpUntil(() => !ReferenceEquals(deleted, document.AppliedPopulation)));

            string created = Assert.Single(document.Outline.Select(static row => row.NodeId), id => !before.Contains(id));
            Assert.True(
                document.Selection.Selected == created,
                $"the apply's own seat on Alpha took the seat from the new card; {document.Selection.Selected ?? "nothing"} is seated.");
            Assert.Equal(created, document.AppliedPublication!.SelectedIntent);
        }
        finally
        {
            release.Set();
            window?.Close();
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>#2099, with the dispatcher held: a Delete whose refresh
    /// fails once is presented by the next read on the worker, and a second
    /// Delete is pressed after that worker finished and before its posted
    /// apply ran, while Alpha is still seated. One card goes off disk and
    /// "Deleted" is spoken once. The second Delete is admitted against the
    /// recovery's publication, which is current, and core refuses a delete
    /// of a card that is gone, so the reader hears the existing canvas
    /// action failure once.</summary>
    [Fact]
    public void TwoDeletesBeforeTheFirstAppliesAfterARefreshThatFailsOnceRemoveOneCard() => StaThread.RunPumped(() =>
    {
        WriteNewestCanvas();
        int refreshes = 0;
        var probe = new CanvasLoadProbeForTests
        {
            OnPoint = point =>
            {
                if (point == CanvasLoadPoint.RefreshBuilt && Interlocked.Increment(ref refreshes) == 1)
                {
                    throw new VaultException.Io("the refresh read failed");
                }
            },
        };
        var spoken = new List<RenderedAnnouncement>();
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas", probe, spoken.Add);
        try
        {
            LoadAndSettle(document);
            document.SeatSelectionSilently("a");
            PumpedDispatcher.Drain();
            CanvasPopulation? applied = document.AppliedPopulation;
            spoken.Clear();

            document.CanvasDeleteSelection();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the first Delete's worker finished.");
            Assert.Same(applied, document.AppliedPopulation);
            Assert.True(document.Selection.Selected == "a", "premise: Alpha is still seated before the first Delete's apply.");
            document.CanvasDeleteSelection();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the second Delete's worker finished.");
            PumpedDispatcher.Drain();
            document.AnnouncerForTests.FlushForTests();

            Assert.True(Volatile.Read(ref refreshes) >= 1, "premise: the first Delete's refresh reached its rows and failed.");
            string disk = File.ReadAllText(Path.Combine(_fixture.Root, "newest.canvas"));
            Assert.DoesNotContain("Alpha", disk, StringComparison.Ordinal);
            Assert.Contains("Beta", disk, StringComparison.Ordinal);
            Assert.Contains("Near", disk, StringComparison.Ordinal);
            Assert.Equal(1, spoken.Count(line => line.Text.StartsWith("Deleted ", StringComparison.Ordinal)));
            Assert.Equal(
                1, spoken.Count(line => line.Text.StartsWith("Canvas action failed: ", StringComparison.Ordinal)));
        }
        finally
        {
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>#2099, with the dispatcher held: a Delete's refresh read
    /// fails, so the commit is marked unpresented and read from disk once
    /// more under the gate the Delete holds. A second Delete pressed while
    /// that read is held hears the RefreshPending sentence once and writes
    /// nothing. It owes no reload: the recovery stores an owed id only after
    /// its rows miss the change, and these rows show it, so no load opens.
    /// Then the recovery presents the Delete, and "Deleted" is spoken
    /// once.</summary>
    [Fact]
    public void AWritePressedWhileTheRecoveryReadsHearsRefreshPendingAndOwesNoReload() => StaThread.RunPumped(() =>
    {
        CancellationToken fact = StaThread.Current;
        WriteNewestCanvas();
        int refreshes = 0;
        int loads = 0;
        var reached = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var probe = new CanvasLoadProbeForTests
        {
            OnPoint = point =>
            {
                if (point == CanvasLoadPoint.Built)
                {
                    _ = Interlocked.Increment(ref loads);
                    return;
                }
                if (point != CanvasLoadPoint.RefreshBuilt)
                {
                    return;
                }
                int refresh = Interlocked.Increment(ref refreshes);
                if (refresh == 1)
                {
                    throw new VaultException.Io("the refresh read failed");
                }
                if (refresh == 2)
                {
                    reached.Set();
                    _ = Parks.Hold(release, fact);
                }
            },
        };
        var spoken = new List<RenderedAnnouncement>();
        CanvasDocumentViewModel document = OpenOnWorker("newest.canvas", probe, spoken.Add);
        try
        {
            LoadAndSettle(document);
            document.SeatSelectionSilently("a");
            PumpedDispatcher.Drain();
            int opened = Volatile.Read(ref loads);
            Assert.True(opened >= 1, "premise: the open reached its built rows.");
            spoken.Clear();

            document.CanvasDeleteSelection();
            Assert.True(reached.Wait(Bound), "premise: the recovery's read reached its probe point.");
            Assert.True(document.Selection.Selected == "a", "premise: Alpha is still seated while the recovery reads.");
            document.CanvasDeleteSelection();
            release.Set();
            Assert.True(document.DrainForTests().Wait(Bound), "premise: the Delete's worker finished.");
            PumpedDispatcher.Drain();
            document.AnnouncerForTests.FlushForTests();

            Assert.Equal(
                1,
                spoken.Count(line => line.Text.StartsWith(
                    "Your last change is saved but not shown yet. Refresh to see it before making more changes.",
                    StringComparison.Ordinal)));
            Assert.Equal(opened, Volatile.Read(ref loads));
            Assert.DoesNotContain(
                spoken, line => line.Text.StartsWith("Canvas action failed: ", StringComparison.Ordinal));
            Assert.Equal(1, spoken.Count(line => line.Text.StartsWith("Deleted ", StringComparison.Ordinal)));
            string disk = File.ReadAllText(Path.Combine(_fixture.Root, "newest.canvas"));
            Assert.DoesNotContain("Alpha", disk, StringComparison.Ordinal);
            Assert.Contains("Beta", disk, StringComparison.Ordinal);
            Assert.Null(document.AppliedPublication!.CommittedUnpresented);
        }
        finally
        {
            release.Set();
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>A guard for CD25: a load with nothing selected seats the first
    /// row (opening, reloading after an outside edit, retargeting after a
    /// rename), on either scheduler.</summary>
    [Theory]
    [InlineData("open", false)]
    [InlineData("open", true)]
    [InlineData("reload after an outside edit", false)]
    [InlineData("reload after an outside edit", true)]
    [InlineData("retarget after a rename", false)]
    [InlineData("retarget after a rename", true)]
    public void ALoadWithNothingSelectedSeatsTheFirstRow(string load, bool worker) => StaThread.RunPumped(() =>
    {
        WriteSeatCanvas();
        CanvasDocumentViewModel document = Open("seat.canvas", worker);
        CanvasDocumentViewModel? retargeted = null;
        try
        {
            LoadAndSettle(document);
            CanvasDocumentViewModel loaded = document;
            if (load != "open")
            {
                document.SelectNode(null, announce: false);
                Assert.Null(document.Selection.Selected);
            }
            if (load == "reload after an outside edit")
            {
                Rewrite("seat.canvas", "Beta", "Beta outside");
                LoadAndSettle(document);
            }
            else if (load == "retarget after a rename")
            {
                // The workspace's retarget: a new document at the new path,
                // the old selection seeded (CD-32), then its load.
                File.Move(Path.Combine(_fixture.Root, "seat.canvas"), Path.Combine(_fixture.Root, "renamed.canvas"));
                retargeted = Open("renamed.canvas", worker, retargetedFrom: "seat.canvas");
                retargeted.Selection.SeedFrom(document.Selection);
                LoadAndSettle(retargeted);
                loaded = retargeted;
            }

            Assert.Equal(CanvasLoadState.Ready, loaded.State);
            Assert.Equal(loaded.Outline[0].NodeId, loaded.Selection.Selected);
        }
        finally
        {
            if (retargeted is not null)
            {
                Close(retargeted);
            }
            Close(document);
        }
    }, Bound * 6, "STA test body timed out.");

    /// <summary>Design 4, unit cases: every kind that declares KeepSelection or
    /// ClearSelection and acts with nothing selected, each through its own
    /// verb on the document, leaves nothing selected and publishes no
    /// intent.</summary>
    [Theory]
    [InlineData("edit connection")]
    [InlineData("delete connection")]
    [InlineData("connect")]
    [InlineData("edit card text")]
    [InlineData("rename group")]
    [InlineData("ungroup")]
    [InlineData("delete marked")]
    [InlineData("color marked")]
    [InlineData("group marked")]
    [InlineData("move marked")]
    [InlineData("place marked below a card")]
    [InlineData("align marked with a card")]
    [InlineData("undo")]
    [InlineData("redo")]
    public void TheChangeRuleLeavesNothingSelectedForEveryKeepKind(string kind)
    {
        WriteSeatCanvas();
        CanvasDocumentViewModel document = Open("seat.canvas", worker: false);
        try
        {
            document.Load();
            Assert.Equal(CanvasLoadState.Ready, document.State);
            if (kind == "align marked with a card")
            {
                // Beta moves down to Gamma's line, clear of the group.
                document.SeatSelectionSilently("b");
                document.ToggleMark();
            }
            else if (kind.Contains("marked", StringComparison.Ordinal))
            {
                document.SeatSelectionSilently("a");
                document.ToggleMark();
                document.SeatSelectionSilently("c");
                document.ToggleMark();
            }
            if (kind is "undo" or "redo")
            {
                document.SeatSelectionSilently("b");
                _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
            }
            if (kind == "redo")
            {
                document.SelectNode(null, announce: false);
                document.CanvasUndo();
            }
            document.SelectNode(null, announce: false);
            Assert.Null(document.Selection.Selected);
            CanvasPopulation? before = document.AppliedPopulation;

            switch (kind)
            {
                case "edit connection":
                    _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
                    break;
                case "delete connection":
                    _ = document.CanvasDeleteConnection("e3");
                    break;
                case "connect":
                    document.CanvasConnect("near", "b", "new");
                    break;
                case "edit card text":
                    Assert.True(document.CanvasCommitCardEdit("near", "Near edited"));
                    break;
                case "rename group":
                    _ = document.CanvasRenameGroup("g", "Renamed");
                    break;
                case "ungroup":
                    document.CanvasUngroup("g");
                    break;
                case "delete marked":
                    document.CanvasDeleteMarked();
                    break;
                case "color marked":
                    document.CanvasColorMarked("2");
                    break;
                case "group marked":
                    _ = document.SubmitGroupMarked("Marked group");
                    break;
                case "move marked":
                    document.Navigator.AttachPresenter(new StillPane());
                    Assert.True(document.Navigator.EnterMoveMode(), "premise: the move mode entered.");
                    Assert.True(document.Navigator.ModeStep(1, 0, large: true));
                    Assert.True(document.Modes.Commit());
                    break;
                case "place marked below a card":
                    document.OpenCardPicker(CanvasCardPickerPurpose.PlaceBelow);
                    Assert.True(document.HandleCardPick(document.LastCardPickerRequestForTests!, "near"));
                    break;
                case "align marked with a card":
                    document.OpenCardPicker(CanvasCardPickerPurpose.AlignWith);
                    Assert.True(document.HandleCardPick(document.LastCardPickerRequestForTests!, "c"));
                    break;
                case "undo":
                    document.CanvasUndo();
                    break;
                default:
                    document.CanvasRedo();
                    break;
            }

            Assert.False(ReferenceEquals(before, document.AppliedPopulation), $"premise: the {kind} published a change.");
            Assert.True(
                document.Selection.Selected is null,
                $"the {kind} seated {document.Selection.Selected} with nothing selected.");
            Assert.Null(document.AppliedPublication!.SelectedIntent);
        }
        finally
        {
            document.Shutdown();
        }
    }

    // --- Fixtures and hosting ----------------------------------------------

    private void WriteNewestCanvas() => WriteCanvas(
        "newest.canvas",
        [Card("near", "Near", 40, 40), Card("a", "Alpha", 20_000, 40), Card("b", "Beta", 20_300, 40)],
        [Edge("e1", "b", "a", "far"), Edge("e2", "near", "near", "loops"), Edge("e3", "near", "b", "reaches")]);

    private void WriteSeatCanvas() => WriteCanvas(
        "seat.canvas",
        [
            Card("near", "Near", 40, 40),
            Card("a", "Alpha", 400, 40),
            Card("b", "Beta", 700, 40),
            Group("g", "Zone", 40, 400, 600, 300),
            Card("c", "Gamma", 80, 460),
        ],
        [Edge("e1", "b", "a", "far"), Edge("e2", "near", "near", "loops"), Edge("e3", "near", "b", "reaches")]);

    private static string Card(string id, string text, int x, int y) =>
        $"{{\"id\":\"{id}\",\"type\":\"text\",\"text\":\"{text}\",\"x\":{x},\"y\":{y},\"width\":200,\"height\":100}}";

    private static string Group(string id, string label, int x, int y, int width, int height) =>
        $"{{\"id\":\"{id}\",\"type\":\"group\",\"label\":\"{label}\",\"x\":{x},\"y\":{y},\"width\":{width},\"height\":{height}}}";

    private static string Edge(string id, string from, string to, string label) =>
        $"{{\"id\":\"{id}\",\"fromNode\":\"{from}\",\"toNode\":\"{to}\",\"fromEnd\":\"none\",\"toEnd\":\"arrow\",\"label\":\"{label}\"}}";

    private void WriteCanvas(string name, string[] nodes, string[] edges) => File.WriteAllText(
        Path.Combine(_fixture.Root, name),
        "{\"nodes\":[" + string.Join(",", nodes) + "],\"edges\":[" + string.Join(",", edges) + "]}");

    /// <summary>An edit made outside the app, to the file's bytes.</summary>
    private void Rewrite(string name, string from, string to)
    {
        string path = Path.Combine(_fixture.Root, name);
        File.WriteAllText(path, File.ReadAllText(path).Replace(from, to, StringComparison.Ordinal));
    }

    private CanvasDocumentViewModel Open(string path, bool worker, string? retargetedFrom = null) => new(
        _session,
        path,
        new CanvasAnnouncer(static _ => { }, TimeSpan.FromMinutes(1)),
        synchronousForTests: !worker,
        retargetedFrom: retargetedFrom);

    /// <summary>The production scheduler: the fact runs under the dispatcher
    /// context, so the document's bodies run on the pool and its applies are
    /// posted back to this thread. What it speaks goes to
    /// <paramref name="spoken"/>, when one is given.</summary>
    private CanvasDocumentViewModel OpenOnWorker(
        string path, CanvasLoadProbeForTests? probe = null, Action<RenderedAnnouncement>? spoken = null)
    {
        Assert.True(PanelWorkScheduler.CurrentContextIsUiDispatcher(), "premise: the fact runs under the dispatcher context.");
        return new CanvasDocumentViewModel(
            _session,
            path,
            new CanvasAnnouncer(spoken ?? (static _ => { }), TimeSpan.FromMinutes(1)),
            synchronousForTests: false,
            loadProbeForTests: probe);
    }

    /// <summary>Load, and wait until the worker is done and its posted apply
    /// has run.</summary>
    private static void LoadAndSettle(CanvasDocumentViewModel document)
    {
        document.Load();
        Assert.True(document.DrainForTests().Wait(Bound), "premise: the load's worker finished.");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => document.State == CanvasLoadState.Ready),
            $"premise: the load applied; the document is {document.State}.");
        PumpedDispatcher.Drain();
    }

    private static void Close(CanvasDocumentViewModel document)
    {
        document.Shutdown();
        Task closed = document.WhenHandleClosed();
        Assert.True(PumpedDispatcher.PumpUntil(() => closed.IsCompleted), "the document's handle never closed.");
    }

    /// <summary>A presenter with no view, for the move mode's navigator.</summary>
    private sealed class StillPane : ICanvasSurfacePresenter
    {
        public CanvasSurfaceKind Projection => CanvasSurfaceKind.Outline;

        public bool ProjectionHasFocus => true;

        public bool CanMoveWithinProjection(bool forward) => true;

        public bool DismissTransientRegion() => false;

        public object? Owner => null;

        public CanvasViewportOutcome ViewportCommand(CanvasViewportVerb verb) => CanvasViewportOutcome.Refused;

        public bool FocusRow(string nodeId) => false;

        public void RevealSeat(string nodeId, CanvasMoveOrigin origin)
        {
        }

        public bool FocusProjection() => false;
    }
}
