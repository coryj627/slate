// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using SlateWindows.Canvas;
using SlateWindows.Graph;
using static SlateWindows.Tests.FilesRegionLandingTests;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-18 (#1671), on every landing tree: the bare
/// <see cref="LandingTreeView"/> (the Files and Tags trees' class), the
/// canvas outline's tree and the Connections tree. A container that leaves
/// in a change to the tree's rows has its peer forget the rows under it, so
/// a held element of a row that left WITH its parent answers "element not
/// available" in the turn of the change, before any layout or client read.
/// A scroll, which clears containers with no change to any rows, resets
/// nothing and leaves no record behind, and a change that follows a scroll
/// in one turn leaves alone a container that serves another row by then.
/// </summary>
public sealed class LandingTreeTests
{
    public static TheoryData<string, string, string, string> LeavingArms()
    {
        var arms = new TheoryData<string, string, string, string>();
        foreach (string kind in (string[])["landing", "outline", "connections"])
        {
            foreach (string rows in (string[])["all", "standard", "recycling"])
            {
                foreach (string change in (string[])["remove", "clear", "swap", "remove-nested"])
                {
                    foreach (string reach in (string[])["tree", "container"])
                    {
                        arms.Add(kind, rows, change, reach);
                    }
                }
            }
        }

        return arms;
    }

    /// <summary>A tree of A (holding A1, which holds A1x, and A2) and B,
    /// all open. A client holds the elements of the rows under A, reached
    /// from the tree's own element or from A's container's (a row whose
    /// parent has no item element). Then A leaves (removed, the rows
    /// cleared, or the rows' source replaced), or A1 is removed from A.
    /// Every held row under the row that left answers "not available" at
    /// once.</summary>
    /// <param name="kind">The tree's class.</param>
    /// <param name="rows">Which rows the tree keeps containers for: all of
    /// them, or the rows in view (a container per row, or reused).</param>
    /// <param name="change">The change to the rows.</param>
    /// <param name="reach">Where the client's walk started.</param>
    [Theory]
    [MemberData(nameof(LeavingArms))]
    public void ALandingTreesLeavingParentForgetsItsRows(string kind, string rows, string change, string reach) => RunSta(() =>
    {
        var a = new Node("A");
        var a1 = new Node("A1");
        a1.Rows.Add(new Node("A1x"));
        a.Rows.Add(a1);
        a.Rows.Add(new Node("A2"));
        var roots = new ObservableCollection<Node> { a, new Node("B") };
        TreeView tree = Build(kind, rows, roots);
        using Shown shown = Show(tree);
        AutomationPeer from = reach == "tree"
            ? UIElementAutomationPeer.CreatePeerForElement(tree)
            : UIElementAutomationPeer.CreatePeerForElement(
                Assert.IsAssignableFrom<TreeViewItem>(tree.ItemContainerGenerator.ContainerFromItem(a)));
        Dictionary<string, AutomationPeer> held = Walk(from);
        Assert.All(["A1", "A1x", "A2"], name => Assert.True(held[name].IsEnabled(), $"premise: {name} read disabled before it left"));

        switch (change)
        {
            case "remove":
                Assert.True(roots.Remove(a));
                break;
            case "clear":
                roots.Clear();
                break;
            case "swap":
                tree.ItemsSource = new ObservableCollection<Node> { new("N") };
                break;
            default:
                Assert.True(a.Rows.Remove(a1));
                break;
        }

        string[] left = change == "remove-nested" ? ["A1x"] : ["A1", "A1x", "A2"];
        Assert.All(left, name => AssertNotAvailable(held[name], $"{name}, in the turn of the change"));
        shown.UpdateLayout();
        PumpedDispatcher.Drain();
        Assert.All(left, name => AssertNotAvailable(held[name], $"{name}, after the layout"));
        Assert.Equal(0, LeavingRowPeers.Held);
    });

    /// <summary>A tree of 120 open folders of two rows, 200 tall, its rows'
    /// elements held by a client, scrolled half way. The scroll clears the
    /// containers of the rows that left the view (in the layout, or in a
    /// later pass of its own when each row has its own container): each is
    /// recorded, none is reset (a reset inside layout is a recursive peer
    /// call), and the record is empty once the turn is over.</summary>
    /// <param name="rows">A container per row in view, or reused.</param>
    [Theory]
    [InlineData("standard")]
    [InlineData("recycling")]
    public void AScrollResetsNothingAndKeepsNoRecord(string rows) => RunSta(() =>
    {
        using Shown shown = ShowFolders(rows, out TreeView tree);
        int resets = LeavingRowPeers.Resets;
        int recorded = LeavingRowPeers.Recorded;

        ScrollHalfWay(tree);
        shown.UpdateLayout();

        // A tree with a container per row clears them in a pass of its own,
        // some time after the layout.
        Assert.True(
            PumpedDispatcher.PumpUntil(() => LeavingRowPeers.Recorded > recorded),
            "premise: the scroll cleared no container that had a peer");
        PumpedDispatcher.Drain();
        Assert.Equal(0, LeavingRowPeers.Held);
        Assert.Equal(resets, LeavingRowPeers.Resets);
    });

    /// <summary>The same tree, reusing its containers, scrolled half way
    /// and laid out; then, in the same turn, its last folder (far out of
    /// view, with no container) is removed. The removal resets the recorded
    /// containers that are still gone, and not the ones the layout has
    /// given to other rows: such a container's peer is its new row's
    /// now.</summary>
    [Fact]
    public void AChangeAfterAScrollLeavesAContainerThatServesAnotherRow() => RunSta(() =>
    {
        using Shown shown = ShowFolders("recycling", out TreeView tree);
        var roots = (ObservableCollection<Node>)tree.ItemsSource;
        ScrollHalfWay(tree);
        shown.UpdateLayout();
        int held = LeavingRowPeers.Held;
        int resets = LeavingRowPeers.Resets;
        int recorded = LeavingRowPeers.Recorded;
        Assert.True(held > 0, "premise: the scroll's layout recorded no container");

        roots.RemoveAt(roots.Count - 1);

        Assert.Equal(recorded, LeavingRowPeers.Recorded);
        Assert.Equal(0, LeavingRowPeers.Held);
        int reset = LeavingRowPeers.Resets - resets;
        Assert.True(reset < held, $"the change reset all {held} recorded containers, the reused ones too");
    });

    /// <summary>120 open folders of two rows in a bare landing tree, 200
    /// tall, shown, with every row in view reached by a client (so each
    /// container has a peer) and the record empty.</summary>
    private static Shown ShowFolders(string rows, out TreeView tree)
    {
        var roots = new ObservableCollection<Node>();
        for (int folder = 0; folder < 120; folder++)
        {
            var node = new Node($"F{folder}");
            node.Rows.Add(new Node($"F{folder}a"));
            node.Rows.Add(new Node($"F{folder}b"));
            roots.Add(node);
        }

        tree = Build("landing", rows, roots);
        tree.Height = 200;
        Shown shown = Show(tree);
        Dictionary<string, AutomationPeer> held = Walk(UIElementAutomationPeer.CreatePeerForElement(tree));
        Assert.True(held.ContainsKey("F0a"), "premise: the client reached no row of the first folder");
        Assert.False(held.ContainsKey("F119"), "premise: the tree keeps a container for every row");
        PumpedDispatcher.Drain();
        Assert.Equal(0, LeavingRowPeers.Held);
        return shown;
    }

    private static void ScrollHalfWay(TreeView tree)
    {
        ScrollViewer scroll = Descendant<ScrollViewer>(tree) ?? throw new InvalidOperationException("the tree has no scroll viewer");
        scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
    }

    private static TreeView Build(string kind, string rows, ObservableCollection<Node> roots)
    {
        TreeView tree = kind switch
        {
            "landing" => new LandingTreeView(),
            "outline" => new CanvasOutlineTree(),
            _ => new ConnectionsTree(),
        };
        VirtualizingPanel.SetIsVirtualizing(tree, rows != "all");
        VirtualizingPanel.SetVirtualizationMode(tree, rows == "recycling" ? VirtualizationMode.Recycling : VirtualizationMode.Standard);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(nameof(Node.Name)));
        tree.ItemTemplate = new HierarchicalDataTemplate(typeof(Node))
        {
            ItemsSource = new Binding(nameof(Node.Rows)),
            VisualTree = text,
        };
        var open = new Style(typeof(TreeViewItem));
        open.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, true));
        tree.ItemContainerStyle = open;
        tree.ItemsSource = roots;
        return tree;
    }

    private static Shown Show(TreeView tree)
    {
        var window = new Window
        {
            Content = tree,
            Width = 400,
            Height = 400,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        window.Show();
        window.UpdateLayout();
        PumpedDispatcher.Drain();
        return new Shown(window);
    }

    /// <summary>Every row under <paramref name="parent"/>, by name, each
    /// level's rows read afresh as a client reads them.</summary>
    private static Dictionary<string, AutomationPeer> Walk(AutomationPeer parent)
    {
        var rows = new Dictionary<string, AutomationPeer>(StringComparer.Ordinal);
        Visit(parent);
        return rows;

        void Visit(AutomationPeer level)
        {
            level.ResetChildrenCache();
            foreach (AutomationPeer child in level.GetChildren() ?? [])
            {
                if (child is ItemAutomationPeer { Item: Node node })
                {
                    rows[node.Name] = child;
                    Visit(child);
                }
            }
        }
    }

    private static T? Descendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T found)
            {
                return found;
            }

            if (Descendant<T>(child) is { } deeper)
            {
                return deeper;
            }
        }

        return null;
    }

    private static void RunSta(Action body) =>
        StaThread.RunPumped(body, TimeSpan.FromSeconds(120), "Landing tree fixture timed out.");

    private sealed class Node(string name)
    {
        public string Name { get; } = name;

        public ObservableCollection<Node> Rows { get; } = [];

        public override string ToString() => Name;
    }

    private sealed class Shown(Window window) : IDisposable
    {
        internal void UpdateLayout() => window.UpdateLayout();

        public void Dispose() => window.Close();
    }
}
