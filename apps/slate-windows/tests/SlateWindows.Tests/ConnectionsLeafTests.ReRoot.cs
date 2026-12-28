// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using SlateWindows.Graph;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W6-2 PR B2 (#746), rule D — the root mode on the leaf's document
/// (B2-2, Terms 11, 15, 16): the pin, the pop, the rename and delete
/// hooks, the note in view recorded under a pin, the shared key through
/// core's stable key, the re-root's line, and the boundary reconciling
/// once with the last candidate (IGL-2).
/// </summary>
public sealed partial class ConnectionsLeafTests
{
    private static string StableKey(string path) => SlateUniffiMethods.GraphStableKeyForPath(path);

    private static string ReRooted(string path) =>
        Render(new GraphA11yEvent.GraphReRooted(System.IO.Path.GetFileName(path)));

    /// <summary>Term 12's leaf half: the effective root pushed, the pin set,
    /// the epoch advanced, ONE audible load, the key core's, the line posted.</summary>
    [Fact]
    public void PinToPushesTheOriginPinsIssuesOneLoadWritesTheKeyAndSpeaksTheLine()
    {
        using GraphVault vault = GraphVault.Copy("pin-to");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            int epoch = host.Leaf.RootEpoch;
            int crossings = host.Leaf.CrossingsForTests["graph_stable_key_for_path"];
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal(Two, host.Leaf.Root);
            Assert.Equal(Hub, host.Leaf.NoteInView);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(epoch + 1, host.Leaf.RootEpoch);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal(StableKey(Two), host.Workspace.GraphViewStateForTests.SelectedKey);
            // Two crossings: the key's own (Term 15) and the receiver's
            // centre-key check at the load's apply (rule C, Term 8).
            Assert.Equal(crossings + 2, host.Leaf.CrossingsForTests["graph_stable_key_for_path"]);
            Assert.Equal([ReRooted(Two), LineFor(host, Two, 1)], host.RelayLines);
        });
    }

    /// <summary>Term 11: while PINNED a note change is recorded and is not a
    /// root change — no epoch, no load, the presentation kept.</summary>
    [Fact]
    public void ANoteChangeUnderAPinIsRecordedAndLoadsNothing()
    {
        using GraphVault vault = GraphVault.Copy("pinned-note-change");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            int epoch = host.Leaf.RootEpoch;
            int loadsBefore = host.Loads;
            host.Clear();

            host.Workspace.OpenPath(Deep, WorkspaceOpenTarget.NewTab);
            host.Settle();
            Assert.Equal(Deep, host.Leaf.NoteInView);
            Assert.Equal(Two, host.Leaf.Root);
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal(epoch, host.Leaf.RootEpoch);
            Assert.Equal(0, host.Loads - loadsBefore);
            Assert.True(host.Leaf.IsCurrent);
            Assert.Empty(host.RelayLines);
        });
    }

    /// <summary>Term 13's leaf half: after the ordinary open of the top
    /// entry's note, the pop restores FOLLOWING on that note with ONE audible
    /// load, the key the restored node's, the line its file name.</summary>
    [Fact]
    public void PopToRestoresFollowingOnTheOpenedNoteWithOneLoad()
    {
        using GraphVault vault = GraphVault.Copy("pop-to-following");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            // The ordinary open of the top entry's note, under the pin.
            host.OpenNote(Hub);
            host.Settle();
            Assert.Equal(Hub, host.Leaf.NoteInView);
            Assert.Equal(Two, host.Leaf.Root);
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.True(host.Leaf.PopTo(Hub, Hub));
            host.Settle();
            Assert.Null(host.Leaf.Pin);
            Assert.Equal(Hub, host.Leaf.Root);
            Assert.Empty(host.Leaf.BackStack);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal(StableKey(Hub), host.Workspace.GraphViewStateForTests.SelectedKey);
            Assert.Equal([ReRooted(Hub), LineFor(host, Hub, 1)], host.RelayLines);
        });
    }

    /// <summary>Term 13: a pop restores a PRIOR PIN when the entry holds one.</summary>
    [Fact]
    public void PopToRestoresAPriorPin()
    {
        using GraphVault vault = GraphVault.Copy("pop-to-prior-pin");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            Assert.True(host.Leaf.PinTo(Deep));
            host.Settle();
            Assert.Equal([(null, Hub), (Two, Two)], host.Leaf.BackStack);
            host.OpenNote(Two);
            host.Settle();
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.True(host.Leaf.PopTo(Two, Two));
            host.Settle();
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal(Two, host.Leaf.Root);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal(StableKey(Two), host.Workspace.GraphViewStateForTests.SelectedKey);
        });
    }

    /// <summary>Term 13 / B2-D5: the top entry must name the note the open
    /// INSTALLED — a rename inside the open's dialog rewrote the entry while
    /// the open installed the old path — else nothing pops.</summary>
    [Fact]
    public void PopToRefusesWhenTheTopDoesNotNameTheInstalledNote()
    {
        using GraphVault vault = GraphVault.Copy("pop-to-refused");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.False(host.Leaf.PopTo(Deep, Deep));
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(0, host.Loads - loadsBefore);
            Assert.Empty(host.RelayLines);
            // FOLLOWING, or an empty stack: nothing to pop.
            Assert.True(host.Leaf.PopTo(Hub, Hub));
            host.Settle();
            Assert.False(host.Leaf.PopTo(Hub, Hub));
        });
    }

    /// <summary>Term 16's rename hook: the pin, the note in view and every
    /// entry move by the same-or-descendant rule — a folder rename moves what
    /// it contains — a moved PIN is Term 3(d)'s root move with one audible
    /// load, and the shared key follows the pin only while it was the pin's.</summary>
    [Fact]
    public void RetargetMovesThePinTheEntriesAndTheKeyByTheDescendantRule()
    {
        using GraphVault vault = GraphVault.Copy("retarget");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Leaf.PinTo("notes/nested/other.md"));
            host.Settle();
            Assert.True(host.Leaf.PinTo(Deep));
            host.Settle();
            Assert.Equal([(null, Hub), ("notes/nested/other.md", "notes/nested/other.md")], host.Leaf.BackStack);
            int epoch = host.Leaf.RootEpoch;
            int loadsBefore = host.Loads;
            int crossings = host.Leaf.CrossingsForTests["graph_stable_key_for_path"];
            host.Clear();

            host.Leaf.Retarget("notes/nested", "moved", activeAndMounted: true);
            // Term 15: a key-moving retarget crosses core's stable key ONCE
            // — the comparison with the old pin's key is the leaf's own
            // memory of what it wrote, no crossing (IPC-6) — before the
            // load's receiver adds its centre-key check at apply.
            Assert.Equal(crossings + 1, host.Leaf.CrossingsForTests["graph_stable_key_for_path"]);
            host.Settle();
            Assert.Equal("moved/deep.md", host.Leaf.Pin);
            Assert.Equal("moved/deep.md", host.Leaf.Root);
            Assert.Equal(epoch + 1, host.Leaf.RootEpoch);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal([(null, Hub), ("moved/other.md", "moved/other.md")], host.Leaf.BackStack);
            Assert.Equal(StableKey("moved/deep.md"), host.Workspace.GraphViewStateForTests.SelectedKey);

            // A key that drifted to another selection is left alone — and the
            // comparison costs no crossing at all.
            host.Workspace.GraphViewStateForTests.SelectedKey = StableKey(Hub);
            crossings = host.Leaf.CrossingsForTests["graph_stable_key_for_path"];
            host.Leaf.Retarget("moved", "elsewhere", activeAndMounted: false);
            Assert.Equal(crossings, host.Leaf.CrossingsForTests["graph_stable_key_for_path"]);
            Assert.Equal("elsewhere/deep.md", host.Leaf.Pin);
            Assert.Equal(StableKey(Hub), host.Workspace.GraphViewStateForTests.SelectedKey);
            // The pin moved without its key, so the key the leaf remembered
            // no longer names its pin (IPC-11): the OLD pin's key selected
            // again is not the pin's, and the next rename leaves it alone.
            host.Workspace.GraphViewStateForTests.SelectedKey = StableKey("moved/deep.md");
            host.Leaf.Retarget("elsewhere", "again", activeAndMounted: false);
            Assert.Equal("again/deep.md", host.Leaf.Pin);
            Assert.Equal(StableKey("moved/deep.md"), host.Workspace.GraphViewStateForTests.SelectedKey);
            Assert.Equal(crossings, host.Leaf.CrossingsForTests["graph_stable_key_for_path"]);
            Assert.True(host.Leaf.IsStale);
            Assert.Equal(1, host.Loads - loadsBefore);

            // The note in view moves too; a path outside the source does not.
            host.Leaf.Retarget(Hub, "hub-renamed.md", activeAndMounted: true);
            Assert.Equal("hub-renamed.md", host.Leaf.NoteInView);
            Assert.Equal([(null, "hub-renamed.md"), ("again/other.md", "again/other.md")], host.Leaf.BackStack);
        });
    }

    /// <summary>Plan 47 CB-46 (#1989): the leaf's follow through the
    /// workspace. The note in view leaves under its spelling and comes back
    /// as Hub.md; the re-seat moves the tab and the leaf's root with it, and
    /// it is not a root change: the reader's selection and view state are
    /// kept, the reload says nothing, and the sync after it is the same-path
    /// no-op. Core renames move the file out and back, so the graph holds
    /// the note under the new spelling. Volume-probed: the two spellings are
    /// one file only where the volume folds case.</summary>
    [Fact]
    public void AReseatOfTheNoteInViewKeepsTheConnectionsSelection()
    {
        using GraphVault vault = GraphVault.Copy("reseat-workspace");
        File.WriteAllText(Path.Combine(vault.Root, "Probe-Case.tmp"), "p");
        bool aliasing = File.Exists(Path.Combine(vault.Root, "probe-case.tmp"));
        File.Delete(Path.Combine(vault.Root, "Probe-Case.tmp"));
        if (!aliasing)
        {
            return;
        }

        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            WorkspaceTabViewModel tab = host.Workspace.ActiveGroup.ActiveTab!;
            string row = FirstRow(host.Leaf);
            host.Leaf.SelectedOccurrence = row;
            int viewState = host.Leaf.ViewStateEpoch;
            _ = host.Session.RenameFile(Hub, "parked.md");
            host.Workspace.InvalidatePath(Hub);
            _ = host.Session.RenameFile("parked.md", "Hub.md");
            host.Clear();

            host.Workspace.ReseatMissingTabs();
            host.Workspace.SyncPanels();
            host.Settle();

            Assert.Equal("Hub.md", tab.Path);
            Assert.Equal("Hub.md", host.Leaf.Root);
            Assert.Equal(row, host.Leaf.SelectedOccurrence);
            Assert.Equal(viewState, host.Leaf.ViewStateEpoch);
            Assert.Empty(host.RelayLines);
        });
    }

    /// <summary>Plan 47 CB-46 (#1989): a re-seat of the note a PINNED leaf
    /// is pinned to, through the workspace. The note in view, pinned as
    /// itself, leaves under its spelling and comes back as Hub.md; the
    /// re-seat moves the pin, the root, the note in view and the pin's
    /// shared key to the new spelling, silently: the reader's selection and
    /// view state kept and the reload saying nothing. The invalidation has
    /// already pruned the back stack's entry for the note (Term 16's delete
    /// hook). Core renames move the file out and back, so the graph holds
    /// the note under the new spelling. Volume-probed.</summary>
    [Fact]
    public void AReseatOfThePinnedNoteMovesThePinAndItsKeySilently()
    {
        using GraphVault vault = GraphVault.Copy("reseat-pinned");
        File.WriteAllText(Path.Combine(vault.Root, "Probe-Case.tmp"), "p");
        bool aliasing = File.Exists(Path.Combine(vault.Root, "probe-case.tmp"));
        File.Delete(Path.Combine(vault.Root, "Probe-Case.tmp"));
        if (!aliasing)
        {
            return;
        }

        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Workspace.ReRootConnectionsOn(Hub));
            host.Settle();
            Assert.Equal(Hub, host.Leaf.Pin);
            string row = FirstRow(host.Leaf);
            host.Leaf.SelectedOccurrence = row;
            int viewState = host.Leaf.ViewStateEpoch;
            _ = host.Session.RenameFile(Hub, "parked.md");
            host.Workspace.InvalidatePath(Hub);
            _ = host.Session.RenameFile("parked.md", "Hub.md");
            host.Clear();

            host.Workspace.ReseatMissingTabs();
            host.Workspace.SyncPanels();
            host.Settle();

            Assert.Equal("Hub.md", host.Leaf.Pin);
            Assert.Equal("Hub.md", host.Leaf.Root);
            Assert.Equal("Hub.md", host.Leaf.NoteInView);
            Assert.Empty(host.Leaf.BackStack);
            Assert.Equal(StableKey("Hub.md"), host.Workspace.GraphViewStateForTests.SelectedKey);
            Assert.Equal(row, host.Leaf.SelectedOccurrence);
            Assert.Equal(viewState, host.Leaf.ViewStateEpoch);
            Assert.Empty(host.RelayLines);
        });
    }

    /// <summary>Term 16's delete hook: the entries under the deleted path
    /// are pruned; the pin and the note in view are kept.</summary>
    [Fact]
    public void PruneDropsTheEntriesUnderTheSourceAndKeepsThePin()
    {
        using GraphVault vault = GraphVault.Copy("prune");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Leaf.PinTo(Deep));
            host.Settle();
            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            Assert.Equal([(null, Hub), (Deep, Deep)], host.Leaf.BackStack);

            host.Leaf.Prune("notes");
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(Two, host.Leaf.Pin);
            host.Leaf.Prune(Two);
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal(Hub, host.Leaf.NoteInView);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
        });
    }

    /// <summary>Term 16: after retirement every entry refuses without mutation.</summary>
    [Fact]
    public void EveryRootModeEntryRefusesOnceRetired()
    {
        using GraphVault vault = GraphVault.Copy("retired-entries");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            string? key = host.Workspace.GraphViewStateForTests.SelectedKey;
            host.Leaf.Retire();
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.False(host.Leaf.PinTo(Deep));
            Assert.False(host.Leaf.PopTo(Hub, Hub));
            host.Leaf.Retarget(Two, "moved.md", activeAndMounted: true);
            host.Leaf.Prune(Hub);
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(key, host.Workspace.GraphViewStateForTests.SelectedKey);
            Assert.Empty(host.RelayLines);
        });
    }

    /// <summary>Term 14: the re-root's line is posted through the relay
    /// unconditionally — the pin mutation constructs the leaf active, so no
    /// gate is consulted at the leaf.</summary>
    [Fact]
    public void TheReRootLineIsPostedWhateverTheActiveLeaf()
    {
        using GraphVault vault = GraphVault.Copy("re-root-line");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.Workspace.ActiveLeaf = Host.OutlineLeaf;
            host.OpenNote(Hub);
            host.Settle();
            int loadsBefore = host.Loads;
            host.Clear();
            Assert.True(host.Leaf.PinTo(Two));
            host.Settle();
            Assert.Contains(ReRooted(Two), host.RelayLines);
        });
    }

    /// <summary>Term 12 through the leaf's own entrance (B2-3): the row's
    /// Show connections runs the pin mutation on Show's shape — the leaf
    /// already active and mounted, so no pane or leaf line — then the
    /// ordinary open in place (no `TabFocused`): the pin, the note in view,
    /// one load, the key, and the lines in Term 14's order.</summary>
    [Fact]
    public void TheLeafsShowConnectionsPinsThenOpensWithOneLoadAndTheLinesInOrder()
    {
        using GraphVault vault = GraphVault.Copy("leaf-entrance");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            GraphConnectionRow row = host.Leaf.Publication.Tree!.Outgoing.First(r => r.Kind == GraphNodeKind.Note);
            string target = row.Path!;
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.True(host.Leaf.IsActionEnabled(GraphRowAction.ShowConnections, row));
            host.Leaf.Execute(GraphRowAction.ShowConnections, row);
            host.Settle();
            Assert.Equal(target, host.Leaf.Pin);
            Assert.Equal(target, host.Leaf.Root);
            Assert.Equal(target, host.Leaf.NoteInView);
            Assert.Equal(target, host.Workspace.ActiveGroup.ActiveTab!.Path);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal(StableKey(target), host.Workspace.GraphViewStateForTests.SelectedKey);
            Assert.Equal([ReRooted(target), LineFor(host, target, 1)], host.Timeline);
        });
    }

    /// <summary>Term 12 / B2D-7: a refused open (the dirty gate's Cancel)
    /// leaves the pin, the stack, the key and the line exactly as the pin
    /// mutation left them — the mac's outcome; the note in view unchanged.</summary>
    [Fact]
    public void AReRootsRefusedOpenLeavesThePinStanding()
    {
        using GraphVault vault = GraphVault.Copy("re-root-refused");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root, dirtyNavigationDecision: (_, _) => WorkspaceDirtyNavigationDecision.Cancel);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            host.Workspace.ActiveGroup.ActiveTab!.Text = "# hub, edited and unsaved\n";
            Assert.True(host.Workspace.ActiveGroup.ActiveTab!.IsDirty);
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.True(host.Workspace.ReRootConnectionsOn(Two));
            host.Settle();
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal(Hub, host.Leaf.NoteInView);
            Assert.Equal(Hub, host.Workspace.ActiveGroup.ActiveTab!.Path);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal(StableKey(Two), host.Workspace.GraphViewStateForTests.SelectedKey);
            Assert.Equal([ReRooted(Two), LineFor(host, Two, 1)], host.RelayLines);
        });
    }

    /// <summary>Term 12 / B2D-6: already pinned on the path — the shared key
    /// repaired, the pane revealed and the leaf activated as B1's triggers
    /// say, no push, no load of the route's own, no re-root line.</summary>
    [Fact]
    public void ASameRootReRootRepairsTheKeyRevealsAndProposesNothing()
    {
        using GraphVault vault = GraphVault.Copy("same-root");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Workspace.ReRootConnectionsOn(Two));
            host.Settle();
            host.Workspace.GraphViewStateForTests.SelectedKey = StableKey(Hub);
            host.Workspace.ActiveLeaf = Host.OutlineLeaf;
            host.Settle();
            int loadsBefore = host.Loads;
            host.Clear();

            Assert.False(host.Workspace.ReRootConnectionsOn(Two));
            host.Settle();
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(StableKey(Two), host.Workspace.GraphViewStateForTests.SelectedKey);
            Assert.True(host.Workspace.ConnectionsLeafIsActive());
            // The mounted switch to a CURRENT leaf loads nothing (Term 3(b)).
            Assert.Equal(0, host.Loads - loadsBefore);
            Assert.DoesNotContain(ReRooted(Two), host.RelayLines);
            Assert.Contains("LeafPanelShown", host.Timeline);
        });
    }

    /// <summary>Term 13 / B2-D5: Back opens the top entry's note first, then
    /// pops with one load; a refused open pops nothing; FOLLOWING or an
    /// empty stack falls through.</summary>
    [Fact]
    public void BackOpensThenPopsAndARefusedOpenPopsNothing()
    {
        using GraphVault vault = GraphVault.Copy("back");
        PumpedDispatcher.Run(() =>
        {
            var decision = WorkspaceDirtyNavigationDecision.Discard;
            using var host = new Host(vault.Root, dirtyNavigationDecision: (_, _) => decision);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.False(host.Workspace.ConnectionsBack());
            Assert.True(host.Workspace.ReRootConnectionsOn(Two));
            host.Settle();
            Assert.Equal(Two, host.Workspace.ActiveGroup.ActiveTab!.Path);

            // A refused open: nothing pops — and nothing of the pop mutation
            // runs either: with the pane collapsed and another leaf active,
            // no pane line, no leaf line, the pane still collapsed.
            host.Workspace.ActiveGroup.ActiveTab!.Text = "# two, edited and unsaved\n";
            host.Workspace.IsRightPaneVisible = false;
            host.Workspace.ActiveLeaf = Host.OutlineLeaf;
            host.Settle();
            decision = WorkspaceDirtyNavigationDecision.Cancel;
            int loadsBefore = host.Loads;
            host.Clear();
            Assert.False(host.Workspace.ConnectionsBack());
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(0, host.Loads - loadsBefore);
            Assert.False(host.Workspace.IsRightPaneVisible);
            Assert.False(host.Workspace.ConnectionsLeafIsActive());
            Assert.Empty(host.Timeline);

            // The open allowed: the note in view moves under the pin, then
            // the pop mutation reveals, activates and restores FOLLOWING on
            // it with one load.
            decision = WorkspaceDirtyNavigationDecision.Discard;
            host.Clear();
            Assert.True(host.Workspace.ConnectionsBack());
            host.Settle();
            Assert.Null(host.Leaf.Pin);
            Assert.Equal(Hub, host.Leaf.Root);
            Assert.Equal(Hub, host.Workspace.ActiveGroup.ActiveTab!.Path);
            Assert.Empty(host.Leaf.BackStack);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.True(host.Workspace.IsRightPaneVisible);
            Assert.True(host.Workspace.ConnectionsLeafIsActive());
            Assert.Equal(StableKey(Hub), host.Workspace.GraphViewStateForTests.SelectedKey);
            // Term 14: the pane's line, the setter's, the re-root's, the summary.
            Assert.Equal(["RightPaneShown", "LeafPanelShown", ReRooted(Hub), LineFor(host, Hub, 1)], host.Timeline);
            Assert.False(host.Workspace.ConnectionsBack());
        });
    }

    /// <summary>B2-3 (IGI-4): the table's Show connections makes the graph's
    /// group and tab active first, then pins; from a split whose other
    /// group is active, the re-root's open lands in the graph's group.</summary>
    [Fact]
    public void TheTablesShowConnectionsFocusesTheGraphsGroupThenPins()
    {
        using GraphVault vault = GraphVault.Copy("table-entrance");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            host.Workspace.SplitRightCommand.Execute(null);
            host.Workspace.OpenGraph();
            SettleTheDocuments(host);
            GraphDocumentViewModel document = host.Workspace.GraphDocument!;
            WorkspaceGroupViewModel graphsGroup = host.Workspace.ActiveGroup;
            // The other group active: the entrance must address the graph's.
            Assert.True(host.Workspace.FocusDirectionalPane("horizontal", -1));
            Assert.NotSame(graphsGroup, host.Workspace.ActiveGroup);
            SettleTheDocuments(host);
            GraphTableRow row = document.Publication.Rows.First(r => string.Equals(r.Path, Two, StringComparison.Ordinal));
            host.Clear();

            Assert.True(document.IsActionEnabled(GraphRowAction.ShowConnections, row));
            document.Execute(GraphRowAction.ShowConnections, row);
            SettleTheDocuments(host);
            Assert.Same(graphsGroup, host.Workspace.ActiveGroup);
            Assert.Equal(Two, host.Leaf.Pin);
            Assert.Equal(Two, host.Workspace.ActiveGroup.ActiveTab!.Path);
            Assert.Equal(StableKey(Two), host.Workspace.GraphViewStateForTests.SelectedKey);
            // The address made the graph tab the note in view before the
            // pin: no effective root, nothing pushed (B2-D7), Back falls through.
            Assert.Empty(host.Leaf.BackStack);
            Assert.False(host.Workspace.ConnectionsBack());
            // A row a republish dropped acts on nothing (the current-row wall).
            var stale = row with { };
            Assert.False(document.IsRowCurrent(stale));
            document.Execute(GraphRowAction.ShowConnections, stale);
            SettleTheDocuments(host);
            Assert.Empty(host.Leaf.BackStack);
        });
    }

    /// <summary>IGL-3: the re-root's open withholds the editor's focus
    /// request, and the leaf's boundary request is the last one raised.</summary>
    [Fact]
    public void AReRootsOpenWithholdsTheEditorsFocusRequest()
    {
        using GraphVault vault = GraphVault.Copy("re-root-focus");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            var requests = new List<string>();
            host.Workspace.EditorPaneFocusRequested += (_, _) => requests.Add("editor");
            host.Workspace.FocusBoundaryRequested += (_, boundary) => requests.Add(boundary.ToString());

            Assert.True(host.Workspace.ReRootConnectionsOn(Two));
            host.Settle();
            Assert.Equal(["RightPane"], requests);
            requests.Clear();
            host.OpenNote(Deep);
            host.Settle();
            Assert.Equal(["editor"], requests);
        });
    }

    /// <summary>IGL-6: an open whose active group changed inside the dirty
    /// gate's pump installs nothing — the captured tab's group must still be
    /// the active one and still hold it.</summary>
    [Fact]
    public void AnOpenWhoseGroupChangedInsideTheGateInstallsNothing()
    {
        using GraphVault vault = GraphVault.Copy("open-group-changed");
        PumpedDispatcher.Run(() =>
        {
            Host? host = null;
            host = new Host(
                vault.Root,
                dirtyNavigationDecision: (_, _) =>
                {
                    // The pump inside the gate: the other group becomes active.
                    Assert.True(host!.Workspace.FocusDirectionalPane("horizontal", -1));
                    return WorkspaceDirtyNavigationDecision.Discard;
                });
            using (host)
            {
                host.ActivateLeaf();
                host.OpenNote(Hub);
                host.Settle();
                host.Workspace.SplitRightCommand.Execute(null);
                host.Settle();
                WorkspaceGroupViewModel origin = host.Workspace.ActiveGroup;
                origin.ActiveTab!.Text = "# hub, edited and unsaved\n";
                Assert.True(origin.ActiveTab!.IsDirty);

                host.OpenNote(Two);
                host.Settle();
                Assert.All(host.Workspace.Groups.SelectMany(group => group.Tabs), tab => Assert.NotEqual(Two, tab.Path));
                Assert.All(host.Workspace.Groups, group => Assert.True(group.ActiveTab is null || group.Tabs.Contains(group.ActiveTab)));
            }
        });
    }

    /// <summary>IGL-2: the outermost boundary reconciles the leaf's root ONCE
    /// with the LAST candidate — a candidate a nested sync recorded earlier
    /// inside the open's dirty dialog (a rename's) is never replayed over the
    /// note the open installed.</summary>
    [Fact]
    public void TheBoundaryReconcilesOnceWithTheLastCandidateNotAnOlderRecordedOne()
    {
        using GraphVault vault = GraphVault.Copy("boundary-once");
        PumpedDispatcher.Run(() =>
        {
            Host? host = null;
            host = new Host(
                vault.Root,
                dirtyNavigationDecision: (_, _) =>
                {
                    // The pump inside the gate: a rename lands, whose
                    // RetargetPath ends in a SyncPanels at nested depth.
                    host!.Workspace.RetargetPath(Hub, "hub-renamed.md");
                    return WorkspaceDirtyNavigationDecision.Discard;
                });
            using (host)
            {
                host.ActivateLeaf();
                host.OpenNote(Hub);
                host.Settle();
                host.Workspace.ActiveGroup.ActiveTab!.Text = "# hub, edited and unsaved\n";
                Assert.True(host.Workspace.ActiveGroup.ActiveTab!.IsDirty, "the tab did not become dirty");
                int loadsBefore = host.Loads;
                host.Clear();

                host.OpenNote(Two);
                host.Settle();
                Assert.Equal(Two, host.Leaf.Root);
                Assert.Equal(Two, host.Leaf.NoteInView);
                Assert.Equal(1, host.Loads - loadsBefore);
                Assert.Equal([LineFor(host, Two, 1)], host.RelayLines);
            }
        });
    }

    /// <summary>Term 15 / A-7 — codex post-implementation pass 2, IPC-8: a
    /// graph publication revalidates only the selection it OBSERVED when
    /// its fetch began. A pair parked before the pin's rename applies after
    /// the rename wrote the new key: the old snapshot lacks the new node,
    /// and the key survives; the next publication, over a snapshot that
    /// carries it, keeps it too.</summary>
    [Fact]
    public void AnOlderPublicationDoesNotEraseAKeyWrittenAfterItsFetchBegan()
    {
        using GraphVault vault = GraphVault.Copy("older-publication");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root, () => 1);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            Assert.True(host.Workspace.ReRootConnectionsOn(Deep));
            host.Settle();
            // The graph VISIBLE in a group beside (a hidden graph tab is
            // never probed), the pin's own tab in view in the active group.
            host.Workspace.SplitRightCommand.Execute(null);
            host.Workspace.OpenGraph();
            SettleTheDocuments(host);
            Assert.True(host.Workspace.FocusDirectionalPane("horizontal", -1));
            SettleTheDocuments(host);
            Assert.Same(TabFor(host, Deep), host.Workspace.ActiveGroup.ActiveTab);
            Assert.True(host.Workspace.GraphTabIsVisible());
            GraphDocumentViewModel document = host.Workspace.GraphDocument!;
            Assert.Equal(StableKey(Deep), host.Workspace.GraphViewStateForTests.SelectedKey);

            // The vault moved on (a probe over an unmoved generation fetches
            // nothing); the graph's next pair PARKED after its crossings: its
            // snapshot is the vault before the rename.
            BumpTheVault(host, 1);
            using var reached = new ManualResetEventSlim(false);
            using var gate = new ManualResetEventSlim(false);
            bool pairRanOut = false;
            document.FetchGateForTests = () =>
            {
                reached.Set();
                if (!gate.Wait(TimeSpan.FromSeconds(40)))
                {
                    Volatile.Write(ref pairRanOut, true);
                }
            };
            try
            {
                host.Workspace.NotifyGraphOfVaultChange();
                // The probe's generation read lands on the dispatcher before the
                // pair is issued: pump until the fetch parks.
                Assert.True(PumpedDispatcher.PumpUntil(() => reached.IsSet, TimeSpan.FromSeconds(10)), "the graph's pair never parked");
                document.FetchGateForTests = null;

                // The pin renamed meanwhile: the key moves to the new pin.
                host.Session.RenameFile(Deep, "deep-renamed.md");
                host.Workspace.RetargetPath(Deep, "notes/nested/deep-renamed.md");
                Assert.Equal(StableKey("notes/nested/deep-renamed.md"), host.Workspace.GraphViewStateForTests.SelectedKey);

                // The older pair applies: the new key survives it.
                gate.Set();
                SettleTheDocuments(host);
                Assert.False(Volatile.Read(ref pairRanOut), "the parked pair was to be held until its release, and its 40 s bound ran out first");
                Assert.Equal(StableKey("notes/nested/deep-renamed.md"), host.Workspace.GraphViewStateForTests.SelectedKey);

                // A publication over the vault as it now stands carries the node
                // and keeps the key; one over a vault where it is gone clears it.
                host.Workspace.NotifyGraphOfVaultChange();
                SettleTheDocuments(host);
                Assert.Equal(StableKey("notes/nested/deep-renamed.md"), host.Workspace.GraphViewStateForTests.SelectedKey);
            }
            finally
            {
                gate.Set();
            }
        });
    }

    /// <summary>A-7 / Term 15 — codex post-implementation pass 3, IPC-13: the
    /// selection a publication judges is the one its WORKER observed
    /// immediately before the snapshot crossing, not the one at issue. A pair
    /// parked BEFORE its compute, a key written while it waits, the pair
    /// released: its snapshot is newer than the write and lacks the node —
    /// the key clears. (The inverse of the IPC-8 fact, whose pair parks
    /// AFTER its crossings.)</summary>
    [Fact]
    public void ASnapshotFetchedAfterAKeyWriteJudgesIt()
    {
        using GraphVault vault = GraphVault.Copy("newer-snapshot");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root, () => 1);
            host.OpenNote(Hub);
            host.Workspace.OpenGraph();
            SettleTheDocuments(host);
            GraphDocumentViewModel document = host.Workspace.GraphDocument!;
            // Attachments in; the image selected.
            document.ViewState.Filter = new GraphFilter(true, true, false);
            _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
            SettleTheDocuments(host);
            GraphTableRow image = document.Publication.Rows.First(row => row.Kind == GraphNodeKind.Attachment);
            Assert.True(document.SelectRow(image.StableKey));
            Assert.Equal(image.StableKey, host.Workspace.GraphViewStateForTests.SelectedKey);

            // Attachments out: the pair issued and parked BEFORE its compute.
            using var reached = new ManualResetEventSlim(false);
            using var gate = new ManualResetEventSlim(false);
            bool pairRanOut = false;
            document.BeforeComputeForTests = () =>
            {
                reached.Set();
                if (!gate.Wait(TimeSpan.FromSeconds(30)))
                {
                    Volatile.Write(ref pairRanOut, true);
                }
            };
            try
            {
                document.ViewState.Filter = GraphViewState.DefaultFilter();
                _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
                Assert.True(reached.Wait(TimeSpan.FromSeconds(10)), "the pair never parked before its compute");
                document.BeforeComputeForTests = null;
                // The key written while the pair waits: the image, from the
                // publication still held.
                Assert.True(document.SelectRow(image.StableKey));

                // The pair fetches AFTER the write: its snapshot lacks the image and
                // judges the key — cleared.
                gate.Set();
                SettleTheDocuments(host);
                Assert.False(Volatile.Read(ref pairRanOut), "the parked pair was to be held until its release, and its 30 s bound ran out first");
                Assert.False(document.Publication.ContainsNode(image.StableKey));
                Assert.Null(host.Workspace.GraphViewStateForTests.SelectedKey);
            }
            finally
            {
                gate.Set();
            }
        });
    }

    /// <summary>A-7 — codex post-implementation pass 3, IPC-13's rows-only
    /// arm: a reorder publishes the HELD snapshot again and judges nothing —
    /// a key the leaf wrote for a note that snapshot does not carry (the
    /// graph filtered to orphans, the pin a linked note) survives the sort;
    /// the next PAIR, over a snapshot that lacks it, clears it (the mac
    /// revalidates at the snapshot's publish point and on its generation
    /// change alone). The sort must stay rows-only: the vault is unmoved,
    /// so the rows' generation is the held snapshot's.</summary>
    [Fact]
    public void AReorderNeverJudgesAKeyTheHeldSnapshotLacks()
    {
        using GraphVault vault = GraphVault.Copy("reorder-key");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root, () => 1);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();
            // The graph beside, filtered to orphans: Hub, linked, is absent.
            host.Workspace.SplitRightCommand.Execute(null);
            host.Workspace.OpenGraph();
            SettleTheDocuments(host);
            GraphDocumentViewModel document = host.Workspace.GraphDocument!;
            document.ViewState.Filter = new GraphFilter(false, true, true);
            _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
            SettleTheDocuments(host);
            Assert.True(host.Workspace.FocusDirectionalPane("horizontal", -1));
            SettleTheDocuments(host);
            string key = StableKey(Hub);
            Assert.False(document.Publication.ContainsNode(key));

            // The leaf pins Hub: its key written (Term 15) for a node the held
            // snapshot does not carry.
            Assert.True(host.Workspace.ReRootConnectionsOn(Hub));
            host.Settle();
            Assert.Equal(key, host.Workspace.GraphViewStateForTests.SelectedKey);
            ulong held = document.Publication.Generation;

            // A sort over the held snapshot: rows only, the key untouched.
            GraphTableSort other = document.Publication.AcceptedSort with { Ascending = !document.Publication.AcceptedSort.Ascending };
            int pairsBefore = document.CrossingsForTests["graph_snapshot"];
            _ = document.Request(new GraphRequest.Sort(other));
            SettleTheDocuments(host);
            Assert.Equal(other, document.Publication.AcceptedSort);
            Assert.Equal(held, document.Publication.Generation);
            Assert.Equal(pairsBefore, document.CrossingsForTests["graph_snapshot"]);
            Assert.Equal(key, host.Workspace.GraphViewStateForTests.SelectedKey);

            // The next PAIR — the same filter — judges it: cleared.
            _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
            SettleTheDocuments(host);
            Assert.False(document.Publication.ContainsNode(key));
            Assert.Null(host.Workspace.GraphViewStateForTests.SelectedKey);
        });
    }

    /// <summary>Terms 12 and 13 — codex post-implementation pass 2, IPC-12: a
    /// pin of the very note in view and a pop back onto the very root each
    /// advance the epoch and issue ONE audible load, superseding a load in
    /// flight; a same-path NOTE change stays the no-op it was.</summary>
    [Fact]
    public void PinningTheNoteInViewItselfAndPoppingBackOntoItEachLoadOnce()
    {
        using GraphVault vault = GraphVault.Copy("same-effective");
        PumpedDispatcher.Run(() =>
        {
            using var host = new Host(vault.Root, () => 1);
            host.ActivateLeaf();
            host.OpenNote(Hub);
            host.Settle();

            // Deeper's reload parked in flight; the pin of Hub itself makes it
            // foreign and loads once more.
            ParkedFetch parked = Park(host.Leaf);
            host.Workspace.ConnectionsDeeperCommand.Execute(null);
            Assert.True(parked.Reached.Wait(TimeSpan.FromSeconds(10)), "Deeper's reload never parked");
            int epoch = host.Leaf.RootEpoch;
            int loadsBefore = host.Loads;
            host.Clear();
            Assert.True(host.Workspace.ReRootConnectionsOn(Hub));
            parked.Gate.Set();
            host.Settle();
            parked.Dispose();
            Assert.False(parked.TimedOut, "Deeper's parked reload was to be held until its release, and its 30 s bound ran out first");
            Assert.Equal(Hub, host.Leaf.Pin);
            Assert.Equal(Hub, host.Leaf.Root);
            Assert.Equal([(null, Hub)], host.Leaf.BackStack);
            Assert.Equal(epoch + 1, host.Leaf.RootEpoch);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal([ReRooted(Hub), LineFor(host, Hub, 2)], host.RelayLines);

            // Back: the open of Hub is a no-op (the tab in view), the pop
            // restores FOLLOWING on the very root — the epoch and one load again.
            epoch = host.Leaf.RootEpoch;
            loadsBefore = host.Loads;
            host.Clear();
            Assert.True(host.Workspace.ConnectionsBack());
            host.Settle();
            Assert.Null(host.Leaf.Pin);
            Assert.Equal(Hub, host.Leaf.Root);
            Assert.Empty(host.Leaf.BackStack);
            Assert.Equal(epoch + 1, host.Leaf.RootEpoch);
            Assert.Equal(1, host.Loads - loadsBefore);
            Assert.Equal([ReRooted(Hub), LineFor(host, Hub, 2)], host.RelayLines);

            // A same-path note change: no epoch, no load.
            epoch = host.Leaf.RootEpoch;
            loadsBefore = host.Loads;
            host.OpenNote(Hub);
            host.Settle();
            Assert.Equal(epoch, host.Leaf.RootEpoch);
            Assert.Equal(0, host.Loads - loadsBefore);
        });
    }
}
