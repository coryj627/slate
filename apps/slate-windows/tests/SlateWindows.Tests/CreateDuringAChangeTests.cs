// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Canvas;
using SlateWindows.FileManagement;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46, 46-51b part 3 (#2190; the owner's answer of 2026-12-25,
/// "Say wait"): a note create that meets a structural change. While a rename
/// runs, the graph's Create note reads as off with the busy sentence as its
/// reason on a ghost's table row, its diagram node and its Connections row,
/// and a press that reaches it anyway (Enter or Invoke on a ghost, or a menu
/// item built before the change) says "Couldn't create note: Wait for the
/// current file operation to finish." and starts no create. The canvas's
/// Convert Card to Note says "Could not create" with the file name and the
/// busy sentence, and keeps its prompt. A create pressed before the change
/// goes ahead after it. Each fact acts from inside the rename, in the
/// sidebar's <c>BeforeStructuralCommitForTesting</c>, through the workspace
/// gate facts' rig, whose Ideas.md links to two missing notes; the seam acts
/// and records, and nothing in it waits.
/// </summary>
public sealed class CreateDuringAChangeTests
{
    private const string Busy = "Wait for the current file operation to finish.";

    private const string GraphBusyLine = "Couldn't create note: " + Busy;

    private const string CanvasBusyLine = "Could not create Meeting notes.md: " + Busy;

    private const string MdRule = "The note path must end in .md.";

    /// <summary>The note of the ghost each fact presses.</summary>
    private const string GhostPath = "Missing idea.md";

    /// <summary>The note of the second ghost, which no fact presses.</summary>
    private const string OtherGhostPath = "Second idea.md";

    /// <summary>Spec line 783: inside a rename the graph's Create note is off
    /// on a ghost's table row, its diagram node and its Connections row, both
    /// documents give the busy sentence as the reason, and the ghost's
    /// Connections hint is that sentence; once the rename ends each is on
    /// again with no reason. Red at the base, where nothing asks the
    /// change.</summary>
    [Fact]
    public void AGraphCreateRowDuringAChangeIsOffWithTheBusyReason() => RunSta(() =>
    {
        using var rig = new WorkspaceChangeGateTests.Rig(seedsGhostLinks: true);
        GraphDocumentViewModel document = OpenTheGraph(rig);
        GraphTableRow row = GhostRow(document);
        GraphTopologyNode node = GhostNode(document);
        (ConnectionsLeafViewModel leaf, GraphConnectionRow connection) = RootTheLeaf(rig);

        bool tableOnDuring = true;
        bool diagramOnDuring = true;
        bool leafOnDuring = true;
        string? tableReasonDuring = null;
        string? leafReasonDuring = null;
        string? hintDuring = null;
        rig.DuringARename(() =>
        {
            tableOnDuring = document.IsActionEnabled(GraphRowAction.CreateNote, row);
            diagramOnDuring = document.IsDiagramActionEnabled(GraphRowAction.CreateNote, node);
            leafOnDuring = leaf.IsActionEnabled(GraphRowAction.CreateNote, connection);
            tableReasonDuring = document.ActionDisabledReason(GraphRowAction.CreateNote);
            leafReasonDuring = leaf.ActionDisabledReason(GraphRowAction.CreateNote);
            hintDuring = leaf.RowHint(connection);
        });

        Assert.False(tableOnDuring, "the table's Create note was on inside the rename");
        Assert.False(diagramOnDuring, "the diagram's Create note was on inside the rename");
        Assert.False(leafOnDuring, "the Connections leaf's Create note was on inside the rename");
        Assert.Equal(Busy, tableReasonDuring);
        Assert.Equal(Busy, leafReasonDuring);
        Assert.Equal(Busy, hintDuring);
        Assert.True(document.IsActionEnabled(GraphRowAction.CreateNote, row), "the table's Create note stayed off after the rename");
        Assert.True(document.IsDiagramActionEnabled(GraphRowAction.CreateNote, node), "the diagram's Create note stayed off after the rename");
        Assert.True(leaf.IsActionEnabled(GraphRowAction.CreateNote, connection), "the Connections leaf's Create note stayed off after the rename");
        Assert.Null(document.ActionDisabledReason(GraphRowAction.CreateNote));
        Assert.Null(leaf.ActionDisabledReason(GraphRowAction.CreateNote));
        Assert.Equal(ConnectionsPhrase.GhostHint, leaf.RowHint(connection));
    });

    /// <summary>Spec line 784: a press on a ghost's Create note inside a
    /// rename, from the table (Enter's route), the diagram (the route a
    /// node's Invoke takes), the Connections leaf, a row menu item the table,
    /// the Diagram or the Connections leaf built before the rename, or a
    /// double press on the table, says the graph's wait line once for each
    /// press and no bare wait line, takes no intent, starts no create and
    /// writes nothing. A menu built inside the rename has Create note off
    /// with the busy sentence as its help text and tooltip. Red at the base,
    /// where each press runs the create inside the change.</summary>
    [Theory]
    [InlineData("table")]
    [InlineData("diagram")]
    [InlineData("connections")]
    [InlineData("table menu")]
    [InlineData("diagram menu")]
    [InlineData("connections menu")]
    [InlineData("double")]
    public void AGraphCreatePressedDuringAChangeStartsNoWorkAndSaysWhy(string press) => RunSta(() =>
    {
        var rendered = new ConcurrentQueue<string>();
        using var rig = new WorkspaceChangeGateTests.Rig(announceRendered: line => rendered.Enqueue(line.Text), seedsGhostLinks: true);
        var creator = new HeldCreator(rig.Sidebar, beforeWork: null);
        rig.Workspace.GraphNoteCreator = creator;
        Window? window = null;
        try
        {
            Func<bool> pressIt;
            Func<MenuItem?>? menuDuring = null;
            int presses = press == "double" ? 2 : 1;
            if (press is "connections" or "connections menu")
            {
                (ConnectionsLeafViewModel leaf, GraphConnectionRow connection) = RootTheLeaf(rig);
                if (press == "connections")
                {
                    pressIt = () =>
                    {
                        leaf.Activate(connection, newTab: false);
                        return true;
                    };
                }
                else
                {
                    var view = new ConnectionsLeafView { Model = leaf };
                    window = ShowInAWindow(view);
                    ConnectionsRowViewModel row = GhostRowIn(view, GhostPath);
                    string title = CreateNoteTitle(leaf.ActionSpecs(GraphNodeKind.Ghost));
                    MenuItem item = Assert.IsType<MenuItem>(CreateItemIn(view.BuildRowMenu(row), title));
                    Assert.True(item.IsEnabled, "premise: the Connections menu built before the rename had Create note off");
                    menuDuring = () => CreateItemIn(view.BuildRowMenu(row), title);
                    pressIt = () => Click(item);
                }
            }
            else
            {
                GraphDocumentViewModel document = OpenTheGraph(rig);
                GraphTableRow ghost = GhostRow(document);
                string title = CreateNoteTitle(document.ActionSpecs(GraphNodeKind.Ghost));
                if (press == "diagram")
                {
                    GraphTopologyNode node = GhostNode(document);
                    pressIt = () => document.ActivateFromDiagram(node);
                }
                else if (press == "diagram menu")
                {
                    var surface = new GraphSurfaceView { Model = document, DataContext = GraphTabOf(rig) };
                    window = ShowInAWindow(surface);
                    GraphTopologyNode node = GhostNode(document);
                    window.UpdateLayout();
                    GraphDiagramView diagram = surface.DiagramForTests;
                    Assert.True(
                        PumpedDispatcher.PumpUntil(() => diagram.Entries.ContainsKey(node.Id)),
                        "premise: the diagram view never drew the ghost's node");
                    MenuItem item = Assert.IsType<MenuItem>(DiagramCreateItem(diagram, node, title));
                    Assert.True(item.IsEnabled, "premise: the Diagram menu built before the rename had Create note off");
                    menuDuring = () => DiagramCreateItem(diagram, node, title);
                    pressIt = () => Click(item);
                }
                else if (press == "table menu")
                {
                    var view = new GraphTableView { Model = document };
                    window = ShowInAWindow(view);
                    _ = KeysOnTheCell(view, ghost);
                    MenuItem item = Assert.IsType<MenuItem>(CreateItem(view, title));
                    Assert.True(item.IsEnabled, "premise: the table menu built before the rename had Create note off");
                    menuDuring = () => CreateItem(view, title);
                    pressIt = () => Click(item);
                }
                else if (press == "double")
                {
                    pressIt = () =>
                    {
                        document.Activate(ghost, modified: false);
                        document.Activate(ghost, modified: false);
                        return true;
                    };
                }
                else
                {
                    pressIt = () =>
                    {
                        document.Activate(ghost, modified: false);
                        return true;
                    };
                }
            }

            long intentBefore = 0;
            long intentAfter = 0;
            bool taken = false;
            MenuItem? offDuring = null;
            int from = rendered.Count;
            rig.DuringARename(() =>
            {
                intentBefore = rig.Sidebar.NewestIntent;
                taken = pressIt();
                intentAfter = rig.Sidebar.NewestIntent;
                // Built after the press: the Diagram's menu is one menu that
                // a build refills, and the held item must still be in it.
                offDuring = menuDuring?.Invoke();
            });
            PumpedDispatcher.PumpUntilDrained(rig.Workspace.DrainGraphNoteCreationForTests());
            PumpedDispatcher.Drain();

            string[] said = [.. rendered.Skip(from)];
            Assert.True(taken, $"premise: the {press} press was not taken");
            Assert.True(
                said.Count(line => line == GraphBusyLine) == presses,
                $"the {press} press inside the rename said: {string.Join(" | ", said)}");
            Assert.Equal(0, rig.BusyCount());
            Assert.Equal(intentBefore, intentAfter);
            Assert.Equal(0, creator.Works);
            Assert.False(File.Exists(Path.Combine(rig.Root, GhostPath)), $"the {press} press inside the rename wrote {GhostPath}");
            if (menuDuring is not null)
            {
                Assert.NotNull(offDuring);
                Assert.False(offDuring.IsEnabled, $"the {press}'s Create note built inside the rename was on");
                Assert.Equal(Busy, AutomationProperties.GetHelpText(offDuring));
                Assert.Equal(Busy, offDuring.ToolTip as string);
            }
        }
        finally
        {
            window?.Close();
            PumpedDispatcher.Drain();
        }
    });

    /// <summary>Spec line 786: Convert Card to Note's Create submitted inside
    /// a rename keeps the prompt and its draft, takes no intent and writes
    /// nothing. A draft that ends in .md says "Could not create" with its file
    /// name alone and the busy sentence, never a folder or the full path; an
    /// empty draft and a folder draft give the .md rule's refusal, and no
    /// "Could not create" line with an empty name. No row says the bare wait
    /// line. Red at the base on the two .md rows, where the submit runs the
    /// convert; the two rule rows are the guard and pass there too.</summary>
    [Theory]
    [InlineData("Projects/Meeting notes.md", CanvasBusyLine)]
    [InlineData(@"C:\Notes\Projects\Meeting notes.md", CanvasBusyLine)]
    [InlineData("", MdRule)]
    [InlineData("Projects/", MdRule)]
    public void ACanvasConvertSubmittedDuringAChangeKeepsThePromptAndSaysWhy(string draft, string expected) => RunSta(() =>
    {
        var rendered = new ConcurrentQueue<string>();
        using var rig = new WorkspaceChangeGateTests.Rig(announceRendered: line => rendered.Enqueue(line.Text));
        (CanvasDocumentViewModel document, CanvasConvertToNotePrompt sheet) = OpenTheConvertPrompt(rig);
        sheet.Draft = draft;

        long intentBefore = 0;
        long intentAfter = 0;
        bool openDuring = false;
        int from = rendered.Count;
        rig.DuringARename(() =>
        {
            intentBefore = rig.Sidebar.NewestIntent;
            rig.Workspace.SubmitCanvasPrompt();
            intentAfter = rig.Sidebar.NewestIntent;
            openDuring = ReferenceEquals(sheet, rig.Workspace.CanvasPromptSheet);
        });
        PumpedDispatcher.PumpUntilDrained(document.DrainForTests());
        PumpedDispatcher.Drain();

        string[] said = [.. rendered.Skip(from)];
        Assert.True(
            said.Count(line => line == expected) == 1,
            $"the submit of \"{draft}\" inside the rename said: {string.Join(" | ", said)}");
        Assert.Equal(0, rig.BusyCount());
        Assert.DoesNotContain(said, line => line.StartsWith("Could not create :", StringComparison.Ordinal));
        Assert.DoesNotContain(
            said,
            line => line.Contains("Projects", StringComparison.Ordinal) || line.Contains(rig.Root, StringComparison.OrdinalIgnoreCase));
        Assert.True(openDuring, "the prompt closed on the refused submit");
        Assert.Same(sheet, rig.Workspace.CanvasPromptSheet);
        Assert.Equal(draft, sheet.Draft);
        Assert.Equal(intentBefore, intentAfter);
        Assert.False(rig.Has("Meeting notes.md"), "the submit inside the rename wrote the note");
    });

    /// <summary>Spec line 787: a create pressed before a rename, its work held
    /// until the rename's seam is reached and let go there, goes ahead: nothing
    /// says the wait line, the note is at its path, the tree lists it, and the
    /// create's history barrier has cleared the rename's undo step. The guard:
    /// it passes at the base too, since the gate reads the change at the press
    /// and never at the create's work.</summary>
    [Theory]
    [InlineData("graph")]
    [InlineData("canvas")]
    public void ACreateWhoseWorkMeetsAChangeGoesAheadAfterIt(string surface) => RunSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        var rendered = new ConcurrentQueue<string>();
        using var rig = new WorkspaceChangeGateTests.Rig(announceRendered: line => rendered.Enqueue(line.Text), seedsGhostLinks: true);
        using var reached = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var creator = new HeldCreator(rig.Sidebar, () =>
        {
            reached.Set();
            _ = Parks.Hold(release, fact);
        });

        Action pressIt;
        string notePath;
        CanvasDocumentViewModel? canvas = null;
        if (surface == "graph")
        {
            rig.Workspace.GraphNoteCreator = creator;
            GraphDocumentViewModel document = OpenTheGraph(rig);
            GraphTableRow ghost = GhostRow(document);
            notePath = SlateUniffiMethods.GraphGhostNotePath(ghost.Label);
            pressIt = () => document.Activate(ghost, modified: false);
        }
        else
        {
            rig.Workspace.CanvasNoteCreator = creator;
            (canvas, CanvasConvertToNotePrompt sheet) = OpenTheConvertPrompt(rig);
            notePath = "Converted.md";
            sheet.Draft = notePath;
            pressIt = rig.Workspace.SubmitCanvasPrompt;
        }

        bool changeRanAtRelease = false;
        int from = rendered.Count;
        try
        {
            pressIt();
            Assert.True(PumpedDispatcher.PumpUntil(() => reached.IsSet), "premise: the create's work never started");
            rig.DuringARename(() =>
            {
                try
                {
                    changeRanAtRelease = rig.Sidebar.IsStructuralChangeRunning;
                }
                finally
                {
                    release.Set();
                }
            });
        }
        finally
        {
            release.Set();
        }

        // The landing's bookkeeping (the history barrier, the refresh) is
        // posted before the drain ends, so it has run once the queue is
        // drained, and before the undo below.
        PumpedDispatcher.PumpUntilDrained(canvas is null ? rig.Workspace.DrainGraphNoteCreationForTests() : canvas.DrainForTests());
        PumpedDispatcher.Drain();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => rig.Sidebar.RootNodes.Any(node => node.Path == notePath)),
            $"the tree never listed {notePath}");

        string[] said = [.. rendered.Skip(from)];
        Assert.True(changeRanAtRelease, "premise: the create's work was let go outside the rename");
        Assert.Equal(1, creator.Works);
        Assert.Equal(0, rig.BusyCount());
        Assert.DoesNotContain(said, line => line.Contains(Busy, StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(rig.Root, notePath)), $"{notePath} is not in the vault");
        rig.Sidebar.UndoStructural();
        Assert.Equal("Nothing to undo.", rig.Sidebar.Status);
    });

    /// <summary>Spec line 796: a graph table shown before a rename, the keys
    /// on a ghost's cell. Inside the rename that cell and another column's
    /// cell of the same row have the busy sentence as help text, a row menu
    /// built then has Create note off with that sentence as its help text and
    /// tooltip, and the keys are on the same cell; as soon as the rename
    /// returns both cells' help text is gone, a new menu has Create note on,
    /// and the keys are still on that cell. Red at the base, where the cell
    /// has no help text inside the rename.</summary>
    [Fact]
    public void AGraphTableOpenBeforeAChangeShowsTheBusyReasonAndDropsItAfter() => RunSta(() =>
    {
        using var rig = new WorkspaceChangeGateTests.Rig(seedsGhostLinks: true);
        GraphDocumentViewModel document = OpenTheGraph(rig);
        GraphTableRow ghost = GhostRow(document);
        string create = CreateNoteTitle(document.ActionSpecs(GraphNodeKind.Ghost));
        var view = new GraphTableView { Model = document };
        Window window = ShowInAWindow(view);
        try
        {
            DataGridCell cell = KeysOnTheCell(view, ghost);
            DataGridCell other = OtherCellOf(view, ghost, cell);
            Assert.True(AutomationProperties.GetHelpText(cell).Length == 0, "premise: the ghost's cell had help text before the rename");
            Assert.True(AutomationProperties.GetHelpText(other).Length == 0, "premise: the ghost's other cell had help text before the rename");
            Assert.True(CreateItem(view, create) is { IsEnabled: true }, "premise: the ghost's menu had no Create note on before the rename");

            object? keysDuring = null;
            string helpDuring = "unread";
            string otherHelpDuring = "unread";
            MenuItem? itemDuring = null;
            object? keysAfter = null;
            string helpAfter = "unread";
            string otherHelpAfter = "unread";
            MenuItem? itemAfter = null;
            DuringAndJustAfterARename(
                rig,
                during: () =>
                {
                    keysDuring = Keyboard.FocusedElement;
                    helpDuring = AutomationProperties.GetHelpText(cell);
                    otherHelpDuring = AutomationProperties.GetHelpText(other);
                    itemDuring = CreateItem(view, create);
                },
                after: () =>
                {
                    keysAfter = Keyboard.FocusedElement;
                    helpAfter = AutomationProperties.GetHelpText(cell);
                    otherHelpAfter = AutomationProperties.GetHelpText(other);
                    itemAfter = CreateItem(view, create);
                });

            Assert.Equal(Busy, helpDuring);
            Assert.Equal(Busy, otherHelpDuring);
            Assert.Same(cell, keysDuring);
            Assert.NotNull(itemDuring);
            Assert.False(itemDuring.IsEnabled, "the ghost's Create note was on inside the rename");
            Assert.Equal(Busy, AutomationProperties.GetHelpText(itemDuring));
            Assert.Equal(Busy, itemDuring.ToolTip as string);
            Assert.Equal(string.Empty, helpAfter);
            Assert.Equal(string.Empty, otherHelpAfter);
            Assert.Same(cell, keysAfter);
            Assert.NotNull(itemAfter);
            Assert.True(itemAfter.IsEnabled, "the ghost's Create note stayed off after the rename");
        }
        finally
        {
            window.Close();
            PumpedDispatcher.Drain();
        }
    });

    /// <summary>Spec line 797: a Connections leaf shown before a rename, the
    /// keys on a ghost's row. Inside the rename that row and the second
    /// ghost's row have the busy sentence as help text and the keys are on
    /// the same row; as soon as the rename returns both rows' help text is
    /// their ghost hint again and the keys are still on that row. Red at the
    /// base, where the row keeps its ghost hint inside the rename.</summary>
    [Fact]
    public void ConnectionsRowsOpenBeforeAChangeShowTheBusyHintAndDropItAfter() => RunSta(() =>
    {
        using var rig = new WorkspaceChangeGateTests.Rig(seedsGhostLinks: true);
        (ConnectionsLeafViewModel leaf, _) = RootTheLeaf(rig);
        var view = new ConnectionsLeafView { Model = leaf };
        Window window = ShowInAWindow(view);
        try
        {
            ConnectionsRowViewModel row = GhostRowIn(view, GhostPath);
            ConnectionsRowViewModel otherRow = GhostRowIn(view, OtherGhostPath);
            ConnectionsTreeItem other = Assert.IsType<ConnectionsTreeItem>(view.RealizeContainer(otherRow));
            ConnectionsTreeItem container = Assert.IsType<ConnectionsTreeItem>(view.RealizeContainer(row));
            Assert.True(container.Focus(), "premise: the ghost's row refused the keys");
            PumpedDispatcher.Drain();
            Assert.True(ReferenceEquals(Keyboard.FocusedElement, container), "premise: the keys are not on the ghost's row");
            string hintBefore = AutomationProperties.GetHelpText(container);
            string otherHintBefore = AutomationProperties.GetHelpText(other);
            Assert.True(hintBefore == leaf.RowHint(row.Row!), $"premise: the ghost's row reads {hintBefore}, not its hint");
            Assert.True(otherHintBefore == leaf.RowHint(otherRow.Row!), $"premise: the second ghost's row reads {otherHintBefore}, not its hint");

            object? keysDuring = null;
            string helpDuring = "unread";
            string otherHelpDuring = "unread";
            object? keysAfter = null;
            string helpAfter = "unread";
            string otherHelpAfter = "unread";
            DuringAndJustAfterARename(
                rig,
                during: () =>
                {
                    keysDuring = Keyboard.FocusedElement;
                    helpDuring = AutomationProperties.GetHelpText(container);
                    otherHelpDuring = AutomationProperties.GetHelpText(other);
                },
                after: () =>
                {
                    keysAfter = Keyboard.FocusedElement;
                    helpAfter = AutomationProperties.GetHelpText(container);
                    otherHelpAfter = AutomationProperties.GetHelpText(other);
                });

            Assert.Equal(Busy, helpDuring);
            Assert.Equal(Busy, otherHelpDuring);
            Assert.Same(container, keysDuring);
            Assert.Equal(hintBefore, helpAfter);
            Assert.Equal(otherHintBefore, otherHelpAfter);
            Assert.Same(container, keysAfter);
        }
        finally
        {
            window.Close();
            PumpedDispatcher.Drain();
        }
    });

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, timeoutMessage: "the create during a change fact timed out.");

    /// <summary>Opens the graph in its own tab with motion off and waits for
    /// its first rows, which list the ghost.</summary>
    private static GraphDocumentViewModel OpenTheGraph(WorkspaceChangeGateTests.Rig rig)
    {
        rig.Workspace.GraphMotionPolicyForTests = new GraphMotionPolicy(() => false);
        rig.Workspace.OpenGraph();
        GraphDocumentViewModel document = Assert.IsType<GraphDocumentViewModel>(rig.Workspace.GraphDocument);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => document.Publication.Rows.Any(IsTheGhost)),
            "premise: the graph's rows never listed the ghost");
        PumpedDispatcher.PumpUntilDrained(document.WhenAllWorkDrained());
        PumpedDispatcher.Drain();
        return document;
    }

    private static bool IsTheGhost(GraphTableRow row) =>
        row.Kind == GraphNodeKind.Ghost && SlateUniffiMethods.GraphGhostNotePath(row.Label) == GhostPath;

    private static GraphTableRow GhostRow(GraphDocumentViewModel document) =>
        Assert.Single(document.Publication.Rows, IsTheGhost);

    /// <summary>Puts the graph in its diagram and answers the ghost's node in
    /// the live diagram's nodes.</summary>
    private static GraphTopologyNode GhostNode(GraphDocumentViewModel document)
    {
        Assert.True(document.SetMode(GraphSurfaceMode.Diagram), "premise: the graph did not take its diagram");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => document.HasLiveDiagram || document.DiagramError is not null),
            "premise: the diagram never built");
        Assert.Null(document.DiagramError);
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => document.DiagramModel is { Topology: { } topology } && topology.Nodes.Any(IsTheGhostNode)),
            "premise: the diagram's nodes never listed the ghost");
        GraphTopologyNode ghost = Assert.Single(document.DiagramModel!.Topology!.Nodes, IsTheGhostNode);
        Assert.True(document.IsNodeCurrent(ghost), "premise: the ghost's node is not the live diagram's");
        return ghost;
    }

    private static bool IsTheGhostNode(GraphTopologyNode node) =>
        node.Kind == GraphNodeKind.Ghost && SlateUniffiMethods.GraphGhostNotePath(node.Label) == GhostPath;

    /// <summary>Shows the Connections leaf and roots it at Ideas.md, opened in
    /// a new tab, and answers the leaf and the ghost among its outgoing
    /// rows.</summary>
    private static (ConnectionsLeafViewModel Leaf, GraphConnectionRow Ghost) RootTheLeaf(WorkspaceChangeGateTests.Rig rig)
    {
        rig.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == "connections");
        rig.Workspace.OpenPath("Ideas.md", WorkspaceOpenTarget.NewTab);
        ConnectionsLeafViewModel leaf = rig.Workspace.Connections;
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => leaf.Publication is { State: ConnectionsLoadState.Ready, ProducedBy.Root: "Ideas.md" }),
            $"premise: the Connections leaf shows {leaf.Root ?? "no note"}, not Ideas.md");
        PumpedDispatcher.PumpUntilDrained(leaf.WhenAllWorkDrained());
        PumpedDispatcher.Drain();
        GraphConnectionRow ghost = Assert.Single(
            leaf.Publication.Tree!.Outgoing,
            row => row.Kind == GraphNodeKind.Ghost && SlateUniffiMethods.GraphGhostNotePath(row.TargetRaw) == GhostPath);
        AssertTheRenameOpensNothing(rig);
        return (leaf, ghost);
    }

    /// <summary>The shown leaf's outgoing ghost row whose note is
    /// <paramref name="notePath"/>.</summary>
    private static ConnectionsRowViewModel GhostRowIn(ConnectionsLeafView view, string notePath)
    {
        view.UpdateLayout();
        return Assert.Single(
            view.RootsForTests[1].Children,
            each => each.Row is { Kind: GraphNodeKind.Ghost } row && SlateUniffiMethods.GraphGhostNotePath(row.TargetRaw) == notePath);
    }

    /// <summary>Writes board.canvas with one text card, opens it, selects the
    /// card and opens Convert Card to Note's prompt. The prompt takes the
    /// workspace's note creator as it opens.</summary>
    private static (CanvasDocumentViewModel Document, CanvasConvertToNotePrompt Sheet) OpenTheConvertPrompt(WorkspaceChangeGateTests.Rig rig)
    {
        _ = rig.Session.CreateExclusive(
            "board.canvas",
            "{\"nodes\":[{\"id\":\"card\",\"type\":\"text\",\"text\":\"Card text\",\"x\":0,\"y\":0,\"width\":200,\"height\":100}],\"edges\":[]}");
        rig.Workspace.OpenPath("board.canvas");
        Assert.True(
            PumpedDispatcher.PumpUntil(
                () => rig.Workspace.ActiveCanvasDocument is { State: CanvasLoadState.Ready } loaded && loaded.RowFor("card") is not null),
            "premise: board.canvas never loaded its card");
        CanvasDocumentViewModel document = Assert.IsType<CanvasDocumentViewModel>(rig.Workspace.ActiveCanvasDocument);
        document.SeatSelectionSilently("card");
        rig.Workspace.CanvasConvertToNoteCommand.Execute(null);
        CanvasConvertToNotePrompt sheet = Assert.IsType<CanvasConvertToNotePrompt>(rig.Workspace.CanvasPromptSheet);
        AssertTheRenameOpensNothing(rig);
        return (document, sheet);
    }

    /// <summary>a.md is still the Files sidebar's selection, so the rig's
    /// rename selects nothing, and opens nothing over the tab a fact
    /// opened.</summary>
    private static void AssertTheRenameOpensNothing(WorkspaceChangeGateTests.Rig rig) =>
        Assert.True(rig.Sidebar.SelectedNode is { Path: "a.md" }, "premise: a.md is not the Files sidebar's selection");

    private static WorkspaceTabViewModel GraphTabOf(WorkspaceChangeGateTests.Rig rig) =>
        rig.Workspace.Groups.SelectMany(group => group.Tabs).First(tab => tab.IsGraph);

    private static string CreateNoteTitle(IEnumerable<GraphRowActionSpec> specs) =>
        specs.Single(spec => spec.Action == GraphRowAction.CreateNote).Title;

    /// <summary>The Create note item of <paramref name="menu"/>, or
    /// null.</summary>
    private static MenuItem? CreateItemIn(ContextMenu? menu, string title) =>
        menu?.Items.OfType<MenuItem>().SingleOrDefault(item => (string)item.Header == title);

    /// <summary>The Create note item of a row menu built now for the table's
    /// current cell, or null.</summary>
    private static MenuItem? CreateItem(GraphTableView view, string title) =>
        CreateItemIn(view.GridForTests.BuildRowActionsMenu(), title);

    /// <summary>The Create note item of the Diagram's menu, built now for
    /// <paramref name="node"/>, or null.</summary>
    private static MenuItem? DiagramCreateItem(GraphDiagramView diagram, GraphTopologyNode node, string title)
    {
        Assert.True(diagram.RebuildMenu(node.Id), "premise: the Diagram built no menu for the ghost's node");
        return CreateItemIn(diagram.MenuForTests, title);
    }

    /// <summary>Clicks <paramref name="item"/> as a menu click does, wherever
    /// its menu is now.</summary>
    private static bool Click(MenuItem item)
    {
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        return true;
    }

    private static Window ShowInAWindow(UIElement content)
    {
        var window = new Window
        {
            Content = content,
            Width = 900,
            Height = 700,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    /// <summary>The keys on <paramref name="row"/>'s cell, put there as a
    /// landing puts them, and that cell.</summary>
    private static DataGridCell KeysOnTheCell(GraphTableView view, GraphTableRow row)
    {
        view.GridForTests.Grid.UpdateLayout();
        Assert.True(view.GridForTests.FocusRowCell(row), "premise: the ghost's cell refused the keys");
        PumpedDispatcher.Drain();
        var cell = Keyboard.FocusedElement as DataGridCell;
        Assert.True(
            cell is { DataContext: var item } && ReferenceEquals(item, row),
            "premise: the keys are not on the ghost's cell");
        return cell;
    }

    /// <summary>The cell of <paramref name="row"/> in the first column that
    /// is not <paramref name="focused"/>'s.</summary>
    private static DataGridCell OtherCellOf(GraphTableView view, GraphTableRow row, DataGridCell focused)
    {
        DataGrid grid = view.GridForTests.Grid;
        DataGridRow container = Assert.IsType<DataGridRow>(grid.ItemContainerGenerator.ContainerFromItem(row));
        DataGridColumn column = grid.Columns.First(each => !ReferenceEquals(each, focused.Column));
        return Assert.IsType<DataGridCell>(column.GetCellContent(container)?.Parent);
    }

    /// <summary>Renames a.md to a2.md as the rig's <c>DuringARename</c> does,
    /// runs <paramref name="during"/> inside the rename and
    /// <paramref name="after"/> as soon as the rename returns, before the
    /// dispatcher runs anything the rename queued, so a republish the rename
    /// starts cannot land between the two reads. a.md must still be the Files
    /// sidebar's selection: selecting it here would open it in the current
    /// tab.</summary>
    private static void DuringAndJustAfterARename(WorkspaceChangeGateTests.Rig rig, Action during, Action after)
    {
        FilesSidebarViewModel sidebar = rig.Sidebar;
        bool reached = false;
        sidebar.BeforeStructuralCommitForTesting = () =>
        {
            sidebar.BeforeStructuralCommitForTesting = null;
            reached = true;
            during();
        };
        try
        {
            Assert.True(sidebar.SelectedNode is { Path: "a.md" }, "premise: a.md is not the Files sidebar's selection");
            sidebar.MutationName = "a2.md";
            Assert.True(sidebar.TryRenameSelected(), $"premise: the rename of a.md did not run: {sidebar.Status}");
            after();
        }
        finally
        {
            sidebar.BeforeStructuralCommitForTesting = null;
        }

        Assert.True(reached, "premise: the rename's seam was not reached");
    }

    /// <summary>The Files sidebar as the graph's and the canvas's note
    /// creator, counting the creates that reach their work and running
    /// <c>beforeWork</c> there, on the create's own worker.</summary>
    private sealed class HeldCreator(FilesSidebarViewModel sidebar, Action? beforeWork) : ISurfaceNoteCreator, ICanvasNoteCreator
    {
        private int _works;

        /// <summary>How many creates reached their work.</summary>
        public int Works => Volatile.Read(ref _works);

        /// <summary>The sidebar's change gate, as the sidebar answers the
        /// canvas's convert.</summary>
        public string? StructuralChangeBusyReason => sidebar.StructuralChangeBusyReason;

        public long TakeCreateIntent() => sidebar.TakeCreateIntent();

        NoteCreateResult ISurfaceNoteCreator.TryCreateNote(string path, string content)
        {
            Work();
            return ((ISurfaceNoteCreator)sidebar).TryCreateNote(path, content);
        }

        CanvasNoteCreateResult ICanvasNoteCreator.TryCreateNote(string path, string content)
        {
            Work();
            return ((ICanvasNoteCreator)sidebar).TryCreateNote(path, content);
        }

        public bool NoteLanded(string path, long intentAtGesture) => sidebar.NoteLanded(path, intentAtGesture);

        public void NoteLanded(string path, string? caveat, long intentAtGesture) => sidebar.NoteLanded(path, caveat, intentAtGesture);

        public void SpeakCaveat(string caveat) => sidebar.SpeakCaveat(caveat);

        private void Work()
        {
            _ = Interlocked.Increment(ref _works);
            beforeWork?.Invoke();
        }
    }
}
