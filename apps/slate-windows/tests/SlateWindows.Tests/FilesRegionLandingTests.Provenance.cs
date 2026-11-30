// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-40 (#1669): every publication of the Files tree keeps the rows
/// it did not change whatever holds the selection, and a list's selection (a
/// dual-pane row, a filter result) keeps its provenance across publications.
/// A list that stops showing the selection hands it to the tree.
/// </summary>
public sealed partial class FilesRegionLandingTests
{
    // ---- Case 1: the tree's rows and a list's selection -------------------

    /// <summary>A1: the dual pane's row holds the selection while the keys
    /// are on the tree's own selected folder, open in the tree. Two
    /// publications for changes elsewhere keep every row's container and
    /// element, the dual pane's row as the selection, the folder as the
    /// tree's, and the keys where they are. Main replaced the tree and moved
    /// the selection, and the keys, onto the tree's row of the list's
    /// path.</summary>
    [Fact]
    public void APublicationKeepsTheTreesRowsWhileADualPaneRowIsSelected() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        ExpandAndList(host, docs);
        SelectAndLand(host, docs);
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
        KeysBackToTheTree(host, docs);

        AssertAListSelectionHoldsThroughTwoPublications(host, opened, listRow, docs, host.ElementWithId<ListBox>("SidebarDualPane"), "z.md", "y.md");
    });

    /// <summary>A2: the same with the folder collapsed, the dual pane's usual
    /// use. Main dropped the selection at the first publication, while the
    /// dual pane still showed the row selected.</summary>
    [Fact]
    public void ADualPaneSelectionWhoseFolderTheTreeHasNotListedSurvivesAPublication() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        SelectAndLand(host, docs);
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
        KeysBackToTheTree(host, docs);
        Assert.False(docs.IsExpanded, "premise: the folder is open");

        AssertAListSelectionHoldsThroughTwoPublications(host, opened, listRow, docs, host.ElementWithId<ListBox>("SidebarDualPane"), "z.md", "y.md");
    });

    /// <summary>The spec's P3 and P11 (synthetic: a seam takes the row out of
    /// its list, a state the reader's own clear routes no longer leave): a
    /// list row no list shows holds the selection, the tree shows a row of
    /// its path, and the keys are on the tree's own selected row. Publications
    /// never move that selection onto the tree, so the keys stay. Main
    /// re-bound it and moved the keys.</summary>
    [Fact]
    public void APublicationNeverMovesAListRowNoListShowsOntoTheTree() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha.md", DateTime.Now), ("c.md", DateTime.Now), ("m.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel c = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
        SelectAndLand(host, c);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "alpha.md");
        Assert.True(host.Sidebar.DualPaneFiles.Remove(listRow), "premise: the seam did not take the row out of its list");
        PumpedDispatcher.Drain();
        KeysBackToTheTree(host, c);

        AssertAListSelectionHoldsThroughTwoPublications(host, opened, listRow, c, list: null, "z.md", "y.md");
    });

    /// <summary>A6's tree half: with the filter on, the tree is hidden and a
    /// result holds the selection. Publications keep the hidden tree's nodes
    /// and its own selected row, and never make the selection a tree row.
    /// Main replaced the tree and re-bound the selection onto it, moving the
    /// tree's selection off the reader's row.</summary>
    [Fact]
    public void APublicationUnderAnActiveFilterKeepsTheHiddenTreeAndItsOwnRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha.md", DateTime.Now), ("alpha two.md", DateTime.Now), ("c.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel c = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
        SelectAndLand(host, c);
        FilterFor(host, "alpha", 2);
        _ = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha.md");
        FileTreeNodeViewModel[] nodes = [.. EveryRow(host.Sidebar.RootNodes)];
        ResetLog(host, opened);

        int publication = 0;
        foreach (string path in new[] { "z.md", "y.md" })
        {
            publication++;
            RewriteOutsideSlate(host, path, DateTime.Now);
            RescanAndRefresh(host);
            Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted), "the filter never ran again");
            Settle(host);
            FileTreeNodeViewModel[] now = [.. EveryRow(host.Sidebar.RootNodes)];
            Assert.True(
                now.Length == nodes.Length && now.Zip(nodes).All(pair => ReferenceEquals(pair.First, pair.Second)),
                $"publication {publication}: the hidden tree's nodes were replaced");
            Assert.True(c.IsSelected, $"publication {publication}: the tree's own row let go of its selection");
            Assert.DoesNotContain(now, node => ReferenceEquals(node, host.Sidebar.SelectedNode));
            AssertNothingOpenedOrSaid(host, opened, $"publication {publication}");
        }
    });

    /// <summary>A5: the tree's own selected row, with the keys on it, is
    /// deleted outside Slate while a dual-pane row holds the selection. The
    /// keys land on its nearest survivor, c.md's held container, unselected,
    /// in one focus change; the dual pane's row stays the selection. Main
    /// re-bound the list's path onto the tree and the keys followed it.</summary>
    [Fact]
    public void TheTreesOwnRowRemovedBesideAListSelectionLandsTheKeysOnItsNearestSurvivor() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel b = host.Sidebar.RootNodes.Single(node => node.Path == "b.md");
        SelectAndLand(host, b);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "z.md");
        KeysBackToTheTree(host, b);
        FileTreeNodeViewModel c = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
        TreeViewItem survivor = ContainerOf(host, c);
        Held held = HoldRows(host);
        ResetLog(host, opened);

        File.Delete(Path.Combine(host.Root, "b.md"));
        RescanAndRefresh(host);

        AssertKeysOnUnselected(c);
        Assert.Same(survivor, Keyboard.FocusedElement);
        Assert.Same(survivor, Assert.Single(host.FocusChanges));
        Assert.Same(listRow, host.Sidebar.SelectedNode);
        Assert.Null(host.Tree.SelectedItem);
        Assert.DoesNotContain(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        AssertRowsKept(host, held, "the removal", "b.md");
        AssertNothingOpenedOrSaid(host, opened, "the removal");

        ResetLog(host, opened);
        RewriteOutsideSlate(host, "y.md", DateTime.Now);
        RescanAndRefresh(host);
        Assert.Empty(host.FocusChanges);
        AssertKeysOnUnselected(c);
        Assert.Same(listRow, host.Sidebar.SelectedNode);
        AssertNothingOpenedOrSaid(host, opened, "the second publication");
    });

    /// <summary>A7, Codex round 3's high on WB-6: a dual-pane row holds the
    /// selection; the first publication changes nothing near the tree's own
    /// selected row, and the second rewrites that row newest, so the sort
    /// would move it. It stays, selected, with its container and the keys:
    /// WPF selects no first row and nothing opens. Main's first publication
    /// re-bound the selection, so the second moved the tree's former
    /// row.</summary>
    [Fact]
    public void TwoPublicationsBesideAListSelectionKeepTheTreesOwnRowWhereTheSortWouldMoveIt() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("d.md", DateTime.Today.AddMinutes(4)), ("c.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("a.md", DateTime.Today.AddMinutes(1)), ("z.md", DateTime.Today.AddMinutes(-30)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel b = host.Sidebar.RootNodes.Single(node => node.Path == "b.md");
        SelectAndLand(host, b);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "d.md");
        KeysBackToTheTree(host, b);
        TreeViewItem container = ContainerOf(host, b);
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "z.md", DateTime.Today.AddMinutes(-20));
        RescanAndRefresh(host);
        Assert.True(b.IsSelected, "publication 1: the tree's own row let go of its selection");
        RewriteOutsideSlate(host, "b.md", DateTime.Today.AddMinutes(9));
        RescanAndRefresh(host);

        Assert.Equal("b.md", host.Sidebar.RootNodes[0].Path);
        Assert.Same(b, host.Sidebar.RootNodes[0]);
        Assert.Same(container, ContainerOf(host, b));
        Assert.Same(b, host.Tree.SelectedItem);
        Assert.True(container.IsSelected, "the tree's own row's container is not selected");
        Assert.Same(listRow, host.Sidebar.SelectedNode);
        Assert.Same(b, FocusedNode());
        Assert.Empty(host.FocusChanges);
        AssertNothingOpenedOrSaid(host, opened, "the two publications");
    });

    /// <summary>The tree's own row (a note under date groups) is rebuilt under
    /// another group with the keys on it, while a dual-pane row holds the
    /// selection: the keys land on its rebuilt row, unselected (the owner's A,
    /// 2026-11-29: "Leave it unselected"), and the list's row stays the
    /// selection. Main re-bound the list's path onto the tree.</summary>
    [Fact]
    public void TheTreesOwnRowRebuiltBesideAListSelectionLandsTheKeysOnItsRebuiltRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("t.md", DateTime.Today.AddMinutes(1)), ("n.md", DaysBack(60)), ("o.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel n = RowIn(GroupHeader(host, "Older"), "n.md");
        SelectAndLand(host, n);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "t.md");
        KeysBackToTheTree(host, n);
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "n.md", DateTime.Now);
        RescanAndRefresh(host);

        FileTreeNodeViewModel rebuilt = RowIn(GroupHeader(host, "Today"), "n.md");
        AssertKeysOnUnselected(rebuilt);
        Assert.Same(ContainerOf(host, rebuilt), Assert.Single(host.FocusChanges));
        Assert.Same(listRow, host.Sidebar.SelectedNode);
        Assert.DoesNotContain(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        AssertNothingOpenedOrSaid(host, opened, "the rebuild");

        ResetLog(host, opened);
        RewriteOutsideSlate(host, "o.md", DaysBack(62));
        RescanAndRefresh(host);
        Assert.Empty(host.FocusChanges);
        AssertKeysOnUnselected(rebuilt);
        AssertNothingOpenedOrSaid(host, opened, "the second publication");
    });

    /// <summary>D2 (c): a list's row whose file is gone lets go of the
    /// selection, judged from the file itself, whether or not the tree has
    /// listed its folder; one whose file is there stays. The tree keeps its
    /// rows and its own row, and the keys stay. Main replaced the tree,
    /// dropped the folder's own selection and moved the keys, and dropped a
    /// selection whose file was there when the tree had not listed it.</summary>
    [Theory]
    [InlineData("open, gone")]
    [InlineData("collapsed, gone")]
    [InlineData("collapsed, there")]
    public void AListRowWhoseFileIsGoneLetsGoOfTheSelection(string arm) => RunSta(() =>
    {
        bool open = arm.StartsWith("open", StringComparison.Ordinal);
        bool gone = arm.EndsWith("gone", StringComparison.Ordinal);
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        if (open)
        {
            ExpandAndList(host, docs);
        }

        SelectAndLand(host, docs);
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
        KeysBackToTheTree(host, docs);
        Held held = HoldRows(host);
        ResetLog(host, opened);

        if (gone)
        {
            File.Delete(Path.Combine(host.Root, "docs", "a.md"));
        }
        else
        {
            RewriteOutsideSlate(host, "docs/b.md", DateTime.Now);
        }

        RescanAndRefresh(host);

        if (gone)
        {
            Assert.True(host.Sidebar.SelectedNode is null, $"{arm}: the selection still names {host.Sidebar.SelectedNode?.Path}");
        }
        else
        {
            Assert.Same(listRow, host.Sidebar.SelectedNode);
        }

        Assert.Same(docs, host.Tree.SelectedItem);
        Assert.True(ContainerOf(host, docs).IsSelected, $"{arm}: the folder's row is not selected");
        Assert.Same(docs, FocusedNode());
        Assert.Empty(host.FocusChanges);
        AssertRowsKept(host, held, arm, "docs/a.md");
        AssertNothingOpenedOrSaid(host, opened, arm);
    });

    /// <summary>D7: the reader clears the filter (the field emptied, Escape in
    /// the field, or Clear filter, which the button and the palette run) after
    /// picking a result, as picked or after the list rebuilt it (a refresh
    /// under the filter, more typing). The picked note's tree row takes the
    /// selection on both halves, silently (the owner's C, 2026-11-29: "The row
    /// you picked"); later publications move nothing. Main left the selection
    /// on the cleared result while the tree showed its own earlier row
    /// selected.</summary>
    [Theory]
    [InlineData("emptied", "picked")]
    [InlineData("escape", "picked")]
    [InlineData("clear filter", "picked")]
    [InlineData("clear filter", "refreshed")]
    [InlineData("clear filter", "typed")]
    public void ClearingTheFilterHandsThePickedResultToTheTree(string route, string history) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha.md", DateTime.Now), ("alpha two.md", DateTime.Now), ("c.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel c = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
        SelectAndLand(host, c);
        FilterFor(host, "alpha", 2);
        _ = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha.md");
        if (history == "refreshed")
        {
            RewriteOutsideSlate(host, "z.md", DateTime.Now);
            RescanAndRefresh(host);
            Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted), "the filter never ran again");
        }
        else if (history == "typed")
        {
            host.Sidebar.FilterText = "alph";
            Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 2), "the filter never ran again");
        }

        Settle(host);
        Assert.True(host.FilterField.Focus(), "premise: the filter field did not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        switch (route)
        {
            case "emptied":
                host.Sidebar.FilterText = string.Empty;
                break;
            case "escape":
                host.Press(Key.Escape);
                break;
            default:
                host.Sidebar.ClearFilterCommand.Execute(null);
                break;
        }

        Settle(host);
        Assert.False(host.Sidebar.IsFilterActive, "premise: the filter is still on");
        FileTreeNodeViewModel alpha = host.Sidebar.RootNodes.Single(node => node.Path == "alpha.md");
        Assert.True(ReferenceEquals(alpha, host.Sidebar.SelectedNode), $"{route}, {history}: the selection is {host.Sidebar.SelectedNode?.Path}, not the tree's alpha.md row");
        Assert.True(alpha.IsSelected, "the tree's alpha.md row does not hold the tree's selection");
        Assert.False(c.IsSelected, "the tree's earlier row kept its selection");
        Assert.Same(alpha, host.Tree.SelectedItem);
        Assert.Empty(host.FocusChanges);
        AssertNothingOpenedOrSaid(host, opened, "the clear");
        Assert.Contains(host.Announced, item => item is A11yEvent.SidebarFilterCleared);

        foreach (string path in new[] { "z.md", "y.md" })
        {
            ResetLog(host, opened);
            RewriteOutsideSlate(host, path, DateTime.Now);
            RescanAndRefresh(host);
            Assert.Same(alpha, host.Sidebar.SelectedNode);
            Assert.Empty(host.FocusChanges);
            AssertNothingOpenedOrSaid(host, opened, $"the publication for {path}");
        }
    });

    /// <summary>D7's second step: the picked result is in a folder the tree
    /// does not show open (never listed, or listed and then collapsed: a
    /// hidden row does not count), so the tree's own selected row takes both
    /// halves, and the File actions act on the row the tree shows selected.
    /// Main left the selection on the cleared result.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearingTheFilterWhenTheTreeHasNotListedThePickedFileKeepsTheTreesRow(bool listedThenCollapsed) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/alpha.md", DateTime.Now), ("c.md", DateTime.Now), ("m.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        if (listedThenCollapsed)
        {
            FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
            ExpandAndList(host, docs);
            docs.IsExpanded = false;
            Settle(host);
        }

        FileTreeNodeViewModel c = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
        SelectAndLand(host, c);
        FilterFor(host, "alpha", 1);
        _ = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "docs/alpha.md");
        ResetLog(host, opened);

        host.Sidebar.ClearFilterCommand.Execute(null);
        Settle(host);

        Assert.Same(c, host.Sidebar.SelectedNode);
        Assert.True(c.IsSelected, "the tree's own row let go of its selection");
        Assert.Same(c, host.Tree.SelectedItem);
        Assert.Equal("c.md", host.Sidebar.MutationName);
        Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        AssertNothingOpenedOrSaid(host, opened, "the clear");
    });

    /// <summary>D7 for the dual pane: turning it off while its row holds the
    /// selection hands the selection to the tree's row of the same path when
    /// the tree shows it, else to the tree's own selected row (the folder),
    /// on both halves, silently. Main left the selection on the hidden list's
    /// row.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TurningTheDualPaneOffHandsItsRowToTheTree(bool folderOpen) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        if (folderOpen)
        {
            ExpandAndList(host, docs);
        }

        SelectAndLand(host, docs);
        _ = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
        ResetLog(host, opened);

        host.Sidebar.IsDualPaneEnabled = false;
        Settle(host);

        FileTreeNodeViewModel expected = folderOpen ? docs.Children.Single(node => node.Path == "docs/a.md") : docs;
        Assert.True(ReferenceEquals(expected, host.Sidebar.SelectedNode), $"the selection is {host.Sidebar.SelectedNode?.Path}, not the tree's {expected.Path}");
        Assert.True(expected.IsSelected, "the tree's row does not hold the tree's selection");
        Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        AssertNothingOpenedOrSaid(host, opened, "the dual pane turned off");
    });

    /// <summary>Major 1 of the red team: a filter result picked, then a
    /// Reveal in File Tree of the same note under the filter. The Reveal's
    /// own clear runs no D7, so its seat selects the row through the setter:
    /// the filter cleared, one focus change to the row, the note opened once
    /// and "Selected: alpha.md" said once.</summary>
    [Fact]
    public void ARevealOfThePickedResultUnderTheFilterOpensItAndSaysItOnce() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha.md", DateTime.Now), ("c.md", DateTime.Now), ("m.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel c = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
        SelectAndLand(host, c);
        FilterFor(host, "alpha", 1);
        _ = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha.md");
        Assert.True(host.FilterField.Focus(), "premise: the filter field did not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        host.Sidebar.SelectPathFromSurface("alpha.md");
        Settle(host);

        FileTreeNodeViewModel alpha = host.Sidebar.RootNodes.Single(node => node.Path == "alpha.md");
        Assert.False(host.Sidebar.IsFilterActive, "the Reveal did not clear the filter");
        Assert.Same(alpha, host.Sidebar.SelectedNode);
        Assert.Same(ContainerOf(host, alpha), Keyboard.FocusedElement);
        Assert.Same(ContainerOf(host, alpha), Assert.Single(host.FocusChanges));
        Assert.Equal(["alpha.md"], opened);
        Assert.Single(host.Announced, item => item is A11yEvent.RowSelected);
    });

    /// <summary>D2 (c) with Slate's own rename: the dual pane's row, in a
    /// folder the tree has not opened, renamed through the File actions. The
    /// selection lets go of the retired path, as main's failed re-bind did;
    /// kept, it would point every File action at a file that no longer
    /// exists.</summary>
    [Fact]
    public void ADualPaneRenameWithItsFolderCollapsedLeavesNoSelectionOnTheOldPath() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        SelectAndLand(host, docs);
        _ = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
        ResetLog(host, opened);

        host.Sidebar.MutationName = "aa.md";
        Assert.True(host.Sidebar.TryRenameSelected(), "premise: the rename did not run");
        Settle(host);

        Assert.True(File.Exists(Path.Combine(host.Root, "docs", "aa.md")), "premise: the rename did not land");
        Assert.True(host.Sidebar.SelectedNode?.Path != "docs/a.md", "the selection still names the renamed file's old path");
        Assert.False(host.Sidebar.RenameCommand.CanExecute(null) && host.Sidebar.SelectedNode?.Path == "docs/a.md", "Rename still acts on the old path");
        Assert.Empty(opened);
    });

    /// <summary>D2 (c) with Slate's own move: the dual pane's row moved
    /// through Move To. Into a folder the tree has opened, the named
    /// successor seats on both halves (CB-39's slot); into one it has not,
    /// the selection lets go of the retired path.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADualPaneMoveWithItsFolderCollapsedLeavesNoSelectionOnTheOldPath(bool targetOpen) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("other/x.md", DateTime.Now), ("m.md", DateTime.Now));
        host.Initialize();
        host.Sidebar.IsDualPaneEnabled = true;
        if (targetOpen)
        {
            ExpandAndList(host, host.Sidebar.RootNodes.Single(node => node.Path == "other"));
        }

        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        SelectAndLand(host, docs);
        _ = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");

        host.Sidebar.MoveToCommand.Execute(null);
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.MoveToCompletion);
        Settle(host);
        var picker = Assert.IsType<SlateWindows.FileManagement.MoveToPickerViewModel>(host.Sidebar.MoveToSheet);
        Assert.True(PumpedDispatcher.PumpUntil(() => picker.IsReady, TimeSpan.FromSeconds(30)), "premise: the picker did not load its folders");
        picker.ActivateCommand.Execute(picker.Rows.Single(row => row.Destination == "other"));
        Settle(host);

        Assert.True(File.Exists(Path.Combine(host.Root, "other", "a.md")), "premise: the move did not land");
        if (targetOpen)
        {
            Assert.Equal("other/a.md", host.Sidebar.SelectedNode?.Path);
            Assert.True(host.Sidebar.SelectedNode!.IsSelected, "the moved row's node does not hold the tree's selection");
            Assert.Contains(EveryRow(host.Sidebar.RootNodes), node => ReferenceEquals(node, host.Sidebar.SelectedNode));
        }
        else
        {
            Assert.True(host.Sidebar.SelectedNode?.Path != "docs/a.md", "the selection still names the moved file's old path");
        }
    });

    // ---- helpers --------------------------------------------------------

    private sealed record Held(Dictionary<string, TreeViewItem> Containers, Dictionary<string, AutomationPeer> Peers, AutomationPeer Tree);

    private static List<string> TrackOpens(Host host)
    {
        var opened = new List<string>();
        host.Sidebar.OpenTargetRequested += (_, request) => opened.Add(request.Path);
        return opened;
    }

    /// <summary>The reader selects <paramref name="row"/> and the tree's
    /// landing puts the keys on it.</summary>
    private static void SelectAndLand(Host host, FileTreeNodeViewModel row)
    {
        host.Sidebar.SelectedNode = row;
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();
        Assert.True(host.Shell.LandOnFilesTree());
        PumpedDispatcher.Drain();
        Assert.Same(row, FocusedNode());
    }

    /// <summary>The reader picks <paramref name="path"/> in a list, through the
    /// list's own selection, so the window's handler sets the sidebar's
    /// selection.</summary>
    private static FileTreeNodeViewModel PickInList(Host host, string listId, IList<FileTreeNodeViewModel> rows, string path)
    {
        Assert.True(PumpedDispatcher.PumpUntil(() => rows.Any(row => row.Path == path)), $"premise: the list never listed {path}");
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();
        ListBox list = host.ElementWithId<ListBox>(listId);
        FileTreeNodeViewModel picked = rows.Single(row => row.Path == path);
        list.SelectedItem = picked;
        PumpedDispatcher.Drain();
        Assert.Same(picked, host.Sidebar.SelectedNode);
        return picked;
    }

    /// <summary>The keys come back to the tree, through its own landing, onto
    /// its selected row <paramref name="expected"/>.</summary>
    private static void KeysBackToTheTree(Host host, FileTreeNodeViewModel expected)
    {
        Assert.True(host.Shell.LandOnFilesTree());
        PumpedDispatcher.Drain();
        Assert.Same(expected, FocusedNode());
    }

    private static void FilterFor(Host host, string query, int results)
    {
        host.Sidebar.FilterText = query;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == results),
            $"premise: the filter did not list {results} results");
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();
    }

    private static void ResetLog(Host host, List<string> opened)
    {
        host.ForgetFocusChanges();
        host.Announced.Clear();
        opened.Clear();
    }

    private static Held HoldRows(Host host)
    {
        AutomationPeer tree = TreePeer(host);
        return new Held(ShownRowContainers(host), ShownRowElements(tree), tree);
    }

    private static void AssertRowsKept(Host host, Held held, string step, params string[] except)
    {
        Dictionary<string, AutomationPeer> peers = ShownRowElements(held.Tree);
        Dictionary<string, TreeViewItem> containers = ShownRowContainers(host);
        foreach ((string key, AutomationPeer peer) in held.Peers.Where(pair => !except.Contains(pair.Key)))
        {
            Assert.True(peers.TryGetValue(key, out AutomationPeer? now) && ReferenceEquals(now, peer), $"{step}: {key}'s row has a new element");
        }

        foreach ((string key, TreeViewItem container) in held.Containers.Where(pair => !except.Contains(pair.Key)))
        {
            Assert.True(containers.TryGetValue(key, out TreeViewItem? now) && ReferenceEquals(now, container), $"{step}: {key}'s row has a new container");
        }
    }

    private static void AssertNothingOpenedOrSaid(Host host, List<string> opened, string step)
    {
        Assert.True(opened.Count == 0, $"{step}: opened {string.Join(", ", opened)}");
        Assert.True(
            !host.Announced.Any(item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected),
            $"{step}: a selection was said: {string.Join(" | ", host.Announced.Select(item => item.GetType().Name))}");
    }

    /// <summary>Two publications for changes elsewhere (<paramref name="rewrites"/>)
    /// while <paramref name="listRow"/> holds the selection and the keys are on
    /// the tree's own selected row <paramref name="treeRow"/>: every row kept,
    /// the selection still the list's own row, the tree's selection and the
    /// keys unmoved, nothing opened or said, and no intent taken.</summary>
    private static void AssertAListSelectionHoldsThroughTwoPublications(
        Host host,
        List<string> opened,
        FileTreeNodeViewModel listRow,
        FileTreeNodeViewModel treeRow,
        ListBox? list,
        params string[] rewrites)
    {
        Held held = HoldRows(host);
        long intent = host.Sidebar.NewestIntent;
        ResetLog(host, opened);
        int publication = 0;
        foreach (string path in rewrites)
        {
            publication++;
            string step = $"publication {publication}";
            RewriteOutsideSlate(host, path, DateTime.Now);
            RescanAndRefresh(host);

            AssertRowsKept(host, held, step);
            Assert.True(
                ReferenceEquals(listRow, host.Sidebar.SelectedNode),
                $"{step}: the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the list's own row");
            Assert.Same(treeRow, host.Tree.SelectedItem);
            Assert.True(ContainerOf(host, treeRow).IsSelected, $"{step}: the tree's own row's container is not selected");
            Assert.Same(treeRow, Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected));
            if (list is not null)
            {
                Assert.Same(listRow, list.SelectedItem);
            }

            Assert.Same(treeRow, FocusedNode());
            Assert.True(host.FocusChanges.Count == 0, $"{step}: the keys moved: {string.Join(" -> ", host.FocusChanges)}");
            AssertNothingOpenedOrSaid(host, opened, step);
            Assert.Equal(intent, host.Sidebar.NewestIntent);
        }
    }
}
