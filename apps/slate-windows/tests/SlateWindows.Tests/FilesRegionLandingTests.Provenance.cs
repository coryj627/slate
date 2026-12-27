// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-40 (#1669): every publication of the Files tree keeps the rows
/// it did not change whatever holds the selection, a list's selection (a
/// dual-pane row, a filter result) keeps its provenance across publications,
/// and the row the keys are on is followed: moved, rebuilt or gone, the keys
/// land on it, its rebuilt row or its nearest survivor, in one focus change,
/// with nothing opened or said. A list that stops showing the selection hands
/// it to the tree, and the filter's results list keeps its rows through a
/// re-run.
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

    /// <summary>Plan 47 CB-46 (#1955, 7287169201.1), as #2220 answers it: the
    /// reader selects a folder's "Loading…" row while the folder loads, the
    /// keys leave the tree, and the tree scrolls (a mouse wheel over it) until
    /// its recycling panel lets go of the folder's row. The folder's own load
    /// then replaces the "Loading…" row while no container shows the folder.
    /// The row lets go of the selection before it leaves, and the folder takes
    /// it silently, as it does with its row shown (#2220, the owner's answer
    /// of 2026-12-24): nothing opens and nothing is said, at the load or at the
    /// next publication. Shown again, the folder's row is selected, and the
    /// keys stay where the reader left them. Before #2220, WPF moved the
    /// selection off a folder's replaced row only from the folder's own
    /// container (<c>TreeViewItem.OnItemsChanged</c>), so the tree and the
    /// sidebar both kept the replaced row, which no list and no tree held,
    /// until the next publication let it go.</summary>
    [Fact]
    public void APlaceholderTheFoldersLoadReplacedWithItsRowScrolledOffSeatsTheFolderSilently() => RunSta(() =>
    {
        using var host = new Host();
        (string, DateTime)[] notes = [("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), .. Enumerable.Range(0, 150).Select(index => ($"r{index:D3}.md", DateTime.Now))];
        SeedNotes(host, notes);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        host.HoldTreeWork();
        docs.IsExpanded = true;
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();
        FileTreeNodeViewModel loading = Assert.Single(docs.Children);
        Assert.True(loading is { IsPlaceholder: true, Name: "Loading…" }, $"premise: docs shows {loading.Name}, not its Loading… row");

        // The reader's arrow or click: the row takes the keys and selects itself.
        Assert.True(ContainerOf(host, loading).Focus(), "premise: the Loading… row did not take the keys");
        PumpedDispatcher.Drain();
        Assert.True(ReferenceEquals(loading, host.Tree.SelectedItem), "premise: the Loading… row's focus did not select it in the tree");
        Assert.True(ReferenceEquals(loading, host.Sidebar.SelectedNode), "premise: the Loading… row's focus did not select it in the sidebar");

        // The keys leave the tree (a row with the keys is never recycled), and
        // the tree scrolls to its end, far past docs.
        Assert.True(host.Beside.Focus(), "premise: the keys did not leave the tree");
        ScrollViewer scroll = ShownShell.Descendants(host.Tree).OfType<ScrollViewer>().First();
        scroll.ScrollToBottom();
        Assert.True(PumpedDispatcher.PumpUntil(DocsRowRecycled), "premise: the scroll left docs' row its container");
        ResetLog(host, opened);

        host.ReleaseTreeWork();
        Assert.True(PumpedDispatcher.PumpUntil(() => docs.HasLoadedChildren), "premise: docs never listed its rows");
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.ChildExpansionCompletion);
        Assert.DoesNotContain(loading, EveryRow(host.Sidebar.RootNodes));
        AssertDocsHoldsTheSelection("the folder's load");
        AssertNothingOpenedOrSaid(host, opened, "the folder's load");

        host.Sidebar.Refresh();
        Settle(host);

        AssertDocsHoldsTheSelection("the publication");
        AssertNothingOpenedOrSaid(host, opened, "the publication");

        // The tree scrolls back: docs' row, realized again, is selected through
        // its node, and the window's echo meets the selection it already has.
        scroll.ScrollToTop();
        Assert.True(PumpedDispatcher.PumpUntil(DocsRowShown), "the scroll back never showed docs' row");
        PumpedDispatcher.Drain();
        Assert.True(ContainerOf(host, docs).IsSelected, "docs' row, shown again, is not selected");
        Assert.Same(docs, host.Tree.SelectedItem);
        AssertDocsHoldsTheSelection("the scroll back");
        Assert.Same(host.Beside, Keyboard.FocusedElement);
        AssertNothingOpenedOrSaid(host, opened, "the scroll back");

        void AssertDocsHoldsTheSelection(string step)
        {
            Assert.True(
                ReferenceEquals(docs, host.Sidebar.SelectedNode),
                $"{step}: the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not docs");
            Assert.Same(docs, Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected));
        }

        bool DocsRowRecycled()
        {
            host.Pane.UpdateLayout();
            return host.Tree.ItemContainerGenerator.ContainerFromItem(docs) is null;
        }

        bool DocsRowShown()
        {
            host.Pane.UpdateLayout();
            return host.Tree.ItemContainerGenerator.ContainerFromItem(docs) is TreeViewItem;
        }
    });

    /// <summary>D7: the reader clears the filter (the field emptied, the field
    /// left with only spaces, Escape in the field, or Clear filter, which the
    /// button and the palette run) after picking a result, as picked or after
    /// the list rebuilt it (a refresh under the filter, more typing). The
    /// picked note's tree row takes the selection on both halves, silently
    /// (the owner's C, 2026-11-29: "The row you picked"); later publications
    /// move nothing. Main left the selection on the cleared result while the
    /// tree showed its own earlier row selected.</summary>
    [Theory]
    [InlineData("emptied", "picked")]
    [InlineData("whitespace", "picked")]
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
            case "whitespace":
                // The red team's Minor 2: only spaces left in the field end the
                // filter too (the tree comes back), though the field is not
                // empty and no "Filter cleared." is said.
                host.Sidebar.FilterText = " ";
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
        if (route != "whitespace")
        {
            Assert.Contains(host.Announced, item => item is A11yEvent.SidebarFilterCleared);
        }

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
    /// halves of the selection. Plan 47 CB-46 (#1955): the File actions follow
    /// the keys, and a choice never moves to another file. alpha.md is picked
    /// with the keys on it, which then go to the filter field, so after the
    /// clear the choice stays on alpha.md, whose row no list shows: the name box
    /// names it, and Move to Trash is off with the palette's sentence until the
    /// keys land on a row. c.md is a file the reader did not choose.</summary>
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
        _ = PickByKeys(host, "SidebarFilterResults", host.Sidebar.FilterResults, "docs/alpha.md");
        Assert.True(host.FilterField.Focus(), "keyboard premise: the filter field could not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        host.Sidebar.ClearFilterCommand.Execute(null);
        Settle(host);

        Assert.Same(c, host.Sidebar.SelectedNode);
        Assert.True(c.IsSelected, "the tree's own row let go of its selection");
        Assert.Same(c, host.Tree.SelectedItem);
        Assert.Equal("alpha.md", host.Sidebar.MutationName);
        Assert.False(host.Sidebar.DeleteCommand.CanExecute(null), "Move to Trash is on for c.md, a file the reader did not choose");
        Assert.Equal(
            SlateWindows.Commands.SlateCommandRegistrar.UnavailableReason,
            SlateWindows.Commands.SlateCommandRegistrar.DisabledReason(
                Assert.IsType<VaultLifecycleViewModel>(host.Shell.DataContext),
                SlateWindows.Commands.ChordTable.Ids.DeleteEntry));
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
    /// exists. The row is picked with the keys (plan 47 CB-46, #1955), so the
    /// File actions take it, and the pane relists docs at the rename's
    /// publication (#2110), so they take the renamed file's row after.</summary>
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
        _ = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
        ResetLog(host, opened);

        host.Sidebar.MutationName = "aa.md";
        Assert.True(host.Sidebar.TryRenameSelected(), "premise: the rename did not run");
        Settle(host);

        Assert.True(File.Exists(Path.Combine(host.Root, "docs", "aa.md")), "premise: the rename did not land");
        AssertNoSelectionAndTheActionsTake(host, "docs/aa.md", "the rename");
        Assert.Empty(opened);
    });

    /// <summary>The sidebar selects nothing, and the keys are on the dual
    /// pane's row of <paramref name="path"/>, a file on disk, which the File
    /// actions take.</summary>
    private static void AssertNoSelectionAndTheActionsTake(Host host, string path, string step)
    {
        Assert.True(host.Sidebar.SelectedNode is null, $"{step}: the selection is {host.Sidebar.SelectedNode?.Path}, not nothing");
        Assert.True(File.Exists(Path.Combine(host.Root, path)), $"premise: {step} left no {path} on disk");
        FileTreeNodeViewModel row = host.Sidebar.DualPaneFiles.Single(file => file.Path == path);
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem { DataContext: FileTreeNodeViewModel keys } && ReferenceEquals(keys, row),
            $"{step}: the keys are on {Keyboard.FocusedElement}, not on the pane's {path}");
        Assert.Same(row, host.Sidebar.ActionRow);
    }

    /// <summary>D2 (c) with Slate's own move: the dual pane's row moved
    /// through Move To. Into a folder the tree has opened, the named
    /// successor seats on both halves (CB-39's slot); into one it has not,
    /// the selection lets go of the retired path, and the pane, relisted at
    /// the move's publication (#2110), lands the keys on the row that stayed.
    /// The row is picked with the keys (plan 47 CB-46, #1955), so Move To
    /// takes it.</summary>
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
        _ = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");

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
            AssertNoSelectionAndTheActionsTake(host, "docs/b.md", "the move");
        }
    });

    /// <summary>The diff red team's Minor 3 (b): D7 hands only a selection no
    /// list shows any more. A dual-pane row picked, then a filter typed and
    /// cleared: the dual pane still shows the row, so it stays the selection
    /// and the tree's own row stays as it was. A filter result picked, then
    /// the dual pane turned off under the filter: the results still show it,
    /// so it stays.</summary>
    [Theory]
    [InlineData("dual pane, filter cleared")]
    [InlineData("filter, dual pane turned off")]
    public void AListThatStillShowsTheSelectionKeepsIt(string arm) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("alpha.md", DateTime.Now), ("alpha two.md", DateTime.Now), ("c.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel treeRow;
        FileTreeNodeViewModel listRow;
        if (arm.StartsWith("dual pane", StringComparison.Ordinal))
        {
            treeRow = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
            SelectAndLand(host, treeRow);
            listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
            FilterFor(host, "alpha", 2);
            ResetLog(host, opened);
            host.Sidebar.ClearFilterCommand.Execute(null);
        }
        else
        {
            treeRow = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
            SelectAndLand(host, treeRow);
            FilterFor(host, "alpha", 2);
            listRow = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha.md");
            ResetLog(host, opened);
            host.Sidebar.IsDualPaneEnabled = false;
        }

        Settle(host);

        Assert.True(ReferenceEquals(listRow, host.Sidebar.SelectedNode), $"{arm}: the selection is {host.Sidebar.SelectedNode?.Path}, not the list's own row");
        Assert.Same(treeRow, Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected));
        AssertNothingOpenedOrSaid(host, opened, arm);
    });

    /// <summary>The diff red team's nit 3, measured: the keys on the tree's
    /// open docs row, a dual-pane row picked, and the dual pane turned off by
    /// a command run from elsewhere (as the palette runs it, the keys on
    /// another element). The palette's restore lands a Files row token through
    /// the tree's own landing (S4), which is the sidebar's selection, so the
    /// keys come back on the row the hand-off selected, docs/a.md, as Tab
    /// does after a filter clear (N2; the owner's C). Main brought them back
    /// to docs.</summary>
    [Fact]
    public void ARestoreAfterTheDualPaneTurnedOffLandsOnTheHandedRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        ExpandAndList(host, docs);
        SelectAndLand(host, docs);
        _ = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/a.md");
        KeysBackToTheTree(host, docs);
        TreeViewItem token = ContainerOf(host, docs);
        Assert.True(host.Above.Focus(), "premise: the stand-in for the palette did not take the keys");
        host.Sidebar.ToggleDualPaneCommand.Execute(null);
        Settle(host);
        ResetLog(host, opened);

        Assert.True(SelectorFocus.LandOnStop(token), "the restore landed nowhere");
        PumpedDispatcher.Drain();

        FileTreeNodeViewModel a = docs.Children.Single(node => node.Path == "docs/a.md");
        Assert.Same(a, host.Sidebar.SelectedNode);
        Assert.Same(a, FocusedNode());
        Assert.Same(ContainerOf(host, a), Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the restore");
    });

    /// <summary>The merge judge's Nit 2: the hand-off's second step, the
    /// tree's own selected row, is taken only when the tree shows it, as the
    /// first step's row is. The tree's own row is a.md, re-seated silently in
    /// the collapsed "Older" group (the owner's B, hidden); the reader picks
    /// the result pear.md, also in "Older", and clears the filter. Neither row
    /// is shown, so nothing is selected, on either half: the File actions act
    /// on nothing the reader cannot see, and when the reader opens "Older"
    /// later, a.md does not come back selected, open and say itself (the
    /// delta red team's Minor 3). Before, the hidden a.md took the selection
    /// again.</summary>
    [Fact]
    public void AHandOffNeverSeatsAHiddenTreeRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(4)), ("b.md", DateTime.Today.AddMinutes(3)), ("o.md", DaysBack(60)), ("pear.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        GroupHeader(host, "Older").IsExpanded = false;
        Settle(host);
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, RowIn(GroupHeader(host, "Today"), "a.md"));
        RewriteOutsideSlate(host, "a.md", DaysBack(62));
        RescanAndRefresh(host);
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        FileTreeNodeViewModel a = RowIn(older, "a.md");
        Assert.False(older.IsExpanded, "premise: the publication opened the collapsed group");
        Assert.True(a.IsSelected && ReferenceEquals(a, host.Sidebar.SelectedNode), "premise: a.md was not re-seated, hidden, as the tree's own row");
        FilterFor(host, "pear", 1);
        _ = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "pear.md");
        Assert.True(a.IsSelected, "premise: the pick took the tree's own row from a.md");
        ResetLog(host, opened);

        host.Sidebar.ClearFilterCommand.Execute(null);
        Settle(host);

        Assert.False(host.Sidebar.IsFilterActive, "premise: the filter is still on");
        Assert.False(GroupHeader(host, "Older").IsExpanded, "the hand-off opened the collapsed group");
        Assert.True(host.Sidebar.SelectedNode is null, $"the hand-off selected {host.Sidebar.SelectedNode?.Path}, which the tree does not show");
        Assert.False(a.IsSelected, "the hidden a.md still holds the tree's selection");
        AssertNothingOpenedOrSaid(host, opened, "the clear");

        GroupHeader(host, "Older").IsExpanded = true;
        Settle(host);

        Assert.True(host.Sidebar.SelectedNode is null, $"opening the group selected {host.Sidebar.SelectedNode?.Path}");
        Assert.DoesNotContain(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        AssertNothingOpenedOrSaid(host, opened, "opening the group");
    });

    /// <summary>The diff red team's Minor 3 (c): the refresh looks up the
    /// file of the list's row selected when it was asked for, and the reader
    /// picks another row before it publishes. The answer for the earlier row
    /// (its file deleted) never lets go of the newer one.</summary>
    [Fact]
    public void ALookupForAnEarlierListRowNeverLetsGoOfANewerOne() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel c = host.Sidebar.RootNodes.Single(node => node.Path == "c.md");
        SelectAndLand(host, c);
        host.Sidebar.IsDualPaneEnabled = true;
        _ = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "a.md");
        File.Delete(Path.Combine(host.Root, "a.md"));
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        host.HoldTreeWork();
        Task<ulong> refresh = host.Sidebar.RefreshForRescanAsync(reportCount: false, CancellationToken.None);
        FileTreeNodeViewModel newer = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "b.md");
        ResetLog(host, opened);
        host.ReleaseTreeWork();
        Assert.True(PumpedDispatcher.PumpUntil(() => refresh.IsCompleted), "the held refresh never published");
        Settle(host);

        Assert.True(ReferenceEquals(newer, host.Sidebar.SelectedNode), $"the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the newer list row b.md");
        Assert.DoesNotContain(host.Sidebar.RootNodes, node => node.Path == "a.md");
        AssertNothingOpenedOrSaid(host, opened, "the publication");
    });

    // ---- Case 2: the row the keys are on -----------------------------------

    /// <summary>B1: a removal landing leaves the keys on c.md, unselected;
    /// c.md is then deleted outside Slate. The keys land on its nearest
    /// survivor, d.md's held container, once; a third publication moves
    /// nothing. Main sent them to the tree's first row.</summary>
    [Fact]
    public void AReaderOnAnUnselectedRowLandsOnItsNearestSurvivor() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now), ("d.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "b.md"));
        File.Delete(Path.Combine(host.Root, "b.md"));
        RescanAndRefresh(host);
        AssertKeysOnUnselected(host.Sidebar.RootNodes.Single(node => node.Path == "c.md"));
        FileTreeNodeViewModel d = host.Sidebar.RootNodes.Single(node => node.Path == "d.md");
        TreeViewItem survivor = ContainerOf(host, d);
        ResetLog(host, opened);

        File.Delete(Path.Combine(host.Root, "c.md"));
        RescanAndRefresh(host);

        AssertKeysOnUnselected(d);
        Assert.Same(survivor, Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the second removal");

        ResetLog(host, opened);
        RewriteOutsideSlate(host, "z.md", DateTime.Now);
        RescanAndRefresh(host);
        Assert.Empty(host.FocusChanges);
        AssertKeysOnUnselected(d);
    });

    /// <summary>B2: the reader's unselected note moves to another date group
    /// outside Slate. The keys land on its rebuilt row, once, unselected; with
    /// that group collapsed, on the group's header. Main sent them to the
    /// first row.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AReaderOnAnUnselectedRowARebuildMovesLandsOnItsRebuiltRow(bool olderOpen) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(4)), ("b.md", DateTime.Today.AddMinutes(3)), ("c.md", DateTime.Today.AddMinutes(2)), ("d.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, RowIn(GroupHeader(host, "Today"), "b.md"));
        File.Delete(Path.Combine(host.Root, "b.md"));
        RescanAndRefresh(host);
        AssertKeysOnUnselected(RowIn(GroupHeader(host, "Today"), "c.md"));
        if (!olderOpen)
        {
            GroupHeader(host, "Older").IsExpanded = false;
            Settle(host);
            AssertKeysOnUnselected(RowIn(GroupHeader(host, "Today"), "c.md"));
        }

        ResetLog(host, opened);
        RewriteOutsideSlate(host, "c.md", DaysBack(61));
        RescanAndRefresh(host);

        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        FileTreeNodeViewModel landing = olderOpen ? RowIn(older, "c.md") : older;
        AssertKeysOnUnselected(landing);
        Assert.Same(ContainerOf(host, landing), Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the rebuild");
    });

    /// <summary>B3k: the sort moves the reader's unselected row out of the
    /// longest run of rows already in order. The keys' row anchors its level,
    /// so its container stays and the keys with it: no focus change. Main
    /// replaced its container and the keys fell to the first row.</summary>
    [Fact]
    public void AReaderOnAnUnselectedRowTheSortMovesKeepsTheKeysOnIt() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("e.md", DateTime.Today.AddMinutes(5)), ("d.md", DateTime.Today.AddMinutes(4)), ("c.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("a.md", DateTime.Today.AddMinutes(1)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "b.md"));
        File.Delete(Path.Combine(host.Root, "b.md"));
        RescanAndRefresh(host);
        FileTreeNodeViewModel a = host.Sidebar.RootNodes.Single(node => node.Path == "a.md");
        AssertKeysOnUnselected(a);
        TreeViewItem container = ContainerOf(host, a);
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "a.md", DateTime.Today.AddMinutes(4).AddSeconds(30));
        RescanAndRefresh(host);

        Assert.Equal(["e.md", "a.md", "d.md", "c.md"], host.Sidebar.RootNodes.Select(node => node.Path));
        Assert.Same(container, ContainerOf(host, a));
        AssertKeysOnUnselected(a);
        Assert.Empty(host.FocusChanges);
        AssertNothingOpenedOrSaid(host, opened, "the move");
    });

    /// <summary>B5 (a landing's state, set with the landing's own focus): the
    /// keys on d.md unselected while a.md is selected; d.md is deleted outside
    /// Slate. The keys land on e.md, d.md's nearest survivor, once; a.md stays
    /// selected. Main sent them to the selected row.</summary>
    [Fact]
    public void AReaderOnAnUnselectedRowBesideAKeptSelectionLandsOnItsNearestSurvivor() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now), ("d.md", DateTime.Now), ("e.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel a = host.Sidebar.RootNodes.Single(node => node.Path == "a.md");
        SelectAndLand(host, a);
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [host.Sidebar.RootNodes.Single(node => node.Path == "d.md")]), "premise: d.md did not take the keys");
        PumpedDispatcher.Drain();
        FileTreeNodeViewModel e = host.Sidebar.RootNodes.Single(node => node.Path == "e.md");
        TreeViewItem survivor = ContainerOf(host, e);
        ResetLog(host, opened);

        File.Delete(Path.Combine(host.Root, "d.md"));
        RescanAndRefresh(host);

        AssertKeysOnUnselected(e);
        Assert.Same(survivor, Assert.Single(host.FocusChanges));
        Assert.Same(a, host.Sidebar.SelectedNode);
        Assert.True(ContainerOf(host, a).IsSelected, "a.md let go of its selection");
        AssertNothingOpenedOrSaid(host, opened, "the removal");
    });

    /// <summary>B4, a guard: nothing selected, the tree's landing puts the
    /// keys on its first row; that row is deleted. The keys land on b.md,
    /// unselected, once (its nearest survivor, and the tree's own landing
    /// too).</summary>
    [Fact]
    public void ALandingOnTheFirstRowStillLandsWhenThatRowGoes() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        Assert.True(host.Shell.LandOnFilesTree());
        PumpedDispatcher.Drain();
        AssertKeysOnUnselected(host.Sidebar.RootNodes[0]);
        ResetLog(host, opened);

        File.Delete(Path.Combine(host.Root, "a.md"));
        RescanAndRefresh(host);

        FileTreeNodeViewModel b = host.Sidebar.RootNodes.Single(node => node.Path == "b.md");
        AssertKeysOnUnselected(b);
        Assert.Same(ContainerOf(host, b), Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the removal");
    });

    /// <summary>A guard for CB-39's order: in one publication the reader's
    /// unselected row is deleted, and (i) a Reveal asked in a whole-tree
    /// refresh's own turn seats at it, or (ii) a Duplicate of the row the
    /// keys are on (plan 47 CB-46, #1955), its publication held until that
    /// row's file is deleted, seats the copy, which takes the keys. One focus
    /// change, to
    /// the seated row: the reader's own landing finds the keys on a live row
    /// and lands nothing.</summary>
    [Theory]
    [InlineData("reveal")]
    [InlineData("duplicate")]
    public void ASeatOrASuccessorThatTookTheKeysWinsOverTheReadersLanding(string arm) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now), ("d.md", DateTime.Now), ("e.md", DateTime.Now), ("docs/n.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "a.md"));
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [host.Sidebar.RootNodes.Single(node => node.Path == "d.md")]), "premise: d.md did not take the keys");
        PumpedDispatcher.Drain();
        if (arm == "duplicate")
        {
            // Duplicate takes d.md, the row the keys are on, while its file is
            // there; its publication waits until the file is gone.
            host.HoldTreeWork();
            host.Sidebar.DuplicateCommand.Execute(null);
        }

        File.Delete(Path.Combine(host.Root, "d.md"));
        using (var scan = new CancelToken())
        {
            _ = host.Session.Rescan(scan);
        }

        ResetLog(host, opened);
        string seated;
        if (arm == "reveal")
        {
            host.Sidebar.SelectPathFromSurface("docs/n.md");
            host.Sidebar.Refresh();
            seated = "docs/n.md";
        }
        else
        {
            host.ReleaseTreeWork();
            seated = "d copy.md";
        }

        Settle(host);
        PumpedDispatcher.Drain();

        FileTreeNodeViewModel row = EveryRow(host.Sidebar.RootNodes).Single(node => node.Path == seated);
        Assert.DoesNotContain(host.Sidebar.RootNodes, node => node.Path == "d.md");
        Assert.Same(row, host.Sidebar.SelectedNode);
        Assert.Same(ContainerOf(host, row), Keyboard.FocusedElement);
        Assert.Same(ContainerOf(host, row), Assert.Single(host.FocusChanges));
    });

    /// <summary>B6 (the owner's B, 2026-11-29: "Follow the selected note"), a
    /// guard: the selected note moves to another date group while the keys
    /// are on another, unselected row. The re-seated note takes the keys,
    /// selected, in one focus change.</summary>
    [Fact]
    public void TheRebuiltSelectionTakesTheKeysFromAnUnselectedReader() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(4)), ("b.md", DateTime.Today.AddMinutes(3)), ("c.md", DateTime.Today.AddMinutes(2)), ("d.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel today = GroupHeader(host, "Today");
        SelectAndLand(host, RowIn(today, "a.md"));
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [today, RowIn(today, "c.md")]), "premise: c.md did not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "a.md", DaysBack(62));
        RescanAndRefresh(host);

        FileTreeNodeViewModel rebuilt = RowIn(GroupHeader(host, "Older"), "a.md");
        Assert.Same(rebuilt, host.Sidebar.SelectedNode);
        Assert.Same(ContainerOf(host, rebuilt), Keyboard.FocusedElement);
        Assert.Same(ContainerOf(host, rebuilt), Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the rebuild");
    });

    /// <summary>The red team's Minor 6: a selected row the sort moves past
    /// the keys' unselected row above it. The selected row is anchored first,
    /// so it keeps its container and its selection; the keys' row cannot keep
    /// the order, moves, and the keys land on it once. Anchoring the first
    /// reader row in published order would move the selected container, and
    /// WPF would select and open the first row.</summary>
    [Fact]
    public void ASelectedRowTheSortMovesPastTheKeysRowKeepsItsContainer() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("e.md", DateTime.Today.AddMinutes(5)), ("d.md", DateTime.Today.AddMinutes(4)), ("c.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("a.md", DateTime.Today.AddMinutes(1)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel b = host.Sidebar.RootNodes.Single(node => node.Path == "b.md");
        FileTreeNodeViewModel d = host.Sidebar.RootNodes.Single(node => node.Path == "d.md");
        SelectAndLand(host, b);
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [d]), "premise: d.md did not take the keys");
        PumpedDispatcher.Drain();
        TreeViewItem selected = ContainerOf(host, b);
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "b.md", DateTime.Today.AddMinutes(9));
        RescanAndRefresh(host);

        Assert.Equal(["b.md", "e.md", "d.md", "c.md", "a.md"], host.Sidebar.RootNodes.Select(node => node.Path));
        Assert.Same(selected, ContainerOf(host, b));
        Assert.True(selected.IsSelected, "the selected row's container is not selected");
        Assert.Same(b, host.Tree.SelectedItem);
        AssertKeysOnUnselected(d);
        Assert.Same(ContainerOf(host, d), Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the move");
    });

    /// <summary>The red team's Minor 3: in one publication the selected note
    /// moves to another date group and the keys' unselected row is deleted.
    /// The re-seated note is the publication's one landing: one focus change,
    /// to it, selected.</summary>
    [Fact]
    public void TheReseatedSelectionIsThePublicationsOneLanding() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(4)), ("b.md", DateTime.Today.AddMinutes(3)), ("c.md", DateTime.Today.AddMinutes(2)), ("d.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel today = GroupHeader(host, "Today");
        SelectAndLand(host, RowIn(today, "a.md"));
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [today, RowIn(today, "c.md")]), "premise: c.md did not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "a.md", DaysBack(62));
        File.Delete(Path.Combine(host.Root, "c.md"));
        RescanAndRefresh(host);

        FileTreeNodeViewModel rebuilt = RowIn(GroupHeader(host, "Older"), "a.md");
        Assert.Same(rebuilt, host.Sidebar.SelectedNode);
        Assert.Same(ContainerOf(host, rebuilt), Keyboard.FocusedElement);
        Assert.Same(ContainerOf(host, rebuilt), Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the publication");
    });

    /// <summary>The diff red team's Minor 1: the same publication with
    /// "Older" collapsed. The re-seated note is hidden there, so it is no
    /// landing (D4 (d) 1 holds "when the tree shows it"): the keys' own row
    /// lands them, on its nearest survivor when it was deleted, on its rebuilt
    /// row when it moved to another group, unselected, in one focus change.
    /// The re-seated note still holds the selection, and "Older" stays
    /// collapsed. Before the fix the keys went to the "Older" header.</summary>
    [Theory]
    [InlineData("deleted")]
    [InlineData("rebuilt")]
    public void AReseatHiddenInACollapsedGroupLeavesTheLandingToTheKeysRow(string arm) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(4)), ("b.md", DateTime.Today.AddMinutes(3)), ("c.md", DateTime.Today.AddMinutes(2)), ("d.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        GroupHeader(host, "Older").IsExpanded = false;
        Settle(host);
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel today = GroupHeader(host, "Today");
        SelectAndLand(host, RowIn(today, "a.md"));
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [today, RowIn(today, "c.md")]), "premise: c.md did not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "a.md", DaysBack(62));
        if (arm == "deleted")
        {
            File.Delete(Path.Combine(host.Root, "c.md"));
        }
        else
        {
            RewriteOutsideSlate(host, "c.md", DaysBack(3));
        }

        RescanAndRefresh(host);

        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        Assert.False(older.IsExpanded, "the publication opened the collapsed group");
        Assert.Same(RowIn(older, "a.md"), host.Sidebar.SelectedNode);
        FileTreeNodeViewModel landing = arm == "deleted"
            ? RowIn(GroupHeader(host, "Today"), "d.md")
            : RowIn(GroupHeader(host, "Previous 7 days"), "c.md");
        AssertKeysOnUnselected(landing);
        Assert.Same(ContainerOf(host, landing), Assert.Single(host.FocusChanges));
        AssertNothingOpenedOrSaid(host, opened, "the publication");
    });

    /// <summary>The diff red team's Minor 3 (a): the selected row and the
    /// keys' unselected row deleted in one publication (B5's state). The keys
    /// land on their own row's nearest survivor, e.md, not the selection's
    /// (b.md), unselected, in one focus change; nothing is selected.</summary>
    [Fact]
    public void TheSelectedRowAndTheKeysRowGoneTogetherLandOnTheKeysRowsSurvivor() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now), ("d.md", DateTime.Now), ("e.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "a.md"));
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [host.Sidebar.RootNodes.Single(node => node.Path == "d.md")]), "premise: d.md did not take the keys");
        PumpedDispatcher.Drain();
        FileTreeNodeViewModel e = host.Sidebar.RootNodes.Single(node => node.Path == "e.md");
        TreeViewItem survivor = ContainerOf(host, e);
        ResetLog(host, opened);

        File.Delete(Path.Combine(host.Root, "a.md"));
        File.Delete(Path.Combine(host.Root, "d.md"));
        RescanAndRefresh(host);

        AssertKeysOnUnselected(e);
        Assert.Same(survivor, Assert.Single(host.FocusChanges));
        AssertNothingSelected(host);
        AssertNothingOpenedOrSaid(host, opened, "the removal");
    });

    // ---- D9: the results list keeps its rows --------------------------------

    /// <summary>The filter on, the reader's result selected with the keys on
    /// it; two publications each add a matching note, so the filter re-runs.
    /// Every result that stays keeps its row and container, the reader's
    /// result stays selected with the keys, and nothing is said again. Main
    /// rebuilt every row, dropped the selection and re-landed the
    /// keys.</summary>
    [Fact]
    public void AFilterReRunKeepsEveryResultRowAndTheSelectedResult() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha.md", DateTime.Now), ("alpha two.md", DateTime.Now), ("c.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "c.md"));
        FilterFor(host, "alpha", 2);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha.md");
        Assert.True(SelectorFocus.FocusItem(list, result), "premise: the result did not take the keys");
        PumpedDispatcher.Drain();
        FileTreeNodeViewModel other = host.Sidebar.FilterResults.Single(node => node.Path == "alpha two.md");
        var containers = new Dictionary<FileTreeNodeViewModel, object>(ReferenceEqualityComparer.Instance)
        {
            [result] = list.ItemContainerGenerator.ContainerFromItem(result),
            [other] = list.ItemContainerGenerator.ContainerFromItem(other),
        };
        ResetLog(host, opened);

        for (int publication = 1; publication <= 2; publication++)
        {
            int expected = 2 + publication;
            long otherModified = other.Summary!.MtimeMs;
            SeedNote(host, $"alpha n{publication}.md", DateTime.Now);
            // A kept result whose file changed reads its new summary.
            RewriteOutsideSlate(host, "alpha two.md", DateTime.Now.AddMinutes(-publication));
            RescanAndRefresh(host);
            Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == expected), $"publication {publication}: the filter never listed the new note");
            Settle(host);
            foreach ((FileTreeNodeViewModel row, object container) in containers)
            {
                Assert.True(host.Sidebar.FilterResults.Contains(row), $"publication {publication}: {row.Path}'s result row was replaced");
                Assert.True(ReferenceEquals(container, list.ItemContainerGenerator.ContainerFromItem(row)), $"publication {publication}: {row.Path}'s result has a new container");
            }

            Assert.True(other.Summary!.MtimeMs != otherModified, $"publication {publication}: the kept alpha two.md row did not take its new summary");

            Assert.Same(result, list.SelectedItem);
            Assert.Same(result, host.Sidebar.SelectedNode);
            Assert.Same(containers[result], Keyboard.FocusedElement);
            Assert.Empty(host.FocusChanges);
            AssertNothingOpenedOrSaid(host, opened, $"publication {publication}");
        }
    });

    /// <summary>A re-run that moves the reader's own result: its title
    /// changed outside Slate, and results order by the effective name, so it
    /// goes from last to first. The reader's result anchors the list: it keeps
    /// its row, its container, its selection and the keys, and the results it
    /// moved past get new rows. Unanchored, the longest run of results in
    /// order would keep the other two and move it, and its selection with
    /// it.</summary>
    [Fact]
    public void TheReadersResultTheReRunMovesKeepsItsRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now), ("alpha c.md", DateTime.Now), ("m.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "m.md"));
        FilterFor(host, "alpha", 3);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha c.md");
        Assert.True(SelectorFocus.FocusItem(list, result), "premise: the result did not take the keys");
        PumpedDispatcher.Drain();
        object container = list.ItemContainerGenerator.ContainerFromItem(result);
        ResetLog(host, opened);

        File.WriteAllText(Path.Combine(host.Root, "alpha c.md"), "---\ntitle: alpha 0\n---\n# alpha c\n");
        RescanAndRefresh(host);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults[0].Path == "alpha c.md"), "premise: the re-run did not move alpha c.md first");
        Settle(host);

        Assert.Same(result, host.Sidebar.FilterResults[0]);
        Assert.Same(result, list.SelectedItem);
        Assert.Same(result, host.Sidebar.SelectedNode);
        Assert.Same(container, list.ItemContainerGenerator.ContainerFromItem(result));
        Assert.Same(container, Keyboard.FocusedElement);
        Assert.Empty(host.FocusChanges);
        AssertNothingOpenedOrSaid(host, opened, "the re-run");
    });

    /// <summary>Codex round 1: the filter and the dual pane both on. The
    /// reader picks a result, then a dual-pane row, which takes the sidebar's
    /// selection and the keys; the results list still marks its own result
    /// selected. A re-run that moves that result (its title changed outside
    /// Slate) keeps its row, its container and the list's mark, and the
    /// dual pane's row keeps the selection. Anchored only by the sidebar's
    /// selection and the keys, the longest run of results in order kept the
    /// other two and re-inserted this one, unselected.</summary>
    [Fact]
    public void AResultTheListMarksKeepsItsRowWhileTheDualPaneHoldsTheSelection() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now), ("alpha c.md", DateTime.Now), ("docs/z.md", DateTime.Now), ("m.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "docs"));
        FilterFor(host, "alpha", 3);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha c.md");
        FileTreeNodeViewModel z = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/z.md");
        Assert.True(ReferenceEquals(result, list.SelectedItem), "premise: the results list let go of its own mark when the dual pane took the selection");
        object container = list.ItemContainerGenerator.ContainerFromItem(result);
        ResetLog(host, opened);

        File.WriteAllText(Path.Combine(host.Root, "alpha c.md"), "---\ntitle: alpha 0\n---\n# alpha c\n");
        RescanAndRefresh(host);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults[0].Path == "alpha c.md"), "premise: the re-run did not move alpha c.md first");
        Settle(host);

        Assert.Same(result, host.Sidebar.FilterResults[0]);
        Assert.Same(result, list.SelectedItem);
        Assert.Same(container, list.ItemContainerGenerator.ContainerFromItem(result));
        Assert.Same(z, host.Sidebar.SelectedNode);
        AssertNothingOpenedOrSaid(host, opened, "the re-run");
    });

    /// <summary>A guard: the reader's result no longer matches (renamed
    /// outside Slate). It leaves the list, the list selects nothing, the
    /// selection lets go of the gone file, and the keys land on a result as
    /// the list's keeper lands them today.</summary>
    [Fact]
    public void AResultTheReRunDropsLandsTheKeysAsToday() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now), ("m.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "m.md"));
        FilterFor(host, "alpha", 2);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha b.md");
        Assert.True(SelectorFocus.FocusItem(list, result), "premise: the result did not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        File.Move(Path.Combine(host.Root, "alpha b.md"), Path.Combine(host.Root, "beta b.md"));
        RescanAndRefresh(host);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 1), "premise: the re-run kept alpha b.md");
        Settle(host);

        Assert.DoesNotContain(host.Sidebar.FilterResults, row => ReferenceEquals(row, result));
        Assert.Null(list.SelectedItem);
        Assert.Null(host.Sidebar.SelectedNode);
        Assert.True(Keyboard.FocusedElement is ListBoxItem item && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), list), $"the keys are on {Keyboard.FocusedElement}, not on a result");
        Assert.Empty(opened);
    });

    /// <summary>The merge judge's Minor 2, as the lead ruled on the delta red
    /// team's Minor 1: the reader's result stops matching while its file
    /// stays (the tag the filter asks for removed outside Slate), so the
    /// re-run drops it and no list shows the selection. While the filter is
    /// on, only the picked note's own tree row takes it: when the tree shows
    /// that row, it holds the selection, silently, so the File actions keep
    /// acting on the note the reader picked and heard; when the note is in a
    /// collapsed folder, the selection lets go, with no row selected
    /// anywhere (not m.md, selected before the filter), and nothing is opened
    /// or said. The keys, which were on the result, land on a result as the
    /// list's keeper lands them today. Before, the selection stayed on the
    /// dropped row, with the File actions on it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AResultTheReRunDropsKeepsItsNoteWhenTheTreeShowsItElseLetsGo(bool shown) => RunSta(() =>
    {
        using var host = new Host();
        string dropped = shown ? "todo a.md" : "docs/todo a.md";
        SeedNotes(host, ("m.md", DateTime.Now), ("z.md", DateTime.Now), ("todo b.md", DateTime.Now), (dropped, DateTime.Now), ("docs/inside.md", DateTime.Now));
        foreach (string tagged in new[] { dropped, "todo b.md" })
        {
            File.WriteAllText(Path.Combine(host.Root, tagged), $"# {Path.GetFileNameWithoutExtension(tagged)}\n\n#todo\n");
        }

        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "#todo", 2);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, dropped);
        Assert.True(SelectorFocus.FocusItem(list, result), "premise: the result did not take the keys");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        File.WriteAllText(Path.Combine(host.Root, dropped), $"# {Path.GetFileNameWithoutExtension(dropped)}\n\nThe tag removed.\n");
        RescanAndRefresh(host);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 1), $"premise: the re-run kept {dropped}");
        Settle(host);

        Assert.True(File.Exists(Path.Combine(host.Root, dropped)), "premise: the note is gone");
        if (shown)
        {
            FileTreeNodeViewModel note = host.Sidebar.RootNodes.Single(node => node.Path == dropped);
            Assert.True(ReferenceEquals(note, host.Sidebar.SelectedNode), $"the selection is {host.Sidebar.SelectedNode?.Path} ({(host.Sidebar.SelectedNode is { } now && host.Sidebar.FilterResults.Contains(now) ? "a result" : "not a tree row")}), not the tree's row of {dropped}");
            Assert.True(note.IsSelected, "the tree's row does not hold the tree's selection");
            Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        }
        else
        {
            Assert.True(host.Sidebar.SelectedNode is null, $"the selection is {host.Sidebar.SelectedNode?.Path}, which the tree does not show at {dropped}");
            Assert.DoesNotContain(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
            Assert.Null(list.SelectedItem);
        }

        Assert.True(Keyboard.FocusedElement is ListBoxItem item && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), list), $"the keys are on {Keyboard.FocusedElement}, not on a result");
        AssertNothingOpenedOrSaid(host, opened, "the re-run");
    });

    /// <summary>The delta red team's Minor 2: a run that fails (a lone "#"
    /// typed after the words, which the filter's grammar refuses) publishes
    /// no results and reports the failure. It decides nothing about matching,
    /// so the reader's result keeps the selection, with the File actions on
    /// it, and nothing is opened or said but the failure.</summary>
    [Fact]
    public void AFailedFilterRunKeepsTheSelection() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now), ("m.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "alpha", 2);
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha a.md");
        ResetLog(host, opened);

        host.Sidebar.FilterText = "alpha #";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 0 && host.Sidebar.Status == "Filter could not be applied."),
            $"premise: the run did not fail (status '{host.Sidebar.Status}', {host.Sidebar.FilterResults.Count} results)");
        Settle(host);

        Assert.True(ReferenceEquals(result, host.Sidebar.SelectedNode), $"the failed run moved the selection to {host.Sidebar.SelectedNode?.Path ?? "nothing"} ({(host.Sidebar.SelectedNode is { } now && !ReferenceEquals(now, result) ? "the tree's row" : "none")})");
        Assert.True(m.IsSelected, "the failed run took the tree's own row from m.md");
        AssertNothingOpenedOrSaid(host, opened, "the failed run");
    });

    /// <summary>The delta judge's Minor 1: a refused query between the pick
    /// and the drop. The failed run empties the list and moves nothing, so
    /// the selection is a result row no list holds; the next run that
    /// decides lists other notes. The picked result is judged by its path,
    /// so that run drops it as any run does: its note's own shown tree row
    /// takes the selection, else it lets go, with no row selected anywhere.
    /// Before, the drop test asked whether the row was still in the list,
    /// so the selection stayed on the detached row, with the File actions on
    /// it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARefusedQueryBetweenThePickAndTheDropStillDropsThePick(bool shown) => RunSta(() =>
    {
        using var host = new Host();
        string picked = shown ? "alpha a.md" : "docs/alpha a.md";
        SeedNotes(host, ("m.md", DateTime.Now), ("alpha b.md", DateTime.Now), (picked, DateTime.Now), ("docs/inside.md", DateTime.Now));
        File.WriteAllText(Path.Combine(host.Root, "alpha b.md"), "# alpha b\n\n#todo\n");
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "alpha", 2);
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, picked);
        ResetLog(host, opened);

        host.Sidebar.FilterText = "alpha #";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 0 && host.Sidebar.Status == "Filter could not be applied."),
            $"premise: the run did not fail (status '{host.Sidebar.Status}', {host.Sidebar.FilterResults.Count} results)");
        Assert.True(ReferenceEquals(result, host.Sidebar.SelectedNode), "premise: the failed run moved the selection");
        host.Sidebar.FilterText = "alpha #todo";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 1 && host.Sidebar.FilterResults[0].Path == "alpha b.md"),
            $"premise: the run did not list alpha b.md alone ({string.Join(", ", host.Sidebar.FilterResults.Select(row => row.Path))})");
        Settle(host);

        if (shown)
        {
            FileTreeNodeViewModel note = host.Sidebar.RootNodes.Single(node => node.Path == picked);
            Assert.True(ReferenceEquals(note, host.Sidebar.SelectedNode), $"the selection is {host.Sidebar.SelectedNode?.Path} ({(ReferenceEquals(host.Sidebar.SelectedNode, result) ? "the detached result row" : "another row")}), not the tree's row of {picked}");
            Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        }
        else
        {
            Assert.True(host.Sidebar.SelectedNode is null, $"the selection is {host.Sidebar.SelectedNode?.Path} ({(ReferenceEquals(host.Sidebar.SelectedNode, result) ? "the detached result row" : "another row")}), which no list and no shown tree row holds");
            Assert.DoesNotContain(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        }

        AssertNothingOpenedOrSaid(host, opened, "the runs");
    });

    /// <summary>The delta judge's Minor 1, the other way: after the refused
    /// query, the reader types back to a query that lists the picked note
    /// again. Judged by its path, the pick is still a result: its new row
    /// becomes the selection, silently, and the list marks it. Nothing
    /// opens and nothing is said, and the tree's own row stays as it was.
    /// Before, the note came back as an unmarked row while the selection
    /// stayed on the detached one.</summary>
    [Fact]
    public void ANoteARefusedQueryDetachedComesBackAsTheSelection() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Now), ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "alpha", 2);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha a.md");
        ResetLog(host, opened);

        host.Sidebar.FilterText = "alpha #";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 0 && host.Sidebar.Status == "Filter could not be applied."),
            $"premise: the run did not fail (status '{host.Sidebar.Status}', {host.Sidebar.FilterResults.Count} results)");
        host.Sidebar.FilterText = "alpha";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 2),
            "premise: the run did not list both notes again");
        Settle(host);

        FileTreeNodeViewModel back = host.Sidebar.FilterResults.Single(row => row.Path == "alpha a.md");
        Assert.True(ReferenceEquals(back, host.Sidebar.SelectedNode), $"the selection is {(ReferenceEquals(host.Sidebar.SelectedNode, result) ? "the detached result row" : host.Sidebar.SelectedNode?.Path ?? "nothing")}, not the note's listed row");
        Assert.Same(back, list.SelectedItem);
        Assert.True(m.IsSelected, "the tree's own row let go of m.md");
        AssertNothingOpenedOrSaid(host, opened, "the runs");
    });

    /// <summary>Plan 47 CB-46 (#1955, 7287169201.2): the same return after a
    /// hand-off. The reader picks a result, types so it drops while the tree
    /// shows the note's own row, and the hand-off seats that row, silently;
    /// then the reader types back to a query that lists the note again. Its
    /// new row becomes the selection, silently, and the list marks it, as
    /// the refused-query route does, and the tree's row the hand-off seated
    /// lets go of the tree's selection. Nothing opens and nothing is said.
    /// Before, the note came back as an unmarked row while the selection
    /// stayed on the hidden tree row.</summary>
    [Fact]
    public void ANoteAHandOffSeatedInTheTreeComesBackAsTheSelection() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Now), ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now));
        File.WriteAllText(Path.Combine(host.Root, "alpha b.md"), "# alpha b\n\n#todo\n");
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "alpha", 2);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha a.md");
        ResetLog(host, opened);

        host.Sidebar.FilterText = "alpha #todo";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 1 && host.Sidebar.FilterResults[0].Path == "alpha b.md"),
            $"premise: the run did not list alpha b.md alone ({string.Join(", ", host.Sidebar.FilterResults.Select(row => row.Path))})");
        FileTreeNodeViewModel note = host.Sidebar.RootNodes.Single(node => node.Path == "alpha a.md");
        Assert.True(ReferenceEquals(note, host.Sidebar.SelectedNode), $"premise: the drop left the selection on {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the tree's row of alpha a.md");
        host.Sidebar.FilterText = "alpha";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 2),
            "premise: the run did not list both notes again");
        Settle(host);

        FileTreeNodeViewModel back = host.Sidebar.FilterResults.Single(row => row.Path == "alpha a.md");
        Assert.True(
            ReferenceEquals(back, host.Sidebar.SelectedNode),
            $"the selection is {(ReferenceEquals(host.Sidebar.SelectedNode, note) ? "the hidden tree row of alpha a.md" : ReferenceEquals(host.Sidebar.SelectedNode, result) ? "the dropped result row" : host.Sidebar.SelectedNode?.Path ?? "nothing")}, not the note's listed row");
        Assert.Same(back, list.SelectedItem);
        Assert.False(note.IsSelected, "the tree's row of alpha a.md still holds the tree's selection");
        AssertNothingOpenedOrSaid(host, opened, "the runs");
    });

    /// <summary>Plan 47 CB-46 (#1955, 7287169201.2; the round-2 red team's
    /// N1): the same return when a publication rebuilt the seated row in
    /// between. Under date groups, the hand-off seats the note's row in
    /// Older; the note is rewritten outside Slate, so the rescan's
    /// publication rebuilds its row under Today and re-seats the selection
    /// there, silently. Typing back to a query that lists the note still
    /// makes its new results row the selection, marked in the list, and the
    /// rebuilt tree row lets go of the tree's selection. Before, the record
    /// named the row the publication replaced, so the next run dropped it
    /// and the note came back unmarked.</summary>
    [Fact]
    public void ANoteAHandOffSeatedComesBackAfterAPublicationRebuiltItsRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Today.AddMinutes(1)), ("alpha a.md", DaysBack(60)), ("alpha b.md", DaysBack(61)));
        string tagged = Path.Combine(host.Root, "alpha b.md");
        File.WriteAllText(tagged, "# alpha b\n\n#todo\n");
        File.SetLastWriteTime(tagged, DaysBack(61));
        host.Initialize();
        UseDateGroups(host);
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel m = RowIn(GroupHeader(host, "Today"), "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "alpha", 2);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        _ = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha a.md");
        host.Sidebar.FilterText = "alpha #todo";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 1 && host.Sidebar.FilterResults[0].Path == "alpha b.md"),
            $"premise: the run did not list alpha b.md alone ({string.Join(", ", host.Sidebar.FilterResults.Select(row => row.Path))})");
        FileTreeNodeViewModel seated = RowIn(GroupHeader(host, "Older"), "alpha a.md");
        Assert.True(ReferenceEquals(seated, host.Sidebar.SelectedNode), $"premise: the drop left the selection on {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the tree's row of alpha a.md");
        ResetLog(host, opened);

        RewriteOutsideSlate(host, "alpha a.md", DateTime.Now);
        RescanAndRefresh(host);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted), "premise: the publication's run never ended");
        FileTreeNodeViewModel rebuilt = RowIn(GroupHeader(host, "Today"), "alpha a.md");
        Assert.False(ReferenceEquals(rebuilt, seated), "premise: the publication kept the seated row");
        Assert.True(ReferenceEquals(rebuilt, host.Sidebar.SelectedNode), $"premise: the publication did not re-seat the selection on the rebuilt row ({host.Sidebar.SelectedNode?.Path ?? "nothing"})");
        host.Sidebar.FilterText = "alpha";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 2),
            "premise: the run did not list both notes again");
        Settle(host);

        FileTreeNodeViewModel back = host.Sidebar.FilterResults.Single(row => row.Path == "alpha a.md");
        Assert.True(
            ReferenceEquals(back, host.Sidebar.SelectedNode),
            $"the selection is {(ReferenceEquals(host.Sidebar.SelectedNode, rebuilt) ? "the rebuilt tree row of alpha a.md" : host.Sidebar.SelectedNode?.Path ?? "nothing")}, not the note's listed row");
        Assert.Same(back, list.SelectedItem);
        Assert.False(rebuilt.IsSelected, "the rebuilt tree row of alpha a.md still holds the tree's selection");
        AssertNothingOpenedOrSaid(host, opened, "the publication and the runs");
    });

    /// <summary>Plan 47 CB-46 (#1955, 7287169201.3): a refused query leaves
    /// the reader's result detached, and the filter's end (the field emptied,
    /// the field left with only spaces, or Clear filter) hands the selection
    /// to the note's tree row. The detached pick goes with the filter: no
    /// record keeps that row object once the filter has ended. Before, only
    /// the next run that decided let go of it, possibly never in the
    /// session.</summary>
    [Theory]
    [InlineData("emptied")]
    [InlineData("whitespace")]
    [InlineData("clear filter")]
    public void TheFiltersEndForgetsADetachedPick(string route) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Now), ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now));
        host.Initialize();
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "alpha", 2);
        FileTreeNodeViewModel result = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha a.md");
        host.Sidebar.FilterText = "alpha #";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 0 && host.Sidebar.Status == "Filter could not be applied."),
            $"premise: the run did not fail (status '{host.Sidebar.Status}', {host.Sidebar.FilterResults.Count} results)");
        Assert.True(ReferenceEquals(result, host.Sidebar.DetachedResultForTests), "premise: the failed run did not hold the pick detached");

        EndTheFilter(host, route);
        Settle(host);

        Assert.False(host.Sidebar.IsFilterActive, "premise: the filter is still on");
        Assert.True(
            host.Sidebar.DetachedResultForTests is null,
            $"{route}: the detached pick {host.Sidebar.DetachedResultForTests?.Path} outlived the filter");
    });

    /// <summary>Plan 47 CB-46 (#1955, 7287169201.2 and .3): the hand-off's
    /// record goes with the filter too. A run drops the reader's result and
    /// the hand-off seats the note's tree row; the filter ends, and the
    /// reader, on that tree row now shown, filters again for a query that
    /// lists the note. The selection stays the tree's row and the list marks
    /// nothing, as for any tree row selected when a filter starts. A record
    /// kept past the filter's end would make the note's results row the
    /// selection.</summary>
    [Theory]
    [InlineData("emptied")]
    [InlineData("whitespace")]
    [InlineData("clear filter")]
    public void AFilterAfterTheFiltersEndLeavesAHandedOffNoteOnItsTreeRow(string route) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Now), ("alpha a.md", DateTime.Now), ("alpha b.md", DateTime.Now));
        File.WriteAllText(Path.Combine(host.Root, "alpha b.md"), "# alpha b\n\n#todo\n");
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
        SelectAndLand(host, m);
        FilterFor(host, "alpha", 2);
        ListBox list = host.ElementWithId<ListBox>("SidebarFilterResults");
        _ = PickInList(host, "SidebarFilterResults", host.Sidebar.FilterResults, "alpha a.md");
        host.Sidebar.FilterText = "alpha #todo";
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted && host.Sidebar.FilterResults.Count == 1 && host.Sidebar.FilterResults[0].Path == "alpha b.md"),
            $"premise: the run did not list alpha b.md alone ({string.Join(", ", host.Sidebar.FilterResults.Select(row => row.Path))})");
        FileTreeNodeViewModel note = host.Sidebar.RootNodes.Single(node => node.Path == "alpha a.md");
        Assert.True(ReferenceEquals(note, host.Sidebar.SelectedNode), "premise: the drop did not hand the pick to its tree row");
        EndTheFilter(host, route);
        Settle(host);
        Assert.False(host.Sidebar.IsFilterActive, "premise: the filter is still on");
        Assert.True(ReferenceEquals(note, host.Sidebar.SelectedNode), "premise: the filter's end moved the selection off the tree's row");
        ResetLog(host, opened);

        FilterFor(host, "alpha", 2);
        Settle(host);

        Assert.True(
            ReferenceEquals(note, host.Sidebar.SelectedNode),
            $"{route}: the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"} ({(host.Sidebar.SelectedNode is { } now && host.Sidebar.FilterResults.Contains(now) ? "a results row" : "not the tree's row")}), not the tree's row of alpha a.md");
        Assert.Null(list.SelectedItem);
        AssertNothingOpenedOrSaid(host, opened, "the new filter");
    });

    /// <summary>The reader ends the filter by <paramref name="route"/>: the
    /// field emptied, the field left with only spaces, or Clear filter.</summary>
    private static void EndTheFilter(Host host, string route)
    {
        switch (route)
        {
            case "emptied":
                host.Sidebar.FilterText = string.Empty;
                break;
            case "whitespace":
                host.Sidebar.FilterText = " ";
                break;
            default:
                host.Sidebar.ClearFilterCommand.Execute(null);
                break;
        }
    }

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
    internal static void SelectAndLand(Host host, FileTreeNodeViewModel row)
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
    internal static FileTreeNodeViewModel PickInList(Host host, string listId, IList<FileTreeNodeViewModel> rows, string path)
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

    /// <summary>Plan 47 CB-46 (#1955): the reader picks <paramref name="path"/>
    /// in a list (<see cref="PickInList"/>) and the keys go to its row, as an
    /// arrow takes them there, so the File actions take the row picked.</summary>
    internal static FileTreeNodeViewModel PickByKeys(Host host, string listId, IList<FileTreeNodeViewModel> rows, string path)
    {
        FileTreeNodeViewModel picked = PickInList(host, listId, rows, path);
        ListBox list = host.ElementWithId<ListBox>(listId);
        list.ScrollIntoView(picked);
        host.Pane.UpdateLayout();
        var row = (ListBoxItem)(list.ItemContainerGenerator.ContainerFromItem(picked)
            ?? throw new InvalidOperationException($"premise: {path} has no shown row"));
        Assert.True(row.Focus(), $"keyboard premise: {path}'s row could not take the keys");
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
