// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using SlateWindows.Canvas;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 4 (#1247, contract R-5; spec review round 23): the outline's
/// landing is a ROW. <c>CanvasOutlineView.FocusTree</c> focused the bare
/// tree, which WPF left holding the keys with no card seated; the facts
/// hold the landing that replaced it — the seated card's row, else the
/// first — reached from the bare tree too (a landing tree), with every
/// arrow from it staying in the outline. Keys are real presses through the input manager, so the
/// surface's own key handling and WPF's directional navigation both
/// answer them.
/// </summary>
public sealed partial class CanvasNavigatorTests
{
    /// <summary>The outline is a landing tree (W7-7 PR 4, R-5 as the owner
    /// amended it): WPF alone kept the keys on a focused tree with no card
    /// seated, from where Left and Right left the outline. Keys sent to the
    /// bare outline — a click on its empty area, Tab, UI Automation's
    /// SetFocus — go on through the projection's own landing in the same
    /// focus change: the seated card's row, else the first row, seated
    /// silently. The tree never has them.</summary>
    [Fact]
    public void KeysSentToTheBareOutlineLandAsTheProjectionDoes() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        document.SeatSelectionSilently(null);
        using OutlineHost host = HostOutline(document);
        TreeView tree = host.Surface.OutlineForTests.TreeForTests;
        Assert.True(host.Beside.Focus());
        Drain(document);
        host.RecordFocus();

        _ = tree.Focus();

        CanvasOutlineRowViewModel first = host.Surface.OutlineForTests.RootsForTests[0];
        Assert.Equal(first.Id, FocusedRowId());
        Assert.Empty(Lines(document));
        host.AssertTreeNeverFocused();

        document.SeatSelectionSilently("loose");
        host.UpdateLayout();
        Assert.True(host.Beside.Focus());
        _ = tree.Focus();
        Assert.Equal("loose", FocusedRowId());
        Assert.Empty(Lines(document));
        host.AssertTreeNeverFocused();
    });

    /// <summary>The seated card's row takes the keys, and the tree itself
    /// never has them.</summary>
    [Fact]
    public void TheOutlineLandsOnTheSeatedRow() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        using OutlineHost host = HostOutline(document);
        document.SeatSelectionSilently("loose");
        host.UpdateLayout();
        Assert.True(host.Beside.Focus());
        host.RecordFocus();

        Assert.True(host.Surface.FocusProjection());

        Assert.Equal("loose", FocusedRowId());
        host.AssertTreeNeverFocused();
    });

    /// <summary>With no card seated the first row takes the keys — seated
    /// silently, as a delivery is — and the tree itself never has
    /// them.</summary>
    [Fact]
    public void WithNothingSeatedTheOutlineLandsOnItsFirstRow() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        document.SeatSelectionSilently(null);
        using OutlineHost host = HostOutline(document);
        Assert.True(host.Beside.Focus());
        Drain(document);
        host.RecordFocus();

        Assert.True(host.Surface.FocusProjection());

        CanvasOutlineRowViewModel first = host.Surface.OutlineForTests.RootsForTests[0];
        Assert.Equal(first.Id, FocusedRowId());
        Assert.Equal(first.Id, document.Selection.Selected);
        Assert.Empty(Lines(document));
        host.AssertTreeNeverFocused();
    });

    /// <summary>Codex round 5: a restore token that is the BARE outline —
    /// nothing seated — lands through the projection's own landing (the
    /// first row, seated silently), not the generic tree landing, whose
    /// row's selection echo narrates a move on top of the row the reader
    /// hears (t0 §1.5).</summary>
    [Fact]
    public void ARestoreTokenOnTheBareOutlineLandsAsTheProjectionDoes() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        document.SeatSelectionSilently(null);
        using OutlineHost host = HostOutline(document);
        IInputElement token = host.Surface.OutlineForTests.TreeForTests;
        Assert.True(host.Beside.Focus());
        Drain(document);
        host.RecordFocus();

        Assert.True(SelectorFocus.LandOnStop((UIElement)token));

        CanvasOutlineRowViewModel first = host.Surface.OutlineForTests.RootsForTests[0];
        Assert.Equal(first.Id, FocusedRowId());
        Assert.Equal(first.Id, document.Selection.Selected);
        Assert.Empty(Lines(document));
        host.AssertTreeNeverFocused();
    });

    /// <summary>The owner's S4 (the completeness sweep's G6): a restore whose
    /// token is a ROW of the outline lands through the projection's own
    /// landing — the seated card's row — never on the token's row, whose
    /// focus would select it, move the seat and narrate the move. The seat
    /// moved since the token was taken (a palette verb, a command).</summary>
    [Fact]
    public void ARestoreTokenOnAnOutlineRowLandsOnTheSeatedRowSilently() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        using OutlineHost host = HostOutline(document);
        document.SeatSelectionSilently("loose");
        host.UpdateLayout();
        Assert.True(host.Surface.FocusProjection());
        Assert.Equal("loose", FocusedRowId());
        CanvasOutlineRowViewModel other = host.Surface.OutlineForTests.RootsForTests
            .First(row => row is { IsConnection: false } && row.Id != "loose");
        document.SeatSelectionSilently(other.Id);
        host.UpdateLayout();
        IInputElement token = Keyboard.FocusedElement;
        Assert.True(host.Beside.Focus());
        document.SeatSelectionSilently("loose");
        host.UpdateLayout();
        Drain(document);

        Assert.True(SelectorFocus.LandOnStop((UIElement)token));

        Assert.Equal("loose", FocusedRowId());
        Assert.Equal("loose", document.Selection.Selected);
        Assert.Empty(Lines(document));
    });

    /// <summary>The arrow witness: from the landed row each arrow keeps the
    /// keys in the outline — the navigator moves or follows, or answers at
    /// an end — and none reaches the buttons beside it.</summary>
    [Theory]
    [InlineData(Key.Left)]
    [InlineData(Key.Right)]
    [InlineData(Key.Up)]
    [InlineData(Key.Down)]
    public void FromTheLandedRowEveryArrowStaysInTheOutline(Key key) => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        document.SeatSelectionSilently(null);
        using OutlineHost host = HostOutline(document);
        Assert.True(host.Beside.Focus());
        Assert.True(host.Surface.FocusProjection());
        host.RecordFocus();

        host.Press(key);

        TreeView tree = host.Surface.OutlineForTests.TreeForTests;
        Assert.True(
            tree.IsKeyboardFocusWithin && !ReferenceEquals(tree, Keyboard.FocusedElement),
            $"{key} took the keys off the outline's rows, to {Keyboard.FocusedElement}");
        host.AssertTreeNeverFocused();
    });

    /// <summary>WB-13 (#1260): deleting the focused row republishes the
    /// outline with a cleared seat and every container rebuilt, so the row
    /// that held the keys is gone. They land on the next row in reading
    /// order, seated silently — never on the window.</summary>
    [Fact]
    public void DeletingTheFocusedRowSeatsTheNextRowInReadingOrder() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        host.RecordFocus();

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.IsType<CanvasOutlineItem>(Keyboard.FocusedElement);
        Assert.Equal("gamma", FocusedRowId());
        Assert.Equal("gamma", document.Selection.Selected);
        host.AssertTreeNeverFocused();
    });

    /// <summary>With no row after it, the previous row takes the keys.</summary>
    [Fact]
    public void DeletingTheLastRowSeatsThePreviousOne() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("gamma");

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.Equal("beta", FocusedRowId());
        Assert.Equal("beta", document.Selection.Selected);
    });

    /// <summary>The only card gone, the outline has no rows: the tree is its
    /// own stop (AR-6) and takes the keys, with nothing seated.</summary>
    [Fact]
    public void DeletingTheOnlyRowLandsOnTheTree() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("solo.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("only");

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.Same(host.Surface.OutlineForTests.TreeForTests, Keyboard.FocusedElement);
        Assert.Null(document.Selection.Selected);
        Assert.Empty(host.Surface.OutlineForTests.RootsForTests);
    });

    /// <summary>Contract C12 / CD-40: the landing is a delivery, so it is
    /// silent — the delete's own sentence is the one line the reader
    /// hears, and no move to the successor is narrated over it.</summary>
    [Fact]
    public void TheDeleteSpeaksOnceAndTheLandingIsSilent() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        _ = Lines(document);
        _announced.Clear();

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.Equal("gamma", FocusedRowId());
        string line = Assert.Single(Lines(document));
        Assert.StartsWith("Deleted ", line, StringComparison.Ordinal);
        Assert.EndsWith($"{CanvasPhrase.UndoChord} to undo", line, StringComparison.Ordinal);
    });

    /// <summary>The issue's other half: the canvas chords answer from where
    /// the keys landed, with no F6 first — Ctrl+Z brings the card back.</summary>
    [Fact]
    public void UndoFromTheSeatedRowRestoresTheCard() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        document.CanvasDeleteSelection();
        host.Settle();
        Assert.DoesNotContain(document.Outline, row => row.NodeId == "beta");

        host.Press(Key.Z, ModifierKeys.Control);

        Assert.True(
            document.Outline.Any(row => row.NodeId == "beta"),
            "Ctrl+Z from " + FocusedRowId() + " did not restore Beta; heard: " + string.Join(" | ", Lines(document)));
    });

    /// <summary>The keys' lineage clears when the reader goes to another
    /// pane: a delete published after that leaves the keys where the reader
    /// put them and seats nothing (the operation's cleared seat stands).</summary>
    [Fact]
    public void ADeleteAfterTheKeysLeftTheOutlineLeavesThemWhereTheyAre() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        Assert.True(host.Beside.Focus());

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.Same(host.Beside, Keyboard.FocusedElement);
        Assert.Null(document.Selection.Selected);
    });

    /// <summary>WB-13 red team (H1): the keys left the outline for an overlay
    /// (the palette) whose command showed the visual board. A delete on the
    /// board leaves the seat the operation cleared — the hidden outline seats
    /// no successor, which would pan the board to it.</summary>
    [Fact]
    public void ABoardDeleteAfterAnOverlayLeftTheOutlineSeatsNothing() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        host.LeaveForAnOverlay();
        document.ShowSurface(CanvasSurfaceKind.Visual);
        host.Settle();
        Assert.Equal("beta", document.Selection.Selected);

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.Null(document.Selection.Selected);
    });

    /// <summary>WB-13 red team (H1): a filter that hides the seated card is
    /// selection-neutral — the kept lineage seats no successor for a
    /// publication that is not a mutation's.</summary>
    [Fact]
    public void AFilterAfterAnOverlayLeftTheOutlineMovesNoSeat() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        host.LeaveForAnOverlay();

        document.FilterText = "Alpha";
        Drain(document);
        host.Settle();

        Assert.Equal("beta", document.Selection.Selected);
    });

    /// <summary>WB-13 red team (H1): the overlay closed and its restore put
    /// the keys somewhere else — the lineage ends there, so a later delete
    /// leaves them where they are and seats nothing.</summary>
    [Fact]
    public void TheLineageEndsWhenTheKeysLandElsewhereAfterAnOverlay() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        host.LeaveForAnOverlay();
        Assert.True(host.Aside.Focus());

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.Same(host.Aside, Keyboard.FocusedElement);
        Assert.Null(document.Selection.Selected);
    });

    /// <summary>W6-1 §E TE-4: the delete's publication carries its receipt,
    /// and the outline's return of the keys marks it — once.</summary>
    [Fact]
    public void ADeleteMarksItsFocusReturnOnce() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        var receipts = new List<CanvasOperationCompletion>();
        document.OutlinePublished += (_, e) =>
        {
            if (e is CanvasOutlinePublishedEventArgs { Receipt: { } receipt })
            {
                receipts.Add(receipt);
            }
        };

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.Equal("gamma", FocusedRowId());
        CanvasOperationCompletion published = Assert.Single(receipts);
        Assert.False(
            published.TryMarkFocusReturned(),
            "the outline returned the keys without marking the operation's receipt");
    });

    /// <summary>#2101: a delete and its undo with the keys on an outline row.
    /// The undo republishes every row, and the row the keys go to is a new
    /// container that can take them before its style names it. Every row
    /// that takes the keys during and after the undo reads its own name, never
    /// its type's (the item's text, #1955).</summary>
    [Fact]
    public void AfterAnUndoEveryRowThatTakesTheKeysReadsItsOwnName() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.ConnectUia();
        host.FocusRow("beta");
        document.CanvasDeleteSelection();
        host.Settle();
        Assert.Equal("gamma", FocusedRowId());
        TreeView tree = host.Surface.OutlineForTests.TreeForTests;
        var reads = new List<(string Name, string Read)>();
        tree.AddHandler(
            Keyboard.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler((_, e) =>
            {
                if (e.NewFocus is TreeViewItem { DataContext: CanvasOutlineRowViewModel row })
                {
                    reads.Add((row.Name, host.RowPeerName(row)));
                }
            }),
            handledEventsToo: true);

        host.Press(Key.Z, ModifierKeys.Control);

        Assert.True(
            document.Outline.Any(row => row.NodeId == "beta"),
            "premise: Ctrl+Z did not restore Beta; announced: " + string.Join(" | ", Lines(document)));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => reads.Count > 0),
            "premise: no row took the keys after the undo.");
        host.Settle();
        Assert.All(reads, read => Assert.StartsWith(read.Name, read.Read, StringComparison.Ordinal));
        var focused = Assert.IsType<CanvasOutlineRowViewModel>(
            (Keyboard.FocusedElement as FrameworkElement)?.DataContext);
        Assert.StartsWith(focused.Name, host.RowPeerName(focused), StringComparison.Ordinal);
    });

    /// <summary>#1955 (comment 7255708159): the keys fall from an outline row
    /// to the window itself, which no overlay gives back. The keys' lineage
    /// ends there, so a delete published after it leaves the keys on the
    /// window and seats no successor, as a delete after the keys went to
    /// another pane does.</summary>
    [Fact]
    public void ADeleteAfterTheKeysFellToTheWindowSeatsNothing() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("beta");
        host.FallToTheWindow();

        document.CanvasDeleteSelection();
        host.Settle();

        Assert.DoesNotContain(document.Outline, row => row.NodeId == "beta");
        Assert.True(
            document.Selection.Selected is null,
            $"the delete seated {document.Selection.Selected} with the keys on the window.");
        Assert.IsAssignableFrom<Window>(Keyboard.FocusedElement);
    });

    /// <summary>#1955 (comment 7258737963, point 2; CD25): a change made while
    /// nothing is selected, with the keys on an outline row it leaves in
    /// place, seats nothing. The rebuilt row takes the keys back as a landing
    /// does, unselected, so no selection changes on the rows and none reaches
    /// a client.</summary>
    [Fact]
    public void AChangeMadeWithNothingSelectedKeepsTheKeysOnTheirRowAndSeatsNothing() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        using OutlineHost host = HostOutline(document);
        host.FocusRow("loose");
        document.SelectNode(null, announce: false);
        host.Settle();
        Assert.Null(document.Selection.Selected);
        Assert.Equal("loose", FocusedRowId());
        CanvasOutlineRowViewModel before =
            host.Surface.OutlineForTests.RootsForTests.Single(row => row.Id == "loose");
        TreeView tree = host.Surface.OutlineForTests.TreeForTests;
        var selections = new List<object?>();
        tree.SelectedItemChanged += (_, e) => selections.Add(e.NewValue);

        _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
        host.Settle();

        CanvasOutlineRowViewModel after =
            host.Surface.OutlineForTests.RootsForTests.Single(row => row.Id == "loose");
        Assert.NotSame(before, after);
        Assert.True(
            document.Selection.Selected is null,
            $"the change seated {document.Selection.Selected} with nothing selected before it.");
        Assert.Equal("loose", FocusedRowId());
        Assert.False(after.IsSelected, "the row that took the keys back reads selected.");
        Assert.Null(tree.SelectedItem);
        Assert.True(
            selections.Count == 0,
            $"the rows raised {selections.Count} selection changes while the keys came back.");
    });

    /// <summary>#2100 (the owner's call, 2026-12-24): UI Automation's
    /// RemoveFromSelection on the seated card's outline row deselects the
    /// card, and speaks nothing, as the board card's RemoveFromSelection
    /// speaks nothing. The row keeps the keys, and nothing reads
    /// selected.</summary>
    [Fact]
    public void AnOutlineRowsRemoveFromSelectionDeselectsItsCard() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        using OutlineHost host = HostOutline(document);
        host.ConnectUia();
        host.FocusRow("loose");
        Drain(document);
        CanvasOutlineRowViewModel row =
            host.Surface.OutlineForTests.RootsForTests.Single(line => line.Id == "loose");

        host.RowSelectionItem(row).RemoveFromSelection();
        host.Settle();

        Assert.True(
            document.Selection.Selected is null,
            $"the row reads not selected and the canvas kept {document.Selection.Selected}.");
        Assert.Null(host.Surface.OutlineForTests.TreeForTests.SelectedItem);
        Assert.Equal("loose", FocusedRowId());
        Assert.Empty(Lines(document));
    });

    /// <summary>#1955 (comment 7258737963, point 2; CD25) after #2100's
    /// deselect: the keys stay on a row with nothing selected, and an undo,
    /// whose rows carry no receipt, republishes every row. The rebuilt row
    /// takes the keys back unselected, nothing is seated, and no selection
    /// changes on the rows: the reader stays on the row they were on through
    /// the republish.</summary>
    [Fact]
    public void AnUndoAfterARowsDeselectKeepsTheKeysOnTheRowAndSeatsNothing() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        using OutlineHost host = HostOutline(document);
        host.ConnectUia();
        _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
        host.Settle();
        Assert.NotNull(document.UndoStack.OfferedUndo);
        host.FocusRow("loose");
        Drain(document);
        CanvasOutlineRowViewModel before =
            host.Surface.OutlineForTests.RootsForTests.Single(row => row.Id == "loose");
        host.RowSelectionItem(before).RemoveFromSelection();
        host.Settle();
        Assert.True(
            document.Selection.Selected is null,
            $"premise: the row's deselect left {document.Selection.Selected} selected.");
        Assert.Equal("loose", FocusedRowId());
        TreeView tree = host.Surface.OutlineForTests.TreeForTests;
        var selections = new List<object?>();
        tree.SelectedItemChanged += (_, e) => selections.Add(e.NewValue);

        host.Press(Key.Z, ModifierKeys.Control);
        host.Settle();

        Assert.True(
            document.UndoStack.OfferedRedo is not null,
            "premise: Ctrl+Z did not undo the connection's edit; announced: " + string.Join(" | ", Lines(document)));
        CanvasOutlineRowViewModel after =
            host.Surface.OutlineForTests.RootsForTests.Single(row => row.Id == "loose");
        Assert.NotSame(before, after);
        Assert.True(
            document.Selection.Selected is null,
            $"the undo seated {document.Selection.Selected} with nothing selected before it.");
        Assert.Equal("loose", FocusedRowId());
        Assert.False(after.IsSelected, "the row that took the keys back reads selected.");
        Assert.Null(tree.SelectedItem);
        Assert.True(
            selections.Count == 0,
            $"the rows raised {selections.Count} selection changes while the keys came back.");
    });

    /// <summary>#1955 (comment 7258737963, point 2; CD25), the successor's
    /// arm: with the keys on a row nothing selects, a redo that removes that
    /// row hands the keys to the next row in reading order, unselected, and
    /// seats nothing.</summary>
    [Fact]
    public void ARedoThatRemovesTheKeysRowWithNothingSelectedSeatsNothing() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("trio.canvas");
        using OutlineHost host = HostOutline(document);
        host.ConnectUia();
        host.FocusRow("beta");
        document.CanvasDeleteSelection();
        host.Settle();
        document.CanvasUndo();
        host.Settle();
        Assert.True(
            document.Outline.Any(row => row.NodeId == "beta") && document.UndoStack.OfferedRedo is not null,
            "premise: the undo did not restore Beta; announced: " + string.Join(" | ", Lines(document)));
        host.FocusRow("beta");
        Drain(document);
        host.RowSelectionItem(
            host.Surface.OutlineForTests.RootsForTests.Single(row => row.Id == "beta")).RemoveFromSelection();
        host.Settle();
        Assert.True(
            document.Selection.Selected is null,
            $"premise: the row's deselect left {document.Selection.Selected} selected.");
        Assert.Equal("beta", FocusedRowId());

        host.Press(Key.Y, ModifierKeys.Control);
        host.Settle();

        Assert.True(
            !document.Outline.Any(row => row.NodeId == "beta"),
            "premise: Ctrl+Y did not delete Beta again; announced: " + string.Join(" | ", Lines(document)));
        Assert.True(
            document.Selection.Selected is null,
            $"the redo seated {document.Selection.Selected} with nothing selected before it.");
        Assert.Equal("gamma", FocusedRowId());
        Assert.Null(host.Surface.OutlineForTests.TreeForTests.SelectedItem);
    });

    /// <summary>An apply that throws once it has new rows: a reload removes
    /// the seated card, and a fault stops its apply before it tells the
    /// projections, raised by the seat it writes or by its first word that
    /// the outline's rows changed. The outline and the table still rebuild
    /// from the new rows, so once the next publication lands no row stands
    /// for the removed card.</summary>
    [Theory]
    [InlineData("seat")]
    [InlineData("rows")]
    public void AnApplyThatThrowsPastItsRowsLeavesNoRemovedRowOnceTheNextPublicationLands(string faultAt) => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        using OutlineHost host = HostOutline(document);
        document.SeatSelectionSilently("loose");
        host.Settle();
        Assert.Contains(host.Surface.OutlineForTests.RootsForTests, row => row.Id == "loose");
        Assert.Contains(TableRowIds(host), id => id == "loose");
        File.WriteAllText(
            Path.Combine(_fixture.Root, "board.canvas"),
            """
            {
              "nodes": [
                {"id":"grp","type":"group","x":-40,"y":-40,"width":560,"height":400,"label":"Research"},
                {"id":"question","type":"text","text":"Core question","x":0,"y":0,"width":240,"height":140,"color":"1"},
                {"id":"evidence","type":"text","text":"Evidence zeta","x":260,"y":0,"width":220,"height":140},
                {"id":"note","type":"file","file":"note0.md","x":0,"y":180,"width":240,"height":140}
              ],
              "edges": [
                {"id":"e1","fromNode":"question","toNode":"evidence","label":"supports"},
                {"id":"e2","fromNode":"question","toNode":"note"}
              ]
            }
            """);
        bool faulted = false;
        PropertyChangedEventHandler fault = (_, changed) =>
        {
            string at = faultAt == "seat" ? nameof(CanvasSelection.Selected) : nameof(CanvasDocumentViewModel.Outline);
            if (!faulted && changed.PropertyName == at && document.IsApplying)
            {
                faulted = true;
                throw new InvalidOperationException("a fault past the apply's rows");
            }
        };
        document.Selection.PropertyChanged += fault;
        document.PropertyChanged += fault;
        try
        {
            _ = Record.Exception(document.Load);
        }
        finally
        {
            document.Selection.PropertyChanged -= fault;
            document.PropertyChanged -= fault;
        }
        Assert.True(faulted, "premise: the reload's apply had its rows and then threw.");
        Assert.DoesNotContain(document.Outline, row => row.NodeId == "loose");
        host.Settle();

        // Rebuilt by the apply that threw, before any later publication.
        Assert.DoesNotContain(host.Surface.OutlineForTests.RootsForTests, row => row.Id == "loose");
        Assert.DoesNotContain(TableRowIds(host), id => id == "loose");

        document.SelectNode("question", announce: false);
        host.Settle();

        Assert.Equal("question", document.Selection.Selected);
        Assert.DoesNotContain(host.Surface.OutlineForTests.RootsForTests, row => row.Id == "loose");
    });

    /// <summary>The failure arm's twin: a reload of bytes that are not UTF-8
    /// fails, its apply clears the rows, and a fault raised by the clear's
    /// seat stops the apply before it sets the failed state or tells the
    /// projections. The document still says it failed, with core's sentence,
    /// and the outline and the table hold no rows, so a landing finds the
    /// failure banner, not an empty canvas.</summary>
    [Fact]
    public void AFailedReloadWhoseClearThrowsStillSaysItFailed() => RunSta(() =>
    {
        CanvasDocumentViewModel document = Open("board.canvas");
        using OutlineHost host = HostOutline(document);
        document.SeatSelectionSilently("loose");
        host.Settle();
        Assert.NotEmpty(host.Surface.OutlineForTests.RootsForTests);
        // Not UTF-8: a lone 0xFF byte inside otherwise valid JSON.
        byte[] head = System.Text.Encoding.UTF8.GetBytes("{\"nodes\":[{\"id\":\"a\",\"type\":\"text\",\"text\":\"");
        byte[] tail = System.Text.Encoding.UTF8.GetBytes("\",\"x\":0,\"y\":0,\"width\":10,\"height\":10}],\"edges\":[]}");
        File.WriteAllBytes(Path.Combine(_fixture.Root, "board.canvas"), [.. head, 0xFF, .. tail]);
        bool faulted = false;
        PropertyChangedEventHandler fault = (_, changed) =>
        {
            if (!faulted && changed.PropertyName == nameof(CanvasSelection.Selected) && document.IsApplying)
            {
                faulted = true;
                throw new InvalidOperationException("a fault after the clear's seat");
            }
        };
        document.Selection.PropertyChanged += fault;
        try
        {
            _ = Record.Exception(document.Load);
        }
        finally
        {
            document.Selection.PropertyChanged -= fault;
        }
        Assert.True(faulted, "premise: the failed reload's apply cleared the seat and then threw.");
        Assert.Empty(document.Outline);
        host.Settle();

        Assert.Equal(CanvasLoadState.Failed, document.State);
        Assert.Equal(document.AppliedPublication!.LoadMessage, document.StateMessage);
        Assert.NotNull(document.StateMessage);
        Assert.Empty(host.Surface.OutlineForTests.RootsForTests);
        Assert.Empty(TableRowIds(host));
    });

    /// <summary>The node ids of the rows the table has bound.</summary>
    private static string[] TableRowIds(OutlineHost host) =>
        [.. host.Surface.TableForTests.GridForTests.Grid.Items.OfType<CanvasTableRow>().Select(static row => row.NodeId)];

    private static string? FocusedRowId() =>
        (Keyboard.FocusedElement as FrameworkElement)?.DataContext is CanvasOutlineRowViewModel row ? row.Id : null;

    /// <summary>The outline projection with a button above and one to each
    /// side, so an arrow that leaves the outline lands somewhere
    /// observable.</summary>
    private static OutlineHost HostOutline(CanvasDocumentViewModel document)
    {
        var surface = new CanvasSurfaceView { Model = document };
        var root = new DockPanel();
        var above = new Button { Content = "Above" };
        var left = new Button { Content = "Left" };
        var right = new Button { Content = "Right" };
        DockPanel.SetDock(above, Dock.Top);
        DockPanel.SetDock(left, Dock.Left);
        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(above);
        root.Children.Add(left);
        root.Children.Add(right);
        root.Children.Add(surface);
        var window = new Window
        {
            Content = root,
            Width = 900,
            Height = 700,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        Assert.Equal(CanvasSurfaceKind.Outline, document.Selection.ActiveSurface);
        return new OutlineHost(window, surface, above, left);
    }

    private sealed class OutlineHost(Window window, CanvasSurfaceView surface, Button beside, Button aside) : IDisposable
    {
        private readonly List<IInputElement> _focusChanges = [];
        private bool _recording;

        internal CanvasSurfaceView Surface { get; } = surface;

        internal Button Beside { get; } = beside;

        /// <summary>A second stop outside the outline.</summary>
        internal Button Aside { get; } = aside;

        /// <summary>The keys leave the outline for a shell overlay (the
        /// palette): the loss classifies as <c>ModalOverlay</c> while the
        /// overlay probe answers true, and the keys sit on
        /// <see cref="Beside"/> as they would in the overlay's field.</summary>
        internal void LeaveForAnOverlay()
        {
            Func<bool> probe = CanvasSurfaceView.ShellOverlayIsOpen;
            CanvasSurfaceView.ShellOverlayIsOpen = static () => true;
            try
            {
                Assert.True(Beside.Focus());
            }
            finally
            {
                CanvasSurfaceView.ShellOverlayIsOpen = probe;
            }
        }

        internal void UpdateLayout() => window.UpdateLayout();

        /// <summary>Layout, then everything queued.</summary>
        internal void Settle()
        {
            window.UpdateLayout();
            PumpedDispatcher.Drain();
            window.UpdateLayout();
        }

        /// <summary>The card seated and its row holding the keys, as a
        /// reader who arrowed to it has them.</summary>
        internal void FocusRow(string nodeId)
        {
            Assert.True(Beside.Focus());
            Surface.Model!.SeatSelectionSilently(nodeId);
            window.UpdateLayout();
            Assert.True(Surface.FocusProjection());
            Assert.Equal(nodeId, FocusedRowId());
        }

        /// <summary>A real press through the input manager, with exactly
        /// these modifiers held in the thread's key state.</summary>
        internal void Press(Key key, ModifierKeys modifiers) =>
            CommandPaletteTests.ThreadModifiers.Hold(modifiers, () => Press(key));

        /// <summary>Every keyboard focus change from here on is kept.</summary>
        internal void RecordFocus()
        {
            if (!_recording)
            {
                _recording = true;
                window.AddHandler(
                    Keyboard.GotKeyboardFocusEvent,
                    new KeyboardFocusChangedEventHandler((_, e) => _focusChanges.Add(e.NewFocus)),
                    handledEventsToo: true);
            }
        }

        internal void AssertTreeNeverFocused()
        {
            TreeView tree = Surface.OutlineForTests.TreeForTests;
            Assert.True(
                !_focusChanges.Any(focus => ReferenceEquals(focus, tree)),
                "the bare outline tree took the keys; focus went "
                + string.Join(" → ", _focusChanges.Select(focus => focus.GetType().Name)));
        }

        internal void Press(Key key)
        {
            InputManager.Current.ProcessInput(new KeyEventArgs(
                Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });
            PumpedDispatcher.Drain();
            window.UpdateLayout();
        }

        /// <summary>The keys fall from where they are to the window itself,
        /// as they do when the element holding them leaves the tree.</summary>
        internal void FallToTheWindow()
        {
            // The window hands keys given to it on to the element it
            // remembers, so it remembers none first, as when that element has
            // gone (EditorPopoverPresenceAndSwapTests does the same).
            FocusManager.SetFocusedElement(window, null);
            _ = Keyboard.Focus(window);
            Assert.True(
                ReferenceEquals(window, Keyboard.FocusedElement),
                "premise: the keys did not fall to the window; they are on " + Keyboard.FocusedElement);
        }

        /// <summary>A UI Automation client's first contact, which connects
        /// the window's root peer. No screen reader is assumed.</summary>
        internal void ConnectUia() =>
            NativeWindow.RequestUiaRoot(new WindowInteropHelper(window).Handle);

        /// <summary>The name a client reads for a top-level row: its item
        /// peer's, which is its container's Name when the container has one,
        /// and the item's text when it has none.</summary>
        internal string RowPeerName(CanvasOutlineRowViewModel row) =>
            RowPeer(row)?.GetName() ?? "(the tree's peer lists no item peer for the row)";

        /// <summary>A top-level row's SelectionItem, as a client calls
        /// it.</summary>
        internal ISelectionItemProvider RowSelectionItem(CanvasOutlineRowViewModel row) =>
            Assert.IsAssignableFrom<ISelectionItemProvider>(
                (RowPeer(row) ?? throw new InvalidOperationException("the tree's peer lists no item peer for the row."))
                    .GetPattern(PatternInterface.SelectionItem));

        private ItemAutomationPeer? RowPeer(CanvasOutlineRowViewModel row) =>
            (UIElementAutomationPeer.CreatePeerForElement(Surface.OutlineForTests.TreeForTests)?.GetChildren() ?? [])
                .OfType<ItemAutomationPeer>()
                .FirstOrDefault(peer => ReferenceEquals(peer.Item, row));

        public void Dispose() => window.Close();
    }
}
