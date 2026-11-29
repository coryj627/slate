// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Canvas;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-37 (#1724, CD25 as the owner answered it on 2026-11-28): a
/// deselect made while an edit installs stands, and a change made with
/// nothing selected leaves nothing selected. The outline marks no row while
/// nothing is selected, so no container it makes later can select one again
/// (Design 1); the table's landing with nothing selected, or with a seat it
/// does not show, is its first shown row and never the row the reader left
/// (Design 1b); the outline keeps the keys on a row a change left in place
/// (Design 1c); only a load falls back to the first row (Design 4). Hosted
/// STA facts on the shown board, over a real <see cref="VaultSession"/> and
/// real canvas bytes. The worker scheduler's halves are in
/// <see cref="CanvasSelectionStandsTests"/>.
/// </summary>
public sealed partial class CanvasRendererPeerTests
{
    /// <summary>The issue's five steps: Alpha seated far off and the view back
    /// on Near, an edit the board has not installed, the deselect, the
    /// install. Nothing is seated after the install and after everything
    /// queued behind it, no ring is drawn, Alpha is not announced again and a
    /// following board does not pan back to it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeselectMadeWhileAnEditInstallsStands(bool follow) => RunSta(() =>
    {
        WriteNewestCanvas();
        using Board board = Open("newest.canvas");
        board.ZoomTo(1);
        if (!follow)
        {
            _ = board.Surface.ViewportCommand(CanvasViewportVerb.ToggleFollowSelection);
        }
        Assert.Equal(follow, board.Renderer.Engine.CommittedViewport.FollowSelection);
        board.Document.SeatSelectionSilently("a");
        board.Settle();
        board.PanTo(0, 0);
        _ = board.Document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
        Assert.False(InstalledIsApplied(board), "premise: the board has not installed the edit yet.");
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;
        board.Announcer.FlushForTests();
        _announced.Clear();

        board.Document.SelectNode(null, announce: false);
        Assert.Null(board.Document.Selection.Selected);
        board.SettleUntil(() => InstalledIsApplied(board));
        SettleEverything(board);

        board.Announcer.FlushForTests();
        Assert.True(
            board.Document.Selection.Selected is null,
            $"the deselect did not stand through the install: {board.Document.Selection.Selected} is seated again.");
        Assert.Null(board.Renderer.Engine.Current!.Selection);
        Assert.DoesNotContain(_announced, line => line.Text.Contains("Text card \"Alpha\"", StringComparison.Ordinal));
        CanvasViewportState after = board.Renderer.Engine.CommittedViewport;
        Assert.True(
            before.SameGeometry(after),
            $"the view moved from ({before.PanX}, {before.PanY}) to ({after.PanX}, {after.PanY}) after the deselect.");
    });

    /// <summary>A restored visual tab: the surface is Visual before any view
    /// shows, so the outline is laid out for the first time when the reader
    /// shows it, long after the deselect. Showing it seats nothing, marks no
    /// row and says nothing.</summary>
    [Fact]
    public void ADeselectStandsWhenTheOutlineIsShownLater() => RunSta(() =>
    {
        WriteNewestCanvas();
        using Board board = OpenRestoredVisualTab("newest.canvas");
        board.ZoomTo(1);
        board.Document.SeatSelectionSilently("a");
        board.Settle();
        _ = board.Document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
        board.Document.SelectNode(null, announce: false);
        board.SettleUntil(() => InstalledIsApplied(board));
        SettleEverything(board);
        Assert.Null(board.Document.Selection.Selected);
        board.Announcer.FlushForTests();
        _announced.Clear();

        board.Document.ShowSurface(CanvasSurfaceKind.Outline, announce: false);
        SettleEverything(board);

        board.Announcer.FlushForTests();
        Assert.True(
            board.Document.Selection.Selected is null,
            $"showing the outline seated {board.Document.Selection.Selected} again.");
        Assert.Empty(MarkedRows(board));
        Assert.Null(board.Surface.OutlineForTests.TreeForTests.SelectedItem);
        Assert.Empty(_announced);
    });

    /// <summary>Design 1: while nothing is selected, or the seat is a card
    /// the outline does not show, no outline row reads selected and the tree
    /// holds no selected item, including the seated card's own row when the
    /// tree's selection was on one of its connection rows.</summary>
    [Theory]
    [InlineData("no edit")]
    [InlineData("an edit before the deselect")]
    [InlineData("the tree on a connection row of the seat")]
    [InlineData("a seat the filter hides")]
    public void TheOutlineMarksNoRowWhileNothingIsSelected(string arrangement) => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        CanvasDocumentViewModel document = board.Document;
        document.ShowSurface(CanvasSurfaceKind.Outline, announce: false);
        SettleEverything(board);
        document.SeatSelectionSilently("a");
        SettleEverything(board);
        Assert.Equal(new[] { "a" }, MarkedRows(board));
        TreeView tree = board.Surface.OutlineForTests.TreeForTests;
        string? expected = null;
        switch (arrangement)
        {
            case "an edit before the deselect":
                _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
                document.SelectNode(null, announce: false);
                break;
            case "the tree on a connection row of the seat":
                CanvasOutlineRowViewModel seat = board.Surface.OutlineForTests.RootsForTests.Single(row => row.Id == "a");
                CanvasOutlineRowViewModel connection = seat.Children.First(row => row.IsConnection);
                connection.IsSelected = true;
                board.Window.UpdateLayout();
                Assert.Same(connection, tree.SelectedItem);
                document.SelectNode(null, announce: false);
                break;
            case "a seat the filter hides":
                document.FilterText = "Alpha";
                SettleEverything(board);
                Assert.DoesNotContain(document.FilteredOutline, row => row.NodeId == "b");
                Assert.Equal(new[] { "a" }, MarkedRows(board));
                // A move on the board, which dims a filtered card and still
                // selects it (contract 34 D4).
                document.SelectNode("b", announce: false);
                expected = "b";
                break;
            default:
                document.SelectNode(null, announce: false);
                break;
        }
        SettleEverything(board);

        Assert.Equal(expected, document.Selection.Selected);
        string[] marked = MarkedRows(board);
        Assert.True(marked.Length == 0, $"the outline still marks {string.Join(", ", marked)} with {expected ?? "nothing"} selected.");
        Assert.Null(tree.SelectedItem);
    });

    /// <summary>Design 1, the landing: after a deselect on the board the
    /// outline's landing is its first row, the documented answer with
    /// nothing seated, and never the card the reader just deselected.</summary>
    [Fact]
    public void EnteringTheOutlineAfterABoardDeselectLandsOnTheFirstRow() => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        board.ZoomTo(1);
        string first = board.Document.Outline[0].NodeId;
        Assert.NotEqual("a", first);
        SeatOnTheBoard(board, "a");
        Assert.True(board.Renderer.Focus(), "premise: the board took the keys.");
        CardSelectionItem(board, "a").RemoveFromSelection();
        Assert.Null(board.Document.Selection.Selected);
        board.Document.ShowSurface(CanvasSurfaceKind.Outline, announce: false);
        SettleEverything(board);

        Assert.True(board.Surface.FocusProjection(), "the outline took no keys.");
        SettleEverything(board);

        Assert.Equal(first, FocusedOutlineRowId());
        Assert.Equal(first, board.Document.Selection.Selected);
    });

    /// <summary>Design 1b: the table's landing with nothing selected, or with
    /// a seat the table does not show, is its first shown row in the reader's
    /// order, seated silently. Never the grid's current row, which is the
    /// last card the table could seat (the card just deselected, or one the
    /// reader left); and a deselect leaves no selected cell on the row.</summary>
    [Theory]
    [InlineData("nothing selected")]
    [InlineData("a seat the filter hides")]
    [InlineData("the grid sorted by title, descending")]
    public void EnteringTheTableAfterABoardDeselectLandsOnTheFirstShownRow(string arrangement) => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        CanvasDocumentViewModel document = board.Document;
        board.ZoomTo(1);
        AccessibleDataGrid grid = board.Surface.TableForTests.GridForTests;
        bool sorted = arrangement.StartsWith("the grid sorted", StringComparison.Ordinal);
        bool filtered = arrangement == "a seat the filter hides";
        if (sorted)
        {
            // The title column, descending: the reader's order, not core's.
            _ = grid.ApplySort(1, ascending: false);
        }
        if (filtered)
        {
            // "t" matches every text card by its kind and not the group.
            document.FilterText = "t";
            SettleEverything(board);
            Assert.DoesNotContain(document.FilteredTableRows, row => row.NodeId == "g");
            Assert.Contains(document.FilteredTableRows, row => row.NodeId == "a");
        }
        SeatOnTheBoard(board, "a");
        Assert.Equal("a", (grid.Grid.CurrentCell.Item as CanvasTableRow)?.NodeId);
        Assert.True(board.Renderer.Focus(), "premise: the board took the keys.");
        if (filtered)
        {
            // A move on the board to the group the filter hides.
            document.SelectNode("g", announce: false);
            Assert.Equal("g", document.Selection.Selected);
        }
        else
        {
            CardSelectionItem(board, "a").RemoveFromSelection();
            Assert.Null(document.Selection.Selected);
            Assert.False(
                HasSelectedCellOn(grid, "a"),
                "the deselected row kept its selected cell, its highlight and its UI Automation selection state.");
        }
        string firstShown = Assert.IsType<CanvasTableRow>(grid.Grid.Items[0]).NodeId;
        Assert.NotEqual("a", firstShown);
        if (sorted)
        {
            Assert.NotEqual(document.TableRows[0].NodeId, firstShown);
        }
        document.ShowSurface(CanvasSurfaceKind.Table, announce: false);
        SettleEverything(board);
        board.Announcer.FlushForTests();
        _announced.Clear();

        Assert.True(board.Surface.FocusProjection(), "the table took no keys.");
        SettleEverything(board);

        board.Announcer.FlushForTests();
        Assert.Equal(firstShown, FocusedTableRowId());
        Assert.Equal(firstShown, document.Selection.Selected);
        Assert.Empty(_announced);
        Assert.False(HasSelectedCellOn(grid, "a"), "the row the reader left kept a selected cell after the landing.");
    });

    /// <summary>Design 1b's other half: the keys on a member's cell, a
    /// group row's Ungroup clears the selection. The keys stay on the cell
    /// and the grid's current row stays theirs, and no cell reads selected:
    /// the republish's position restore selected the current cell again,
    /// which left its highlight and its UI Automation selection state on a
    /// card while nothing is selected.</summary>
    [Fact]
    public void TheTableKeepsNoSelectedCellWhileNothingIsSelected() => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        CanvasDocumentViewModel document = board.Document;
        AccessibleDataGrid grid = board.Surface.TableForTests.GridForTests;
        document.ShowSurface(CanvasSurfaceKind.Table, announce: false);
        SettleEverything(board);
        document.SeatSelectionSilently("c");
        SettleEverything(board);
        Assert.True(board.Surface.FocusProjection(), "premise: the table took the keys.");
        SettleEverything(board);
        Assert.Equal("c", FocusedTableRowId());
        Assert.True(HasSelectedCellOn(grid, "c"), "premise: the seated row's cell reads selected.");

        CanvasContextDispatch.Execute(
            document,
            new CanvasContextTarget.Node("g", "group", InGroup: false),
            CanvasContextVerb.Ungroup,
            owner: null,
            activate: static () => { });
        SettleEverything(board);

        Assert.DoesNotContain(document.Outline, row => row.NodeId == "g");
        Assert.Null(document.Selection.Selected);
        Assert.Equal("c", FocusedTableRowId());
        Assert.Equal("c", (grid.Grid.CurrentCell.Item as CanvasTableRow)?.NodeId);
        string[] selected = [.. grid.Grid.SelectedCells.Select(cell => (cell.Item as CanvasTableRow)?.NodeId ?? "?")];
        Assert.True(selected.Length == 0, $"with nothing selected the table still selects {string.Join(", ", selected)}.");
    });

    /// <summary>Design 1c: the keys on a member's row, a group row's context
    /// menu Ungroup clears the selection and leaves that row in place. The
    /// rebuilt row takes the keys back, which seats it, and the keys never
    /// fall to the window.</summary>
    [Fact]
    public void UngroupFromAGroupRowKeepsTheKeysOnTheMembersRow() => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        CanvasDocumentViewModel document = board.Document;
        document.ShowSurface(CanvasSurfaceKind.Outline, announce: false);
        SettleEverything(board);
        document.SeatSelectionSilently("c");
        SettleEverything(board);
        Assert.True(board.Surface.FocusProjection(), "premise: the outline took the keys.");
        SettleEverything(board);
        Assert.Equal("c", FocusedOutlineRowId());

        CanvasContextDispatch.Execute(
            document,
            new CanvasContextTarget.Node("g", "group", InGroup: false),
            CanvasContextVerb.Ungroup,
            owner: null,
            activate: static () => { });
        SettleEverything(board);

        Assert.DoesNotContain(document.Outline, row => row.NodeId == "g");
        Assert.True(
            Keyboard.FocusedElement is CanvasOutlineItem,
            $"the keys fell to {Keyboard.FocusedElement?.GetType().Name ?? "nothing"} after the ungroup.");
        Assert.Equal("c", FocusedOutlineRowId());
        Assert.Equal("c", document.Selection.Selected);
    });

    /// <summary>CD25: with nothing selected, a change a reader makes on the
    /// board leaves nothing selected: no seat, no ring, and a following board
    /// does not move. Nothing selected is reached the way a reader reaches
    /// it, by deleting the selected card.</summary>
    [Theory]
    [InlineData("undo")]
    [InlineData("redo")]
    [InlineData("delete marked")]
    [InlineData("color marked")]
    [InlineData("move marked")]
    [InlineData("group marked")]
    [InlineData("rename group from its menu")]
    [InlineData("ungroup from its menu")]
    public void ANothingSelectedChangeLeavesNothingSelected(string change) => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        CanvasDocumentViewModel document = board.Document;
        board.ZoomTo(1);
        if (change.EndsWith(" marked", StringComparison.Ordinal))
        {
            document.SeatSelectionSilently("a");
            document.ToggleMark();
            document.SeatSelectionSilently("c");
            document.ToggleMark();
        }
        if (change is "undo" or "redo")
        {
            // The arranging edit, laid out before the deselect below.
            document.SeatSelectionSilently("b");
            _ = document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
            SettleEverything(board);
        }
        document.SeatSelectionSilently("b");
        document.CanvasDeleteSelection();
        SettleEverything(board);
        Assert.DoesNotContain(document.Outline, row => row.NodeId == "b");
        Assert.Null(document.Selection.Selected);
        if (change == "redo")
        {
            document.CanvasUndo();
            SettleEverything(board);
            if (document.Selection.Selected is { } seated)
            {
                SeatOnTheBoard(board, seated);
                CardSelectionItem(board, seated).RemoveFromSelection();
                SettleEverything(board);
            }
            Assert.Null(document.Selection.Selected);
        }
        // The view away from the first card, so a board that followed a seat
        // there would move.
        board.PanTo(-600, -300);
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;
        CanvasPopulation? population = document.AppliedPopulation;

        switch (change)
        {
            case "undo":
                document.CanvasUndo();
                break;
            case "redo":
                document.CanvasRedo();
                break;
            case "delete marked":
                document.CanvasDeleteMarked();
                break;
            case "color marked":
                document.CanvasColorMarked("2");
                break;
            case "move marked":
                document.Navigator.AttachPresenter(new StillPane());
                Assert.True(document.Navigator.EnterMoveMode(), "premise: the move mode entered.");
                Assert.True(document.Navigator.ModeStep(1, 0, large: true));
                Assert.True(document.Modes.Commit());
                break;
            case "group marked":
                _ = document.SubmitGroupMarked("Marked group");
                break;
            case "rename group from its menu":
                document.GroupRenameRequested += (groupId, title) =>
                {
                    _ = document.CanvasRenameGroup(groupId, "Renamed");
                };
                CanvasContextDispatch.Execute(
                    document, new CanvasContextTarget.Node("g", "group", InGroup: false), CanvasContextVerb.RenameGroup, null, static () => { });
                break;
            default:
                CanvasContextDispatch.Execute(
                    document, new CanvasContextTarget.Node("g", "group", InGroup: false), CanvasContextVerb.Ungroup, null, static () => { });
                break;
        }
        SettleEverything(board);

        Assert.False(ReferenceEquals(population, document.AppliedPopulation), $"premise: the {change} published a change.");
        Assert.True(
            document.Selection.Selected is null,
            $"the {change} seated {document.Selection.Selected} with nothing selected.");
        Assert.Null(board.Renderer.Engine.Current!.Selection);
        CanvasViewportState after = board.Renderer.Engine.CommittedViewport;
        Assert.True(
            before.SameGeometry(after),
            $"the view moved from ({before.PanX}, {before.PanY}) to ({after.PanX}, {after.PanY}) after the {change}.");
    });

    /// <summary>The owner's example: Delete removes the selected card, Ctrl+Z
    /// brings it back with nothing selected, and a second Delete says
    /// "Nothing selected." and deletes nothing.</summary>
    [Fact]
    public void DeleteUndoDeleteDeletesNothingTheSecondTime() => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        CanvasDocumentViewModel document = board.Document;
        board.ZoomTo(1);
        string first = document.Outline[0].NodeId;
        Assert.NotEqual("a", first);
        document.SeatSelectionSilently("a");
        board.Settle();

        document.CanvasDeleteSelection();
        SettleEverything(board);
        Assert.DoesNotContain(document.Outline, row => row.NodeId == "a");
        document.CanvasUndo();
        SettleEverything(board);
        Assert.Contains(document.Outline, row => row.NodeId == "a");
        board.Announcer.FlushForTests();
        _announced.Clear();
        document.CanvasDeleteSelection();
        SettleEverything(board);

        board.Announcer.FlushForTests();
        Assert.Contains(_announced, line => line.Text == "Nothing selected.");
        Assert.Contains(document.Outline, row => row.NodeId == "a");
        Assert.True(
            document.Outline.Any(row => row.NodeId == first),
            $"the second Delete deleted {first}, the first card, which the undo had seated.");
    });

    /// <summary>A guard for CD25: a create made with nothing selected seats
    /// what it creates, today and after.</summary>
    [Theory]
    [InlineData("new card")]
    [InlineData("new group")]
    [InlineData("add link card")]
    public void ACreateWithNothingSelectedSeatsWhatItCreates(string create) => RunSta(() =>
    {
        WriteSeatCanvas();
        using Board board = Open("seat.canvas");
        CanvasDocumentViewModel document = board.Document;
        board.ZoomTo(1);
        document.SeatSelectionSilently("b");
        document.CanvasDeleteSelection();
        SettleEverything(board);
        Assert.Null(document.Selection.Selected);
        var before = document.Outline.Select(row => row.NodeId).ToHashSet(StringComparer.Ordinal);

        switch (create)
        {
            case "new card":
                document.CanvasNewCard();
                break;
            case "new group":
                _ = document.CanvasNewGroup("Second");
                break;
            default:
                _ = document.CanvasAddLinkCard("https://example.com/");
                break;
        }
        SettleEverything(board);

        string created = Assert.Single(document.Outline.Select(row => row.NodeId), id => !before.Contains(id));
        Assert.Equal(created, document.Selection.Selected);
    });

    // --- CB-37 fixtures and readings ---------------------------------------

    /// <summary>The fixture of <see cref="TheNewestRequestForTheViewWins"/>:
    /// Near at the origin, Alpha and Beta twenty thousand units away.</summary>
    private void WriteNewestCanvas() => WriteCanvas(
        "newest.canvas",
        [Card("near", "Near", 40, 40), Card("a", "Alpha", 20_000, 40), Card("b", "Beta", 20_300, 40)],
        [Edge("e1", "b", "a", "far"), Edge("e2", "near", "near", "loops"), Edge("e3", "near", "b", "reaches")]);

    /// <summary>Near first in reading order, Alpha and Beta beside it, and the
    /// group Zone holding Gamma.</summary>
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

    /// <summary>A restored visual tab (WorkspaceTabViewModel's attach): the
    /// surface is Visual before any view shows, so the outline has never been
    /// laid out.</summary>
    private Board OpenRestoredVisualTab(string path)
    {
        var announcer = new CanvasAnnouncer(_announced.Add, TimeSpan.FromMinutes(1));
        var document = new CanvasDocumentViewModel(_session, path, announcer, synchronousForTests: true);
        document.Selection.ActiveSurface = CanvasSurfaceKind.Visual;
        document.Load();
        return new Board(document, announcer, ownsDocument: true);
    }

    /// <summary>A card seated and drawn: the board's install of the seat is
    /// what its card peers read, so the peer's deselect door answers only
    /// once the ring is on the card.</summary>
    private static void SeatOnTheBoard(Board board, string nodeId)
    {
        board.Document.SeatSelectionSilently(nodeId);
        board.SettleUntil(() => board.Renderer.Engine.Current?.Selection == nodeId);
    }

    private static bool InstalledIsApplied(Board board) => ReferenceEquals(
        board.Renderer.Engine.Current?.Source.Loaded?.Population, board.Document.AppliedPublication?.Loaded?.Population);

    /// <summary>Layout, everything queued on the dispatcher, the board's
    /// install of what the document applied, and layout and the queue again:
    /// a settle that waits on conditions, never on a clock.</summary>
    private static void SettleEverything(Board board)
    {
        board.Window.UpdateLayout();
        PumpedDispatcher.Drain();
        board.SettleUntil(() => InstalledIsApplied(board));
        board.Window.UpdateLayout();
        PumpedDispatcher.Drain();
    }

    /// <summary>Every outline row that reads selected, at any depth.</summary>
    private static string[] MarkedRows(Board board)
    {
        var marked = new List<string>();
        void Walk(IEnumerable<CanvasOutlineRowViewModel> rows)
        {
            foreach (CanvasOutlineRowViewModel row in rows)
            {
                if (row.IsSelected)
                {
                    marked.Add(row.Id);
                }
                Walk(row.Children);
            }
        }
        Walk(board.Surface.OutlineForTests.RootsForTests);
        return [.. marked];
    }

    /// <summary>A client's selection pattern on a card's peer: the board's
    /// own deselect door is its RemoveFromSelection.</summary>
    private static ISelectionItemProvider CardSelectionItem(Board board, string nodeId) =>
        Assert.IsAssignableFrom<ISelectionItemProvider>(
            Assert.IsAssignableFrom<AutomationPeer>(board.Renderer.PeerFor(CanvasPeerKey.Card(nodeId)))
                .GetPattern(PatternInterface.SelectionItem));

    private static string? FocusedOutlineRowId() =>
        Keyboard.FocusedElement is CanvasOutlineItem { DataContext: CanvasOutlineRowViewModel row } ? row.Id : null;

    private static string? FocusedTableRowId() =>
        Keyboard.FocusedElement is DataGridCell { DataContext: CanvasTableRow row } ? row.NodeId : null;

    private static bool HasSelectedCellOn(AccessibleDataGrid grid, string nodeId) =>
        grid.Grid.SelectedCells.Any(cell => cell.Item is CanvasTableRow row && row.NodeId == nodeId);

    /// <summary>A presenter that moves no view, for the move mode's
    /// navigator: the fact reads the board's viewport, so the mode's own
    /// presenter must not be the thing that moves it.</summary>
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
