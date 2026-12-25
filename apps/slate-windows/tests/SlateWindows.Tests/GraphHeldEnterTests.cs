// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (#2222): a held Enter that reaches the graph diagram or the Connections tree
/// does nothing until the key is let go. On a link whose note does not exist yet, each repeat
/// ran Create note, which writes an empty file without asking. The real window over a real
/// vault, with the Files sidebar as the note creator, as the lifecycle installs it.
/// </summary>
public sealed class GraphHeldEnterTests
{
    private const string Diagram = "diagram";
    private const string Connections = "Connections tree";

    /// <summary>A repeat on a missing note's node or row writes no file, opens nothing and does not
    /// say that a note was created.</summary>
    [Theory]
    [InlineData(Diagram, false)]
    [InlineData(Diagram, true)]
    [InlineData(Connections, false)]
    [InlineData(Connections, true)]
    public void ARepeatOnAMissingNoteCreatesNoFile(string surface, bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(surface);
        string missing = bench.TakeTheKeysToTheMissingNote();
        WorkspaceItemState shown = bench.Shown;
        int created = bench.Created;

        using var keys = new TimedKeys(bench.Window);
        HoldFromElsewhere(keys, underNvda);
        bench.SettleTheCreate();

        Assert.False(bench.Exists(missing), $"a repeat of an Enter pressed elsewhere created {missing} from the {surface}");
        Assert.True(bench.Created == created, $"a repeat of an Enter pressed elsewhere said that a note was created from the {surface}");
        Assert.Equal(shown, bench.Shown);
    });

    /// <summary>A repeat on a note's node or row opens nothing.</summary>
    [Theory]
    [InlineData(Diagram, false)]
    [InlineData(Diagram, true)]
    [InlineData(Connections, false)]
    [InlineData(Connections, true)]
    public void ARepeatOnANoteOpensNothing(string surface, bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(surface);
        bench.TakeTheKeysToTheNote();
        WorkspaceItemState shown = bench.Shown;

        using var keys = new TimedKeys(bench.Window);
        HoldFromElsewhere(keys, underNvda);
        bench.Settle();

        Assert.True(shown == bench.Shown, $"a repeat of an Enter pressed elsewhere opened {bench.Shown.Path} from the {surface}");
    });

    /// <summary>A repeat on a group of the Connections tree folds nothing. A new press folds
    /// it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARepeatOnAGroupFoldsNothing(bool underNvda) => RunSta(() =>
    {
        using var bench = new Bench(Connections);
        ConnectionsRowViewModel group = bench.TakeTheKeysToAGroup();

        using var keys = new TimedKeys(bench.Window);
        HoldFromElsewhere(keys, underNvda);
        Assert.True(group.IsExpanded, "a repeat of an Enter pressed elsewhere folded the group");

        keys.Down(2000);
        keys.Up(2080);
        Assert.False(group.IsExpanded, "a new Enter did not fold the group");
    });

    /// <summary>A new press on a missing note creates it and opens it, as it did (green on
    /// both).</summary>
    [Theory]
    [InlineData(Diagram)]
    [InlineData(Connections)]
    public void ANewEnterOnAMissingNoteCreatesIt(string surface) => RunSta(() =>
    {
        using var bench = new Bench(surface);
        string missing = bench.TakeTheKeysToTheMissingNote();

        HeldKeys.Down(bench.Window, Key.Enter, held: false);
        HeldKeys.Up(bench.Window, Key.Enter);
        bench.SettleTheCreate();

        Assert.True(bench.Exists(missing), $"a new Enter did not create {missing} from the {surface}");
        Assert.Equal(missing, bench.Shown.Path);
    });

    /// <summary>A new press on a note opens it, as it did (green on both).</summary>
    [Theory]
    [InlineData(Diagram)]
    [InlineData(Connections)]
    public void ANewEnterOnANoteOpensIt(string surface) => RunSta(() =>
    {
        using var bench = new Bench(surface);
        bench.TakeTheKeysToTheNote();

        HeldKeys.Down(bench.Window, Key.Enter, held: false);
        HeldKeys.Up(bench.Window, Key.Enter);
        bench.Settle();

        Assert.Equal(Bench.Note, bench.Shown.Path);
    });

    /// <summary>An Enter held back in the Connections tree opens its note as it was pressed. A
    /// plain Enter opens it in the current tab though Ctrl goes down while it waits, and
    /// Ctrl+Enter opens a new tab though Ctrl is let go (Codex round 1).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEnterHeldBackInTheTreeActsWithItsOwnModifiers(bool ctrlEnter) => RunSta(() =>
    {
        using var bench = new Bench(Connections);
        using var keys = new TimedKeys(bench.Window);
        bench.PressEnterInTheFilter(keys);
        bench.TakeTheKeysToTheNote();
        int tabs = bench.Tabs;

        if (ctrlEnter)
        {
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () => keys.Pair(400));
            keys.NoOtherEnterCame();
        }
        else
        {
            keys.Pair(400);
            CommandPaletteTests.ThreadModifiers.Hold(ModifierKeys.Control, () =>
            {
                keys.Down(430, Key.LeftCtrl);
                if (keys.HeldOneBack)
                {
                    keys.NoOtherEnterCame();
                }
            });
        }

        bench.Settle();
        Assert.Equal(Bench.Note, bench.Shown.Path);
        Assert.True(
            bench.Tabs == tabs + (ctrlEnter ? 1 : 0),
            $"{(ctrlEnter ? "Ctrl+Enter" : "a plain Enter")} left {bench.Tabs} tabs open, from {tabs}");
    });

    /// <summary>One repeat of an Enter pressed elsewhere: the keyboard's own, or the pair NVDA
    /// sends in its place while it still takes the keys to be in a text. One, since a second
    /// would unfold a group the first had folded.</summary>
    private static void HoldFromElsewhere(TimedKeys keys, bool underNvda)
    {
        if (underNvda)
        {
            keys.PairsAfterARawPress(0, 1);
        }
        else
        {
            keys.RawRepeats(0, 1);
            keys.Up(80);
        }
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "The held-Enter graph fact timed out.");

    /// <summary>The shipped window over a note that links to a note and to a missing one, with
    /// the graph's diagram or the Connections tree shown.</summary>
    private sealed class Bench : IDisposable
    {
        internal const string Note = "target.md";
        private const string Hub = "hub.md";

        private readonly ShownShell _host;
        private readonly ShownShellSidebar _files;
        private readonly GraphDiagramView? _diagram;

        public Bench(string surface)
        {
            _host = new ShownShell(
                startInteractionBackgroundWork: false,
                (Hub, "# Hub\n\n[[target]] and [[missing]].\n"),
                (Note, "# Target\n"));
            _files = new ShownShellSidebar(_host);
            Workspace.GraphNoteCreator = _files.Sidebar;
            _host.Shell.Activate();
            _host.Settle();
            if (surface == Diagram)
            {
                _diagram = OpenTheDiagram();
            }
            else
            {
                OpenTheConnections();
            }

            Settle();
        }

        public Window Window => _host.Shell;

        public WorkspaceItemState Shown =>
            Workspace.ActiveGroup.ActiveTab?.Item ?? throw new Xunit.Sdk.XunitException("premise: no tab is open");

        public int Tabs => Workspace.ActiveGroup.Tabs.Count;

        /// <summary>An Enter in the Files filter, which does nothing there, so that the next one may
        /// be its first repeat.</summary>
        public void PressEnterInTheFilter(TimedKeys keys)
        {
            TextBox filter = _host.Shell.SidebarFilterTextBox;
            Assert.True(filter.Focus() && filter.IsKeyboardFocused, $"premise: the Files filter took no keys (they are on {Keyboard.FocusedElement})");
            Settle();
            keys.Pair(0);
        }

        /// <summary>How often the workspace has said that a note was created.</summary>
        public int Created => _host.Announced.Count(said =>
            said is A11yEvent.Graph { Event: GraphA11yEvent.GraphStatus { Note: GraphStatusNote.NoteCreated } });

        private WorkspaceViewModel Workspace => _host.Workspace;

        private ConnectionsLeafView Tree => _host.Shell.ConnectionsLeafSurface;

        public bool Exists(string path) => File.Exists(Path.Combine(_host.Root, path));

        /// <summary>Puts the keys on the missing note's node or row. Answers the path Create
        /// note gives it.</summary>
        public string TakeTheKeysToTheMissingNote()
        {
            string path;
            if (_diagram is { } diagram)
            {
                GraphTopologyNode ghost = diagram.Entries.Values.Single(entry => entry.Kind == GraphNodeKind.Ghost);
                path = SlateUniffiMethods.GraphGhostNotePath(ghost.Label);
                SelectAndFocus(diagram, ghost.Id);
            }
            else
            {
                ConnectionsRowViewModel row = Rows().Single(candidate => candidate.Row is { Kind: GraphNodeKind.Ghost });
                path = SlateUniffiMethods.GraphGhostNotePath(row.Row!.TargetRaw);
                Focus(row);
            }

            Assert.False(Exists(path), $"premise: {path} exists already");
            return path;
        }

        /// <summary>Puts the keys on the note's node or row.</summary>
        public void TakeTheKeysToTheNote()
        {
            if (_diagram is { } diagram)
            {
                SelectAndFocus(diagram, diagram.Entries.Values.Single(entry => entry.Path == Note).Id);
            }
            else
            {
                Focus(Rows().Single(candidate => candidate.Row?.Path == Note));
            }

            Assert.NotEqual(Note, Shown.Path);
        }

        /// <summary>Puts the keys on an expanded group that has rows.</summary>
        public ConnectionsRowViewModel TakeTheKeysToAGroup()
        {
            ConnectionsRowViewModel group = Tree.RootsForTests
                .First(root => root.IsGroup && root.Children.Any(child => child.Row is not null));
            Assert.True(group.IsExpanded, "premise: the group is folded");
            Focus(group);
            return group;
        }

        public void SettleTheCreate()
        {
            PumpedDispatcher.PumpUntilDrained(Workspace.DrainGraphNoteCreationForTests(), TimeSpan.FromSeconds(30));
            Settle();
        }

        public void Settle()
        {
            _host.Settle();
            if (Workspace.GraphDocument is { } document)
            {
                PumpedDispatcher.PumpUntilDrained(document.WhenAllWorkDrained(), TimeSpan.FromSeconds(30));
            }

            PumpedDispatcher.PumpUntilDrained(Workspace.Connections.WhenAllWorkDrained(), TimeSpan.FromSeconds(30));
            _host.Settle();
        }

        public void Dispose()
        {
            _files.Dispose();
            _host.Dispose();
        }

        private GraphDiagramView OpenTheDiagram()
        {
            Workspace.OpenGraph();
            GraphDocumentViewModel document = Workspace.GraphDocument
                ?? throw new Xunit.Sdk.XunitException("premise: Open Graph made no graph document");
            Settle();
            Assert.True(document.SetMode(GraphSurfaceMode.Diagram), "premise: the graph did not switch to Diagram");
            Assert.True(
                PumpedDispatcher.PumpUntil(() => document.HasLiveDiagram || document.DiagramError is not null, TimeSpan.FromSeconds(30)),
                "premise: the diagram never built");
            Assert.Null(document.DiagramError);
            _host.Settle();
            GraphDiagramView diagram = ShownShell.Descendants(_host.Shell).OfType<GraphDiagramView>().Single(view => view.IsVisible);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => diagram.Entries.Count == 3, TimeSpan.FromSeconds(30)),
                $"premise: the diagram shows {diagram.Entries.Count} nodes, not the two notes and the missing one");
            return diagram;
        }

        private void OpenTheConnections()
        {
            Workspace.OpenPath(Hub);
            Workspace.IsRightPaneVisible = true;
            Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "connections");
            Settle();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => Tree.IsVisible && Rows().Count(row => row.Row is not null) == 2, TimeSpan.FromSeconds(30)),
                "premise: the Connections tree does not show the note and the missing one");
        }

        private List<ConnectionsRowViewModel> Rows() => [.. Tree.RootsForTests.SelectMany(root => root.Children)];

        private static void SelectAndFocus(GraphDiagramView diagram, ulong id)
        {
            Assert.True(diagram.Focus(), $"premise: the diagram took no keys (they are on {Keyboard.FocusedElement})");
            Assert.True(diagram.SelectNode(id, announce: false), "premise: the node could not be selected");
            Assert.Equal(id, diagram.SelectedId);
        }

        private void Focus(ConnectionsRowViewModel row)
        {
            ConnectionsTreeItem container = Tree.RealizeContainer(row)
                ?? throw new Xunit.Sdk.XunitException("premise: the row has no container");
            Assert.True(
                LandingTreeViewItem.FocusUnselected(container) && ReferenceEquals(container, Keyboard.FocusedElement),
                $"premise: the row took no keys (they are on {Keyboard.FocusedElement})");
            Settle();
        }
    }
}
