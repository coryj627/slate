// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-18 (#1671): a row that leaves the Files tree WITH its parent
/// (the last note of a date group, a row inside a folder a rescan removed,
/// a row of a replaced tree) answers UI Automation "element not available",
/// as a row that leaves alone does. It answered "enabled: false" for as long
/// as a client held it: nothing read its parent's rows again, so its parent
/// still listed it. NVDA reads the states of a row WPF deselects on its way
/// out, and said "unavailable" before the landing row.
/// </summary>
public sealed partial class FilesRegionLandingTests
{
    /// <summary>The issue's vault: grouped by date, a.md and b.md in "Today"
    /// and p.md alone in "Older". The reader on p.md deletes it through the
    /// sidebar, and "Older" leaves with it. The row's element, held from
    /// before, answers "not available" at once, and again after a client
    /// has walked the tree. The keys are on "Today", unselected, the only
    /// element they reached; nothing is selected.</summary>
    [Fact]
    public void ARowThatLeavesWithItsDateGroupAnswersNotAvailable() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(2)), ("b.md", DateTime.Today.AddMinutes(1)), ("p.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel today = GroupHeader(host, "Today");
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(GroupHeader(host, "Older"), "p.md"), opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Assert.True(held["p.md"].IsEnabled(), "premise: the row read disabled before it left");

        host.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.TrashCompletion.IsCompleted), "the delete never finished");
        Settle(host);

        Assert.False(File.Exists(Path.Combine(host.Root, "p.md")), "premise: the delete left the note");
        Assert.DoesNotContain(host.Sidebar.RootNodes, node => node is { IsGroupHeader: true, Name: "Older" });
        AssertNotAvailable(held["p.md"], "p.md's row, before any client read the tree again");
        _ = ShownRowElements(tree);
        AssertNotAvailable(held["p.md"], "p.md's row, after a client's walk");
        AssertNotAvailable(held["group:Older"], "Older's header, after a client's walk");
        AssertKeysOnUnselected(today);
        TreeViewItem landed = ContainerOf(host, today);
        Assert.All(host.FocusChanges, focus => Assert.Same(landed, focus));
        AssertNothingSelected(host);
        Assert.Empty(opened);
    });

    /// <summary>The control, true before CB-18: p.md and q.md in "Older",
    /// and the reader deletes p.md. "Older" stays, a client's walk reads its
    /// rows again, and p.md's held element answers "not
    /// available".</summary>
    [Fact]
    public void ARowThatLeavesAloneAnswersNotAvailable() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(1)), ("p.md", DaysBack(60)), ("q.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(older, "p.md"), opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);

        host.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.TrashCompletion.IsCompleted), "the delete never finished");
        Settle(host);

        Assert.Same(older, GroupHeader(host, "Older"));
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        AssertNotAvailable(held["p.md"], "p.md's row, after a client's walk");
        Assert.True(ReferenceEquals(held["q.md"], shown["q.md"]), "the delete gave q.md's row a new element");
        Assert.True(shown["q.md"].IsEnabled(), "q.md's row reads disabled");
        AssertKeysOnUnselected(RowIn(older, "q.md"));
    });

    /// <summary>A folder open on a sub-folder, open too, with the reader on
    /// a note of the sub-folder; the outer folder is removed outside Slate
    /// and a rescan drops its row. The sub-folder's row and the note's row
    /// left with it, two levels of rows under one leaving row: both held
    /// elements answer "not available" at once, and the outer folder's own
    /// after a client's walk.</summary>
    [Fact]
    public void ARowInsideAFolderARescanRemovesAnswersNotAvailable() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("outer/inner/x.md", DateTime.Now), ("outer/y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        FileTreeNodeViewModel outer = host.Sidebar.RootNodes.Single(node => node.Path == "outer");
        ExpandAndList(host, outer);
        FileTreeNodeViewModel inner = RowIn(outer, "outer/inner");
        ExpandAndList(host, inner);
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(inner, "outer/inner/x.md"), opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Assert.True(held["outer/inner/x.md"].IsEnabled(), "premise: the row read disabled before it left");

        Directory.Delete(Path.Combine(host.Root, "outer"), recursive: true);
        RescanAndRefresh(host);

        Assert.DoesNotContain(host.Sidebar.RootNodes, node => node.Path == "outer");
        AssertNotAvailable(held["outer/inner/x.md"], "the note's row, before any client read the tree again");
        AssertNotAvailable(held["outer/inner"], "the sub-folder's row, before any client read the tree again");
        AssertNotAvailable(held["outer/y.md"], "the outer folder's note, before any client read the tree again");
        _ = ShownRowElements(tree);
        AssertNotAvailable(held["outer"], "the outer folder's row, after a client's walk");
        AssertNotAvailable(held["outer/inner/x.md"], "the note's row, after a client's walk");
        AssertKeysOnUnselected(host.Sidebar.RootNodes.Single(node => node.Path == "z.md"));
        AssertNothingSelected(host);
        Assert.Empty(opened);
    });

    /// <summary>Group by date turned off with the reader on a note of
    /// "Older": the publication replaces the tree's rows, and the note is
    /// selected again on a new row. The elements of the rows the old tree
    /// showed inside its date groups, held from before, answer "not
    /// available" at once; the old headers' own after a client's
    /// walk.</summary>
    [Fact]
    public void ARowOfAReplacedTreeAnswersNotAvailable() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(2)), ("b.md", DateTime.Today.AddMinutes(1)), ("p.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel oldRow = RowIn(GroupHeader(host, "Older"), "p.md");
        var opened = new List<string>();
        _ = LandOnRow(host, oldRow, opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);

        host.Sidebar.GroupByDate = false;
        Settle(host);

        Assert.DoesNotContain(host.Sidebar.RootNodes, node => node.IsGroupHeader);
        FileTreeNodeViewModel again = host.Sidebar.RootNodes.Single(node => node.Path == "p.md");
        Assert.NotSame(oldRow, again);
        AssertNotAvailable(held["p.md"], "p.md's old row, before any client read the tree again");
        AssertNotAvailable(held["a.md"], "a.md's old row, before any client read the tree again");
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        AssertNotAvailable(held["group:Older"], "Older's header, after a client's walk");
        AssertNotAvailable(held["group:Today"], "Today's header, after a client's walk");
        AssertNotAvailable(held["p.md"], "p.md's old row, after a client's walk");
        Assert.True(shown["p.md"].IsEnabled(), "p.md's new row reads disabled");
        Assert.Same(again, host.Sidebar.SelectedNode);
        Assert.Same(ContainerOf(host, again), Keyboard.FocusedElement);
        Assert.Empty(opened);
    });

    /// <summary>The Tags tree, which a refresh empties and fills with new
    /// rows each time: "alpha" open on "alpha/beta", and a refresh. The old
    /// "alpha/beta" row left with the old "alpha" row; its held element
    /// answers "not available" at once.</summary>
    [Fact]
    public void ANestedTagThatLeavesOnARefreshAnswersNotAvailable() => RunSta(() =>
    {
        using var host = new Host();
        host.Initialize(tagged: true, nestedTag: true);
        FilesSidebarViewModel sidebar = host.Sidebar;
        TreeView tags = ShowTags(host);
        TreeViewItem nested = ExpandToNestedTag(host, tags);
        var oldTag = Assert.IsType<SidebarTagViewModel>(nested.DataContext);
        AutomationPeer tree = Assert.IsAssignableFrom<AutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(tags));
        AutomationPeer alpha = ItemPeerOf(tree, sidebar.Tags.Single(tag => tag.Full == "alpha"));
        AutomationPeer held = ItemPeerOf(alpha, oldTag);
        Assert.True(held.IsEnabled(), "premise: the nested tag's row read disabled before it left");

        sidebar.Refresh();
        PumpedDispatcher.PumpUntilDrained(sidebar.TreeRefreshCompletion);
        PumpedDispatcher.Drain();

        SidebarTagViewModel again = sidebar.Tags.Single(tag => tag.Full == "alpha").Children.Single(tag => tag.Full == "alpha/beta");
        Assert.NotSame(oldTag, again);
        AssertNotAvailable(held, "the old alpha/beta row, before any client read the tree again");
        tree.ResetChildrenCache();
        AssertNotAvailable(alpha, "the old alpha row, after a client read the tree's rows again");
        AssertNotAvailable(held, "the old alpha/beta row, after a client read the tree's rows again");
    });

    /// <summary>The element of <paramref name="item"/>'s row among
    /// <paramref name="parent"/>'s rows, read afresh as a client reads
    /// them.</summary>
    private static AutomationPeer ItemPeerOf(AutomationPeer parent, object item)
    {
        parent.ResetChildrenCache();
        return (parent.GetChildren() ?? []).Single(child => child is ItemAutomationPeer row && ReferenceEquals(row.Item, item));
    }

    /// <summary>A read of <paramref name="row"/>'s enabled state is refused
    /// as "element not available": the answer a client takes as "this row is
    /// gone". An answer of false is the defect, a row NVDA calls
    /// "unavailable".</summary>
    internal static void AssertNotAvailable(AutomationPeer row, string which)
    {
        bool? answered = null;
        try
        {
            answered = row.IsEnabled();
        }
        catch (ElementNotAvailableException)
        {
        }

        Assert.True(answered is null, $"{which} answered enabled: {answered}, not \"element not available\"");
    }
}
