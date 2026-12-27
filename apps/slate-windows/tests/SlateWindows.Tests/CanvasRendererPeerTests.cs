// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using SlateWindows.Canvas;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// WB-26 (#1277), contract 34 D3–D5: a labelled edge is a live peer on the
/// visual board — named by core's traversal phrase with both endpoints,
/// windowed like a card through the same cells, realized at the current
/// zoom (its union when that fits the view, else its designated endpoint),
/// and invokable to the endpoint D5's end-style table names. Hosted STA
/// facts over a real <see cref="VaultSession"/> and real canvas bytes.
/// </summary>
public sealed partial class CanvasRendererPeerTests : IDisposable
{
    private const string Supports =
        "Text card \"Alpha\" connects to Text card \"Beta\", labelled \"supports\"";

    private readonly FixtureVault _fixture;
    private readonly VaultSession _session;
    private readonly List<RenderedAnnouncement> _announced = [];

    public CanvasRendererPeerTests()
    {
        _fixture = FixtureVault.Create(0, "canvas-renderer-peers");
        _session = VaultSession.OpenFilesystem(_fixture.Root);
        using var cancel = new CancelToken();
        _session.ScanInitial(cancel);
    }

    public void Dispose()
    {
        _session.Dispose();
        _fixture.Dispose();
    }

    /// <summary>D5 and DD-2: the board's children are its windowed cards,
    /// then one Custom "connection" peer per windowed labelled edge, named
    /// by core's phrase; an unlabelled edge has no peer.</summary>
    [Fact]
    public void ALabelledEdgeInTheWindowIsAChildOfTheBoard() => RunSta(() =>
    {
        WriteCanvas(
            "near.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            [Edge("e1", "a", "b", "supports"), Edge("e2", "a", "b", null)]);
        using Board board = Open("near.canvas");
        board.PanTo(0, 0);

        List<AutomationPeer> children = board.Children();
        Assert.Equal(
            ["Alpha", "Beta", Supports],
            children.Select(peer => peer.GetName()));
        CanvasEdgeAutomationPeer edge = Assert.Single(children.OfType<CanvasEdgeAutomationPeer>());
        Assert.Equal(CanvasPeerKey.Edge("e1"), edge.Key);
        Assert.Equal(AutomationControlType.Custom, edge.GetAutomationControlType());
        Assert.Equal("connection", edge.GetLocalizedControlType());
        Assert.Equal("CanvasEdge", edge.GetClassName());
        Assert.Equal("CanvasEdge:e1", edge.GetAutomationId());
        Assert.False(edge.IsOffscreen());
        Assert.NotNull(edge.GetPattern(PatternInterface.Invoke));
        Assert.NotNull(edge.GetPattern(PatternInterface.VirtualizedItem));
        Assert.Null(edge.GetPattern(PatternInterface.SelectionItem));
        Assert.False(edge.GetBoundingRectangle().IsEmpty);
        Assert.Null(board.Renderer.PeerFor(CanvasPeerKey.Edge("e2")));
    });

    /// <summary>D3/D4: an edge whose two cards lie together beyond the
    /// window is a placeholder — the virtualized-item pattern, Invoke
    /// refused — and its realization pans, at the current zoom, until the
    /// whole union is in view, promoting the same peer. The edge points at
    /// the LEFT card, so a pan to its designated endpoint alone would leave
    /// the right card out of view.</summary>
    [Fact]
    public void AnEdgeIsAPlaceholderOffWindowAndPromotesOnRealize() => RunSta(() =>
    {
        WriteCanvas(
            "far.canvas",
            [Card("home", "Home", 40, 40), Card("a", "Alpha", 20_000, 40), Card("b", "Beta", 20_300, 40)],
            [Edge("e1", "b", "a", "cites")]);
        using Board board = Open("far.canvas");
        board.PanTo(0, 0);
        CanvasViewportState before = board.Renderer.Engine.Current!.Viewport;
        Assert.True(
            500 * before.Zoom <= before.ViewWidth && 100 * before.Zoom <= before.ViewHeight,
            $"premise: the union (500×100) fits the {before.ViewWidth}×{before.ViewHeight} view at zoom {before.Zoom}.");

        CanvasEdgeAutomationPeer edge = board.HeldEdge("e1");
        Assert.DoesNotContain(board.Children(), peer => ReferenceEquals(peer, edge));
        Assert.True(edge.IsOffscreen());
        Assert.NotNull(edge.GetPattern(PatternInterface.VirtualizedItem));
        Assert.Null(edge.GetPattern(PatternInterface.Invoke));

        ((IVirtualizedItemProvider)edge).Realize();
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e1")) == CanvasPeerCell.Materialized);

        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        Assert.Equal(before.Zoom, after.Zoom);
        AssertInView(after, 20_000, 40, 500, 100);
        Assert.Same(edge, board.Renderer.PeerFor(CanvasPeerKey.Edge("e1")));
        Assert.Contains(board.Children(), peer => ReferenceEquals(peer, edge));
        Assert.False(edge.IsOffscreen());
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(edge.GetPattern(PatternInterface.Invoke));
        invoke.Invoke();
        Assert.Equal("a", board.Document.Selection.Selected);
    });

    /// <summary>D3/D4 with a union wider than the view: no pan at the current zoom contains it.
    /// Plan 47 CB-36 (#1721, the lead's ruling 4): the edge's element is its chip, so the
    /// realization brings the chip, at the line's midpoint, wholly into view and never zooms (D4:
    /// a realization always scrolls into view). Invoke then selects the end-style table's
    /// endpoint with one announcement and pans to it, as a move made on the board does. Before
    /// CB-36 the realization panned to that endpoint, and the element realized was the union.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void AnEdgeLongerThanTheViewportRealizesOnItsChip(bool fromArrow, bool toArrow) => RunSta(() =>
    {
        // The designated endpoint is the LEFT card in both rows: the
        // to-node for (false,true), the from-node for (true,false).
        (string from, string to) = toArrow ? ("right", "left") : ("left", "right");
        WriteCanvas(
            "long.canvas",
            [Card("home", "Home", 40, 40), Card("left", "Left", 20_000, 40), Card("right", "Right", 120_000, 40)],
            [Edge("e1", from, to, "spans", fromArrow, toArrow)]);
        using Board board = Open("long.canvas");
        board.PanTo(0, 0);
        CanvasViewportState before = board.Renderer.Engine.Current!.Viewport;
        Assert.True(
            100_200 * before.Zoom > before.ViewWidth,
            $"premise: the union (100,200 wide) exceeds the {before.ViewWidth} view at zoom {before.Zoom}.");

        CanvasEdgeAutomationPeer edge = board.HeldEdge("e1");
        Assert.True(edge.IsOffscreen());
        ((IVirtualizedItemProvider)edge).Realize();
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e1")) == CanvasPeerCell.Materialized);

        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        Assert.Equal(before.Zoom, after.Zoom);
        DrawnChip chip = Assert.Single(Chips(board.Renderer));
        AssertBoxInView(after, chip.Box, "the realized edge's chip");
        Assert.Same(edge, board.Renderer.PeerFor(CanvasPeerKey.Edge("e1")));
        Assert.False(edge.IsOffscreen());

        board.Document.SeatSelectionSilently("home");
        _announced.Clear();
        ((IInvokeProvider)edge.GetPattern(PatternInterface.Invoke)!).Invoke();
        board.Settle();
        board.Announcer.FlushForTests();
        Assert.Equal("left", board.Document.Selection.Selected);
        Assert.Single(_announced);
        AssertInView(board.Renderer.Engine.Current!.Viewport, 20_000, 40, 200, 100);
    });

    /// <summary>Plan 47 CB-36 (the lead's ruling 4): a short edge with a long label has a chip wider
    /// than its union, so the realization contains the union and the chip together: the element
    /// and both its cards are in view.</summary>
    [Fact]
    public void AShortEdgesLongLabelIsInViewAfterItsRealization() => RunSta(() =>
    {
        WriteCanvas(
            "narrow.canvas",
            [Card("home", "Home", 40, 40), Card("top", "Top", 20_000, 0, 60, 40), Card("low", "Low", 20_000, 200, 60, 40)],
            [Edge("e1", "top", "low", "a label much wider than its two narrow cards")]);
        using Board board = Open("narrow.canvas");
        board.ZoomTo(1);
        CanvasEdgeAutomationPeer edge = board.HeldEdge("e1");

        ((IVirtualizedItemProvider)edge).Realize();
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e1")) == CanvasPeerCell.Materialized);

        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        DrawnChip chip = Assert.Single(Chips(board.Renderer));
        Assert.True(chip.Box.Width > 60, $"premise: the chip ({chip.Box.Width} wide) is not wider than its cards.");
        AssertBoxInView(after, chip.Box, "the realized edge's chip");
        AssertInView(after, 20_000, 0, 60, 240);
    });

    /// <summary>Plan 47 CB-36: a realization asked for while a zoom is committed and not yet
    /// installed pans by the chip as the committed zoom will draw it. A chip's padding does not
    /// scale with the zoom, so the installed zoom's chip has another size in canvas units, and a
    /// pan made by it leaves the drawn chip hanging past the view's edge.</summary>
    [Fact]
    public void ARealizationDuringAZoomPansByTheChipTheCommittedZoomDraws() => RunSta(() =>
    {
        WriteCanvas(
            "zoom-lag.canvas",
            [Card("home", "Home", 40, 40), Card("left", "Left", 20_000, 40), Card("right", "Right", 120_000, 40)],
            [Edge("e1", "left", "right", "spans")]);
        using Board board = Open("zoom-lag.canvas");
        board.ZoomTo(4);
        CanvasEdgeAutomationPeer edge = board.HeldEdge("e1");

        board.Renderer.Engine.CommitViewport(view => view.WithZoom(1, 0, 0).PannedTo(0, 0));
        Assert.True(
            board.Renderer.Engine.Current!.Viewport.Zoom == 4,
            "premise: the zoom installed before the realization was asked for.");
        ((IVirtualizedItemProvider)edge).Realize();
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e1")) == CanvasPeerCell.Materialized);

        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        Assert.Equal(1, after.Zoom);
        DrawnChip chip = Assert.Single(Chips(board.Renderer));
        AssertBoxInView(after, chip.Box, "the chip realized during the zoom");
    });

    /// <summary>D5's end-style table, every cell: Invoke selects the
    /// arrow's head when exactly one end has an arrow, else the
    /// to-node, with one announcement.</summary>
    [Theory]
    [InlineData(false, true, "b")]
    [InlineData(true, false, "a")]
    [InlineData(false, false, "b")]
    [InlineData(true, true, "b")]
    public void InvokeSelectsTheEndpointTheEndStyleTableNames(bool fromArrow, bool toArrow, string selected) => RunSta(() =>
    {
        WriteCanvas(
            "table.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40), Card("c", "Gamma", 40, 200)],
            [Edge("e1", "a", "b", "relates", fromArrow, toArrow)]);
        using Board board = Open("table.canvas");
        board.PanTo(0, 0);
        CanvasEdgeAutomationPeer edge = Assert.Single(board.Children().OfType<CanvasEdgeAutomationPeer>());

        board.Document.SeatSelectionSilently("c");
        _announced.Clear();
        ((IInvokeProvider)edge.GetPattern(PatternInterface.Invoke)!).Invoke();
        board.Announcer.FlushForTests();

        Assert.Equal(selected, board.Document.Selection.Selected);
        Assert.Single(_announced);
    });

    /// <summary>D3: an edge peer is the same object for as long as anything
    /// holds it, across installs, within its renderer; a second pane's
    /// renderer holds its own.</summary>
    [Fact]
    public void TheSameEdgePeerIsReturnedWhileAnythingHoldsIt() => RunSta(() =>
    {
        WriteCanvas(
            "same.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            [Edge("e1", "a", "b", "supports")]);
        using Board board = Open("same.canvas");
        board.PanTo(0, 0);
        CanvasEdgeAutomationPeer edge = Assert.Single(board.Children().OfType<CanvasEdgeAutomationPeer>());

        board.PanTo(-10, 0);
        Assert.Same(edge, board.Renderer.PeerFor(CanvasPeerKey.Edge("e1")));
        Assert.Same(edge, Assert.Single(board.Children().OfType<CanvasEdgeAutomationPeer>()));

        using Board second = Open(board);
        second.PanTo(0, 0);
        CanvasEdgeAutomationPeer other = Assert.Single(second.Children().OfType<CanvasEdgeAutomationPeer>());
        Assert.NotSame(edge, other);
        Assert.Equal(edge.GetName(), other.GetName());
    });

    /// <summary>D3's first-touch cell: the descriptor index finds an edge by
    /// its name without minting or windowing anything; the container's name
    /// search — the cards' door, which realizes what it finds — hands back
    /// that edge's peer and pans the edge into view at the current zoom; a
    /// search after an edge continues in document order.</summary>
    [Fact]
    public void FindItemByNameResolvesAnEdge() => RunSta(() =>
    {
        const string Cites =
            "Text card \"Beta\" connects to Text card \"Alpha\", labelled \"cites\"";
        WriteCanvas(
            "find.canvas",
            [Card("home", "Home", 40, 40), Card("a", "Alpha", 20_000, 40), Card("b", "Beta", 20_300, 40)],
            [Edge("e1", "a", "b", "supports"), Edge("e2", "b", "a", "cites")]);
        using Board board = Open("find.canvas");
        board.PanTo(0, 0);
        CanvasPresentationState installed = board.Renderer.Engine.Current!;

        Assert.Equal(CanvasPeerKey.Edge("e1"), board.Renderer.FindByName(null, Supports));
        Assert.Equal(CanvasPeerKey.Edge("e2"), board.Renderer.FindByName(null, Cites));
        Assert.Same(installed, board.Renderer.Engine.Current);
        Assert.False(installed.Topology.Placements.ContainsKey(CanvasPeerKey.Edge("e1")));

        // The search mints the edge's peer and realizes it; with no UIA
        // client listening the provider it hands back may be null, so the
        // fact holds the peer the search minted, as the cards' fact does.
        // "cites" points at the LEFT card, so only the union pan shows both.
        _ = ((IItemContainerProvider)board.Peer).FindItemByProperty(
            null, AutomationElementIdentifiers.NameProperty.Id, Cites);
        CanvasEdgeAutomationPeer edge = board.HeldEdge("e2");
        Assert.Equal(CanvasPeerKey.Edge("e2"), board.Renderer.FindByName(board.HeldEdge("e1"), null));
        Assert.Null(board.Renderer.FindByName(edge, null));

        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e2")) == CanvasPeerCell.Materialized);
        Assert.Contains(CanvasPeerKey.Edge("e2"), board.Renderer.Engine.Current!.Retained);
        Assert.Same(edge, board.Renderer.PeerFor(CanvasPeerKey.Edge("e2")));
        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        Assert.Equal(installed.Viewport.Zoom, after.Zoom);
        AssertInView(after, 20_000, 40, 500, 100);
    });

    /// <summary>A point on an endpoint card is the CARD (a reader's mouse or touch hears the card).
    /// Plan 47 CB-36 (#1721): the edge's rectangle is its drawn chip, on the line between the
    /// cards, so it covers neither card; a point on the chip is the edge; a point of the old
    /// union rectangle that is on neither card nor chip is the board.</summary>
    [Fact]
    public void APointOnAnEndpointCardIsTheCardNotTheEdge() => RunSta(() =>
    {
        WriteCanvas(
            "point.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 400, 240)],
            [Edge("e1", "a", "b", "supports")]);
        using Board board = Open("point.canvas");
        board.PanTo(0, 0);
        List<AutomationPeer> children = board.Children();
        CanvasCardAutomationPeer alpha = children.OfType<CanvasCardAutomationPeer>().Single(card => card.Key.Id == "a");
        CanvasCardAutomationPeer beta = children.OfType<CanvasCardAutomationPeer>().Single(card => card.Key.Id == "b");
        CanvasEdgeAutomationPeer edge = Assert.Single(children.OfType<CanvasEdgeAutomationPeer>());

        Rect a = alpha.GetBoundingRectangle();
        Rect b = beta.GetBoundingRectangle();
        Rect chip = edge.GetBoundingRectangle();
        Point aCentre = new(a.X + (a.Width / 2), a.Y + (a.Height / 2));
        Point bCentre = new(b.X + (b.Width / 2), b.Y + (b.Height / 2));
        Assert.False(chip.Contains(aCentre) || chip.Contains(bCentre), "premise: the edge's rectangle covers a card's centre.");
        Assert.Same(alpha, board.Peer.GetPeerFromPoint(aCentre));
        Assert.Same(beta, board.Peer.GetPeerFromPoint(bCentre));
        Assert.Same(edge, board.Peer.GetPeerFromPoint(new Point(chip.X + (chip.Width / 2), chip.Y + (chip.Height / 2))));
        // The union's top-right corner: on neither card nor the chip, so the board's.
        Rect union = Rect.Union(a, b);
        Assert.Same(board.Peer, board.Peer.GetPeerFromPoint(new Point(union.Right - 2, union.Top + 2)));
    });

    /// <summary>Plan 47 CB-36 (#1721): the point walk follows what is drawn. A chip is drawn over
    /// the cards, so a point on a chip is its connection even over a card (here a self-loop's chip
    /// on its own card); a point on that card away from the chip is the card; a point on a
    /// connection's bare line, away from its chip, is the board itself.</summary>
    [Fact]
    public void APointOnAChipIsTheConnectionAndOnTheBareLineIsTheBoard() => RunSta(() =>
    {
        WriteCanvas(
            "chippoint.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 600, 40), Card("c", "Gamma", 40, 300)],
            [Edge("spans", "a", "b", "spans"), Edge("loop", "c", "c", "loops")]);
        using Board board = Open("chippoint.canvas");
        board.ZoomTo(1);
        List<AutomationPeer> children = board.Children();
        CanvasCardAutomationPeer gamma = children.OfType<CanvasCardAutomationPeer>().Single(card => card.Key.Id == "c");
        CanvasEdgeAutomationPeer spans = children.OfType<CanvasEdgeAutomationPeer>().Single(edge => edge.Key.Id == "spans");
        CanvasEdgeAutomationPeer loop = children.OfType<CanvasEdgeAutomationPeer>().Single(edge => edge.Key.Id == "loop");
        Rect loopChip = loop.GetBoundingRectangle();
        Rect spansChip = spans.GetBoundingRectangle();
        Rect card = gamma.GetBoundingRectangle();
        Assert.True(card.Contains(loopChip), "premise: the self-loop's chip does not sit on its card.");

        Assert.Same(loop, board.Peer.GetPeerFromPoint(new Point(loopChip.X + (loopChip.Width / 2), loopChip.Y + (loopChip.Height / 2))));
        Assert.Same(gamma, board.Peer.GetPeerFromPoint(new Point(card.X + 4, card.Y + 4)));
        Assert.Same(spans, board.Peer.GetPeerFromPoint(new Point(spansChip.X + (spansChip.Width / 2), spansChip.Y + (spansChip.Height / 2))));
        // The line from Alpha's centre to Beta's runs at their centres' height; a point on it
        // between Alpha and the chip is on no card and no chip.
        Point onTheLine = board.Renderer.ViewToScreen(new Rect(new Point(300, 90), new Size(0, 0))).TopLeft;
        Assert.False(spansChip.Contains(onTheLine), "premise: the line's point lies on the chip.");
        Assert.Same(board.Peer, board.Peer.GetPeerFromPoint(onTheLine));
    });

    /// <summary>Peers materialize up to a view beyond the board, and an edge's
    /// union can reach further still: a point beside the board — over the
    /// sidebar or the editor — is never a card or an edge, nor the board
    /// itself, so the window's walk reaches the sibling control that is
    /// there, with the board shown or hidden (codex round 5).</summary>
    [Fact]
    public void APointBesideTheBoardIsNeverOneOfItsPeers() => RunSta(() =>
    {
        WriteCanvas(
            "wide.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 6_000, 40)],
            [Edge("e1", "a", "b", "a label long enough to straddle the edge")]);
        using Board board = Open("wide.canvas");
        board.ZoomTo(1);
        // Plan 47 CB-36 (#1721): the edge's rectangle is its chip, at the line's midpoint
        // (x 3,120 here). Pan the board until the chip straddles its right edge.
        double width = board.Renderer.ActualWidth;
        board.PanTo(width - 3_120, 0);
        CanvasEdgeAutomationPeer edge = Assert.Single(board.Children().OfType<CanvasEdgeAutomationPeer>());
        Rect bounds = board.Peer.GetBoundingRectangle();
        Rect chip = edge.GetBoundingRectangle();
        var beside = new Point(bounds.Right + (chip.Right - bounds.Right) / 2, chip.Top + (chip.Height / 2));
        Assert.True(
            chip.Contains(beside) && !bounds.Contains(beside),
            $"premise: the edge's chip {chip} reaches past the board {bounds} to {beside}.");

        Assert.Null(board.Peer.GetPeerFromPoint(beside));
        Assert.Same(edge, board.Peer.GetPeerFromPoint(new Point(bounds.Right - 2, chip.Top + (chip.Height / 2))));

        // Through the window, onto the sibling switcher button above the board.
        AutomationPeer window = UIElementAutomationPeer.CreatePeerForElement(board.Window);
        FrameworkElement outlineChoice = FindByAutomationId(board.Window, "CanvasShowOutline");
        AutomationPeer choice = UIElementAutomationPeer.CreatePeerForElement(outlineChoice);
        Rect choiceRect = choice.GetBoundingRectangle();
        var onChoice = new Point(choiceRect.X + (choiceRect.Width / 2), choiceRect.Y + (choiceRect.Height / 2));
        Assert.False(bounds.Contains(onChoice), "premise: the switcher button sits off the board.");
        foreach (bool hidden in new[] { false, true })
        {
            board.Renderer.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
            board.Window.UpdateLayout();
            AutomationPeer? hit = window.GetPeerFromPoint(onChoice);
            Assert.True(
                hit is not null && hit is not CanvasRendererAutomationPeer && hit is not CanvasBoardAutomationPeer,
                $"the window's walk answered {hit?.GetType().Name ?? "null"} for the switcher button (board hidden: {hidden}).");
        }
        board.Renderer.Visibility = Visibility.Visible;
    });

    /// <summary>D4: the newest request for the view wins (codex round 5). With
    /// the board still installing what the document applied, a realization
    /// owed to that install and a reveal of a card the user selects on the
    /// board — in either order — or a fit verb after the realization end with
    /// the view where the NEWER request put it.</summary>
    [Theory]
    [InlineData("realize, then select")]
    [InlineData("select, then realize")]
    [InlineData("realize, then fit")]
    [InlineData("hidden: select, then realize")]
    [InlineData("hidden: select, edit, then realize")]
    [InlineData("select, edit, realize, then hide")]
    [InlineData("realize, then toggle follow off")]
    [InlineData("realize, then toggle follow on")]
    [InlineData("invoke, then actual size")]
    [InlineData("invoke, then zoom to selection")]
    [InlineData("nothing selected: realize, then zoom to selection")]
    public void TheNewestRequestForTheViewWins(string order) => RunSta(() =>
    {
        WriteCanvas(
            "newest.canvas",
            [Card("near", "Near", 40, 40), Card("a", "Alpha", 20_000, 40), Card("b", "Beta", 20_300, 40)],
            [Edge("e1", "b", "a", "far"), Edge("e2", "near", "near", "loops"), Edge("e3", "near", "b", "reaches")]);
        using Board board = Open("newest.canvas");
        board.ZoomTo(1);
        if (order == "realize, then toggle follow on")
        {
            _ = board.Surface.ViewportCommand(CanvasViewportVerb.ToggleFollowSelection);
        }
        var far = Assert.IsAssignableFrom<IVirtualizedItemProvider>(board.HeldEdge("e1").GetPattern(PatternInterface.VirtualizedItem));
        board.Document.SeatSelectionSilently("a");

        if (order is "hidden: select, edit, then realize" or "select, edit, realize, then hide")
        {
            // Both requests owed: the reveal to the hidden board's showing or
            // the pending install, the realization to that install. The
            // reveal is the older and must never be paid over the edge.
            bool hideFirst = order.StartsWith("hidden", StringComparison.Ordinal);
            if (hideFirst)
            {
                board.Renderer.Visibility = Visibility.Collapsed;
            }
            board.Renderer.SelectAnnounced("near");
            _ = board.Document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
            far.Realize();
            if (!hideFirst)
            {
                board.Renderer.Visibility = Visibility.Collapsed;
            }
            board.SettleUntil(() => ReferenceEquals(
                board.Renderer.Engine.Current!.Source.Loaded!.Population, board.Document.AppliedPublication!.Loaded!.Population));
            board.Renderer.Visibility = Visibility.Visible;
            board.Window.UpdateLayout();
            board.Settle();
            AssertInView(board.Renderer.Engine.Current!.Viewport, 20_000, 40, 500, 100);
            return;
        }

        if (order.StartsWith("hidden", StringComparison.Ordinal))
        {
            // A hidden board owes its reveal until it shows again; a
            // realization made meanwhile pans at once, and the reveal it
            // superseded must not undo it when the board shows.
            board.Renderer.Visibility = Visibility.Collapsed;
            board.Renderer.SelectAnnounced("near");
            far.Realize();
            board.Renderer.Visibility = Visibility.Visible;
            board.Window.UpdateLayout();
            board.Settle();
            AssertInView(board.Renderer.Engine.Current!.Viewport, 20_000, 40, 500, 100);
            return;
        }

        // The document applies an edit the board has not installed yet.
        _ = board.Document.CanvasEditConnection("e2", "circles", CanvasConnectionDirection.ToTarget);
        Assert.False(
            ReferenceEquals(board.Renderer.Engine.Current!.Source.Loaded!.Population, board.Document.AppliedPublication!.Loaded!.Population),
            "premise: the board has not installed the applied edit yet.");

        switch (order)
        {
            case "realize, then select":
                far.Realize();
                board.Renderer.SelectAnnounced("near");
                break;
            case "select, then realize":
                board.Renderer.SelectAnnounced("near");
                far.Realize();
                break;
            case "realize, then toggle follow off":
            case "realize, then toggle follow on":
                // The toggle moves nothing, so the realization it follows
                // still stands (codex round 7).
                far.Realize();
                _ = board.Surface.ViewportCommand(CanvasViewportVerb.ToggleFollowSelection);
                break;
            case "invoke, then zoom to selection":
                // Invoke selects Beta, far off, while the board still installs
                // the scene before it; Zoom to Selection fits the selection
                // the reader just made, not the board's stale one (codex
                // round 8).
                board.Document.SeatSelectionSilently("near");
                ((IInvokeProvider)board.HeldEdge("e3").GetPattern(PatternInterface.Invoke)!).Invoke();
                _ = board.Surface.ViewportCommand(CanvasViewportVerb.ZoomToSelection);
                break;
            case "nothing selected: realize, then zoom to selection":
                // Nothing to fit, so nothing superseded. The board follows
                // the selection here: the deselect stands through the
                // pending edit's install (#1724, plan 47 CB-37), so there is
                // no seat for a following board to reveal over the
                // realization.
                Assert.True(board.Renderer.Engine.CommittedViewport.FollowSelection, "premise: following is on.");
                board.Document.SelectNode(null, announce: false);
                Assert.Null(board.Document.Selection.Selected);
                far.Realize();
                _ = board.Surface.ViewportCommand(CanvasViewportVerb.ZoomToSelection);
                break;
            case "invoke, then actual size":
                // The long "reaches" edge is on the window; its Invoke owes
                // a reveal of Beta, far off, to the pending install. The
                // newer verb supersedes it (codex round 7).
                ((IInvokeProvider)board.HeldEdge("e3").GetPattern(PatternInterface.Invoke)!).Invoke();
                _ = board.Surface.ViewportCommand(CanvasViewportVerb.ActualSize);
                break;
            default:
                far.Realize();
                _ = board.Surface.ViewportCommand(CanvasViewportVerb.FitCanvas);
                break;
        }
        CanvasViewportState requested = board.Renderer.Engine.CommittedViewport;
        board.SettleUntil(() => ReferenceEquals(
            board.Renderer.Engine.Current!.Source.Loaded!.Population, board.Document.AppliedPublication!.Loaded!.Population));
        board.Settle();

        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        switch (order)
        {
            case "realize, then select":
                AssertInView(after, 40, 40, 200, 100);
                break;
            case "select, then realize":
            case "realize, then toggle follow off":
            case "realize, then toggle follow on":
                AssertInView(after, 20_000, 40, 500, 100);
                break;
            case "nothing selected: realize, then zoom to selection":
                AssertInView(after, 20_000, 40, 500, 100);
                Assert.True(
                    board.Document.Selection.Selected is null,
                    $"the deselect did not stand through the edit's install: {board.Document.Selection.Selected} is seated (#1724).");
                break;
            case "invoke, then zoom to selection":
                Assert.Equal("b", board.Document.Selection.Selected);
                AssertInView(after, 20_300, 40, 200, 100);
                break;
            case "invoke, then actual size":
                Assert.True(
                    requested.SameGeometry(after),
                    $"the older reveal moved the view the newer verb set: {requested.PanX},{requested.PanY} became {after.PanX},{after.PanY}.");
                break;
            default:
                // Fit centres the canvas's bounds (40..20,500) at its clamped
                // zoom; the owed realization would have panned to the edge.
                Assert.True(after.Zoom < 0.5, $"the fit was undone: zoom {after.Zoom}.");
                Assert.InRange((10_270 * after.Zoom) + after.PanX, (after.ViewWidth / 2) - 2, (after.ViewWidth / 2) + 2);
                break;
        }
    });

    /// <summary>A held edge peer answers only while its edge is a peer on
    /// this board: once the edge loses its label or is deleted, or the pane
    /// closes, it exposes no pattern and reads offscreen, and the registry
    /// hands it out no more; an undo that brings the edge back brings the
    /// same peer back (codex).</summary>
    [Fact]
    public void AHeldEdgePeerGoesUnavailableWhenItsEdgeStopsBeingAPeer() => RunSta(() =>
    {
        WriteCanvas(
            "gone.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            [Edge("e1", "a", "b", "supports"), Edge("e2", "a", "b", "cites")]);
        using Board board = Open("gone.canvas");
        board.PanTo(0, 0);
        CanvasEdgeAutomationPeer supports = board.HeldEdge("e1");
        CanvasEdgeAutomationPeer cites = board.HeldEdge("e2");

        // Unlabelled: no longer a peer (DD-2).
        _ = board.Document.CanvasEditConnection("e1", null, CanvasConnectionDirection.ToTarget);
        board.SettleUntil(() => board.Renderer.Engine.Current!.Source.Loaded!.Population.SceneByEdge["e1"].SpeakableName is null);
        AssertGone(supports);
        Assert.Null(board.Renderer.PeerFor(CanvasPeerKey.Edge("e1")));

        // Deleted.
        _ = board.Document.CanvasDeleteConnection("e2");
        board.SettleUntil(() => !board.Renderer.Engine.Current!.Source.Loaded!.Population.SceneByEdge.ContainsKey("e2"));
        AssertGone(cites);
        Assert.Null(board.Renderer.PeerFor(CanvasPeerKey.Edge("e2")));

        // Undone: the edge is back, and the peer the reader holds is it again.
        board.Document.CanvasUndo();
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e2")) == CanvasPeerCell.Materialized);
        Assert.Same(cites, board.Renderer.PeerFor(CanvasPeerKey.Edge("e2")));
        Assert.NotNull(cites.GetPattern(PatternInterface.Invoke));

        // The pane closes.
        board.Renderer.Shutdown();
        AssertGone(cites);

        static void AssertGone(CanvasEdgeAutomationPeer peer)
        {
            Assert.Equal(string.Empty, peer.GetName());
            Assert.True(peer.IsOffscreen());
            Assert.True(peer.GetBoundingRectangle().IsEmpty);
            Assert.Null(peer.GetPattern(PatternInterface.VirtualizedItem));
            Assert.Null(peer.GetPattern(PatternInterface.Invoke));
        }
    });

    /// <summary>The board installs what the document applied a moment
    /// later: in that moment a kept action must not reach what the document
    /// already dropped, and an edge's Invoke obeys the direction the document
    /// already applied (codex round 3).</summary>
    [Fact]
    public void ARetainedActionObeysWhatTheDocumentAppliedBeforeTheBoardInstallsIt() => RunSta(() =>
    {
        WriteCanvas(
            "lag.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40), Card("c", "Gamma", 40, 200)],
            [Edge("e1", "a", "b", "supports"), Edge("e2", "a", "b", "cites")]);
        using Board board = Open("lag.canvas");
        board.ZoomTo(1);
        var deletedInvoke = Assert.IsAssignableFrom<IInvokeProvider>(board.HeldEdge("e1").GetPattern(PatternInterface.Invoke));
        var deletedRealize = Assert.IsAssignableFrom<IVirtualizedItemProvider>(board.HeldEdge("e1").GetPattern(PatternInterface.VirtualizedItem));
        var turnedInvoke = Assert.IsAssignableFrom<IInvokeProvider>(board.HeldEdge("e2").GetPattern(PatternInterface.Invoke));
        board.Document.SeatSelectionSilently("c");

        _ = board.Document.CanvasDeleteConnection("e1");
        _ = board.Document.CanvasEditConnection("e2", "cites", CanvasConnectionDirection.FromTarget);
        CanvasPopulation applied = board.Document.AppliedPublication!.Loaded!.Population;
        CanvasPopulation installed = board.Renderer.Engine.Current!.Source.Loaded!.Population;
        Assert.True(
            !applied.SceneByEdge.ContainsKey("e1") && installed.SceneByEdge.ContainsKey("e1")
                && applied.SceneByEdge["e2"].FromArrow && !installed.SceneByEdge["e2"].FromArrow,
            "premise: the document applied both edits and the board has not installed them yet.");

        Assert.Throws<ElementNotAvailableException>(deletedInvoke.Invoke);
        Assert.Throws<ElementNotAvailableException>(deletedRealize.Realize);
        Assert.Equal("c", board.Document.Selection.Selected);

        turnedInvoke.Invoke();
        Assert.Equal("a", board.Document.Selection.Selected);
    });

    /// <summary>D3/D4 between the document's apply and the board's install: a
    /// realization asked for in that moment waits for the scene the document
    /// applied and pans by ITS geometry — here a relabel that widens the chip
    /// of an edge longer than the view, so a pan by the installed chip would
    /// leave the applied one hanging past the view's edge (plan 47 CB-36: the
    /// realization pans to the chip; before it, a direction change moved the
    /// designated endpoint it panned to) — and a search for an edge the
    /// document already deleted hands nothing back and moves nothing (codex
    /// round 4).</summary>
    [Fact]
    public void ARealizationWaitsForTheSceneTheDocumentApplied() => RunSta(() =>
    {
        WriteCanvas(
            "realize-lag.canvas",
            [Card("home", "Home", 40, 40), Card("left", "Left", 20_000, 40), Card("right", "Right", 120_000, 40)],
            [Edge("e1", "right", "left", "spans"), Edge("e2", "home", "left", "gone")]);
        using Board board = Open("realize-lag.canvas");
        board.ZoomTo(1);
        CanvasEdgeAutomationPeer edge = board.HeldEdge("e1");
        var realize = Assert.IsAssignableFrom<IVirtualizedItemProvider>(edge.GetPattern(PatternInterface.VirtualizedItem));
        const string Gone = "Text card \"Home\" connects to Text card \"Left\", labelled \"gone\"";
        const string Wide = "a label far too long to fit one chip of two hundred canvas units at all";
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;

        _ = board.Document.CanvasEditConnection("e1", Wide, CanvasConnectionDirection.ToTarget);
        _ = board.Document.CanvasDeleteConnection("e2");
        CanvasPopulation installed = board.Renderer.Engine.Current!.Source.Loaded!.Population;
        Assert.True(
            installed.SceneByEdge["e1"].Label == "spans" && installed.SceneByEdge.ContainsKey("e2"),
            "premise: the board has not installed the document's edits yet.");

        Assert.Null(((IItemContainerProvider)board.Peer).FindItemByProperty(
            null, AutomationElementIdentifiers.NameProperty.Id, Gone));
        Assert.True(before.SameGeometry(board.Renderer.Engine.CommittedViewport), "the search for a deleted edge panned.");
        Assert.Null(board.Renderer.RealizePeer(CanvasPeerKey.Edge("e2")));
        realize.Realize();
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e1")) == CanvasPeerCell.Materialized);

        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        Assert.Equal(before.Zoom, after.Zoom);
        DrawnChip chip = Assert.Single(Chips(board.Renderer));
        Assert.True(chip.Text.EndsWith('…'), $"premise: the drawn chip \"{chip.Text}\" is not the applied label's.");
        AssertBoxInView(after, chip.Box, "the realized edge's applied chip");
        Assert.False(edge.IsOffscreen());
    });

    /// <summary>D5: an edge's Invoke always says where it landed — when its
    /// endpoint is already the seat, and on a second Invoke of the same
    /// edge — with exactly one announcement each time (codex round
    /// 3).</summary>
    [Theory]
    [InlineData(false, true, "b")]
    [InlineData(true, false, "a")]
    [InlineData(false, false, "b")]
    [InlineData(true, true, "b")]
    public void InvokingAnEdgeWhoseEndpointIsTheSeatStillSaysWhereItLanded(bool fromArrow, bool toArrow, string selected) => RunSta(() =>
    {
        WriteCanvas(
            "seated.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            [Edge("e1", "a", "b", "relates", fromArrow, toArrow)]);
        using Board board = Open("seated.canvas");
        board.PanTo(0, 0);
        var invoke = Assert.IsAssignableFrom<IInvokeProvider>(board.HeldEdge("e1").GetPattern(PatternInterface.Invoke));
        board.Document.SeatSelectionSilently(selected);

        for (int round = 1; round <= 2; round++)
        {
            _announced.Clear();
            invoke.Invoke();
            board.Announcer.FlushForTests();
            Assert.Equal(selected, board.Document.Selection.Selected);
            Assert.Single(_announced);
        }
    });

    /// <summary>D3's identity is (renderer, document, key): a peer held on
    /// one canvas never answers for another canvas the same board shows that
    /// reuses the edge's id, and the board showing the first canvas again
    /// hands back the peer the reader held (codex).</summary>
    [Fact]
    public void AnEdgePeerHeldOnOneCanvasNeverAnswersForAnother() => RunSta(() =>
    {
        WriteCanvas(
            "first.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            [Edge("e1", "a", "b", "supports")]);
        WriteCanvas(
            "second.canvas",
            [Card("a", "Gamma", 40, 40), Card("b", "Delta", 300, 40)],
            [Edge("e1", "b", "a", "refutes")]);
        using Board board = Open("first.canvas");
        board.PanTo(0, 0);
        CanvasEdgeAutomationPeer first = board.HeldEdge("e1");
        Assert.Equal(Supports, first.GetName());

        CanvasDocumentViewModel second = OpenDocument("second.canvas");
        try
        {
            board.Show(second);
            board.SettleUntil(() => board.Renderer.Engine.Current!.Source.Loaded!.Population.SceneByNode["a"].Title == "Gamma");
            Assert.Equal(string.Empty, first.GetName());
            Assert.Null(first.GetPattern(PatternInterface.VirtualizedItem));
            CanvasEdgeAutomationPeer other = board.HeldEdge("e1");
            Assert.NotSame(first, other);
            Assert.Equal(
                "Text card \"Delta\" connects to Text card \"Gamma\", labelled \"refutes\"",
                other.GetName());

            board.Show(board.Document);
            board.SettleUntil(() => board.Renderer.Engine.Current!.Source.Loaded!.Population.SceneByNode["a"].Title == "Alpha");
            Assert.Same(first, board.Renderer.PeerFor(CanvasPeerKey.Edge("e1")));
            Assert.Equal(Supports, first.GetName());
        }
        finally
        {
            second.Shutdown();
        }
    });

    /// <summary>A client keeps the pattern interfaces it was handed and calls
    /// them later, so every action rechecks when it runs (codex round 2): a
    /// retained provider whose peer's canvas the board no longer shows, or
    /// whose edge left the window, refuses as unavailable and moves nothing
    /// on the canvas the board shows now.</summary>
    [Fact]
    public void ARetainedProviderRefusesOnceItsPeerIsUnavailable() => RunSta(() =>
    {
        WriteCanvas(
            "first.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40), Card("far", "Far", 9_000, 40)],
            [Edge("e1", "a", "b", "supports")]);
        WriteCanvas(
            "second.canvas",
            [Card("a", "Gamma", 40, 40), Card("b", "Delta", 300, 40), Card("far", "Away", 9_000, 40)],
            [Edge("e1", "b", "a", "refutes")]);
        using Board board = Open("first.canvas");
        board.ZoomTo(1);
        CanvasEdgeAutomationPeer edge = board.HeldEdge("e1");
        var card = Assert.IsType<CanvasCardAutomationPeer>(board.Renderer.PeerFor(CanvasPeerKey.Card("a")));
        var edgeInvoke = Assert.IsAssignableFrom<IInvokeProvider>(edge.GetPattern(PatternInterface.Invoke));
        var edgeRealize = Assert.IsAssignableFrom<IVirtualizedItemProvider>(edge.GetPattern(PatternInterface.VirtualizedItem));
        var cardInvoke = Assert.IsAssignableFrom<IInvokeProvider>(card.GetPattern(PatternInterface.Invoke));
        var cardItem = Assert.IsAssignableFrom<ISelectionItemProvider>(card.GetPattern(PatternInterface.SelectionItem));

        // The board shows another canvas that reuses every id.
        CanvasDocumentViewModel second = OpenDocument("second.canvas");
        try
        {
            board.Show(second);
            board.SettleUntil(() => ReferenceEquals(board.Renderer.InstalledDocument, second));
            board.PanTo(-8_000, 0);
            second.SeatSelectionSilently("far");
            board.Settle();
            CanvasViewportState away = board.Renderer.Engine.CommittedViewport;

            Assert.Throws<ElementNotAvailableException>(edgeRealize.Realize);
            Assert.Throws<ElementNotAvailableException>(edgeInvoke.Invoke);
            Assert.Throws<ElementNotAvailableException>(cardInvoke.Invoke);
            Assert.Throws<ElementNotAvailableException>(cardItem.Select);
            Assert.False(cardItem.IsSelected);
            board.Settle();
            Assert.Equal("far", second.Selection.Selected);
            Assert.True(away.SameGeometry(board.Renderer.Engine.CommittedViewport), "a retained provider moved the other canvas's view.");
            Assert.DoesNotContain(CanvasPeerKey.Edge("e1"), board.Renderer.Engine.Current!.Retained);
        }
        finally
        {
            board.Show(board.Document);
            second.Shutdown();
        }

        // Back on its own canvas, panned so the edge is off the window: the
        // action pattern it kept refuses, the placeholder's rule.
        board.SettleUntil(() => ReferenceEquals(board.Renderer.InstalledDocument, board.Document));
        board.PanTo(-20_000, -20_000);
        Assert.NotEqual(CanvasPeerCell.Materialized, board.Cell(CanvasPeerKey.Edge("e1")));
        board.Document.SeatSelectionSilently("far");
        Assert.Throws<ElementNotAvailableException>(edgeInvoke.Invoke);
        Assert.Equal("far", board.Document.Selection.Selected);
    });

    /// <summary>The engine installs off the dispatcher, so just after the
    /// board goes back to a canvas its installed state is still the other
    /// canvas's: until its own state installs, a held peer reads nothing and
    /// nothing is minted from the other canvas's scene (codex round
    /// 2).</summary>
    [Fact]
    public void AHeldPeerReadsNothingUntilItsCanvasIsInstalledAgain() => RunSta(() =>
    {
        WriteCanvas(
            "first.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            [Edge("e1", "a", "b", "supports")]);
        WriteCanvas(
            "second.canvas",
            [Card("a", "Gamma", 40, 40), Card("b", "Delta", 300, 40)],
            [Edge("e1", "b", "a", "refutes")]);
        using Board board = Open("first.canvas");
        board.PanTo(0, 0);
        CanvasEdgeAutomationPeer first = board.HeldEdge("e1");
        CanvasDocumentViewModel second = OpenDocument("second.canvas");
        try
        {
            board.Show(second);
            board.SettleUntil(() => ReferenceEquals(board.Renderer.InstalledDocument, second));

            board.Show(board.Document);
            Assert.True(
                ReferenceEquals(board.Renderer.InstalledDocument, second),
                "premise: the switch back has not installed yet.");
            Assert.Equal(string.Empty, first.GetName());
            Assert.Null(first.GetPattern(PatternInterface.VirtualizedItem));
            Assert.Null(board.Renderer.PeerFor(CanvasPeerKey.Edge("e1")));
            Assert.Null(board.Renderer.FindByName(null, null));
            Assert.Empty(board.Renderer.MaterializedPeers());
            // The board's own cached children drop the other canvas's peers
            // at the switch, not at the install (codex round 8).
            Assert.Empty(board.Peer.GetChildren() ?? []);

            board.SettleUntil(() => ReferenceEquals(board.Renderer.InstalledDocument, board.Document));
            Assert.Equal(Supports, first.GetName());
            Assert.Same(first, board.Renderer.PeerFor(CanvasPeerKey.Edge("e1")));
        }
        finally
        {
            second.Shutdown();
        }
    });

    /// <summary>D3's retirement rule for documents (codex round 8): a canvas
    /// the board has left for another is not kept alive by the board's peer
    /// registry, its publication provenance or its cached children once
    /// nothing else holds it. (A board left with NO document keeps its last
    /// installed publication, whose lease closes through its document — the
    /// engine's, before this chunk, and torn down with the pane.)</summary>
    [Fact]
    public void ACanvasTheBoardHasLeftIsNotKeptAliveByIt() => RunSta(() =>
    {
        WriteCanvas(
            "left.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            [Edge("e1", "a", "b", "supports")]);
        WriteCanvas("stay.canvas", [Card("c", "Gamma", 40, 40)], []);
        using Board board = Open("stay.canvas");
        board.PanTo(0, 0);
        WeakReference left = VisitAndLeave(board);
        for (int attempt = 0; attempt < 5 && left.IsAlive; attempt++)
        {
            PumpDispatcher();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Assert.False(left.IsAlive, "the canvas the board left is still alive.");
    });

    /// <summary>Show a canvas, mint its peers, then leave it; out of line so
    /// no frame of the fact keeps it reachable.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private WeakReference VisitAndLeave(Board board)
    {
        CanvasDocumentViewModel visited = OpenDocument("left.canvas");
        board.Show(visited);
        board.SettleUntil(() => ReferenceEquals(board.Renderer.InstalledDocument, visited));
        Assert.Equal(3, board.Children().Count);
        Assert.NotNull(board.HeldEdge("e1"));
        board.Show(board.Document);
        board.SettleUntil(() => ReferenceEquals(board.Renderer.InstalledDocument, board.Document));
        _ = board.Children();
        visited.Shutdown();
        return new WeakReference(visited);
    }

    /// <summary>D4 during a move preview: the realization targets the
    /// rectangles the board DRAWS. The committed union is wider than the
    /// view, the previewed one fits, so the whole previewed edge comes into
    /// view (codex).</summary>
    [Fact]
    public void AnEdgeRealizesOnTheRectanglesItsBoardDraws() => RunSta(() =>
    {
        WriteCanvas(
            "preview.canvas",
            [Card("home", "Home", 40, 40), Card("a", "Alpha", 20_000, 40), Card("b", "Beta", 23_000, 40)],
            [Edge("e1", "b", "a", "cites")]);
        using Board board = Open("preview.canvas");
        board.ZoomTo(1);
        CanvasViewportState before = board.Renderer.Engine.Current!.Viewport;
        Assert.True(3_200 * before.Zoom > before.ViewWidth, "premise: the committed union is wider than the view.");

        // Move Beta left, in the preview only, until its union with Alpha fits.
        board.Document.Navigator.AttachPresenter(board.Surface);
        board.Document.SeatSelectionSilently("b");
        Assert.True(board.Document.Navigator.EnterMoveMode(), "premise: move mode starts on the seated card.");
        CanvasRect Beta() => board.Document.Transient!.Rects["b"];
        for (int step = 0; step < 400 && (board.Document.Transient?.Rects.ContainsKey("b") != true
            || (Beta().X + Beta().Width - 20_000) * before.Zoom > before.ViewWidth * 0.8); step++)
        {
            Assert.True(board.Document.Navigator.ModeStep(-1, 0, large: true), "premise: the preview moves.");
        }
        board.SettleUntil(() => board.Renderer.Engine.Current!.TransientRects?.ContainsKey("b") == true);
        CanvasRect previewed = Beta();
        double right = previewed.X + previewed.Width;
        Assert.True((right - 20_000) * before.Zoom <= before.ViewWidth, "premise: the previewed union fits the view.");

        // Move mode follows the moved card into view (and keeps a moving
        // card's edges materialized); pan back home so the realization, not
        // the preview's own reveal, brings the edge into view.
        board.PanTo(0, 0);
        CanvasViewportState home = board.Renderer.Engine.Current!.Viewport;
        Assert.True(
            (20_000 * home.Zoom) + home.PanX > home.ViewWidth,
            "premise: panned home, the previewed edge is out of view.");
        CanvasEdgeAutomationPeer edge = board.HeldEdge("e1");
        ((IVirtualizedItemProvider)edge).Realize();
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Edge("e1")) == CanvasPeerCell.Materialized);

        CanvasViewportState after = board.Renderer.Engine.Current!.Viewport;
        Assert.Equal(before.Zoom, after.Zoom);
        AssertInView(after, 20_000, 40, right - 20_000, 100);
        _ = board.Document.Navigator.CancelMode();
    });

    /// <summary>D3: a structure change raises the container's one
    /// children-invalidated event — adding a labelled edge between two
    /// windowed cards adds one child and raises exactly one.</summary>
    [Fact]
    public void AStructureChangeRaisesChildrenInvalidatedOncePerInstall() => RunSta(() =>
    {
        WriteCanvas(
            "grow.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 300, 40)],
            []);
        using Board board = Open("grow.canvas");
        board.PanTo(0, 0);
        Assert.Equal(2, board.Children().Count);
        int announced = CanvasRendererAutomationPeer.ChildrenInvalidatedForTests;

        board.Document.CanvasConnect("a", "b", "supports");
        board.SettleUntil(() => board.Renderer.Engine.Current!.Topology.Placements.Keys.Any(key => key.IsEdge));

        Assert.Equal(announced + 1, CanvasRendererAutomationPeer.ChildrenInvalidatedForTests);
        Assert.Equal(Supports, Assert.Single(board.Children().OfType<CanvasEdgeAutomationPeer>()).GetName());
    });

    /// <summary>Plan 47 CB-36 (#1838, contract 34 D9): the board paints its cards in core's
    /// scene order and never re-sorts it, so a group listed before its members is painted under
    /// them and one listed after them is painted over them, on every run, as hit testing answers.
    /// The cards layer used to paint in its placements dictionary's order, a string-hash order
    /// that changes from process to process (step 0 saw the group painted 11th, 6th and 1st).
    /// Twelve overlapping nodes whose positions are scrambled against the scene's order, so
    /// neither a dictionary walk (a premise below checks this run's dictionary order differs) nor
    /// a sort by position can pass. Two cards outside the window are not painted: one whose key a
    /// client retains (a tombstone placement) and one with no placement at all. The expected
    /// rectangles come from the fixture's own geometry, not from the placements the board paints
    /// from.</summary>
    [Fact]
    public void TheBoardPaintsItsCardsInSceneOrderSoAGroupIsUnderItsMembers() => RunSta(() =>
    {
        var nodes = new List<string> { Group("g", "Shelf", 0, 0, 900, 600) };
        var expected = new List<(string Id, Rect Document)> { ("g", new Rect(0, 0, 900, 600)) };
        for (int index = 0; index < 10; index++)
        {
            if (index == 3)
            {
                nodes.Add(Card("away", "Away", 25_000, 300));
            }
            if (index == 5)
            {
                nodes.Add(Card("far", "Far One", 20_000, 40));
            }
            // Positions scrambled against the scene's order: x by 3 i mod 10, y by 7 i mod 10.
            int x = 20 + (40 * ((index * 3) % 10));
            int y = 20 + (20 * ((index * 7) % 10));
            nodes.Add(Card($"c{index}", $"Card {index}", x, y));
            expected.Add(($"c{index}", new Rect(x, y, 200, 100)));
        }
        nodes.Add(Group("h", "Late", 10, 150, 500, 300));
        expected.Add(("h", new Rect(10, 150, 500, 300)));
        WriteCanvas("order.canvas", [.. nodes], []);
        using Board board = Open("order.canvas");
        board.ZoomTo(0.5);
        CanvasBoardAutomationPeer far = Assert.IsType<CanvasCardAutomationPeer>(board.Renderer.PeerFor(CanvasPeerKey.Card("far")));
        board.Renderer.Engine.CommitRetained(System.Collections.Immutable.ImmutableHashSet.Create(CanvasPeerKey.Card("far")));
        board.SettleUntil(() => board.Cell(CanvasPeerKey.Card("far")) == CanvasPeerCell.Placeholder);
        CanvasPresentationState state = board.Renderer.Engine.Current!;
        Assert.Equal(
            new[] { "g", "c0", "c1", "c2", "away", "c3", "c4", "far", "c5", "c6", "c7", "c8", "c9", "h" },
            state.Source.Loaded!.Population.SceneNodes.Select(node => node.NodeId));
        Assert.Null(board.Cell(CanvasPeerKey.Card("away")));
        string[] dictionaryOrder = [.. state.Topology.Placements
            .Where(entry => !entry.Key.IsEdge && entry.Value.Cell == CanvasPeerCell.Materialized)
            .Select(entry => entry.Key.Id)];
        Assert.False(
            dictionaryOrder.SequenceEqual(expected.Select(entry => entry.Id)),
            "premise: this run's placements dictionary walks in the scene's order, so a dictionary walk would pass by luck.");

        string[] painted = [.. PaintedCardRectangles(board.Renderer).Select(rect =>
            expected.FirstOrDefault(entry => SameRect(ViewRect(state.Viewport, entry.Document), rect)).Id ?? $"(unknown {rect})")];

        Assert.Equal(expected.Select(entry => entry.Id), painted);
        GC.KeepAlive(far);
    });

    /// <summary>Plan 47 CB-36 (#1722, contract 34 D3): a UI Automation client's FIRST search on
    /// the board's ItemContainer door returns the off-window card or labelled edge it realizes:
    /// by name, and as the next item after "Home" (property 0). The element the client holds is
    /// the board's own item: once the install lands it is the board's child of that name, on
    /// screen. (Its parent is read after the install may have landed, which re-parents it to the
    /// board either way; that the door connects it to the board before the install is
    /// <see cref="TheItemTheDoorHandsOutIsUnderTheBoardBeforeItsInstall"/>'s to show.) Before
    /// CB-36 the first call answered nothing while it still realized and panned: WPF wraps a peer
    /// only once its parent and window handle are set or it finds the peer in a root's child
    /// lists, and the minted peer was in no child list until the install. The client is UI
    /// Automation's own, on a pool thread, while this thread pumps.</summary>
    [Theory]
    [InlineData("Far One", false)]
    [InlineData(FarEdge, false)]
    [InlineData("Far One", true)]
    public void AClientsFirstSearchReturnsTheOffWindowItemItRealizes(string name, bool nextAfterHome) => RunSta(() =>
    {
        WriteFarCanvas("first.canvas");
        using Board board = Open("first.canvas");
        board.PanTo(0, 0);
        CanvasPeerKey key = name == FarEdge ? CanvasPeerKey.Edge("e1") : CanvasPeerKey.Card("far");
        Assert.Null(board.Cell(key));
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;
        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;

        AutomationElement? found = AsAClient(() =>
        {
            var container = (ItemContainerPattern)ClientBoard(handle).GetCurrentPattern(ItemContainerPattern.Pattern);
            return nextAfterHome
                ? container.FindItemByProperty(
                    container.FindItemByProperty(null, AutomationElement.NameProperty, "Home")
                        ?? throw new Xunit.Sdk.XunitException("premise: the client found no \"Home\"."),
                    null,
                    null)
                : container.FindItemByProperty(null, AutomationElement.NameProperty, name);
        });

        Assert.True(found is not null, $"the client's first search for \"{name}\" returned nothing (#1722).");
        (string held, string parent) = AsAClient(() => (
            found.Current.Name,
            TreeWalker.RawViewWalker.GetParent(found)?.Current.AutomationId ?? "(none)"));
        Assert.Equal(name, held);
        Assert.Equal("CanvasVisualBoard", parent);

        board.SettleUntil(() => board.Cell(key) == CanvasPeerCell.Materialized);
        (bool same, bool offscreen, System.Windows.Rect bounds) = AsAClient(() =>
        {
            AutomationElement? child = TreeWalker.RawViewWalker.GetFirstChild(ClientBoard(handle));
            while (child is not null && child.Current.Name != name)
            {
                child = TreeWalker.RawViewWalker.GetNextSibling(child);
            }
            return (child is not null && Automation.Compare(child, found), found.Current.IsOffscreen, found.Current.BoundingRectangle);
        });
        Assert.True(same, $"the element the search returned is not the board's child \"{name}\" after the install (D3).");
        Assert.False(offscreen, $"the element the search returned for \"{name}\" still reads offscreen after the install.");
        Assert.False(bounds.IsEmpty, $"the element the search returned for \"{name}\" has an empty rectangle after the install.");
        // D3 and D4: the door realizes what it finds, so the board pans to it and holds its key
        // while the client holds the element; a next-item walk therefore moves the board item by item.
        Assert.NotEqual((before.PanX, before.PanY), (board.Renderer.Engine.CommittedViewport.PanX, board.Renderer.Engine.CommittedViewport.PanY));
        Assert.Contains(key, board.Renderer.Engine.Current!.Retained);
        GC.KeepAlive(found);
    });

    /// <summary>Plan 47 CB-36 (#1722): the item the door hands out is the board's item from
    /// the moment it is handed out, before the install that lists it: its provider exists and
    /// its parent is the board, so a client that asks for the parent at once is answered with the
    /// board. Called in process right after a client has connected the board, with nothing pumped
    /// in between, so the install cannot have landed (step 0's P5: before CB-36 this very call
    /// answered null, WPF's own answer).</summary>
    [Fact]
    public void TheItemTheDoorHandsOutIsUnderTheBoardBeforeItsInstall() => RunSta(() =>
    {
        WriteFarCanvas("door.canvas");
        using Board board = Open("door.canvas");
        board.PanTo(0, 0);
        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;
        _ = AsAClient(() => ClientBoard(handle).Current.Name);

        IRawElementProviderSimple? provider = ((IItemContainerProvider)board.Peer).FindItemByProperty(
            null, AutomationElementIdentifiers.NameProperty.Id, "Far One");
        CanvasBoardAutomationPeer peer = Assert.IsType<CanvasCardAutomationPeer>(
            board.Renderer.PeerFor(CanvasPeerKey.Card("far")));

        Assert.Null(board.Cell(CanvasPeerKey.Card("far")));
        Assert.True(provider is not null, "the door answered nothing for \"Far One\" (#1722).");
        Assert.Same(board.Peer, peer.GetParent());
    });

    /// <summary>Plan 47 CB-36 (found with #1722, the same class): while a card is seated outside
    /// the board's window, a client reading the board's Selection gets that card, as a D3
    /// placeholder: offscreen, with the realize door and no SelectionItem. Before CB-36 the board
    /// handed back an array holding null for it, and the client read nothing selected. Follow
    /// Selection is off, so the seat never materializes: its peer is first minted by the board's
    /// own Selection, here in process before this fact's client connects the board, and then
    /// read through the client. (A board no client can reach is
    /// <see cref="ABoardNoClientCanReachNeverHandsBackASelectionHoldingNull"/>'s.)</summary>
    [Fact]
    public void AClientReadsASeatOffTheWindowAsTheSelection() => RunSta(() =>
    {
        WriteFarCanvas("seat.canvas");
        using Board board = Open("seat.canvas");
        board.Renderer.Engine.CommitViewport(view => view.WithFollowSelection(false));
        board.PanTo(0, 0);
        board.Document.SeatSelectionSilently("far");
        board.SettleUntil(() => board.Renderer.Engine.Current!.Selection == "far");
        Assert.Null(board.Cell(CanvasPeerKey.Card("far")));

        // In process, before this fact's client: never an array holding null.
        Assert.DoesNotContain(((ISelectionProvider)board.Peer).GetSelection(), provider => provider is null);

        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;
        string[] selected = AsAClient(() =>
        {
            var selection = (SelectionPattern)ClientBoard(handle).GetCurrentPattern(SelectionPattern.Pattern);
            return selection.Current.GetSelection()
                .Select(element => $"{element.Current.Name} offscreen={element.Current.IsOffscreen} "
                    + $"realizable={element.GetCurrentPropertyValue(AutomationElement.IsVirtualizedItemPatternAvailableProperty)}")
                .ToArray();
        });

        Assert.Equal(new[] { "Far One offscreen=True realizable=True" }, selected);
    });

    /// <summary>Plan 47 CB-36: a board in no window, which no UI Automation client can reach,
    /// never hands back a selection holding null for a seat outside its window: the provider
    /// cannot be made (the board has no window handle, so the connection declines), and the
    /// array is empty. Before CB-36 it held null. With no presentation source at all, no client
    /// running on the desktop can connect this board first.</summary>
    [Fact]
    public void ABoardNoClientCanReachNeverHandsBackASelectionHoldingNull() => RunSta(() =>
    {
        WriteFarCanvas("unhosted.canvas");
        CanvasDocumentViewModel document = OpenDocument("unhosted.canvas");
        var surface = new CanvasSurfaceView { Model = document };
        CanvasRendererView renderer = surface.VisualForTests;
        try
        {
            document.ShowSurface(CanvasSurfaceKind.Visual);
            surface.Measure(new Size(900, 700));
            surface.Arrange(new Rect(0, 0, 900, 700));
            surface.UpdateLayout();
            renderer.Engine.CommitViewport(view => view.WithFollowSelection(false).PannedTo(0, 0));
            document.SeatSelectionSilently("far");
            PumpUntil(() => renderer.Engine.Current is { Selection: "far", Source.Loaded: not null } state
                && state.Viewport.ViewWidth > 0
                && state.Viewport.SameGeometry(renderer.Engine.CommittedViewport));
            Assert.Null(PresentationSource.FromVisual(renderer));
            Assert.False(renderer.Engine.Current!.Topology.Placements.ContainsKey(CanvasPeerKey.Card("far")));
            Assert.Equal(Visibility.Visible, renderer.Visibility);
            var board = Assert.IsType<CanvasRendererAutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(renderer));

            IRawElementProviderSimple[] selected = ((ISelectionProvider)board).GetSelection();

            Assert.DoesNotContain(selected, provider => provider is null);
        }
        finally
        {
            renderer.Shutdown();
            document.Shutdown();
        }
    });

    /// <summary>Plan 47 CB-36: a hidden board (the Outline view showing) answers a client that
    /// still holds it with nothing: its search finds nothing, realizes nothing and pans nothing,
    /// and its selection is empty, as its children already are. Before CB-36 the hidden board's
    /// search realized and panned it.</summary>
    [Fact]
    public void AHiddenBoardsDoorAnswersNothingAndMovesNothing() => RunSta(() =>
    {
        WriteFarCanvas("hidden.canvas");
        using Board board = Open("hidden.canvas");
        board.PanTo(0, 0);
        board.Document.SeatSelectionSilently("home");
        board.SettleUntil(() => board.Renderer.Engine.Current!.Selection == "home");
        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;
        AutomationElement held = AsAClient(() => ClientBoard(handle));

        board.Document.ShowSurface(CanvasSurfaceKind.Outline);
        board.Window.UpdateLayout();
        board.Settle();
        Assert.NotEqual(Visibility.Visible, board.Renderer.Visibility);
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;

        (bool foundNothing, int selected) = AsAClient(() =>
        {
            var container = (ItemContainerPattern)held.GetCurrentPattern(ItemContainerPattern.Pattern);
            var selection = (SelectionPattern)held.GetCurrentPattern(SelectionPattern.Pattern);
            return (container.FindItemByProperty(null, AutomationElement.NameProperty, "Far One") is null,
                selection.Current.GetSelection().Length);
        });
        board.Settle();

        Assert.True(foundNothing, "the hidden board's search returned an element.");
        Assert.Equal(0, selected);
        CanvasViewportState after = board.Renderer.Engine.CommittedViewport;
        Assert.Equal((before.PanX, before.PanY, before.Zoom), (after.PanX, after.PanY, after.Zoom));
        Assert.DoesNotContain(CanvasPeerKey.Card("far"), board.Renderer.Engine.Current!.Retained);
    });

    /// <summary>Plan 47 CB-36 (#1721, CD24): a labelled edge's element reports its drawn chip's
    /// rectangle as its bounds, not its endpoints' union. The chip sits on the midpoint of the
    /// line the board draws between the cards' centres (here cards of different sizes, so that
    /// point is not the union's centre), at the text size factor; a self-loop's chip sits on its
    /// card's centre. Off the window the element is empty, as before.</summary>
    [Theory]
    [InlineData(1.0, false)]
    [InlineData(1.5, false)]
    [InlineData(1.0, true)]
    public void ALabelledEdgesBoundsAreItsDrawnChip(double factor, bool selfLoop) => RunSta(() => WithTextScale(factor, () =>
    {
        WriteCanvas(
            "chip.canvas",
            [Card("a", "Alpha", 40, 40, 200, 100), Card("b", "Beta", 400, 200, 300, 160)],
            [Edge("e1", "a", selfLoop ? "a" : "b", "supports")]);
        using Board board = Open("chip.canvas", "Slate.Light.xaml");
        board.ZoomTo(1);
        CanvasViewportState view = board.Renderer.Engine.Current!.Viewport;
        CanvasEdgeAutomationPeer edge = Assert.Single(board.Children().OfType<CanvasEdgeAutomationPeer>());
        DrawnChip chip = Assert.Single(Chips(board.Renderer));

        Point midpoint = selfLoop
            ? new Point(140, 90)
            : new Point((140 + 550) / 2.0, (90 + 280) / 2.0);
        Point centre = new(chip.Box.X + (chip.Box.Width / 2), chip.Box.Y + (chip.Box.Height / 2));
        Point expected = new((midpoint.X * view.Zoom) + view.PanX, (midpoint.Y * view.Zoom) + view.PanY);
        Assert.True(
            Math.Abs(centre.X - expected.X) <= 1 && Math.Abs(centre.Y - expected.Y) <= 1,
            $"the chip is centred at {centre}, not on the line's midpoint {expected}.");
        Assert.Equal(10 * factor * 1.6, chip.Box.Height, 2);
        Rect bounds = edge.GetBoundingRectangle();
        Rect drawn = board.Renderer.ViewToScreen(chip.Box);
        Assert.True(
            Math.Abs(bounds.X - drawn.X) <= 0.5 && Math.Abs(bounds.Y - drawn.Y) <= 0.5
                && Math.Abs(bounds.Width - drawn.Width) <= 0.5 && Math.Abs(bounds.Height - drawn.Height) <= 0.5,
            $"the edge reports {bounds}; its chip is drawn at {drawn} (#1721).");

        board.PanTo(-50_000, -50_000);
        Assert.True(edge.GetBoundingRectangle().IsEmpty, "an edge off the window reported a rectangle.");
    }));

    /// <summary>Plan 47 CB-36 (#1721, the owner's answer 1): the chips layer draws one chip for each
    /// windowed labelled edge, in the scene's edge order, between the cards and the selection ring:
    /// a fill of the board's surface, a 1-pixel outline in the connection's own brush, and the
    /// canvas text brush. An unlabelled edge, a blank label, an edge to a missing card and an
    /// edge off the window draw none; a windowed edge whose chip lies past the board's edge draws
    /// one. Brushes are compared by identity with the theme's own, since the connection brush and
    /// the card border share a colour.</summary>
    [Fact]
    public void TheChipsLayerDrawsOneChipPerWindowedLabelledEdgeAboveTheCardsAndBelowTheRing() => RunSta(() =>
    {
        WriteCanvas(
            "layer.canvas",
            [
                Card("a", "Alpha", 40, 40), Card("b", "Beta", 400, 40),
                Card("c", "Gamma", 40, 300), Card("d", "Delta", 400, 300),
                Card("m1", "Margin one", 1_100, 40), Card("m2", "Margin two", 1_500, 40),
                Card("f1", "Far one", 20_000, 40), Card("f2", "Far two", 20_400, 40),
            ],
            [
                Edge("near", "a", "b", "near"),
                Edge("plain", "c", "d", null),
                Edge("blank", "a", "c", "   "),
                Edge("lost", "a", "nowhere", "lost"),
                Edge("margin", "m1", "m2", "margin"),
                Edge("far", "f1", "f2", "far"),
            ]);
        using Board board = Open("layer.canvas", "Slate.Light.xaml");
        board.ZoomTo(1);
        board.Document.SeatSelectionSilently("a");
        board.SettleUntil(() => board.Renderer.Engine.Current!.Selection == "a");

        List<DrawnChip> chips = Chips(board.Renderer);
        Assert.Equal(new[] { "near", "margin" }, chips.Select(chip => chip.Text));
        // The board's visual children, bottom to top: the lines, the cards, the chips, the ring. A
        // drawing visual hands out a new copy of its drawing at each read, so each layer is known
        // by what it holds.
        Assert.Equal(4, System.Windows.Media.VisualTreeHelper.GetChildrenCount(board.Renderer));
        Assert.Equal(
            board.Renderer.ChipsDrawingForTests!.Bounds,
            ((System.Windows.Media.DrawingVisual)System.Windows.Media.VisualTreeHelper.GetChild(board.Renderer, 2)).Drawing.Bounds);
        Assert.Equal(
            board.Renderer.CardsDrawingForTests!.Bounds,
            ((System.Windows.Media.DrawingVisual)System.Windows.Media.VisualTreeHelper.GetChild(board.Renderer, 1)).Drawing.Bounds);
        Assert.NotEqual(board.Renderer.ChipsDrawingForTests!.Bounds, board.Renderer.CardsDrawingForTests!.Bounds);
        // The ring around the seat "a": 2 pixels outside the card, its 2-pixel pen half outside that.
        Rect ringAround = ViewRect(board.Renderer.Engine.Current!.Viewport, new Rect(40, 40, 200, 100));
        ringAround.Inflate(3, 3);
        Rect top = ((System.Windows.Media.DrawingVisual)System.Windows.Media.VisualTreeHelper.GetChild(board.Renderer, 3)).Drawing.Bounds;
        Assert.True(
            Math.Abs(top.X - ringAround.X) <= 0.5 && Math.Abs(top.Y - ringAround.Y) <= 0.5
                && Math.Abs(top.Width - ringAround.Width) <= 0.5 && Math.Abs(top.Height - ringAround.Height) <= 0.5,
            $"the top layer holds {top}, not the ring around the seat at {ringAround}.");
        Rect visible = new(0, 0, board.Renderer.ActualWidth, board.Renderer.ActualHeight);
        Assert.False(visible.Contains(chips[1].Box), "premise: the margin edge's chip lies inside the board.");
        // A windowed edge whose chip lies past the board is a child that reads on screen, as a card
        // in the window's margin does, and reports its chip (Call 3).
        CanvasEdgeAutomationPeer margin = Assert.Single(
            board.Children().OfType<CanvasEdgeAutomationPeer>(), edge => edge.Key == CanvasPeerKey.Edge("margin"));
        Assert.False(margin.IsOffscreen(), "a windowed edge whose chip lies past the board read offscreen.");
        Assert.False(board.Peer.GetBoundingRectangle().IntersectsWith(margin.GetBoundingRectangle()));
        foreach (DrawnChip chip in chips)
        {
            Assert.Same(board.Window.FindResource("Slate.SurfaceBrush"), chip.Fill);
            Assert.Same(board.Window.FindResource("Slate.Canvas.EdgeBrush"), chip.Outline?.Brush);
            Assert.Equal(1.0, chip.Outline!.Thickness);
            Assert.All(chip.Glyphs, glyph => Assert.Same(board.Window.FindResource("Slate.Canvas.TextBrush"), glyph.ForegroundBrush));
        }
    });

    /// <summary>Plan 47 CB-36 (#1721, contract 34 D11): a chip's text is the card typeface at
    /// base 10 times the text size factor times the zoom, never under 4 (the Mac's floor, which
    /// keeps a chip at the lowest zoom above a reader's smallest box), and the chip is 1.6 times
    /// that tall.</summary>
    [Theory]
    [InlineData(1.0, 1.0, 10.0)]
    [InlineData(1.5, 1.0, 15.0)]
    [InlineData(1.0, 2.0, 20.0)]
    [InlineData(1.0, 0.1, 4.0)]
    public void AChipsTextFollowsTheTextSizeAndTheZoomWithAFloor(double factor, double zoom, double size) => RunSta(() => WithTextScale(factor, () =>
    {
        WriteCanvas("size.canvas", [Card("a", "Alpha", 40, 40), Card("b", "Beta", 400, 40)], [Edge("e1", "a", "b", "spans")]);
        using Board board = Open("size.canvas", "Slate.Light.xaml");
        board.ZoomTo(zoom);

        DrawnChip chip = Assert.Single(Chips(board.Renderer));

        Assert.Equal(size, chip.FontSize, 2);
        Assert.Equal(size * 1.6, chip.Box.Height, 2);
    }));

    /// <summary>Plan 47 CB-36 (#1721): a chip is one line. A long label is cut off with an
    /// ellipsis at 200 canvas units; every character WPF breaks a line at (CR, LF, NEL, vertical
    /// tab, form feed, the Unicode line and paragraph separators) and each tab reads as a space,
    /// and the ends are trimmed, so a label with a break or trailing spaces draws whole on one
    /// line.</summary>
    [Fact]
    public void ALongLabelIsCutOffAndABrokenOneDrawsOnOneLine() => RunSta(() =>
    {
        WriteCanvas(
            "label.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 400, 40), Card("c", "Gamma", 40, 300), Card("d", "Delta", 400, 300),
                Card("e", "Epsilon", 40, 560), Card("f", "Zeta", 400, 560), Card("g", "Eta", 40, 820), Card("h", "Theta", 400, 820)],
            [
                Edge("long", "a", "b", "a label far too long to fit one chip of two hundred canvas units at all"),
                Edge("broken", "c", "d", "spans\\nmore\\tthan"),
                Edge("trailing", "e", "f", "\\nlead   "),
                Edge("paged", "g", "h", "one\\u000btwo\\u000cthree\\u2028four"),
            ]);
        using Board board = Open("label.canvas", "Slate.Light.xaml");
        board.ZoomTo(1);

        List<DrawnChip> chips = Chips(board.Renderer);

        Assert.Equal(4, chips.Count);
        Assert.EndsWith("…", chips[0].Text, StringComparison.Ordinal);
        Assert.Equal(200, chips[0].Box.Width, 1);
        Assert.Equal("spans more than", chips[1].Text);
        Assert.Equal("lead", chips[2].Text);
        Assert.True(chips[2].Box.Width < 200, "a short label filled the cap.");
        Assert.Equal("one two three four", chips[3].Text);
    });

    /// <summary>Plan 47 CB-36 (the owner's answer 2): chips draw in the scene's edge order, so where
    /// twin connections' chips meet, the later one covers the earlier, on every run. Both
    /// connections stay elements, each reporting its own chip, and a reader's point and the
    /// pointer on the shared chip find the later one, the one drawn on top.</summary>
    [Fact]
    public void ALaterChipCoversAnEarlierOne() => RunSta(() =>
    {
        WriteCanvas(
            "twins.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 400, 40)],
            [Edge("e1", "a", "b", "abcd"), Edge("e2", "b", "a", "dcba")]);
        using Board board = Open("twins.canvas", "Slate.Light.xaml");
        board.ZoomTo(1);

        List<DrawnChip> chips = Chips(board.Renderer);

        Assert.Equal(new[] { "abcd", "dcba" }, chips.Select(chip => chip.Text));
        Assert.True(
            Math.Abs(chips[0].Box.X - chips[1].Box.X) <= 0.5 && Math.Abs(chips[0].Box.Width - chips[1].Box.Width) <= 0.5,
            $"premise: the twins' chips differ ({chips[0].Box} and {chips[1].Box}).");
        CanvasEdgeAutomationPeer[] edges = [.. board.Children().OfType<CanvasEdgeAutomationPeer>()];
        Assert.Equal(2, edges.Length);
        Assert.All(edges, edge => Assert.False(edge.GetBoundingRectangle().IsEmpty));
        CanvasEdgeAutomationPeer later = Assert.Single(edges, edge => edge.Key == CanvasPeerKey.Edge("e2"));
        Rect shared = later.GetBoundingRectangle();
        Assert.Same(later, board.Peer.GetPeerFromPoint(new Point(shared.X + (shared.Width / 2), shared.Y + (shared.Height / 2))));
        board.Renderer.PointerMovedForTests(new Point(chips[1].Box.X + (chips[1].Box.Width / 2), chips[1].Box.Y + (chips[1].Box.Height / 2)));
        Assert.Equal(CanvasPeerKey.Edge("e2"), board.Renderer.HoverKeyForTests);
    });

    /// <summary>Plan 47 CB-46 (#1955, CB-36's first PR): the board's item search refuses a
    /// property it does not search, AutomationId here, as the platform's invalid argument, in
    /// process and to a UI Automation client, and realizes and pans nothing. WPF's own door
    /// searches AutomationId; the board searches names only, on purpose. Before, it answered
    /// null.</summary>
    [Fact]
    public void TheItemSearchRefusesAPropertyItDoesNotSearch() => RunSta(() =>
    {
        WriteFarCanvas("refuse.canvas");
        using Board board = Open("refuse.canvas");
        board.PanTo(0, 0);
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;
        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;

        Assert.Throws<ArgumentException>(() => ((IItemContainerProvider)board.Peer).FindItemByProperty(
            null, AutomationElementIdentifiers.AutomationIdProperty.Id, "CanvasCard:far"));
        string answer = AsAClient(() =>
        {
            var container = (ItemContainerPattern)ClientBoard(handle).GetCurrentPattern(ItemContainerPattern.Pattern);
            try
            {
                return container.FindItemByProperty(null, AutomationElement.AutomationIdProperty, "CanvasCard:far") is null
                    ? "nothing"
                    : "an element";
            }
            catch (ArgumentException)
            {
                return "an argument error";
            }
        });
        board.Settle();

        Assert.Equal("an argument error", answer);
        CanvasViewportState after = board.Renderer.Engine.CommittedViewport;
        Assert.Equal((before.PanX, before.PanY, before.Zoom), (after.PanX, after.PanY, after.Zoom));
        Assert.DoesNotContain(CanvasPeerKey.Card("far"), board.Renderer.Engine.Current!.Retained);
    });

    /// <summary>Plan 47 CB-46 (#1955, CB-36's first PR): a Name search whose value is not text
    /// names no item, so the door answers nothing and realizes nothing. Called in process, since a
    /// UI Automation client refuses a number for the Name property before it reaches the board.
    /// A client has connected the board first, so an element the door handed out would reach it.
    /// Before, the search walked to the first item and realized it.</summary>
    [Fact]
    public void TheItemSearchAnswersNothingForANameThatIsNotText() => RunSta(() =>
    {
        WriteFarCanvas("number.canvas");
        using Board board = Open("number.canvas");
        board.PanTo(0, 0);
        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;
        _ = AsAClient(() => ClientBoard(handle).Current.Name);
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;

        IRawElementProviderSimple? found = ((IItemContainerProvider)board.Peer).FindItemByProperty(
            null, AutomationElementIdentifiers.NameProperty.Id, 42);
        board.Settle();

        Assert.True(found is null, "the search for the Name 42 handed out an element.");
        CanvasViewportState after = board.Renderer.Engine.CommittedViewport;
        Assert.Equal((before.PanX, before.PanY, before.Zoom), (after.PanX, after.PanY, after.Zoom));
        Assert.DoesNotContain(CanvasPeerKey.Card("home"), board.Renderer.Engine.Current!.Retained);
    });

    /// <summary>Plan 47 CB-46 (#1955, CB-36's first PR): a search that starts after an item of
    /// another board (a second pane on the same canvas) is in no walk of this board's, so the
    /// door answers nothing and realizes and pans nothing, as WPF's door answers a start it does
    /// not hold. Before, it went on from the other board's item and realized the next one
    /// here.</summary>
    [Fact]
    public void TheItemSearchAnswersNothingAfterAnotherBoardsItem() => RunSta(() =>
    {
        WriteFarCanvas("foreign.canvas");
        using Board board = Open("foreign.canvas");
        board.PanTo(0, 0);
        using Board other = Open(board);
        other.PanTo(0, 0);
        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;
        nint otherHandle = new System.Windows.Interop.WindowInteropHelper(other.Window).Handle;
        _ = AsAClient(() => ClientBoard(handle).Current.Name + ClientBoard(otherHandle).Current.Name);
        IRawElementProviderSimple foreign = ((IItemContainerProvider)other.Peer).FindItemByProperty(
            null, AutomationElementIdentifiers.NameProperty.Id, "Home")
            ?? throw new Xunit.Sdk.XunitException("premise: the other board's door found no \"Home\".");
        board.Settle();
        CanvasViewportState before = board.Renderer.Engine.CommittedViewport;

        IRawElementProviderSimple? found = ((IItemContainerProvider)board.Peer).FindItemByProperty(foreign, 0, null);
        board.Settle();

        Assert.True(found is null, "the search after the other board's \"Home\" handed out an element.");
        CanvasViewportState after = board.Renderer.Engine.CommittedViewport;
        Assert.Equal((before.PanX, before.PanY, before.Zoom), (after.PanX, after.PanY, after.Zoom));
        Assert.DoesNotContain(CanvasPeerKey.Card("far"), board.Renderer.Engine.Current!.Retained);
    });

    /// <summary>Plan 47 CB-46 (#1955, CB-36's first PR): a seated card's selection item names
    /// the board as its container, as the graph's node names its diagram, so a client reading the
    /// container gets the board element. Before, it named none.</summary>
    [Fact]
    public void ACardsSelectionContainerIsTheBoard() => RunSta(() =>
    {
        WriteFarCanvas("container.canvas");
        using Board board = Open("container.canvas");
        board.PanTo(0, 0);
        board.Document.SeatSelectionSilently("home");
        board.SettleUntil(() => board.Renderer.Engine.Current!.Selection == "home");
        nint handle = new System.Windows.Interop.WindowInteropHelper(board.Window).Handle;

        (bool selected, bool theBoard) = AsAClient(() =>
        {
            AutomationElement boardElement = ClientBoard(handle);
            AutomationElement card = boardElement.FindFirst(
                TreeScope.Children, new PropertyCondition(AutomationElement.NameProperty, "Home"))
                ?? throw new Xunit.Sdk.XunitException("premise: the client found no \"Home\" on the board.");
            var item = (SelectionItemPattern)card.GetCurrentPattern(SelectionItemPattern.Pattern);
            AutomationElement? container = item.Current.SelectionContainer;
            return (item.Current.IsSelected, container is not null && Automation.Compare(container, boardElement));
        });

        Assert.True(selected, "premise: the client reads \"Home\" as not selected.");
        Assert.True(theBoard, "the seated card's selection item names no container, or one that is not the board.");
    });

    /// <summary>Plan 47 CB-46 (#1955, CB-36's second PR): each card's and each labelled edge's
    /// clickable point is the middle of what the board draws of it on the board: a whole card's
    /// middle, the middle of the part of a card the board's edge leaves, a chip's middle; and a
    /// reader's point there finds that element. An item off the window has no clickable point.
    /// Before, every board item's clickable point was (0, 0), the screen's corner.</summary>
    [Fact]
    public void EachBoardItemsClickablePointIsOnWhatTheBoardDrawsOfIt() => RunSta(() =>
    {
        WriteCanvas(
            "click.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 400, 40), Card("far", "Far One", 20_000, 40)],
            [Edge("e1", "a", "b", "supports")]);
        using Board board = Open("click.canvas");
        board.ZoomTo(1);
        board.PanTo(-140, 0);
        List<AutomationPeer> children = board.Children();
        AutomationPeer alpha = Assert.Single(children, peer => peer.GetName() == "Alpha");
        AutomationPeer beta = Assert.Single(children, peer => peer.GetName() == "Beta");
        CanvasEdgeAutomationPeer edge = Assert.Single(children.OfType<CanvasEdgeAutomationPeer>());
        Rect onTheBoard = board.Peer.GetBoundingRectangle();
        Rect betaBounds = beta.GetBoundingRectangle();
        Assert.True(alpha.GetBoundingRectangle().Left < onTheBoard.Left, "premise: the board's edge does not cut Alpha.");
        Assert.True(onTheBoard.Contains(betaBounds), "premise: Beta is not wholly on the board.");

        Point betaPoint = beta.GetClickablePoint();

        Assert.Equal(betaBounds.X + (betaBounds.Width / 2), betaPoint.X, 1);
        Assert.Equal(betaBounds.Y + (betaBounds.Height / 2), betaPoint.Y, 1);
        foreach (AutomationPeer peer in new AutomationPeer[] { alpha, beta, edge })
        {
            Point point = peer.GetClickablePoint();
            Assert.True(onTheBoard.Contains(point), $"{peer.GetName()}'s clickable point {point} is off the board {onTheBoard}.");
            Assert.Same(peer, board.Peer.GetPeerFromPoint(point));
        }
        CanvasCardAutomationPeer far = Assert.IsType<CanvasCardAutomationPeer>(board.Renderer.PeerFor(CanvasPeerKey.Card("far")));
        Assert.True(far.IsOffscreen(), "premise: \"Far One\" is in the board's window.");
        Point none = far.GetClickablePoint();
        Assert.True(double.IsNaN(none.X) && double.IsNaN(none.Y), $"an item off the window has the clickable point {none}.");
    });

    /// <summary>Plan 47 CB-46 (#1955, CB-36's second PR): a card's title reads in its script's
    /// direction, by Unicode's rule for a paragraph (its first strong letter). A title that
    /// starts in Hebrew, or with digits before Hebrew, reads from the card's right inset; one that
    /// starts with Latin letters reads from its left inset, with Hebrew after them or not.
    /// Before, every title read from the left inset.</summary>
    [Fact]
    public void ACardsTitleReadsInItsScriptsDirection() => RunSta(() =>
    {
        WriteCanvas(
            "direction.canvas",
            [Card("he", Shalom, 40, 40), Card("digits", "12 " + Shalom, 300, 40),
                Card("en", "Home", 40, 200), Card("mixed", "Home " + Shalom, 300, 200)],
            []);
        using Board board = Open("direction.canvas", "Slate.Light.xaml");
        board.ZoomTo(1);

        List<(Rect Card, Rect Ink)> titles = TitleInk(board.Renderer);

        foreach ((string what, int x, int y, bool fromTheRight) in new[]
        {
            ("Hebrew", 40, 40, true),
            ("digits then Hebrew", 300, 40, true),
            ("Latin", 40, 200, false),
            ("Latin then Hebrew", 300, 200, false),
        })
        {
            (Rect card, Rect ink) = Assert.Single(titles, title => SameRect(title.Card, new Rect(x, y, 200, 100)));
            Assert.False(ink.IsEmpty, $"premise: the {what} title drew no glyphs.");
            Assert.True(
                fromTheRight
                    ? Math.Abs(ink.Right - (card.Right - 4)) <= 3
                    : Math.Abs(ink.Left - (card.Left + 4)) <= 3,
                $"the {what} title's glyphs span {ink} on the card {card}; they should start at its "
                + (fromTheRight ? "right" : "left") + " inset.");
        }
    });

    /// <summary>Plan 47 CB-46 (#1955, Codex on CB-36's second PR's finding): a card too narrow
    /// for its insets, a 40-unit card at 20 percent zoom, draws no title, Hebrew or Latin. WPF
    /// reads a MaxTextWidth of 0 as no limit, so before, a long title ran over the cards beside
    /// it.</summary>
    [Fact]
    public void ACardTooNarrowForItsInsetsDrawsNoTitle() => RunSta(() =>
    {
        string hebrew = string.Join(" ", Enumerable.Repeat(Shalom + " " + Olam, 12));
        string latin = string.Join(" ", Enumerable.Repeat("Alpha beta gamma delta", 8));
        WriteCanvas(
            "narrow.canvas",
            [Card("he", hebrew, 40, 40, 40, 100), Card("en", latin, 200, 40, 40, 100)],
            []);
        using Board board = Open("narrow.canvas", "Slate.Light.xaml");
        board.ZoomTo(0.2);

        List<(Rect Card, Rect Ink)> titles = TitleInk(board.Renderer);

        foreach ((string what, double x) in new[] { ("Hebrew", 8.0), ("Latin", 40.0) })
        {
            (Rect card, Rect ink) = Assert.Single(titles, title => SameRect(title.Card, new Rect(x, 8, 8, 20)));
            Assert.True(ink.IsEmpty, $"the {what} title on the card {card}, which has no width for text, drew glyphs at {ink}.");
        }
    });

    /// <summary>Plan 47 CB-46 (#1955, CB-36's second PR): a connection's label in a
    /// right-to-left script reads from the chip's right, so where the label is cut off its
    /// ellipsis stands at the chip's left, and the text stays inside the chip; a short one that
    /// fits stays inside its chip too. Before, the label read left to right and its ellipsis
    /// stood at the right.</summary>
    [Fact]
    public void ARightToLeftLabelCutOffEndsAtTheChipsLeft() => RunSta(() =>
    {
        string label = string.Join(" ", Enumerable.Repeat(Shalom + " " + Olam, 8));
        WriteCanvas(
            "rtlchip.canvas",
            [Card("a", "Alpha", 40, 40), Card("b", "Beta", 400, 40), Card("c", "Gamma", 40, 300), Card("d", "Delta", 400, 300)],
            [Edge("e1", "a", "b", label), Edge("e2", "c", "d", Shalom)]);
        using Board board = Open("rtlchip.canvas", "Slate.Light.xaml");
        board.ZoomTo(1);
        var layer = Assert.IsType<System.Windows.Media.DrawingGroup>(board.Renderer.ChipsDrawingForTests);
        Assert.Equal(2, layer.Children.Count);
        List<DrawnChip> chips = Chips(board.Renderer);
        Assert.Equal(2, chips.Count);
        Rect box = chips[0].Box;
        Rect shortBox = chips[1].Box;

        Rect ellipsis = GlyphInk(layer.Children[0], System.Windows.Media.Matrix.Identity, run => run.Characters.Contains('\u2026'));
        Rect words = GlyphInk(layer.Children[0], System.Windows.Media.Matrix.Identity, run => !run.Characters.Contains('\u2026'));
        Rect shortWords = GlyphInk(layer.Children[1], System.Windows.Media.Matrix.Identity, _ => true);

        Assert.False(ellipsis.IsEmpty, "premise: the long label is not cut off.");
        Assert.False(words.IsEmpty, "premise: the long label's chip drew no words.");
        Assert.False(shortWords.IsEmpty, "premise: the short label's chip drew no words.");
        Assert.True(ellipsis.Right <= words.Left + 0.5, $"the ellipsis at {ellipsis} is not at the left of the words at {words}.");
        Assert.True(
            Math.Min(ellipsis.Left, words.Left) >= box.Left - 0.5 && Math.Max(ellipsis.Right, words.Right) <= box.Right + 0.5,
            $"the long label's glyphs at {ellipsis} and {words} leave the chip {box}.");
        Assert.True(
            shortWords.Left >= shortBox.Left - 0.5 && shortWords.Right <= shortBox.Right + 0.5,
            $"the short label's glyphs at {shortWords} leave the chip {shortBox}.");
    });

    /// <summary>Plan 47 CB-46 (#1955, found with CB-36's second PR's finding): the board's
    /// tooltip shows a cut off title in its script's direction, as the card draws it: a Hebrew
    /// title right to left, a Latin one left to right. Before, the tooltip's text always flowed
    /// left to right.</summary>
    [Fact]
    public void TheTooltipShowsATitleInItsScriptsDirection() => RunSta(() =>
    {
        string hebrew = string.Join(" ", Enumerable.Repeat(Shalom + " " + Olam, 12));
        string latin = string.Join(" ", Enumerable.Repeat("Alpha beta gamma delta", 8));
        WriteCanvas("tipdirection.canvas", [Card("he", hebrew, 40, 40), Card("en", latin, 300, 40)], []);
        using Board board = Open("tipdirection.canvas");
        WindowActivation.Activate(board.Window);
        board.ZoomTo(1);
        var text = (System.Windows.Controls.TextBlock)board.Renderer.TooltipChromeForTests.Child;

        board.Document.SeatSelectionSilently("he");
        board.SettleUntil(() => board.Renderer.TooltipIsOpenForTests && board.Renderer.TooltipTextForTests == hebrew);
        FlowDirection hebrewFlow = text.FlowDirection;
        board.Document.SeatSelectionSilently("en");
        board.SettleUntil(() => board.Renderer.TooltipIsOpenForTests && board.Renderer.TooltipTextForTests == latin);
        FlowDirection latinFlow = text.FlowDirection;

        Assert.Equal(FlowDirection.RightToLeft, hebrewFlow);
        Assert.Equal(FlowDirection.LeftToRight, latinFlow);
    });

    // --- Fixture -----------------------------------------------------------

    /// <summary>Hebrew "shalom" and "olam", a right-to-left script's words.</summary>
    private const string Shalom = "\u05E9\u05DC\u05D5\u05DD";

    private const string Olam = "\u05E2\u05D5\u05DC\u05DD";

    private const string FarEdge =
        "Text card \"Alpha\" connects to Text card \"Beta\", labelled \"cites\"";

    /// <summary>"Home" in view at the origin; "Far One", and "Alpha" over "Beta" with the labelled
    /// edge "cites" between them, tens of thousands of units away. The edge's union is 200 by
    /// 260 units, so a realization at zoom 1 contains it on any board at least that big.</summary>
    private void WriteFarCanvas(string name) => WriteCanvas(
        name,
        [Card("home", "Home", 40, 40), Card("far", "Far One", 20_000, 40), Card("a", "Alpha", 30_000, 40), Card("b", "Beta", 30_000, 200)],
        [Edge("e1", "a", "b", "cites")]);

    /// <summary>A UI Automation client's read, made on a pool thread through UI Automation's
    /// core while this thread pumps, as a reader's is (CB-25's recipe).</summary>
    private static T AsAClient<T>(Func<T> read)
    {
        Task<T> task = Task.Run(read);
        PumpedDispatcher.PumpUntilDrained(task, TimeSpan.FromSeconds(30));
        return task.Result;
    }

    /// <summary>The board as a client finds it: walking from the window, which connects the
    /// window's automation root and the board.</summary>
    private static AutomationElement ClientBoard(nint handle) =>
        AutomationElement.FromHandle(handle).FindFirst(
            TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "CanvasVisualBoard"))
        ?? throw new Xunit.Sdk.XunitException("the client found no board.");

    /// <summary>The cards layer's fill rectangles in paint order: one child group per card, its
    /// first drawing the fill.</summary>
    private static List<Rect> PaintedCardRectangles(CanvasRendererView renderer)
    {
        var rectangles = new List<Rect>();
        if (renderer.CardsDrawingForTests is System.Windows.Media.DrawingGroup layer)
        {
            foreach (System.Windows.Media.Drawing card in layer.Children)
            {
                if (card is System.Windows.Media.DrawingGroup { Children: [System.Windows.Media.GeometryDrawing { Geometry: System.Windows.Media.RectangleGeometry fill }, ..] })
                {
                    rectangles.Add(fill.Rect);
                }
            }
        }
        return rectangles;
    }

    /// <summary>Each painted card's fill rectangle and the ink of its title's glyphs, in paint
    /// order.</summary>
    private static List<(Rect Card, Rect Ink)> TitleInk(CanvasRendererView renderer)
    {
        var titles = new List<(Rect Card, Rect Ink)>();
        if (renderer.CardsDrawingForTests is System.Windows.Media.DrawingGroup layer)
        {
            foreach (System.Windows.Media.Drawing card in layer.Children)
            {
                if (card is System.Windows.Media.DrawingGroup { Children: [System.Windows.Media.GeometryDrawing { Geometry: System.Windows.Media.RectangleGeometry fill }, ..] })
                {
                    titles.Add((fill.Rect, GlyphInk(card, System.Windows.Media.Matrix.Identity, _ => true)));
                }
            }
        }
        return titles;
    }

    /// <summary>The union of the ink of the glyph runs <paramref name="take"/> accepts under a
    /// drawing, each through the transforms of the groups above it (WPF draws right-to-left text
    /// under a mirroring transform), in the drawing's coordinates.</summary>
    private static Rect GlyphInk(
        System.Windows.Media.Drawing drawing, System.Windows.Media.Matrix above, Func<System.Windows.Media.GlyphRun, bool> take)
    {
        Rect ink = Rect.Empty;
        switch (drawing)
        {
            case System.Windows.Media.DrawingGroup group:
                System.Windows.Media.Matrix within = group.Transform is { } transform ? transform.Value * above : above;
                foreach (System.Windows.Media.Drawing child in group.Children)
                {
                    ink.Union(GlyphInk(child, within, take));
                }
                break;
            case System.Windows.Media.GlyphRunDrawing { GlyphRun: { } run } when take(run):
                Rect bounds = run.BuildGeometry().Bounds;
                if (!bounds.IsEmpty)
                {
                    bounds.Transform(above);
                    ink.Union(bounds);
                }
                break;
        }
        return ink;
    }

    private static Rect ViewRect(CanvasViewportState viewport, Rect document) => new(
        (document.X * viewport.Zoom) + viewport.PanX,
        (document.Y * viewport.Zoom) + viewport.PanY,
        document.Width * viewport.Zoom,
        document.Height * viewport.Zoom);

    private static bool SameRect(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) < 0.01
        && Math.Abs(a.Width - b.Width) < 0.01 && Math.Abs(a.Height - b.Height) < 0.01;

    private static string Group(string id, string label, int x, int y, int width, int height) =>
        $"{{\"id\":\"{id}\",\"type\":\"group\",\"label\":\"{label}\",\"x\":{x},\"y\":{y},\"width\":{width},\"height\":{height}}}";

    private static string Card(string id, string text, int x, int y) =>
        $"{{\"id\":\"{id}\",\"type\":\"text\",\"text\":\"{text}\",\"x\":{x},\"y\":{y},\"width\":200,\"height\":100}}";

    private static string Card(string id, string text, int x, int y, int width, int height) =>
        $"{{\"id\":\"{id}\",\"type\":\"text\",\"text\":\"{text}\",\"x\":{x},\"y\":{y},\"width\":{width},\"height\":{height}}}";

    /// <summary>One chip as the chips layer drew it: its box (the rounded rectangle), the
    /// brushes and pen it was drawn with, its glyph runs, and the characters they spell.</summary>
    private sealed record DrawnChip(
        Rect Box,
        System.Windows.Media.Brush? Fill,
        System.Windows.Media.Pen? Outline,
        IReadOnlyList<System.Windows.Media.GlyphRunDrawing> Glyphs)
    {
        internal string Text => string.Concat(Glyphs.SelectMany(glyph => glyph.GlyphRun.Characters));

        internal double FontSize => Glyphs.Count == 0 ? 0 : Glyphs[0].GlyphRun.FontRenderingEmSize;
    }

    /// <summary>The chips layer's chips in paint order: one child group per chip, its first
    /// rectangle drawing the box.</summary>
    private static List<DrawnChip> Chips(CanvasRendererView renderer)
    {
        var chips = new List<DrawnChip>();
        if (renderer.ChipsDrawingForTests is not System.Windows.Media.DrawingGroup layer)
        {
            return chips;
        }
        foreach (System.Windows.Media.Drawing chip in layer.Children)
        {
            System.Windows.Media.GeometryDrawing? box = null;
            var glyphs = new List<System.Windows.Media.GlyphRunDrawing>();
            void Walk(System.Windows.Media.Drawing drawing)
            {
                switch (drawing)
                {
                    case System.Windows.Media.DrawingGroup group:
                        foreach (System.Windows.Media.Drawing child in group.Children)
                        {
                            Walk(child);
                        }
                        break;
                    case System.Windows.Media.GeometryDrawing { Geometry: System.Windows.Media.RectangleGeometry } geometry when box is null:
                        box = geometry;
                        break;
                    case System.Windows.Media.GlyphRunDrawing glyph:
                        glyphs.Add(glyph);
                        break;
                }
            }
            Walk(chip);
            if (box is not null)
            {
                chips.Add(new DrawnChip(((System.Windows.Media.RectangleGeometry)box.Geometry).Rect, box.Brush, box.Pen, glyphs));
            }
        }
        return chips;
    }

    /// <summary>A text scale factor for the body, restored after it.</summary>
    private static void WithTextScale(double factor, Action body)
    {
        TextScaleService? previous = TextScaleService.Current;
        using var service = new TextScaleService(() => factor);
        TextScaleService.Current = service;
        try
        {
            body();
        }
        finally
        {
            TextScaleService.Current = previous;
        }
    }

    private static string Edge(
        string id, string from, string to, string? label, bool fromArrow = false, bool toArrow = true) =>
        $"{{\"id\":\"{id}\",\"fromNode\":\"{from}\",\"toNode\":\"{to}\","
        + $"\"fromEnd\":\"{(fromArrow ? "arrow" : "none")}\",\"toEnd\":\"{(toArrow ? "arrow" : "none")}\""
        + (label is null ? string.Empty : $",\"label\":\"{label}\"")
        + "}";

    private void WriteCanvas(string name, string[] nodes, string[] edges) => File.WriteAllText(
        Path.Combine(_fixture.Root, name),
        "{\"nodes\":[" + string.Join(",", nodes) + "],\"edges\":[" + string.Join(",", edges) + "]}");

    private static void AssertInView(CanvasViewportState viewport, double x, double y, double width, double height)
    {
        double left = (x * viewport.Zoom) + viewport.PanX;
        double top = (y * viewport.Zoom) + viewport.PanY;
        Assert.True(
            left >= 0 && top >= 0
                && left + (width * viewport.Zoom) <= viewport.ViewWidth
                && top + (height * viewport.Zoom) <= viewport.ViewHeight,
            $"the rect ({x}, {y}, {width}×{height}) sits at view ({left}, {top}) in the "
            + $"{viewport.ViewWidth}×{viewport.ViewHeight} view at zoom {viewport.Zoom}.");
    }

    /// <summary>A drawn box, in view coordinates, wholly inside the view. The pan that brings a
    /// box in is the smallest one, which leaves it flush with the view's edge, so the edge is
    /// allowed a hundredth of a pixel of rounding.</summary>
    private static void AssertBoxInView(CanvasViewportState viewport, Rect box, string what)
    {
        const double Rounding = 0.01;
        Assert.True(
            box.Left >= -Rounding && box.Top >= -Rounding
                && box.Right <= viewport.ViewWidth + Rounding && box.Bottom <= viewport.ViewHeight + Rounding,
            $"{what} sits at {box}, outside the {viewport.ViewWidth}×{viewport.ViewHeight} view (D4).");
    }

    private Board Open(string path, string? theme = null)
    {
        var announcer = new CanvasAnnouncer(_announced.Add, TimeSpan.FromMinutes(1));
        var document = new CanvasDocumentViewModel(_session, path, announcer, synchronousForTests: true);
        document.Load();
        return new Board(document, announcer, ownsDocument: true, theme);
    }

    private CanvasDocumentViewModel OpenDocument(string path)
    {
        var document = new CanvasDocumentViewModel(
            _session, path, new CanvasAnnouncer(_announced.Add, TimeSpan.FromMinutes(1)), synchronousForTests: true);
        document.Load();
        return document;
    }

    private static Board Open(Board shown) => new(shown.Document, shown.Announcer, ownsDocument: false);

    /// <summary>One shown visual board over a document: the surface in a
    /// window, its renderer, and a client's board peer.</summary>
    private sealed class Board : IDisposable
    {
        private readonly Window _window;
        private readonly CanvasSurfaceView _surface;
        private readonly bool _ownsDocument;

        internal Board(CanvasDocumentViewModel document, CanvasAnnouncer announcer, bool ownsDocument, string? theme = null)
        {
            Document = document;
            Announcer = announcer;
            _ownsDocument = ownsDocument;
            var surface = new CanvasSurfaceView { Model = document };
            _surface = surface;
            Renderer = surface.VisualForTests;
            _window = new Window
            {
                Content = surface,
                Width = 900,
                Height = 700,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            if (theme is not null)
            {
                // The app's own theme dictionary, so the board draws with real brushes: an
                // unthemed host draws every brush transparent.
                _window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/SlateWindows;component/Themes/{theme}", UriKind.Absolute),
                });
            }
            _window.Show();
            document.ShowSurface(CanvasSurfaceKind.Visual);
            _window.UpdateLayout();
            Peer = Assert.IsType<CanvasRendererAutomationPeer>(
                UIElementAutomationPeer.CreatePeerForElement(Renderer));
            SettleUntil(() => Renderer.Engine.Current is { Source.Loaded: not null } state
                && state.Viewport.ViewWidth > 0);
        }

        internal CanvasDocumentViewModel Document { get; }

        internal Window Window => _window;

        /// <summary>The pane's surface — the navigator's presenter once it
        /// has focus, which a hosted fact attaches by hand.</summary>
        internal CanvasSurfaceView Surface => _surface;

        /// <summary>The document's announcer: a navigation line waits out
        /// its coalescing window, so the facts flush it before
        /// counting.</summary>
        internal CanvasAnnouncer Announcer { get; }

        internal CanvasRendererView Renderer { get; }

        internal CanvasRendererAutomationPeer Peer { get; }

        internal List<AutomationPeer> Children()
        {
            Peer.ResetChildrenCache();
            return Peer.GetChildren() ?? [];
        }

        /// <summary>A client's hold on an edge's peer (minted on first
        /// use), as a reader keeps what it found.</summary>
        internal CanvasEdgeAutomationPeer HeldEdge(string edgeId) =>
            Assert.IsType<CanvasEdgeAutomationPeer>(Renderer.PeerFor(CanvasPeerKey.Edge(edgeId)));

        internal CanvasPeerCell? Cell(CanvasPeerKey key) =>
            Renderer.Engine.Current?.Topology.Placements.TryGetValue(key, out CanvasPeerPlacement? placement) == true
                ? placement.Cell
                : null;

        /// <summary>The pane shows another document (a tab switch rebinds
        /// the surface).</summary>
        internal void Show(CanvasDocumentViewModel document)
        {
            _surface.Model = document;
            document.ShowSurface(CanvasSurfaceKind.Visual);
            _window.UpdateLayout();
        }

        /// <summary>A fixed zoom with the origin at the view's corner: the
        /// board opens fitted to its content, which a fact whose premise is
        /// a length against the view must not depend on.</summary>
        internal void ZoomTo(double zoom)
        {
            Renderer.Engine.CommitViewport(view => view.WithZoom(zoom, 0, 0).PannedTo(0, 0));
            Settle();
        }

        internal void PanTo(double panX, double panY)
        {
            Renderer.Engine.CommitViewport(view => view.PannedTo(panX, panY));
            Settle();
        }

        internal void Settle() => SettleUntil(() => true);

        internal void SettleUntil(Func<bool> condition) => PumpUntil(() =>
            Renderer.Engine.Current is { } state
            && state.Viewport.SameGeometry(Renderer.Engine.CommittedViewport)
            && condition());

        public void Dispose()
        {
            Renderer.Shutdown();
            _window.Close();
            if (_ownsDocument)
            {
                Document.Shutdown();
            }
        }
    }

    private static FrameworkElement FindByAutomationId(DependencyObject root, string id)
    {
        var pending = new Stack<DependencyObject>([root]);
        while (pending.Count > 0)
        {
            DependencyObject next = pending.Pop();
            if (next is FrameworkElement element && AutomationProperties.GetAutomationId(element) == id)
            {
                return element;
            }
            for (int index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(next); index++)
            {
                pending.Push(System.Windows.Media.VisualTreeHelper.GetChild(next, index));
            }
        }
        throw new Xunit.Sdk.XunitException($"no element with AutomationId {id}.");
    }

    private static void RunSta(Action body) =>
        StaThread.Run(body, TimeSpan.FromSeconds(120), "STA test body timed out.");

    private static void PumpUntil(Func<bool> condition)
    {
        var budget = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && budget.Elapsed < TimeSpan.FromSeconds(10))
        {
            PumpDispatcher();
            Thread.Yield();
        }
        Assert.True(condition(), "premise: the pumped condition never held.");
    }

    private static void PumpDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        _ = System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}
