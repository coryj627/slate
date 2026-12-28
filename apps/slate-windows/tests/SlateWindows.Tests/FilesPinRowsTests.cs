// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using uniffi.slate_uniffi;
using static SlateWindows.Tests.FilesRegionLandingTests;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-41 (#1668, CD29): a pin or an unpin reorders the one level that
/// holds the note's row, in memory, by the publication's move rule. The pinned
/// row, the folders above it and every row it does not move past keep their
/// containers and their UI Automation elements; only the rows it moves past are
/// put back in new containers. The keys stay where they are, or, on a row the
/// pin moves past, land on it once. A pin from a list (the dual pane, the
/// filter's results) leaves the selection on the list's row; no row of the
/// level anchors then, so the fewest rows move, usually the note's own tree
/// row. A pin while a publication is still to come asks the refresh again
/// instead.
/// </summary>
/// <remarks>
/// <para>
/// The facts run on the shipped Files pane (<see cref="Host"/>). The
/// containers are what they prove: <c>main</c>'s rebuild gave every row a new
/// one, so the keys moved to a new container and a reader heard a focus
/// change. A UI Automation client on other threads (<see cref="TreeClient"/>)
/// guards that every element a screen reader holds stays alive and shown;
/// CB-41's step 0 measured that the elements survived even <c>main</c>'s
/// rebuild, and a peer the test held in process would be kept whatever WPF
/// did. It is not the test project's first in-process client:
/// <c>CanvasRendererPeerTests</c>, <c>EditorSemanticTextRangeTests</c> and
/// <c>LayoutItemsControlTests</c> connect their own, so the process-wide
/// listening Call 5 logs predates these facts. The facts sit in a collection
/// of their own that runs alone, so no other test runs in the process while
/// the client is connected, and each connect and dispose logs whether UI
/// Automation counts a client as listening (Call 5).
/// </para>
/// <para>
/// The vault (<see cref="OpenVault"/>): <c>a-folder</c> (<c>child.md</c>,
/// <c>other.md</c>, <c>sub</c> with <c>deep.md</c>, <c>w.md</c>),
/// <c>b.md</c>, <c>m.md</c>, <c>y.md</c> and <c>z-folder</c>
/// (<c>child.md</c>, <c>other.md</c>), with <c>a-folder</c>,
/// <c>a-folder/sub</c> and <c>z-folder</c> open, every note modified today.
/// </para>
/// </remarks>
[Collection(nameof(FilesPinRowsCollection))]
public sealed class FilesPinRowsTests
{
    /// <summary>The rows of <c>a-folder</c>, open, as a pin or a sort moves
    /// them with the folder.</summary>
    private static readonly string[] AFolderRows =
    [
        "a-folder",
        "a-folder/child.md",
        "a-folder/other.md",
        "a-folder/sub",
        "a-folder/sub/deep.md",
        "a-folder/w.md",
    ];

    /// <summary>P1: the reader on the selected note pins it. The pinned row
    /// anchors its level, so it keeps its container and the keys stay on it
    /// with no focus change; the rows after it keep theirs; only the rows it
    /// moves past (with an open folder's rows among them) are new. With Group by
    /// date the pin moves the note in its group with no tree work.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APinKeepsThePinnedRowAndEveryRowItDoesNotDisplace(bool grouped) => RunSta(() =>
    {
        using Host host = OpenVault(grouped);
        FilesSidebarViewModel sidebar = host.Sidebar;
        string path = grouped ? "y.md" : "m.md";
        FileTreeNodeViewModel note = Note(host, path);
        SelectAndLand(host, note);
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.Equal(
            grouped ? ["y.md", "b.md", "m.md"] : ["m.md", "a-folder", "b.md", "y.md", "z-folder"],
            Paths(grouped ? GroupHeader(host, "Today").Children : sidebar.RootNodes));
        watch.AssertRebuiltOnly("the pin", grouped ? ["b.md", "m.md"] : [.. AFolderRows, "b.md"]);
        watch.AssertKeysStayOn(note, "the pin");
        AssertSelected(host, note);
        watch.AssertSaid("the pin", $"Pinned {path}.");
        watch.AssertNoTreeWork("the pin");
    });

    /// <summary>P2: the same for an unpin, from a pin made through the
    /// command.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnUnpinKeepsTheUnpinnedRowAndEveryRowItDoesNotDisplace(bool grouped) => RunSta(() =>
    {
        using Host host = OpenVault(grouped);
        string path = grouped ? "y.md" : "m.md";
        SelectAndLand(host, Note(host, path));
        host.Sidebar.PinCommand.Execute(null);
        Settle(host);
        FileTreeNodeViewModel note = Note(host, path);
        SelectAndLand(host, note);
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        host.Sidebar.UnpinCommand.Execute(null);
        Settle(host);

        Assert.Equal(
            grouped ? ["b.md", "m.md", "y.md"] : ["a-folder", "b.md", "m.md", "y.md", "z-folder"],
            Paths(grouped ? GroupHeader(host, "Today").Children : host.Sidebar.RootNodes));
        watch.AssertRebuiltOnly("the unpin", grouped ? ["b.md", "m.md"] : [.. AFolderRows, "b.md"]);
        watch.AssertKeysStayOn(note, "the unpin");
        AssertSelected(host, note);
        watch.AssertSaid("the unpin", $"Unpinned {path}.");
        watch.AssertNoTreeWork("the unpin");
    });

    /// <summary>P4, restated for plan 47 CB-46 (#1955; the owner's answer of
    /// 2026-12-24, "The one the keys are on"): the keys on <c>b.md</c>,
    /// unselected (the state a removal landing leaves), while <c>m.md</c> is
    /// selected; the File menu gives the keys back to <c>b.md</c> and Pin runs.
    /// Pin takes <c>b.md</c>, the row the keys are on, seated first. The pinned
    /// row anchors its level, so <c>b.md</c> keeps its container and the keys
    /// stay on it, now selected, with no focus change; <c>a-folder</c>'s rows
    /// move. Main pinned <c>m.md</c>. A landing once on a displaced row stays
    /// the publication's (contract 40's R-5 addendum of 2026-12-25).</summary>
    [Fact]
    public void APinTakesTheRowTheKeysAreOnAndKeepsThemOnIt() => RunSta(() =>
    {
        using Host host = OpenVault();
        FileTreeNodeViewModel m = Note(host, "m.md");
        FileTreeNodeViewModel b = Note(host, "b.md");
        SelectAndLand(host, m);
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [b]), "premise: b.md did not take the keys");
        PumpedDispatcher.Drain();
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.Equal(["b.md", "a-folder", "m.md", "y.md", "z-folder"], Paths(host.Sidebar.RootNodes));
        watch.AssertRebuiltOnly("the pin", [.. AFolderRows]);
        watch.AssertKeysStayOn(b, "the pin");
        AssertSelected(host, b);
        Assert.Same(watch.ContainerHeld("m.md"), ContainerOf(host, m));
        watch.AssertSaidWithTheSeat("the pin", "Pinned b.md.");
        watch.AssertNoTreeWork("the pin");
    });

    /// <summary>P5, restated for plan 47 CB-46 (#1955): the tree's
    /// <c>a-folder</c> selected with the keys on it, and <c>a-folder/w.md</c>
    /// (the fourth of its level's four rows) picked in the dual pane with the
    /// keys, so the dual pane's row is the selection and the row the File
    /// actions take. The pin keeps that selection, on both halves of the dual
    /// pane, and the tree's own selected <c>a-folder</c>. Nothing anchors
    /// <c>a-folder</c>'s level, so the longer run in order stays: only
    /// <c>w.md</c>'s row is new. The keys stay on the dual pane's row, nothing
    /// says "Selected:", and Unpin stays on. Before CB-46 the keys went back to
    /// the tree first; on the tree's folder Pin is now off.</summary>
    [Fact]
    public void APinFromTheDualPaneKeepsItsRowAsTheSelection() => RunSta(() =>
    {
        using Host host = OpenVault();
        host.Sidebar.IsDualPaneEnabled = true;
        Settle(host);
        FileTreeNodeViewModel folder = Note(host, "a-folder");
        SelectAndLand(host, folder);
        FileTreeNodeViewModel listRow = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "a-folder/w.md");
        Assert.Same(folder, host.Tree.SelectedItem);
        ListBox dualPane = host.ElementWithId<ListBox>("SidebarDualPane");
        var keys = (ListBoxItem)dualPane.ItemContainerGenerator.ContainerFromItem(listRow);
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.True(
            ReferenceEquals(listRow, host.Sidebar.SelectedNode),
            $"the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the dual pane's row");
        Assert.Same(listRow, dualPane.SelectedItem);
        Assert.Equal(["a-folder/w.md", "a-folder/child.md", "a-folder/other.md", "a-folder/sub"], Paths(folder.Children));
        watch.AssertRebuiltOnly("the pin", ["a-folder/w.md"]);
        Assert.Same(folder, host.Tree.SelectedItem);
        Assert.True(watch.ContainerHeld("a-folder").IsSelected, "the tree's a-folder let go of its selection");
        Assert.Same(keys, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the pin moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        watch.AssertSaid("the pin", "Pinned w.md.");
        Assert.True(host.Sidebar.UnpinCommand.CanExecute(null), "Unpin is off after the pin");
        watch.AssertNoTreeWork("the pin");
    });

    /// <summary>P6: the tree's <c>m.md</c> selected, then the filter "other"
    /// and its <c>a-folder/other.md</c> result picked with the keys (plan 47
    /// CB-46, #1955), so the result is the
    /// selection and the tree is hidden. The pin keeps the result as the
    /// selection: nothing opens, nothing says "Selected:", and the tree's
    /// <c>m.md</c> keeps its container and its selection. In
    /// <c>a-folder</c>'s level nothing anchors and the runs tie, so the pinned
    /// row's run stays and only <c>child.md</c>'s row is new. The unpin acts
    /// on the same note, and its tie moves the unpinned row. No UI Automation
    /// client: the filter hides the tree, and a client finds no Files tree to
    /// walk.</summary>
    [Fact]
    public void APinFromTheFilterResultsKeepsTheResultAsTheSelection() => RunSta(() =>
    {
        using Host host = OpenVault();
        FileTreeNodeViewModel m = Note(host, "m.md");
        FileTreeNodeViewModel folder = Note(host, "a-folder");
        SelectAndLand(host, m);
        host.Sidebar.FilterText = "other";
        FileTreeNodeViewModel result = PickByKeys(host, "SidebarFilterResults", host.Sidebar.FilterResults, "a-folder/other.md");
        var watch = new Watch(host, client: null);

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.True(
            ReferenceEquals(result, host.Sidebar.SelectedNode),
            $"the pin: the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the result");
        Assert.Equal(["a-folder/other.md", "a-folder/child.md", "a-folder/sub", "a-folder/w.md"], Paths(folder.Children));
        watch.AssertRebuiltOnly("the pin", ["a-folder/child.md"], everyRowShown: false);
        Assert.Same(m, host.Tree.SelectedItem);
        Assert.True(watch.ContainerHeld("m.md").IsSelected, "the pin: the tree's m.md let go of its selection");
        watch.AssertSaid("the pin", "Pinned other.md.");
        watch.AssertNoTreeWork("the pin");

        watch.Again();
        host.Sidebar.UnpinCommand.Execute(null);
        Settle(host);

        Assert.True(
            ReferenceEquals(result, host.Sidebar.SelectedNode),
            $"the unpin: the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the result");
        Assert.Equal(["a-folder/child.md", "a-folder/other.md", "a-folder/sub", "a-folder/w.md"], Paths(folder.Children));
        watch.AssertRebuiltOnly("the unpin", ["a-folder/other.md"], everyRowShown: false);
        Assert.Same(m, host.Tree.SelectedItem);
        watch.AssertSaid("the unpin", "Unpinned other.md.");
        Assert.False(host.Sidebar.UnpinAllCommand.CanExecute(null), "a pin is left after the unpin: the unpin acted on another note");
        watch.AssertNoTreeWork("the unpin");
    });

    /// <summary>P7: a level that ends in an overflow row (a folder past the
    /// listing's cap ends with one; synthetic here, the cap being 5,000 rows).
    /// The pin and the unpin leave it last, with its container, and move only
    /// the rows the note passes.</summary>
    [Fact]
    public void APinInALevelThatEndsInAnOverflowRowKeepsItLast() => RunSta(() =>
    {
        using Host host = OpenVault();
        // The overflow row needs a container, so it must be in view: with
        // z-folder open the tree's thirteen rows run past the pane, so
        // z-folder is closed first (eleven rows).
        Note(host, "z-folder").IsExpanded = false;
        FileTreeNodeViewModel overflow = FileTreeNodeViewModel.Overflow("More than 5,000 items; refine the folder or filter.");
        host.Sidebar.RootNodes.Add(overflow);
        Settle(host);
        FileTreeNodeViewModel m = Note(host, "m.md");
        SelectAndLand(host, m);
        TreeViewItem overflowRow = Assert.IsAssignableFrom<TreeViewItem>(host.Tree.ItemContainerGenerator.ContainerFromItem(overflow));
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.Equal(["m.md", "a-folder", "b.md", "y.md", "z-folder", "~"], Paths(host.Sidebar.RootNodes));
        Assert.Same(overflowRow, host.Tree.ItemContainerGenerator.ContainerFromItem(overflow));
        watch.AssertRebuiltOnly("the pin", [.. AFolderRows, "b.md"]);
        watch.AssertKeysStayOn(m, "the pin");
        watch.AssertSaid("the pin", "Pinned m.md.");

        watch.Again();
        host.Sidebar.UnpinCommand.Execute(null);
        Settle(host);

        Assert.Equal(["a-folder", "b.md", "m.md", "y.md", "z-folder", "~"], Paths(host.Sidebar.RootNodes));
        Assert.Same(overflowRow, host.Tree.ItemContainerGenerator.ContainerFromItem(overflow));
        watch.AssertRebuiltOnly("the unpin", [.. AFolderRows, "b.md"]);
        watch.AssertKeysStayOn(m, "the unpin");
        watch.AssertSaid("the unpin", "Unpinned m.md.");
    });

    /// <summary>P8: a pin while a publication is still to come (its tree work
    /// held) changes nothing in memory and asks the refresh again, which lists
    /// with the pin; the one publication then puts the pinned note first in its
    /// level. A pin in memory would be undone by the held publication, which
    /// captured the order before the pin. The selected row keeps its container
    /// through the publication and the keys do not move, except when the
    /// grouping itself is changing: it makes every file row a new node, so that
    /// arm checks the order and the selection only.</summary>
    [Theory]
    [InlineData("a refresh, grouping off")]
    [InlineData("a refresh, grouped by date")]
    [InlineData("Group by date just turned on")]
    [InlineData("Name (Z to A) just chosen")]
    public void APinWhileAPublicationIsToComeKeepsThePinnedOrder(string toCome) => RunSta(() =>
    {
        bool grouped = toCome == "a refresh, grouped by date";
        bool groupingChanges = toCome == "Group by date just turned on";
        using Host host = OpenVault(grouped);
        string path = grouped ? "y.md" : "m.md";
        FileTreeNodeViewModel note = Note(host, path);
        SelectAndLand(host, note);
        TreeViewItem selected = ContainerOf(host, note);
        int started = host.TreeWorkStarted;
        host.HoldTreeWork();
        switch (toCome)
        {
            case "Group by date just turned on":
                host.Sidebar.GroupByDate = true;
                break;
            case "Name (Z to A) just chosen":
                host.Sidebar.SortMode = SidebarSortMode.NameDescending;
                break;
            default:
                host.Sidebar.Refresh();
                break;
        }

        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.TreeWorkStarted == started + 1),
            $"premise: the held publication's tree work never started ({host.TreeWorkStarted - started} started)");
        Assert.True(host.Sidebar.IsTreePublicationPending, "premise: no publication is still to come");
        FileTreeNodeViewModel[] rows = [.. EveryRow(host.Sidebar.RootNodes)];
        host.ForgetFocusChanges();
        host.Announced.Clear();

        host.Sidebar.PinCommand.Execute(null);
        PumpedDispatcher.Drain();
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();

        Assert.Equal(rows, EveryRow(host.Sidebar.RootNodes));
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.TreeWorkStarted == started + 2),
            $"the pin asked no refresh while a publication was still to come ({host.TreeWorkStarted - started} tree works started)");

        host.ReleaseTreeWork();
        Settle(host);

        IList<FileTreeNodeViewModel> pinnedLevel = grouped || groupingChanges ? GroupHeader(host, "Today").Children : host.Sidebar.RootNodes;
        Assert.Equal(path, pinnedLevel[0].Path);
        Assert.Equal(path, host.Sidebar.SelectedNode?.Path);
        if (groupingChanges)
        {
            return;
        }

        Assert.Same(note, host.Sidebar.SelectedNode);
        Assert.Same(selected, ContainerOf(host, note));
        Assert.True(selected.IsSelected, "the selected row's container let go of its selection");
        Assert.Same(selected, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the keys moved: {string.Join(" -> ", host.FocusChanges)}");
    });

    /// <summary>P9 (Call 13): two notes with the same modified time. A pin
    /// and an unpin of each, the selection on it, then a refresh: the refresh's
    /// listing gives the order the unpin left, so it moves no row. Rows of
    /// equal time list by name, case-folded, then by path, in memory and in a
    /// listing alike (P16 holds the folders and the case).</summary>
    [Fact]
    public void AnUnpinAmongRowsOfEqualTimeLeavesTheListingsOrder() => RunSta(() =>
    {
        using var host = new Host();
        DateTime same = Today(5);
        // v.md is the third root row the host's start asks for.
        SeedNotes(host, ("b.md", Today(9)), ("t-folder/t1.md", same), ("t-folder/t2.md", same), ("t-folder/u.md", Today(1)), ("v.md", Today(2)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        ExpandAndList(host, Note(host, "t-folder"));
        Settle(host);
        foreach (string path in new[] { "t-folder/t1.md", "t-folder/t2.md" })
        {
            SelectAndLand(host, Note(host, path));
            host.Sidebar.PinCommand.Execute(null);
            Settle(host);
            SelectAndLand(host, Note(host, path));
            host.Sidebar.UnpinCommand.Execute(null);
            Settle(host);
            SelectAndLand(host, Note(host, path));
            Assert.Equal(["t-folder/t1.md", "t-folder/t2.md", "t-folder/u.md"], Paths(Note(host, "t-folder").Children));
            var watch = new Watch(host, client: null);

            host.Sidebar.Refresh();
            Settle(host);

            watch.AssertRebuiltOnly($"the refresh after {path}'s unpin", []);
            Assert.True(host.FocusChanges.Count == 0, $"the refresh after {path}'s unpin moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        }
    });

    /// <summary>P10: <c>a-folder</c> listed, then collapsed and selected, and
    /// its <c>w.md</c> picked in the dual pane with the keys (plan 47 CB-46,
    /// #1955). The pin sorts the collapsed
    /// folder's loaded rows, so expanding it shows <c>w.md</c> first, with no
    /// tree work for the pin or the expansion. The selection stays the dual
    /// pane's row.</summary>
    [Fact]
    public void APinInACollapsedLoadedFolderSortsItsRows() => RunSta(() =>
    {
        using Host host = OpenVault();
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel folder = Note(host, "a-folder");
        folder.IsExpanded = false;
        Settle(host);
        Assert.True(folder.HasLoadedChildren, "premise: the collapsed a-folder let go of its rows");
        SelectAndLand(host, folder);
        FileTreeNodeViewModel listRow = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "a-folder/w.md");
        var watch = new Watch(host, client: null);

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);
        folder.IsExpanded = true;
        Settle(host);

        Assert.Equal(["a-folder/w.md", "a-folder/child.md", "a-folder/other.md", "a-folder/sub"], Paths(folder.Children));
        watch.AssertNoTreeWork("the pin and the expansion");
        Assert.True(
            ReferenceEquals(listRow, host.Sidebar.SelectedNode),
            $"the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the dual pane's row");
        watch.AssertSaid("the pin", "Pinned w.md.");
    });

    /// <summary>R1 (a guard; AGENTS.md's republish fact): after a pin, a note
    /// created outside Slate and the watcher's publication. The pin's order is
    /// the listing's, so the publication keeps every row, the keys stay on the
    /// pinned row with no focus change, every element the client holds is the
    /// one the tree shows, and nothing is said.</summary>
    [Fact]
    public void AWatcherRunAfterAPinKeepsTheReadersRowAndElement() => RunSta(() =>
    {
        using Host host = OpenVault();
        SelectAndLand(host, Note(host, "m.md"));
        host.Sidebar.PinCommand.Execute(null);
        Settle(host);
        FileTreeNodeViewModel note = Note(host, "m.md");
        SelectAndLand(host, note);
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        string created = Path.Combine(host.Root, "c.md");
        File.WriteAllText(created, "# c\n");
        File.SetLastWriteTime(created, Today(10));
        RescanAndRefresh(host);

        Assert.Equal(["m.md", "a-folder", "b.md", "c.md", "y.md", "z-folder"], Paths(host.Sidebar.RootNodes));
        watch.AssertRebuiltOnly("the watcher's publication", [], added: ["c.md"]);
        watch.AssertKeysStayOn(note, "the watcher's publication");
        AssertSelected(host, note);
        watch.AssertSaid("the watcher's publication");
    });

    /// <summary>S1 (a guard; the sort half's remainder, accepted by the owner
    /// on 2026-12-09): #1668's example. Name (Z to A) with the client holding
    /// every row: every held element is alive and is the one the tree shows;
    /// the selected <c>a-folder/child.md</c> and its folder keep their
    /// containers; every row the sort moves has a new container (asserted, so a
    /// change in WPF is seen); the keys do not move.</summary>
    [Fact]
    public void AReverseSortKeepsEveryHeldElementAndTheSelectedRowsContainer() => RunSta(() =>
    {
        using Host host = OpenVault();
        FileTreeNodeViewModel child = Note(host, "a-folder/child.md");
        SelectAndLand(host, child);
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        Settle(host);

        Assert.Equal(["z-folder", "y.md", "m.md", "b.md", "a-folder"], Paths(host.Sidebar.RootNodes));
        watch.AssertRebuiltOnly(
            "the sort",
            [.. AFolderRows.Except(["a-folder", "a-folder/child.md"]), "b.md", "m.md", "y.md", "z-folder", "z-folder/child.md", "z-folder/other.md"]);
        watch.AssertKeysStayOn(child, "the sort");
        AssertSelected(host, child);
        watch.AssertSaid("the sort", "Sorted by name, Z to A.");
    });

    /// <summary>S2 (a guard; CB-40's K9): the keys on <c>z-folder/child.md</c>,
    /// unselected, and the selection on <c>a-folder/child.md</c>. Name (Z to A)
    /// moves <c>z-folder</c>, and the keys land on its <c>child.md</c>'s new
    /// container once, unselected; the element the client holds for it is the
    /// one the tree shows.</summary>
    [Fact]
    public void AReaderInsideAFolderTheSortMovesLandsOnItsRowOnce() => RunSta(() =>
    {
        using Host host = OpenVault();
        FileTreeNodeViewModel selected = Note(host, "a-folder/child.md");
        FileTreeNodeViewModel folder = Note(host, "z-folder");
        FileTreeNodeViewModel keys = Note(host, "z-folder/child.md");
        SelectAndLand(host, selected);
        Assert.True(SelectorFocus.FocusRowUnselected(host.Tree, [folder, keys]), "premise: z-folder/child.md did not take the keys");
        PumpedDispatcher.Drain();
        using TreeClient client = TreeClient.Connect(host);
        var watch = new Watch(host, client);

        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        Settle(host);

        AssertKeysOnUnselected(keys);
        Assert.Same(ContainerOf(host, keys), Assert.Single(host.FocusChanges));
        AssertSelected(host, selected);
        Assert.Same(watch.ContainerHeld("a-folder/child.md"), ContainerOf(host, selected));
        client.AssertEveryHeldRowShown("the sort");
        watch.AssertSaid("the sort", "Sorted by name, Z to A.");
    });

    /// <summary>P11 (F8, F10): Unpin all reads the pins, so a pin and an unpin
    /// raise its state, for the menu that shows it: Unpin Note, and Unpin All
    /// in Folder, which empties the folder's pins and asks a refresh. The Unpin
    /// Note arms are red on main in both groupings: the rebuild's selection
    /// churn did not raise it. The Unpin All in Folder arms are red on
    /// 3a286de6 (the diff red team's Minor 4): its refresh raised nothing
    /// where it kept the selection.</summary>
    [Theory]
    [InlineData(false, "Unpin Note")]
    [InlineData(true, "Unpin Note")]
    [InlineData(false, "Unpin All in Folder")]
    [InlineData(true, "Unpin All in Folder")]
    public void APinAndAnUnpinRaiseUnpinAllsState(bool grouped, string unpin) => RunSta(() =>
    {
        using Host host = OpenVault(grouped);
        SelectAndLand(host, Note(host, grouped ? "y.md" : "m.md"));
        ICommand unpinAll = host.Sidebar.UnpinAllCommand;
        Assert.False(unpinAll.CanExecute(null), "premise: a pin is set before the fact's own");
        int raised = 0;
        unpinAll.CanExecuteChanged += (_, _) => raised++;

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.True(raised > 0, "the pin did not raise Unpin all's state");
        Assert.True(unpinAll.CanExecute(null));
        raised = 0;

        (unpin == "Unpin Note" ? host.Sidebar.UnpinCommand : unpinAll).Execute(null);
        Settle(host);

        Assert.True(raised > 0, $"{unpin} did not raise Unpin all's state");
        Assert.False(unpinAll.CanExecute(null));
    });

    /// <summary>P12 (Codex round 2): a sort or grouping change whose refresh
    /// failed leaves the tree in the order and shape it showed, with nothing
    /// still to come. A pin then asks the refresh again, which lists every
    /// level as the settings now ask, with the pin, so the next refresh moves
    /// no row. A step in memory reordered one level by a sort the rest of the
    /// tree did not show, or a date group's rows with grouping off, and the
    /// next refresh moved them all again. Its red proof is on the product code
    /// before round 2's fix (8e82a516): on <c>main</c>, whose pin asked a
    /// refresh whenever grouping was on, the "Group by date turned on" arm is
    /// green, a guard there (Codex round 5).</summary>
    [Theory]
    [InlineData("Name (Z to A)")]
    [InlineData("Group by date turned on")]
    [InlineData("Group by date turned off")]
    public void APinAfterAChangeWhoseRefreshFailedAsksTheRefreshAgain(string change) => RunSta(() =>
    {
        bool groupedFirst = change == "Group by date turned off";
        using Host host = OpenVault(groupedFirst);
        string path = groupedFirst ? "y.md" : "m.md";
        SelectAndLand(host, Note(host, path));
        FileTreeNodeViewModel[] shown = [.. EveryRow(host.Sidebar.RootNodes)];
        host.FailNextTreeWork();
        switch (change)
        {
            case "Name (Z to A)":
                host.Sidebar.SortMode = SidebarSortMode.NameDescending;
                break;
            default:
                host.Sidebar.GroupByDate = !groupedFirst;
                break;
        }

        Settle(host);
        Assert.False(host.Sidebar.IsTreePublicationPending, "premise: a publication is still to come");
        // The change's refresh failed, so the tree is the one it was.
        Assert.Equal(shown, EveryRow(host.Sidebar.RootNodes));
        int started = host.TreeWorkStarted;
        host.Announced.Clear();

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.True(
            host.TreeWorkStarted > started,
            "the pin asked no refresh, though the tree shows an order the settings no longer ask for");
        switch (change)
        {
            case "Name (Z to A)":
                Assert.Equal(["m.md", "z-folder", "y.md", "b.md", "a-folder"], Paths(host.Sidebar.RootNodes));
                Assert.Equal(["z-folder/other.md", "z-folder/child.md"], Paths(Note(host, "z-folder").Children));
                break;
            case "Group by date turned on":
                Assert.Equal(path, GroupHeader(host, "Today").Children[0].Path);
                break;
            default:
                Assert.DoesNotContain(host.Sidebar.RootNodes, row => row.IsGroupHeader);
                Assert.Equal(path, host.Sidebar.RootNodes[0].Path);
                break;
        }

        Assert.Equal(path, host.Sidebar.SelectedNode?.Path);
        Assert.Contains(host.Announced, said => SlateUniffiMethods.A11yRender(said).Text == $"Pinned {path}.");
        FileTreeNodeViewModel[] pinned = [.. EveryRow(host.Sidebar.RootNodes)];

        host.Sidebar.Refresh();
        Settle(host);

        Assert.Equal(pinned, EveryRow(host.Sidebar.RootNodes));
    });

    /// <summary>P13 (Codex round 3): a change of the pins whose refresh failed
    /// (Unpin All in Folder; a pin asked of a refresh because a publication
    /// was still to come) leaves <c>a-folder</c> in the order it showed, with
    /// nothing still to come. A pin of <c>m.md</c> at the root then asks the
    /// refresh again, which lists <c>a-folder</c> with the pins as they now
    /// are, so the next refresh moves no row. A step in memory reordered the
    /// root alone and left <c>a-folder</c> stale until that refresh. Its red
    /// proof is on the product code before round 3's fix (cc43dd0d): on
    /// <c>main</c>, whose pin with grouping off asked no refresh, the "a pin
    /// asked of a refresh" arm fails its premise and proves nothing (Codex
    /// round 5).</summary>
    [Theory]
    [InlineData("Unpin All in Folder")]
    [InlineData("a pin asked of a refresh")]
    public void APinAfterAPinChangeWhoseRefreshFailedAsksTheRefreshAgain(string change) => RunSta(() =>
    {
        using Host host = OpenVault();
        SelectAndLand(host, Note(host, "a-folder/w.md"));
        string[] aFolder;
        if (change == "Unpin All in Folder")
        {
            host.Sidebar.PinCommand.Execute(null);
            Settle(host);
            Assert.Equal(["a-folder/w.md", "a-folder/child.md", "a-folder/other.md", "a-folder/sub"], Paths(Note(host, "a-folder").Children));
            host.FailNextTreeWork();
            host.Sidebar.UnpinAllCommand.Execute(null);
            Settle(host);
            Assert.Empty(host.Sidebar.PinnedForTests);
            aFolder = ["a-folder/child.md", "a-folder/other.md", "a-folder/sub", "a-folder/w.md"];
        }
        else
        {
            int before = host.TreeWorkStarted;
            host.HoldTreeWork();
            host.Sidebar.Refresh();
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.TreeWorkStarted == before + 1),
                "premise: the held refresh's tree work never started");
            Assert.True(host.Sidebar.IsTreePublicationPending, "premise: no publication is still to come");
            host.FailNextTreeWork();
            host.Sidebar.PinCommand.Execute(null);
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.TreeWorkStarted == before + 2),
                "premise: the pin asked no refresh while a publication was still to come");
            host.ReleaseTreeWork();
            Settle(host);
            Assert.Contains("a-folder/w.md", host.Sidebar.PinnedForTests);
            aFolder = ["a-folder/w.md", "a-folder/child.md", "a-folder/other.md", "a-folder/sub"];
        }

        Assert.False(host.Sidebar.IsTreePublicationPending, "premise: a publication is still to come");
        string[] stale = change == "Unpin All in Folder"
            ? ["a-folder/w.md", "a-folder/child.md", "a-folder/other.md", "a-folder/sub"]
            : ["a-folder/child.md", "a-folder/other.md", "a-folder/sub", "a-folder/w.md"];
        Assert.Equal(stale, Paths(Note(host, "a-folder").Children));
        SelectAndLand(host, Note(host, "m.md"));
        int started = host.TreeWorkStarted;
        host.Announced.Clear();

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.True(
            host.TreeWorkStarted > started,
            "the pin asked no refresh, though the tree shows pins the settings no longer hold");
        Assert.Equal("m.md", host.Sidebar.RootNodes[0].Path);
        Assert.Equal(aFolder, Paths(Note(host, "a-folder").Children));
        Assert.Equal("m.md", host.Sidebar.SelectedNode?.Path);
        Assert.Contains(host.Announced, said => SlateUniffiMethods.A11yRender(said).Text == "Pinned m.md.");
        FileTreeNodeViewModel[] pinned = [.. EveryRow(host.Sidebar.RootNodes)];

        host.Sidebar.Refresh();
        Settle(host);

        Assert.Equal(pinned, EveryRow(host.Sidebar.RootNodes));
    });

    /// <summary>P14 (Codex round 4): <c>q-folder</c>'s rows listed while a
    /// pin or an unpin from a list was made (its load, or an Expand Loaded
    /// Folders run, held until after it) land in the order the pins now give,
    /// so the next pin or unpin in the folder moves only the rows it passes,
    /// with no tree work. A load lists with the ordering at its start, and its
    /// rows landed in the order before the pin.</summary>
    [Theory]
    [InlineData("its load", false)]
    [InlineData("its load", true)]
    [InlineData("Expand Loaded Folders", false)]
    public void AFolderListedAcrossAPinLandsInTheOrderThePinsGive(string load, bool unpin) => RunSta(() =>
    {
        using var host = new Host();
        // q-folder, r1.md and r2.md are the three root rows the host's start
        // asks for; q-folder is not listed until the fact lists it.
        SeedNotes(
            host,
            ("q-folder/a.md", Today(4)),
            ("q-folder/b.md", Today(3)),
            ("q-folder/c.md", Today(2)),
            ("q-folder/d.md", Today(1)),
            ("r1.md", Today(6)),
            ("r2.md", Today(5)));
        host.Initialize();
        Settle(host);
        FileTreeNodeViewModel folder = Note(host, "q-folder");
        Assert.False(folder.HasLoadedChildren, "premise: q-folder was listed before the fact listed it");
        if (unpin)
        {
            PinFromAList(host, "q-folder/b.md", pin: true);
            PinFromAList(host, "q-folder/d.md", pin: true);
        }

        int before = host.TreeWorkStarted;
        host.HoldTreeWork();
        if (load == "its load")
        {
            folder.IsExpanded = true;
        }
        else
        {
            host.Sidebar.ExpandLoadedCommand.Execute(null);
        }

        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.TreeWorkStarted == before + 1),
            "premise: q-folder's listing never reached the tree worker");
        PinFromAList(host, "q-folder/d.md", pin: !unpin);
        host.ReleaseTreeWork();
        Assert.True(PumpedDispatcher.PumpUntil(() => folder.HasLoadedChildren), "q-folder never listed its rows");
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.ExpandLoadedCompletion);
        Settle(host);

        Assert.Equal(
            unpin
                ? ["q-folder/b.md", "q-folder/a.md", "q-folder/c.md", "q-folder/d.md"]
                : ["q-folder/d.md", "q-folder/a.md", "q-folder/b.md", "q-folder/c.md"],
            Paths(folder.Children));
        SelectAndLand(host, Note(host, "q-folder/b.md"));
        var watch = new Watch(host, client: null);
        string step = unpin ? "the unpin" : "the pin";

        (unpin ? host.Sidebar.UnpinCommand : host.Sidebar.PinCommand).Execute(null);
        Settle(host);

        Assert.Equal(
            unpin
                ? ["q-folder/a.md", "q-folder/b.md", "q-folder/c.md", "q-folder/d.md"]
                : ["q-folder/b.md", "q-folder/d.md", "q-folder/a.md", "q-folder/c.md"],
            Paths(folder.Children));
        watch.AssertRebuiltOnly(step, unpin ? ["q-folder/a.md"] : ["q-folder/d.md", "q-folder/a.md"]);
        watch.AssertNoTreeWork(step);
    });

    /// <summary>P15 (Codex round 4): P14's folder load, with <c>q-folder/s</c>
    /// open under the closed folder (the folder opened, <c>s</c> opened, the
    /// folder closed and the tree refreshed), so the load lists <c>s</c>'s
    /// rows too. A pin from a list while the load ran sorts them as well, and
    /// the next pin in <c>s</c> moves only the row it passes.</summary>
    [Fact]
    public void AnOpenFolderListedUnderAFolderAcrossAPinLandsInTheOrderThePinsGive() => RunSta(() =>
    {
        using var host = new Host();
        // q-folder, r1.md and r2.md are the three root rows the host's start
        // asks for.
        SeedNotes(host, ("q-folder/s/x.md", Today(2)), ("q-folder/s/y.md", Today(1)), ("r1.md", Today(6)), ("r2.md", Today(5)));
        host.Initialize();
        Settle(host);
        ExpandAndList(host, Note(host, "q-folder"));
        ExpandAndList(host, Note(host, "q-folder/s"));
        Note(host, "q-folder").IsExpanded = false;
        host.Sidebar.Refresh();
        Settle(host);
        FileTreeNodeViewModel folder = Note(host, "q-folder");
        Assert.False(folder.HasLoadedChildren, "premise: the closed q-folder kept its rows through the refresh");

        int before = host.TreeWorkStarted;
        host.HoldTreeWork();
        folder.IsExpanded = true;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.TreeWorkStarted == before + 1),
            "premise: q-folder's listing never reached the tree worker");
        PinFromAList(host, "q-folder/s/y.md", pin: true);
        host.ReleaseTreeWork();
        Assert.True(PumpedDispatcher.PumpUntil(() => folder.HasLoadedChildren), "q-folder never listed its rows");
        Settle(host);

        FileTreeNodeViewModel open = Note(host, "q-folder/s");
        Assert.True(open.IsExpanded && open.HasLoadedChildren, "premise: q-folder's load did not list the open s");
        Assert.Equal(["q-folder/s/y.md", "q-folder/s/x.md"], Paths(open.Children));
        SelectAndLand(host, Note(host, "q-folder/s/x.md"));
        var watch = new Watch(host, client: null);

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.Equal(["q-folder/s/x.md", "q-folder/s/y.md"], Paths(open.Children));
        watch.AssertRebuiltOnly("the pin", ["q-folder/s/y.md"]);
        watch.AssertNoTreeWork("the pin");
    });

    /// <summary>P16 (the diff red team's Major 1; Call 13 as the lead amended
    /// it on 2026-12-09): under Modified (newest) every folder ties on time, and
    /// so do notes of one time. Ties break on the name, case-folded, then on the
    /// path, as core lists a level, so the root keeps core's order (and
    /// <c>main</c>'s) before a pin of <c>n.md</c>, after it, after its unpin and
    /// after the refresh that follows, and none of those steps moves a row. Red
    /// on 3a286de6, whose tie-break was the path alone: <c>Bravo.md</c> before
    /// <c>alpha.md</c>, and <c>Archive</c>, <c>Projects</c>, <c>daily</c>.</summary>
    [Fact]
    public void RowsThatTieUnderADateSortKeepCoresOrderThroughAPinAndARefresh() => RunSta(() =>
    {
        using var host = new Host();
        DateTime same = Today(2);
        SeedNotes(
            host,
            ("Archive/a.md", Today(1)),
            ("Bravo.md", same),
            ("Projects/p.md", Today(1)),
            ("alpha.md", same),
            ("daily/d.md", Today(1)),
            ("n.md", Today(4)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        string[] order = ["n.md", "alpha.md", "Bravo.md", "Archive", "daily", "Projects"];
        Assert.Equal(order, Paths(host.Sidebar.RootNodes));

        foreach (string step in new[] { "the pin", "the unpin", "the refresh after the unpin" })
        {
            SelectAndLand(host, Note(host, "n.md"));
            var watch = new Watch(host, client: null);
            switch (step)
            {
                case "the pin":
                    host.Sidebar.PinCommand.Execute(null);
                    break;
                case "the unpin":
                    host.Sidebar.UnpinCommand.Execute(null);
                    break;
                default:
                    host.Sidebar.Refresh();
                    break;
            }

            Settle(host);

            Assert.Equal(order, Paths(host.Sidebar.RootNodes));
            watch.AssertRebuiltOnly(step, []);
            Assert.True(host.FocusChanges.Count == 0, $"{step} moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        }
    });

    /// <summary>P18 (Codex round 7): a sort or grouping change whose refresh
    /// failed, <c>q-folder</c> opened under it, then the change undone by a
    /// second change whose refresh failed too. The tree's record of its latest
    /// whole-tree publication matches the settings again, but
    /// <c>q-folder</c>'s rows show the other ordering. A pin of
    /// <c>q-folder/c.md</c> asks the refresh, which lists the folder as the
    /// settings ask, with the pin, so the next refresh moves no row. Red on
    /// 09a19259: the pin stepped <c>q-folder</c>'s rows in memory from the
    /// other ordering, moving a row the note does not pass (or leaving a date
    /// group's rows with grouping off), and started no tree work.</summary>
    [Theory]
    [InlineData("Name (Z to A) and back")]
    [InlineData("Group by date on and off")]
    public void APinInAFolderOpenedUnderAnUndoneChangeAsksTheRefresh(string change) => RunSta(() =>
    {
        using var host = new Host();
        // q-folder, r1.md and r2.md are the three root rows the host's start
        // asks for; q-folder is not listed until the fact opens it.
        SeedNotes(
            host,
            ("q-folder/a.md", Today(1)),
            ("q-folder/b.md", Today(3)),
            ("q-folder/c.md", Today(2)),
            ("r1.md", Today(6)),
            ("r2.md", Today(5)));
        host.Initialize();
        bool sort = change == "Name (Z to A) and back";
        if (!sort)
        {
            host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        }

        Settle(host);
        FileTreeNodeViewModel folder = Note(host, "q-folder");
        Assert.False(folder.HasLoadedChildren, "premise: q-folder was listed before the fact opened it");
        host.FailNextTreeWork();
        if (sort)
        {
            host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        }
        else
        {
            host.Sidebar.GroupByDate = true;
        }

        Settle(host);
        ExpandAndList(host, folder);
        Settle(host);
        Assert.Equal(
            sort ? ["q-folder/c.md", "q-folder/b.md", "q-folder/a.md"] : ["group:Today"],
            Paths(folder.Children));
        host.FailNextTreeWork();
        if (sort)
        {
            host.Sidebar.SortMode = SidebarSortMode.NameAscending;
        }
        else
        {
            host.Sidebar.GroupByDate = false;
        }

        Settle(host);
        Assert.False(host.Sidebar.IsTreePublicationPending, "premise: a publication is still to come");
        Assert.Equal(sort ? SidebarSortMode.NameAscending : SidebarSortMode.ModifiedNewest, host.Sidebar.SortMode);
        Assert.False(host.Sidebar.GroupByDate, "premise: Group by date is still on");
        Assert.True(
            sort
                ? Paths(folder.Children).SequenceEqual(["q-folder/c.md", "q-folder/b.md", "q-folder/a.md"])
                : folder.Children.Any(row => row.IsGroupHeader),
            "premise: the second change's failed refresh relisted q-folder");
        SelectAndLand(host, Note(host, "q-folder/c.md"));
        int started = host.TreeWorkStarted;
        host.Announced.Clear();

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.True(
            host.TreeWorkStarted > started,
            "the pin asked no refresh, though q-folder shows an ordering the settings no longer ask for");
        Assert.Equal(
            sort
                ? ["q-folder/c.md", "q-folder/a.md", "q-folder/b.md"]
                : ["q-folder/c.md", "q-folder/b.md", "q-folder/a.md"],
            Paths(Note(host, "q-folder").Children));
        Assert.Equal("q-folder/c.md", host.Sidebar.SelectedNode?.Path);
        Assert.Contains(host.Announced, said => SlateUniffiMethods.A11yRender(said).Text == "Pinned c.md.");
        FileTreeNodeViewModel[] pinned = [.. EveryRow(host.Sidebar.RootNodes)];

        host.Sidebar.Refresh();
        Settle(host);

        Assert.Equal(pinned, EveryRow(host.Sidebar.RootNodes));
    });

    // ---- helpers --------------------------------------------------------

    /// <summary>A pin or an unpin of <paramref name="path"/> from a dual-pane
    /// row (<see cref="HoldAListSelection"/>); nothing waits for a folder's
    /// load.</summary>
    private static void PinFromAList(Host host, string path, bool pin)
    {
        HoldAListSelection(host, path);
        (pin ? host.Sidebar.PinCommand : host.Sidebar.UnpinCommand).Execute(null);
        PumpedDispatcher.Drain();
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "Files pin fixture timed out.");

    private static DateTime Today(int minutes) => DateTime.Today.AddMinutes(minutes);

    /// <summary>The vault every fact but P9, P14, P15 and P16 starts from (the class's remarks),
    /// published, with its folders open and laid out; with
    /// <paramref name="grouped"/>, Group by date on first.</summary>
    private static Host OpenVault(bool grouped = false)
    {
        var host = new Host();
        try
        {
            SeedNotes(
                host,
                ("a-folder/child.md", Today(6)),
                ("a-folder/other.md", Today(5)),
                ("a-folder/sub/deep.md", Today(4)),
                ("a-folder/w.md", Today(3)),
                ("b.md", Today(9)),
                ("m.md", Today(8)),
                ("y.md", Today(7)),
                ("z-folder/child.md", Today(2)),
                ("z-folder/other.md", Today(1)));
            host.Initialize();
            if (grouped)
            {
                UseDateGroups(host);
            }

            foreach (string folder in new[] { "a-folder", "a-folder/sub", "z-folder" })
            {
                ExpandAndList(host, Note(host, folder));
            }

            Settle(host);
            return host;
        }
        catch
        {
            host.Dispose();
            throw;
        }
    }

    /// <summary>The tree's row at <paramref name="path"/>, at any depth, shown
    /// or not.</summary>
    private static FileTreeNodeViewModel Note(Host host, string path) =>
        EveryRow(host.Sidebar.RootNodes).Single(node => node is { IsGroupHeader: false, IsPlaceholder: false } && node.Path == path);

    /// <summary>A level's rows: each path, a date group as <c>group:</c> and
    /// its label, a placeholder as <c>~</c>.</summary>
    private static string[] Paths(IEnumerable<FileTreeNodeViewModel> level) =>
        [.. level.Select(node => node.IsGroupHeader ? "group:" + node.Name : node.IsPlaceholder ? "~" : node.Path)];

    /// <summary><paramref name="row"/> is the selection on both halves, and
    /// the only row selected.</summary>
    private static void AssertSelected(Host host, FileTreeNodeViewModel row)
    {
        Assert.True(
            ReferenceEquals(row, host.Sidebar.SelectedNode),
            $"the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not {row.Path}");
        Assert.Same(row, host.Tree.SelectedItem);
        Assert.Same(row, Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected));
        Assert.True(ContainerOf(host, row).IsSelected, $"{row.Path}'s container is not selected");
    }

    /// <summary>What a fact holds before the step it tests: every shown row's
    /// container, the client's elements, the newest intent and the tree work
    /// started, with the focus, announcement and open logs emptied.</summary>
    private sealed class Watch
    {
        private readonly Host _host;
        private readonly TreeClient? _client;
        private readonly List<string> _opened = [];
        private Dictionary<string, TreeViewItem> _containers = [];
        private long _intent;
        private int _treeWork;

        public Watch(Host host, TreeClient? client)
        {
            _host = host;
            _client = client;
            host.Sidebar.OpenTargetRequested += (_, request) => _opened.Add(request.Path);
            Again();
        }

        /// <summary>Holds everything again, for the next step.</summary>
        public void Again()
        {
            Settle(_host);
            _containers = ShownRowContainers(_host);
            _client?.HoldEveryRow();
            _intent = _host.Sidebar.NewestIntent;
            _treeWork = _host.TreeWorkStarted;
            _host.ForgetFocusChanges();
            _host.Announced.Clear();
            _opened.Clear();
        }

        public TreeViewItem ContainerHeld(string key) =>
            _containers.TryGetValue(key, out TreeViewItem? container)
                ? container
                : throw new InvalidOperationException($"premise: {key}'s row had no container");

        /// <summary>Every row of <paramref name="rebuilt"/> has a new container
        /// (or none yet, while the tree is hidden); every other row held keeps
        /// its own; with <paramref name="everyRowShown"/>, the tree shows the
        /// rows it held and <paramref name="added"/>, and no others; and every
        /// element the client holds is alive and is the one the tree
        /// shows.</summary>
        public void AssertRebuiltOnly(
            string step,
            IReadOnlyCollection<string> rebuilt,
            bool everyRowShown = true,
            IReadOnlyCollection<string>? added = null)
        {
            Dictionary<string, TreeViewItem> now = ShownRowContainers(_host);
            foreach (string key in rebuilt)
            {
                TreeViewItem held = ContainerHeld(key);
                Assert.False(
                    now.TryGetValue(key, out TreeViewItem? container) && ReferenceEquals(container, held),
                    $"{step}: {key}'s row kept its container, where the step moves it");
            }

            foreach ((string key, TreeViewItem held) in _containers.Where(pair => !rebuilt.Contains(pair.Key)))
            {
                Assert.True(
                    now.TryGetValue(key, out TreeViewItem? container) && ReferenceEquals(container, held),
                    $"{step}: {key}'s row has a new container");
            }

            if (everyRowShown)
            {
                Assert.Equal(
                    _containers.Keys.Concat(added ?? []).Order(StringComparer.Ordinal),
                    now.Keys.Order(StringComparer.Ordinal));
            }

            _client?.AssertEveryHeldRowShown(step);
        }

        /// <summary>The keys are still on <paramref name="row"/>'s container,
        /// the one held, with no focus change at all.</summary>
        public void AssertKeysStayOn(FileTreeNodeViewModel row, string step)
        {
            TreeViewItem held = ContainerHeld(row.Path);
            Assert.True(
                ReferenceEquals(held, Keyboard.FocusedElement),
                $"{step}: the keys are on {Keyboard.FocusedElement} ({(Keyboard.FocusedElement as FrameworkElement)?.DataContext}), not on {row.Path}'s row as held");
            Assert.True(
                _host.FocusChanges.Count == 0,
                $"{step}: the keys moved: {string.Join(" -> ", _host.FocusChanges.Select(focus => (focus as FrameworkElement)?.DataContext ?? focus))}");
        }

        /// <summary>The step said exactly <paramref name="said"/>, opened
        /// nothing and took no intent.</summary>
        public void AssertSaid(string step, params string[] said)
        {
            Assert.Equal(said, _host.Announced.Select(item => SlateUniffiMethods.A11yRender(item).Text));
            Assert.True(_opened.Count == 0, $"{step}: opened {string.Join(", ", _opened)}");
            Assert.True(_intent == _host.Sidebar.NewestIntent, $"{step}: took an intent ({_intent} to {_host.Sidebar.NewestIntent})");
        }

        /// <summary>Plan 47 CB-46 (#1955): the step said exactly
        /// <paramref name="said"/>, opened nothing and took one intent, the
        /// File action's seat of the row the keys are on.</summary>
        public void AssertSaidWithTheSeat(string step, params string[] said)
        {
            Assert.Equal(said, _host.Announced.Select(item => SlateUniffiMethods.A11yRender(item).Text));
            Assert.True(_opened.Count == 0, $"{step}: opened {string.Join(", ", _opened)}");
            Assert.True(_intent + 1 == _host.Sidebar.NewestIntent, $"{step}: took {_host.Sidebar.NewestIntent - _intent} intents, not the seat's one");
        }

        public void AssertNoTreeWork(string step) =>
            Assert.True(
                _treeWork == _host.TreeWorkStarted,
                $"{step}: started {_host.TreeWorkStarted - _treeWork} pieces of tree work");
    }

    /// <summary>A UI Automation client on other threads, as a screen reader
    /// connects: it walks the Files tree from its window's handle, holds each
    /// row's element and reads it live. It registers no event handler; on
    /// dispose it removes every handler UI Automation holds for the process and
    /// drops each element it held.</summary>
    private sealed class TreeClient : IDisposable
    {
        private readonly nint _window;
        private Dictionary<string, (AutomationElement Element, string Id)> _held = [];

        private TreeClient(nint window) => _window = window;

        public static TreeClient Connect(Host host)
        {
            LogListening("before the client connects");
            return new(Assert.IsType<HwndSource>(PresentationSource.FromVisual(host.Tree)).Handle);
        }

        /// <summary>Holds every row element the tree shows now.</summary>
        public void HoldEveryRow()
        {
            _held = Walk();
            Assert.True(_held.Count > 0, "premise: the client found no row in the Files tree");
        }

        /// <summary>Every held element is alive (it reads its name) and is the
        /// element the tree shows for its row now.</summary>
        public void AssertEveryHeldRowShown(string step)
        {
            Dictionary<string, (AutomationElement Element, string Id)> now = Walk();
            List<string> wrong = On(() =>
            {
                var lines = new List<string>();
                foreach ((string key, (AutomationElement element, string id)) in _held)
                {
                    try
                    {
                        _ = element.Current.Name;
                    }
                    catch (ElementNotAvailableException)
                    {
                        lines.Add($"{key}'s held element is gone");
                        continue;
                    }

                    if (!now.TryGetValue(key, out (AutomationElement Element, string Id) shown))
                    {
                        lines.Add($"the tree shows no {key}");
                    }
                    else if (shown.Id != id)
                    {
                        lines.Add($"the tree shows another element for {key}");
                    }
                }

                return lines;
            });
            Assert.True(wrong.Count == 0, $"{step}: {string.Join("; ", wrong)}");
        }

        public void Dispose()
        {
            _held = [];
            _ = On(() =>
            {
                Automation.RemoveAllEventHandlers();
                return 0;
            });
            LogListening("after the client's dispose");
        }

        /// <summary>Call 5: whether UI Automation counts a client as listening
        /// in this process. Logged before each client connects and after each
        /// dispose; if it stays true after a dispose, the tests that run later
        /// in the process run with a client listening, and that is a Call
        /// then.</summary>
        private static void LogListening(string when) =>
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"ClientsAreListening {when}: {System.Windows.Automation.Provider.AutomationInteropProvider.ClientsAreListening}");

        /// <summary>Every tree item UI Automation shows under the Files tree,
        /// keyed by its names from the root (each name's part before its first
        /// comma), with its runtime id.</summary>
        private Dictionary<string, (AutomationElement Element, string Id)> Walk() => On(() =>
        {
            var rows = new Dictionary<string, (AutomationElement Element, string Id)>(StringComparer.Ordinal);
            AutomationElement tree = AutomationElement.FromHandle(_window).FindFirst(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "FilesTree"))
                ?? throw new InvalidOperationException("the client found no Files tree");
            Visit(tree, string.Empty);
            return rows;

            void Visit(AutomationElement parent, string prefix)
            {
                TreeWalker walker = TreeWalker.ControlViewWalker;
                for (AutomationElement? child = walker.GetFirstChild(parent); child is not null; child = walker.GetNextSibling(child))
                {
                    if (child.Current.ControlType != ControlType.TreeItem)
                    {
                        continue;
                    }

                    string key = prefix + child.Current.Name.Split(',')[0].Trim();
                    rows[key] = (child, string.Join(".", child.GetRuntimeId()));
                    if (child.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out object pattern)
                        && ((ExpandCollapsePattern)pattern).Current.ExpandCollapseState == ExpandCollapseState.Expanded)
                    {
                        Visit(child, key + "/");
                    }
                }
            }
        });

        /// <summary>Runs <paramref name="work"/> on a thread of its own while
        /// this thread pumps, so the tree's provider answers.</summary>
        private static T On<T>(Func<T> work)
        {
            Task<T> task = Task.Run(work);
            PumpedDispatcher.PumpUntilDrained(task, TimeSpan.FromSeconds(60));
            return task.Result;
        }
    }
}

/// <summary>Plan 47 CB-41: a connected UI Automation client turns on what the
/// process raises for listeners, so the pin facts, whose client stays
/// connected through each fact, run alone. Other classes connect in-process
/// clients too (<see cref="FilesPinRowsTests"/>' remarks).</summary>
[CollectionDefinition(nameof(FilesPinRowsCollection), DisableParallelization = true)]
public sealed class FilesPinRowsCollection;
