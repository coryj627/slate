// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 44 WB-6 (#1522, #1515): every publication of the Files tree keeps the
/// rows it did not change — a date group's header and its rows too, an
/// organic publication's (after Slate's own mutation) too — and a selected row
/// the publication removed or rebuilt never takes the tree with it. A row that
/// is gone hands the keys to the nearest row that survived, focused without a
/// selection, with nothing opened and nothing said; a selected note the
/// publication only rebuilt (its date group changed, the grouping changed)
/// stays selected on its new row and takes the keys.
/// </summary>
public sealed partial class FilesRegionLandingTests
{
    /// <summary>Group by date on, notes in two buckets, and a note edited
    /// outside Slate that stays in its bucket: after the rescan every group
    /// header and every row under it is the element held before it, on screen
    /// with its own name. Until WB-6 no date group was ever kept, so every
    /// group and every row under it had a new element on every run
    /// (#1522).</summary>
    [Fact]
    public void ARescanKeepsEveryDateGroupAndEveryRowUnderIt() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)), ("p.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        Assert.Equal(["Today", "Older"], host.Sidebar.RootNodes.Select(node => node.Name));
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);
        Assert.Equal(["a.md", "b.md", "group:Older", "group:Today", "o.md", "p.md"], held.Keys.Order(StringComparer.Ordinal));

        RewriteOutsideSlate(host, "a.md", DateTime.Today.AddMinutes(4));
        RescanAndRefresh(host);

        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach ((string key, AutomationPeer row) in held)
        {
            Assert.True(shown.TryGetValue(key, out AutomationPeer? now), $"the rescan dropped {key}'s row");
            Assert.True(ReferenceEquals(row, now), $"the rescan gave {key}'s row a new element");
            AssertReadsAsAShownRow(row, key);
        }
        AssertTheSameContainers(host, heldContainers, held.Keys);
    });

    /// <summary>A date group the reader collapsed stays collapsed through a
    /// rescan: the same header, still closed. A fresh group is always built
    /// open, so the published header's expansion is the truth; opened, it
    /// lists its rows as they are now — a note that joined it while it was
    /// closed among them.</summary>
    [Fact]
    public void ACollapsedDateGroupStaysCollapsedThroughARescan() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)), ("p.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        older.IsExpanded = false;
        Settle(host);

        RewriteOutsideSlate(host, "a.md", DateTime.Today.AddMinutes(4));
        SeedNote(host, "q.md", DaysBack(62));
        RescanAndRefresh(host);

        Assert.Same(older, GroupHeader(host, "Older"));
        Assert.False(older.IsExpanded, "the rescan reopened the collapsed date group");
        older.IsExpanded = true;
        Settle(host);
        Assert.Equal(["o.md", "p.md", "q.md"], older.Children.Select(node => node.Path));
    });

    /// <summary>A note in "Older" rewritten now leaves "Older" for "Today":
    /// its old row is released, a fresh row for it is under "Today", and every
    /// other row and both headers keep their elements — a removal and an
    /// insertion, never the tree replaced.</summary>
    [Fact]
    public void ANoteWhoseDateBucketChangedLeavesOneGroupAndEntersAnother() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)), ("p.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel before = RowIn(GroupHeader(host, "Older"), "o.md");
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        RewriteOutsideSlate(host, "o.md", DateTime.Now);
        RescanAndRefresh(host);

        FileTreeNodeViewModel moved = RowIn(GroupHeader(host, "Today"), "o.md");
        Assert.NotSame(before, moved);
        Assert.DoesNotContain(GroupHeader(host, "Older").Children, node => node.Path == "o.md");
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach ((string key, AutomationPeer row) in held.Where(pair => pair.Key != "o.md"))
        {
            Assert.True(ReferenceEquals(row, shown[key]), $"the rescan gave {key}'s row a new element");
            AssertReadsAsAShownRow(row, key);
        }

        AssertReadsAsAShownRow(shown["o.md"], "o.md");
        AssertTheSameContainers(host, heldContainers, held.Keys.Where(key => key != "o.md"));
    });

    /// <summary>A note created through the sidebar — an organic publication,
    /// not a rescan's — keeps every row that was there: the same elements,
    /// on screen. The new note's row reads as a shown row, and the create's
    /// pending hand-off selects it and arms its inline rename. Until WB-6 an
    /// organic publication replaced the whole tree (#1515 case 1).</summary>
    [Fact]
    public void AnOrganicPublicationKeepsEveryRowItDidNotChange() => RunSta(() =>
    {
        using var host = new Host();
        host.Initialize(nested: true);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);
        bool renameArmed = false;
        host.Sidebar.InlineRenameRequested += () => renameArmed = true;

        host.Sidebar.CreateNoteCommand.Execute(null);
        Settle(host);

        FileTreeNodeViewModel created = host.Sidebar.RootNodes.Single(node => node.Path == "Untitled.md");
        Assert.Same(created, host.Sidebar.SelectedNode);
        Assert.True(renameArmed, "the create's inline rename was never armed");
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach ((string key, AutomationPeer row) in held)
        {
            Assert.True(ReferenceEquals(row, shown[key]), $"the create gave {key}'s row a new element");
            AssertReadsAsAShownRow(row, key);
        }

        AssertReadsAsAShownRow(shown["Untitled.md"], "Untitled.md");
        AssertTheSameContainers(host, heldContainers, held.Keys);
    });

    /// <summary>A rename through the sidebar names its successor
    /// (<c>RequestSelectionAt</c>), and the organic publication's pending
    /// selection seats it on the kept tree: the renamed row is selected, and
    /// every other row keeps its element.</summary>
    [Fact]
    public void ARenameCommitsPendingSelectionOnTheKeptTree() => RunSta(() =>
    {
        using var host = new Host();
        host.Initialize(nested: true);
        host.Sidebar.SelectedNode = host.Sidebar.RootNodes.Single(node => node.Path == "note1.md");
        Settle(host);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        host.Sidebar.MutationName = "renamed.md";
        Assert.True(host.Sidebar.TryRenameSelected());
        Settle(host);

        FileTreeNodeViewModel renamed = host.Sidebar.RootNodes.Single(node => node.Path == "renamed.md");
        Assert.Same(renamed, host.Sidebar.SelectedNode);
        Assert.True(renamed.IsSelected, "the renamed row's node is not selected");
        Assert.True(ContainerOf(host, renamed).IsSelected, "the renamed row's container is not selected");
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach ((string key, AutomationPeer row) in held.Where(pair => pair.Key != "note1.md"))
        {
            Assert.True(ReferenceEquals(row, shown[key]), $"the rename gave {key}'s row a new element");
        }
        AssertTheSameContainers(host, heldContainers, held.Keys.Where(key => key != "note1.md"));
    });

    /// <summary>#1515 case 3: the reader's selected note deleted outside
    /// Slate, then a rescan. The keys are on the next sibling's row — the
    /// same node, kept — focused without a selection: no container is
    /// selected, the tree has no selected item, the sidebar has no selected
    /// node, nothing opened and nothing said. Every other row keeps its
    /// element. Until WB-6 the removed selected row replaced the whole tree,
    /// because WPF's tree selects its first row — and opens its note — when
    /// the selected row's container leaves in place.</summary>
    [Fact]
    public void ARemovedSelectedRowLandsTheKeysOnItsNeighbourWithoutSelectingIt() => RunSta(() =>
    {
        using var host = new Host();
        host.Initialize();
        var opened = new List<string>();
        _ = LandOnSelected(host, "note1.md", opened);
        FileTreeNodeViewModel next = host.Sidebar.RootNodes.Single(node => node.Path == "note2.md");
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        File.Delete(Path.Combine(host.Root, "note1.md"));
        RescanAndRefresh(host);

        AssertKeysOnUnselected(next);
        AssertNothingSelected(host);
        Assert.Empty(opened);
        Assert.Empty(host.Announced);
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach ((string key, AutomationPeer row) in held.Where(pair => pair.Key != "note1.md"))
        {
            Assert.True(ReferenceEquals(row, shown[key]), $"the rescan gave {key}'s row a new element");
        }

        host.AssertKeysNeverOnAWindow();
        AssertTheSameContainers(host, heldContainers, held.Keys.Where(key => key != "note1.md"));
    });

    /// <summary>R-9 (a)'s "else": every row the reader's note had around it
    /// deleted outside Slate, and a new note created, then a rescan. No row
    /// survived, so the keys take the tree's own landing — its first row,
    /// unselected — through the same one resolver, on the publication that
    /// replaces the tree.</summary>
    [Fact]
    public void ARemovedSelectedRowWithNoSurvivorLandsOnTheTree() => RunSta(() =>
    {
        using var host = new Host();
        host.Initialize();
        var opened = new List<string>();
        _ = LandOnSelected(host, "note1.md", opened);

        foreach (string note in Directory.EnumerateFiles(host.Root, "*.md"))
        {
            File.Delete(note);
        }

        File.WriteAllText(Path.Combine(host.Root, "new.md"), "# New\n");
        RescanAndRefresh(host);

        AssertKeysOnUnselected(Assert.Single(host.Sidebar.RootNodes));
        AssertNothingSelected(host);
        Assert.Empty(opened);
        Assert.Empty(host.Announced);
        host.AssertKeysNeverOnAWindow();
    });

    /// <summary>The reader's note inside an open folder deleted outside
    /// Slate: the keys are on its next sibling in the folder, the same kept
    /// node, unselected, and the folder, its other notes and the root's rows
    /// keep their elements. The survivor is read from the row's place before
    /// the publication moves anything: the reconcile removes the row from the
    /// kept folder's own rows, so a walk of the old tree afterwards finds
    /// nothing below the root.</summary>
    [Fact]
    public void ARemovedSelectedRowInsideAnOpenFolderLandsTheKeysOnItsNextSibling() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("notes/a.md", DateTime.Now), ("notes/b.md", DateTime.Now), ("notes/c.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        FileTreeNodeViewModel notes = host.Sidebar.RootNodes.Single(node => node.Path == "notes");
        ExpandAndList(host, notes);
        FileTreeNodeViewModel next = RowIn(notes, "notes/c.md");
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(notes, "notes/b.md"), opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        File.Delete(Path.Combine(host.Root, "notes", "b.md"));
        RescanAndRefresh(host);

        AssertKeysOnUnselected(next);
        AssertNothingSelected(host);
        Assert.Empty(opened);
        Assert.Empty(host.Announced);
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach ((string key, AutomationPeer row) in held.Where(pair => pair.Key != "notes/b.md"))
        {
            Assert.True(ReferenceEquals(row, shown[key]), $"the rescan gave {key}'s row a new element");
        }
        AssertTheSameContainers(host, heldContainers, held.Keys.Where(key => key != "notes/b.md"));
    });

    /// <summary>R-9 (a)'s "else its parent": with the reader on a note in an
    /// open folder, every note in the folder deleted outside Slate (the
    /// folder stays): the keys are on the folder's row, unselected.</summary>
    [Fact]
    public void ARemovedSelectedRowWhoseOpenFolderEmptiedLandsTheKeysOnTheFolder() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("notes/a.md", DateTime.Now), ("notes/b.md", DateTime.Now), ("notes/c.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        File.WriteAllText(Path.Combine(host.Root, "notes", ".keep"), string.Empty);
        host.Initialize();
        FileTreeNodeViewModel notes = host.Sidebar.RootNodes.Single(node => node.Path == "notes");
        ExpandAndList(host, notes);
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(notes, "notes/b.md"), opened);

        foreach (string note in new[] { "a.md", "b.md", "c.md" })
        {
            File.Delete(Path.Combine(host.Root, "notes", note));
        }

        RescanAndRefresh(host);

        Assert.Same(notes, host.Sidebar.RootNodes.Single(node => node.Path == "notes"));
        AssertKeysOnUnselected(notes);
        AssertNothingSelected(host);
        Assert.Empty(opened);
        Assert.Empty(host.Announced);
    });

    /// <summary>Group by date on (newest first; Group by date sets that sort
    /// in place of a name sort): the reader's note in "Today" deleted
    /// outside Slate. The keys are on the next note in the kept group,
    /// unselected, and both headers keep their elements.</summary>
    [Fact]
    public void ARemovedSelectedRowUnderADateGroupLandsTheKeysOnItsNextSiblingInTheGroup() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("c.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel today = GroupHeader(host, "Today");
        Assert.Equal(["a.md", "b.md", "c.md"], today.Children.Select(node => node.Path));
        FileTreeNodeViewModel next = RowIn(today, "c.md");
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(today, "b.md"), opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        File.Delete(Path.Combine(host.Root, "b.md"));
        RescanAndRefresh(host);

        AssertKeysOnUnselected(next);
        AssertNothingSelected(host);
        Assert.Empty(opened);
        Assert.Empty(host.Announced);
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        Assert.True(ReferenceEquals(held["group:Today"], shown["group:Today"]), "the rescan gave Today's header a new element");
        Assert.True(ReferenceEquals(held["group:Older"], shown["group:Older"]), "the rescan gave Older's header a new element");
        AssertTheSameContainers(host, heldContainers, ["group:Today", "group:Older", "a.md", "c.md", "o.md"]);
    });

    /// <summary>Group by date on, a collapsed folder at the root (folders sort
    /// before the groups), "Today" holding only the reader's note and "Older"
    /// one more: the note deleted outside Slate empties "Today", and the keys
    /// are on the "Older" header — the next row at the gone group's level —
    /// unselected. A surviving date group's header is a row that can take
    /// the keys.</summary>
    [Fact]
    public void ARemovedSelectedRowThatEmptiesItsDateGroupLandsTheKeysOnTheNextGroup() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("archive/x.md", DaysBack(90)), ("t.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        Assert.Equal(["archive", string.Empty, string.Empty], host.Sidebar.RootNodes.Select(node => node.Path));
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(GroupHeader(host, "Today"), "t.md"), opened);

        File.Delete(Path.Combine(host.Root, "t.md"));
        RescanAndRefresh(host);

        Assert.DoesNotContain(host.Sidebar.RootNodes, node => node is { IsGroupHeader: true, Name: "Today" });
        AssertKeysOnUnselected(older);
        AssertNothingSelected(host);
        Assert.Empty(opened);
        Assert.Empty(host.Announced);
    });

    /// <summary>The reader's selected note in "Older" rewritten now, with a
    /// rename half typed in the name field: the rescan moves it to "Today"
    /// as a new row, and that row is the selection — the tree's selected
    /// item, its container selected and holding the keys, the only element
    /// the keys reached. The name field still holds what was typed, nothing
    /// opened, nothing was said, and every other row and both headers keep
    /// their elements. A row the reconcile did not keep is not always gone:
    /// a note of the same path the publication rebuilt is re-selected
    /// silently.</summary>
    [Fact]
    public void ASelectedNoteWhoseDateBucketChangedStaysSelectedOnItsNewRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("t.md", DateTime.Today.AddMinutes(1)), ("n.md", DaysBack(60)), ("o.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel before = RowIn(GroupHeader(host, "Older"), "n.md");
        var opened = new List<string>();
        _ = LandOnRow(host, before, opened);
        host.Sidebar.MutationName = "half-typed";
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);
        host.ForgetFocusChanges();

        RewriteOutsideSlate(host, "n.md", DateTime.Now);
        RescanAndRefresh(host);

        FileTreeNodeViewModel moved = RowIn(GroupHeader(host, "Today"), "n.md");
        Assert.NotSame(before, moved);
        Assert.Same(moved, host.Sidebar.SelectedNode);
        Assert.Same(moved, host.Tree.SelectedItem);
        TreeViewItem container = ContainerOf(host, moved);
        Assert.True(container.IsSelected, "the new row's container is not selected");
        Assert.Same(container, Keyboard.FocusedElement);
        Assert.All(host.FocusChanges, focus => Assert.Same(container, focus));
        Assert.Equal("half-typed", host.Sidebar.MutationName);
        Assert.Empty(opened);
        Assert.Empty(host.Announced);
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach (string key in new[] { "t.md", "o.md", "group:Today", "group:Older" })
        {
            Assert.True(ReferenceEquals(held[key], shown[key]), $"the rescan gave {key}'s row a new element");
        }
        AssertTheSameContainers(host, heldContainers, ["t.md", "o.md", "group:Today", "group:Older"]);
    });

    /// <summary>Group by date turned on under the reader's selected note —
    /// an organic publication, which now keeps rows — moves the note from the
    /// root into "Today". It stays the selection on its new row, which holds
    /// the keys and is the only element they reached; nothing opens and no
    /// selection is announced (the setter's own sort sentence may be), and
    /// the folder at the root keeps its element.</summary>
    [Fact]
    public void TurningGroupByDateOnKeepsTheSelectedNoteSelected() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("archive/x.md", DaysBack(90)), ("a.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("c.md", DateTime.Today.AddMinutes(1)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        var opened = new List<string>();
        _ = LandOnSelected(host, "b.md", opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        host.Sidebar.GroupByDate = true;
        Settle(host);

        FileTreeNodeViewModel moved = RowIn(GroupHeader(host, "Today"), "b.md");
        Assert.Same(moved, host.Sidebar.SelectedNode);
        TreeViewItem container = ContainerOf(host, moved);
        Assert.True(container.IsSelected, "the note's new row is not selected");
        Assert.Same(container, Keyboard.FocusedElement);
        Assert.All(host.FocusChanges, focus => Assert.Same(container, focus));
        Assert.Empty(opened);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Assert.True(ReferenceEquals(held["archive"], ShownRowElements(tree)["archive"]), "the folder's row got a new element");
        AssertTheSameContainers(host, heldContainers, ["archive"]);
    });

    /// <summary>The reader's selected note in "Today" dated sixty days back
    /// outside Slate while "Older" is collapsed: the note's new row is under
    /// the collapsed "Older" and is the selection, "Older" is the same header
    /// and still collapsed, and the keys are on its header — the row the
    /// reader sees — unselected. The tree has no selected item to show,
    /// nothing opened and nothing was said; opened, the group shows the note
    /// selected.</summary>
    [Fact]
    public void ASelectedNoteThatMovesIntoACollapsedDateGroupStaysSelectedWithTheKeysOnTheGroup() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Today.AddMinutes(2)), ("n.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        older.IsExpanded = false;
        Settle(host);
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(GroupHeader(host, "Today"), "n.md"), opened);

        RewriteOutsideSlate(host, "n.md", DaysBack(60));
        RescanAndRefresh(host);

        Assert.Same(older, GroupHeader(host, "Older"));
        Assert.False(older.IsExpanded, "the rescan opened the collapsed group");
        FileTreeNodeViewModel moved = RowIn(older, "n.md");
        Assert.Same(moved, host.Sidebar.SelectedNode);
        TreeViewItem header = ContainerOf(host, older);
        Assert.Same(header, Keyboard.FocusedElement);
        Assert.False(header.IsSelected, "the keys' landing selected the group's header");
        Assert.Null(host.Tree.SelectedItem);
        Assert.True(moved.IsSelected, "the note's new row does not hold the selection");
        Assert.Empty(opened);
        Assert.Empty(host.Announced);

        older.IsExpanded = true;
        Settle(host);
        Assert.Same(moved, host.Tree.SelectedItem);
        Assert.True(ContainerOf(host, moved).IsSelected, "opened, the group does not show the note selected");
        Assert.Empty(opened);
    });

    /// <summary>Codex round 2: the hidden selection left on a note the
    /// publication moved into a collapsed group lets go when the reader
    /// selects another row. Expanding the group later shows the note
    /// unselected: its container never comes back selected, so WPF never
    /// re-selects it, and nothing reopens or is announced.</summary>
    [Fact]
    public void AHiddenSelectedNoteLetsGoWhenAnotherRowIsSelected() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Today.AddMinutes(2)), ("n.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        older.IsExpanded = false;
        Settle(host);
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(GroupHeader(host, "Today"), "n.md"), opened);
        RewriteOutsideSlate(host, "n.md", DaysBack(60));
        RescanAndRefresh(host);
        FileTreeNodeViewModel hidden = RowIn(older, "n.md");
        Assert.True(hidden.IsSelected, "premise: the moved note does not hold the hidden selection");

        var later = new List<string>();
        FileTreeNodeViewModel other = LandOnRow(host, RowIn(GroupHeader(host, "Today"), "m.md"), later);
        Assert.False(hidden.IsSelected, "the hidden note kept its selection when another row took it");
        older.IsExpanded = true;
        Settle(host);

        Assert.Same(other, host.Sidebar.SelectedNode);
        Assert.Same(other, host.Tree.SelectedItem);
        Assert.False(ContainerOf(host, hidden).IsSelected, "the expanded group shows the abandoned note selected");
        Assert.Empty(later);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    });

    /// <summary>PR review (Codoki): the row taking the selection from a
    /// hidden selected note is a date group's header, which opens nothing
    /// itself. The header holds the tree's selection now, so the hidden
    /// note lets go of it all the same (S1). Expanding its group later shows
    /// the note unselected, and nothing reopens.</summary>
    [Fact]
    public void AHiddenSelectedNoteLetsGoWhenAGroupHeaderIsSelected() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Today.AddMinutes(2)), ("n.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        older.IsExpanded = false;
        Settle(host);
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(GroupHeader(host, "Today"), "n.md"), opened);
        RewriteOutsideSlate(host, "n.md", DaysBack(60));
        RescanAndRefresh(host);
        FileTreeNodeViewModel hidden = RowIn(older, "n.md");
        Assert.True(hidden.IsSelected, "premise: the moved note does not hold the hidden selection");

        var later = new List<string>();
        FileTreeNodeViewModel today = LandOnRow(host, GroupHeader(host, "Today"), later);
        Assert.False(hidden.IsSelected, "the hidden note kept its selection when a group header took it");
        older.IsExpanded = true;
        Settle(host);

        Assert.Same(today, host.Sidebar.SelectedNode);
        Assert.Same(today, host.Tree.SelectedItem);
        Assert.False(ContainerOf(host, hidden).IsSelected, "the expanded group shows the abandoned note selected");
        Assert.Empty(later);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    });

    /// <summary>Codex round 1 (high): the reader's selected note deleted
    /// through the sidebar. The delete lets go of the selection before its
    /// refresh, so the tree's own selected row is what leaves: it is
    /// deselected before its container does, and the keys land on its
    /// neighbour, unselected. WPF's tree selects no first row, nothing opens
    /// and no selection is announced; every other row keeps its
    /// element.</summary>
    [Fact]
    public void ADeleteThroughTheSidebarLandsTheKeysOnTheNeighbourAndOpensNothing() => RunSta(() =>
    {
        using var host = new Host();
        host.Initialize();
        var opened = new List<string>();
        _ = LandOnSelected(host, "note1.md", opened);
        FileTreeNodeViewModel next = host.Sidebar.RootNodes.Single(node => node.Path == "note2.md");
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        host.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.TrashCompletion.IsCompleted), "the delete never finished");
        Settle(host);

        Assert.False(File.Exists(Path.Combine(host.Root, "note1.md")), "premise: the delete left the note");
        AssertKeysOnUnselected(next);
        AssertNothingSelected(host);
        Assert.Empty(opened);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        foreach ((string key, AutomationPeer row) in held.Where(pair => pair.Key != "note1.md"))
        {
            Assert.True(ReferenceEquals(row, shown[key]), $"the delete gave {key}'s row a new element");
        }
        AssertTheSameContainers(host, heldContainers, held.Keys.Where(key => key != "note1.md"));
    });

    /// <summary>Codex round 1 (high, its sibling): the tree's selected row is
    /// a folder while the dual pane holds the selection — a note of that
    /// folder — and the folder is deleted outside Slate. The tree's row is
    /// deselected before its container leaves, so WPF selects no first row:
    /// nothing opens, no selection is announced, and the tree has no
    /// selected item.</summary>
    [Fact]
    public void ATreeRowSelectedBesideTheDualPanesSelectionLeavesWithoutOpeningAnything() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("y.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        host.Sidebar.IsDualPaneEnabled = true;
        var opened = new List<string>();
        FileTreeNodeViewModel docs = LandOnRow(host, host.Sidebar.RootNodes.Single(node => node.Path == "docs"), opened);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.DualPaneFiles.Any(node => node.Path == "docs/a.md")),
            "premise: the dual pane never listed the folder");
        host.Sidebar.SelectedNode = host.Sidebar.DualPaneFiles.Single(node => node.Path == "docs/a.md");
        Settle(host);
        Assert.True(docs.IsSelected, "premise: the tree's row let go of its selection");
        opened.Clear();
        host.Announced.Clear();

        Directory.Delete(Path.Combine(host.Root, "docs"), recursive: true);
        RescanAndRefresh(host);

        Assert.Null(host.Tree.SelectedItem);
        Assert.DoesNotContain(ShownRowContainers(host), pair => pair.Value.IsSelected);
        Assert.Empty(opened);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    });

    /// <summary>The red team's M1: the tree's selected row is not the
    /// sidebar's selection — a dual-pane row holds it, picked in the dual
    /// pane's own list — and the tree's row is edited outside Slate so that
    /// the sort would move it. Plan 47 CB-40 (#1669): the publication keeps
    /// the tree's rows while a list's row is selected, and the tree's own
    /// selected row anchors its level: it keeps its container, still
    /// selected, with the keys on it, and the rows the sort moves past it get
    /// new ones. WPF selects no first row, and nothing opens or is announced.
    /// (WB-6 replaced the tree here and landed the keys on the row's rebuilt
    /// row, unselected.)</summary>
    [Fact]
    public void AListSelectionBesideTheTreesRowPublishesWithoutOpeningAnything() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("d.md", DateTime.Today.AddMinutes(4)), ("c.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("a.md", DateTime.Today.AddMinutes(1)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        Assert.Equal(["d.md", "c.md", "b.md", "a.md"], host.Sidebar.RootNodes.Select(node => node.Path));
        var opened = new List<string>();
        FileTreeNodeViewModel treeRow = LandOnSelected(host, "b.md", opened);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "d.md");
        Assert.True(treeRow.IsSelected, "premise: the tree's row let go of its selection");
        Assert.Same(treeRow, FocusedNode());
        TreeViewItem container = ContainerOf(host, treeRow);
        opened.Clear();
        host.Announced.Clear();
        host.ForgetFocusChanges();

        RewriteOutsideSlate(host, "b.md", DateTime.Today.AddMinutes(5));
        RescanAndRefresh(host);

        Assert.Equal(["b.md", "d.md", "c.md", "a.md"], host.Sidebar.RootNodes.Select(node => node.Path));
        Assert.Same(container, ContainerOf(host, treeRow));
        Assert.Same(treeRow, host.Tree.SelectedItem);
        Assert.True(container.IsSelected, "the tree's row's container is not selected");
        Assert.Same(listRow, host.Sidebar.SelectedNode);
        Assert.Same(treeRow, FocusedNode());
        Assert.Empty(host.FocusChanges);
        Assert.Empty(opened);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    });

    /// <summary>Codex round 3 (high): two publications beside a list's
    /// selection, the second editing the tree's own selected row so the sort
    /// would move it. Plan 47 CB-40 (#1669): no publication moves a list's
    /// selection onto the tree (WB-6's first publication re-bound it by path,
    /// on both halves), so the second still reads the tree's row as the
    /// tree's own selection and anchors it. Neither publication lets a
    /// selected container leave, so nothing opens and no selection is
    /// announced.</summary>
    [Fact]
    public void TwoPublicationsBesideAListSelectionNeverOpenAnything() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("d.md", DateTime.Today.AddMinutes(4)), ("c.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("a.md", DateTime.Today.AddMinutes(1)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        var opened = new List<string>();
        _ = LandOnSelected(host, "b.md", opened);
        HoldAListSelection(host, "d.md");
        opened.Clear();
        host.Announced.Clear();

        RescanAndRefresh(host);
        RewriteOutsideSlate(host, "b.md", DateTime.Today.AddMinutes(5));
        RescanAndRefresh(host);

        Assert.Empty(opened);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
        Assert.True(
            EveryRow(host.Sidebar.RootNodes).Count(node => node.IsSelected) <= 1,
            "more than one tree row holds the selection");
    });

    /// <summary>Codex round 3: a note a publication moved into a collapsed
    /// group holds the hidden selection; the reader selects a list's row (a
    /// note of the dual pane's own listing, picked in its list), then a
    /// visible tree row. The tree row taking the selection clears every other
    /// selected tree node — the hidden one too — so the group opened later
    /// shows the note unselected and nothing reopens.</summary>
    [Fact]
    public void AHiddenSelectionLetsGoWhenATreeRowTakesItAfterAListRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("m.md", DateTime.Today.AddMinutes(2)), ("n.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel older = GroupHeader(host, "Older");
        older.IsExpanded = false;
        Settle(host);
        var opened = new List<string>();
        _ = LandOnRow(host, RowIn(GroupHeader(host, "Today"), "n.md"), opened);
        RewriteOutsideSlate(host, "n.md", DaysBack(60));
        RescanAndRefresh(host);
        FileTreeNodeViewModel hidden = RowIn(older, "n.md");
        Assert.True(hidden.IsSelected, "premise: the moved note does not hold the hidden selection");

        host.Sidebar.IsDualPaneEnabled = true;
        _ = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o.md");
        Assert.True(hidden.IsSelected, "a list's row took the tree's own selection");
        var later = new List<string>();
        FileTreeNodeViewModel other = LandOnRow(host, RowIn(GroupHeader(host, "Today"), "m.md"), later);
        Assert.False(hidden.IsSelected, "the hidden note kept its selection when a tree row took it");
        older.IsExpanded = true;
        Settle(host);

        Assert.Same(other, host.Sidebar.SelectedNode);
        Assert.False(ContainerOf(host, hidden).IsSelected, "the expanded group shows the abandoned note selected");
        Assert.Empty(later);
    });

    /// <summary>Codex round 1: a note created through the sidebar from a
    /// selected row takes the selection on both halves — the tree's
    /// selected item, its node and its container — and the row it was
    /// created from, which the publication now keeps, lets go of
    /// it.</summary>
    [Fact]
    public void CreatingFromASelectedRowMovesBothHalvesOfTheSelectionToTheNewRow() => RunSta(() =>
    {
        using var host = new Host();
        host.Initialize();
        var opened = new List<string>();
        FileTreeNodeViewModel from = LandOnSelected(host, "note1.md", opened);

        host.Sidebar.CreateNoteCommand.Execute(null);
        Settle(host);

        FileTreeNodeViewModel created = host.Sidebar.RootNodes.Single(node => node.Path == "Untitled.md");
        Assert.Same(created, host.Sidebar.SelectedNode);
        Assert.Same(created, host.Tree.SelectedItem);
        Assert.True(created.IsSelected, "the new row's node is not selected");
        Assert.True(ContainerOf(host, created).IsSelected, "the new row's container is not selected");
        Assert.False(from.IsSelected, "the row the note was created from still holds the selection");
        Assert.False(ContainerOf(host, from).IsSelected, "the row the note was created from still shows selected");
    });

    /// <summary>Codex round 1: a note duplicated from "Older" while "Today"
    /// is collapsed. The copy, modified now, joins the collapsed "Today",
    /// and the duplicate's named successor takes the selection — the copy's
    /// node, the original's let go of — and the keys land on the "Today"
    /// header holding it, which stays collapsed and unselected.</summary>
    [Fact]
    public void ADuplicateIntoACollapsedDateGroupLandsTheKeysOnTheGroupHoldingIt() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("t.md", DateTime.Today.AddMinutes(1)), ("o.md", DaysBack(60)), ("p.md", DaysBack(61)));
        host.Initialize();
        UseDateGroups(host);
        FileTreeNodeViewModel today = GroupHeader(host, "Today");
        today.IsExpanded = false;
        Settle(host);
        var opened = new List<string>();
        FileTreeNodeViewModel original = LandOnRow(host, RowIn(GroupHeader(host, "Older"), "o.md"), opened);

        host.Sidebar.DuplicateCommand.Execute(null);
        Settle(host);

        Assert.Same(today, GroupHeader(host, "Today"));
        Assert.False(today.IsExpanded, "the duplicate opened the collapsed group");
        FileTreeNodeViewModel copy = Assert.Single(today.Children, node => node.Path != "t.md");
        Assert.Same(copy, host.Sidebar.SelectedNode);
        Assert.True(copy.IsSelected, "the copy's node does not hold the selection");
        Assert.False(original.IsSelected, "the original still holds the selection");
        TreeViewItem header = ContainerOf(host, today);
        Assert.Same(header, Keyboard.FocusedElement);
        Assert.False(header.IsSelected, "the keys' landing selected the group's header");

        // Codex round 2's sibling: another row selected, the hidden copy lets
        // go, and the group opened later shows it unselected.
        var later = new List<string>();
        _ = LandOnRow(host, RowIn(GroupHeader(host, "Older"), "p.md"), later);
        Assert.False(copy.IsSelected, "the hidden copy kept its selection when another row took it");
        today.IsExpanded = true;
        Settle(host);
        Assert.False(ContainerOf(host, copy).IsSelected, "the expanded group shows the copy selected");
        Assert.Empty(later);
    });

    /// <summary>Codex round 4: a Reveal in File Tree waits for a note whose
    /// folder has not listed its rows yet, and the reader then duplicates
    /// another note. The duplicate's named successor is the newer intent, so
    /// the waiting Reveal is dropped: the copy takes the selection and the
    /// keys in one move, and the revealed note is not selected, opened or
    /// announced.</summary>
    [Fact]
    public void ADuplicateAfterAWaitingRevealSeatsTheCopyAndDropsTheReveal() => RunSta(() =>
    {
        using var host = new Host();
        var opened = new List<string>();
        FileTreeNodeViewModel original = WaitForAReveal(host, opened);

        host.Sidebar.DuplicateCommand.Execute(null);
        host.ReleaseTreeWork();
        SettleLoads(host);

        FileTreeNodeViewModel copy = Assert.Single(host.Sidebar.RootNodes, node => node.Path is not ("a.md" or "b.md" or "docs"));
        Assert.Same(copy, host.Sidebar.SelectedNode);
        Assert.True(copy.IsSelected, "the copy's node does not hold the selection");
        Assert.False(original.IsSelected, "the original still holds the selection");
        Assert.False(RevealedRow(host).IsSelected, "the waiting Reveal selected its note after the duplicate");
        Assert.Same(ContainerOf(host, copy), Assert.Single(host.FocusChanges));
        Assert.DoesNotContain("docs/n.md", opened);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);

        // Dropped, not deferred: a later publication seats nothing either.
        RescanAndRefresh(host);
        Assert.False(RevealedRow(host).IsSelected, "the waiting Reveal seated at a later publication");
        Assert.DoesNotContain("docs/n.md", opened);
    });

    /// <summary>Codex round 4's sibling: a note created through the sidebar
    /// while a Reveal waits. The create's rename arm is the newer intent: the
    /// new row takes the selection and its name field, and the revealed note
    /// is not selected or opened.</summary>
    [Fact]
    public void ACreateAfterAWaitingRevealSeatsTheNewRowAndDropsTheReveal() => RunSta(() =>
    {
        using var host = new Host();
        var opened = new List<string>();
        _ = WaitForAReveal(host, opened);

        host.Sidebar.CreateNoteCommand.Execute(null);
        host.ReleaseTreeWork();
        SettleLoads(host);

        FileTreeNodeViewModel created = host.Sidebar.RootNodes.Single(node => node.Path == "Untitled.md");
        Assert.Same(created, host.Sidebar.SelectedNode);
        Assert.True(created.IsSelected, "the new row's node does not hold the selection");
        Assert.False(RevealedRow(host).IsSelected, "the waiting Reveal selected its note after the create");
        Assert.DoesNotContain("docs/n.md", opened);

        // Dropped, not deferred: a later publication seats nothing either.
        RescanAndRefresh(host);
        Assert.False(RevealedRow(host).IsSelected, "the waiting Reveal seated at a later publication");
        Assert.DoesNotContain("docs/n.md", opened);
    });

    /// <summary>The round-4 fix's red team: a trash's work runs on a worker
    /// behind its progress bar, and the reader asks for a Reveal in File Tree
    /// from another surface while it runs, into a folder that has not listed
    /// its rows. That Reveal is newer than the trash, so the trash's focus
    /// restore keeps it and the trash's publication seats it: the revealed
    /// note takes the selection, as a Reveal does, and the keys move once, to
    /// its row.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARevealAskedDuringATrashSeatsWhenTheTrashPublishes(bool batch) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/n.md", DateTime.Now), ("a.md", DateTime.Now), ("b.md", DateTime.Now));
        host.Initialize();
        var opened = new List<string>();
        FileTreeNodeViewModel trashed = LandOnSelected(host, "a.md", opened);
        trashed.IsBatchSelected = batch;
        bool waited = false;
        host.Sidebar.TrashStagedForTesting = _ =>
        {
            Assert.True(host.Above.Focus());
            host.ForgetFocusChanges();
            host.Sidebar.SelectPathFromSurface("docs/n.md");
            waited = ReferenceEquals(trashed, host.Sidebar.SelectedNode);
        };

        // Plan 47 CB-39: the Reveal's folder load is held until the trash has
        // published, so the Reveal seats at one point only: the trash's
        // refresh cancels the held load and lists the folder itself.
        host.HoldTreeWork();
        (batch ? host.Sidebar.BatchTrashCommand : host.Sidebar.DeleteCommand).Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.TrashCompletion.IsCompleted), "the trash never finished");
        host.ReleaseTreeWork();
        SettleLoads(host);

        Assert.True(waited, "premise: the Reveal seated before the trash finished");
        Assert.False(File.Exists(Path.Combine(host.Root, "a.md")), "premise: the trash left the note");
        FileTreeNodeViewModel revealed = RevealedRow(host);
        Assert.Same(revealed, host.Sidebar.SelectedNode);
        Assert.True(revealed.IsSelected, "the revealed note's node does not hold the selection");
        Assert.Contains("docs/n.md", opened);
        TreeViewItem container = ContainerOf(host, revealed);
        Assert.True(container.IsKeyboardFocused, $"the keys are on {Keyboard.FocusedElement}, not on the revealed row");
        Assert.True(
            host.FocusChanges.Count == 1 && ReferenceEquals(host.FocusChanges[0], container),
            $"the keys moved {host.FocusChanges.Count} times");
    });

    /// <summary>The reader's <c>a.md</c> selected with the keys on it, then a
    /// Reveal in File Tree of <c>docs/n.md</c> asked while its folder is
    /// collapsed and unlisted. Plan 47 CB-39: the folder's own load seats a
    /// Reveal now, so the load is held and the Reveal waits; the fact releases
    /// it. The reader selects first, since a selection made after the Reveal
    /// is a newer intent that drops it.</summary>
    private static FileTreeNodeViewModel WaitForAReveal(Host host, List<string> opened)
    {
        SeedNotes(host, ("docs/n.md", DateTime.Now), ("a.md", DateTime.Now), ("b.md", DateTime.Now));
        host.Initialize();
        FileTreeNodeViewModel original = LandOnSelected(host, "a.md", opened);
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        Assert.False(docs.IsExpanded, "premise: the folder starts open");
        host.HoldTreeWork();
        host.Sidebar.SelectPathFromSurface("docs/n.md");
        Assert.False(docs.HasLoadedChildren, "premise: the folder listed its rows while its load was held");
        Assert.Same(original, host.Sidebar.SelectedNode);
        return original;
    }

    private static FileTreeNodeViewModel RevealedRow(Host host) =>
        host.Sidebar.RootNodes.Single(node => node.Path == "docs").Children.Single(node => node.Path == "docs/n.md");

    /// <summary>A delete through the dual pane lets go of the sidebar's
    /// selection before its refresh, and the tree's own row stays selected.
    /// A later edit outside Slate makes the sort move that row. The
    /// publication keeps rows (Plan 47 CB-40: whatever holds the selection;
    /// WB-6's S2 kept them here because nothing was selected), and the tree's
    /// selected row is anchored like the reader's row (S3): its container
    /// stays, so WPF selects no first row and nothing opens or is
    /// announced.</summary>
    [Fact]
    public void AfterADualPaneDeleteTheTreesSelectedRowStaysWhereTheSortWouldMoveIt() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("e.md", DateTime.Today.AddMinutes(5)), ("d.md", DateTime.Today.AddMinutes(4)), ("c.md", DateTime.Today.AddMinutes(3)), ("b.md", DateTime.Today.AddMinutes(2)), ("a.md", DateTime.Today.AddMinutes(1)));
        host.Initialize();
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        var opened = new List<string>();
        FileTreeNodeViewModel treeRow = LandOnSelected(host, "b.md", opened);
        TreeViewItem container = ContainerOf(host, treeRow);
        // Plan 47 CB-46 (#1955): the File actions take the row the keys are on, so the
        // reader's pick in the dual pane takes the keys there, as an arrow or a click does.
        host.Sidebar.IsDualPaneEnabled = true;
        Settle(host);
        _ = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "e.md");
        host.Sidebar.DeleteCommand.Execute(null);
        Assert.True(PumpedDispatcher.PumpUntil(() => host.Sidebar.TrashCompletion.IsCompleted), "the delete never finished");
        Settle(host);
        Assert.False(File.Exists(Path.Combine(host.Root, "e.md")), "premise: the delete left the note");
        Assert.Null(host.Sidebar.SelectedNode);
        Assert.True(treeRow.IsSelected, "premise: the tree's row let go of its selection");
        opened.Clear();
        host.Announced.Clear();

        RewriteOutsideSlate(host, "b.md", DateTime.Today.AddMinutes(6));
        RescanAndRefresh(host);

        Assert.Equal(["b.md", "d.md", "c.md", "a.md"], host.Sidebar.RootNodes.Select(node => node.Path));
        Assert.Same(treeRow, host.Sidebar.RootNodes[0]);
        Assert.Same(container, ContainerOf(host, treeRow));
        Assert.Same(treeRow, host.Tree.SelectedItem);
        Assert.Empty(opened);
        Assert.DoesNotContain(host.Announced, item => item is A11yEvent.RowSelected or A11yEvent.TreeFolderSelected);
    });

    /// <summary>The reader's selected note renamed through the sidebar: the
    /// rename names its successor, the publication's pending selection seats
    /// it, and the keys go to the renamed row in one move — the focus log
    /// names only that row's container, never a neighbour's on the way. The
    /// notes beside it keep their elements.</summary>
    [Fact]
    public void RenamingTheSelectedRowLandsTheKeysOnTheRenamedRowInOneFocusChange() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("c.md", DateTime.Now));
        host.Initialize();
        var opened = new List<string>();
        _ = LandOnSelected(host, "b.md", opened);
        AutomationPeer tree = TreePeer(host);
        Dictionary<string, AutomationPeer> held = ShownRowElements(tree);
        Dictionary<string, TreeViewItem> heldContainers = ShownRowContainers(host);

        host.Sidebar.MutationName = "bb.md";
        Assert.True(host.Sidebar.TryRenameSelected());
        Settle(host);

        FileTreeNodeViewModel renamed = host.Sidebar.RootNodes.Single(node => node.Path == "bb.md");
        Assert.Same(renamed, host.Sidebar.SelectedNode);
        TreeViewItem container = ContainerOf(host, renamed);
        Assert.True(container.IsSelected, "the renamed row is not selected");
        Assert.Same(container, Keyboard.FocusedElement);
        Assert.Same(container, Assert.Single(host.FocusChanges));
        Dictionary<string, AutomationPeer> shown = ShownRowElements(tree);
        Assert.True(ReferenceEquals(held["a.md"], shown["a.md"]), "the rename gave a.md's row a new element");
        Assert.True(ReferenceEquals(held["c.md"], shown["c.md"]), "the rename gave c.md's row a new element");
        AssertTheSameContainers(host, heldContainers, ["a.md", "c.md"]);
    });

    // ---- #2220: a folder's load under the reader ----------------------

    /// <summary>#2220 (the owner's answer of 2026-12-24: silently): the
    /// reader's keys are on a folder's "Loading…" row when the folder's load
    /// lists its rows. The row lets go of the selection before it leaves, and
    /// the folder takes it, on both halves and with the keys, silently:
    /// nothing opens (not its folder note), no selection line is said, and no
    /// intent is taken. Before, WPF selected the folder in the row's place and
    /// the window took that for the reader's pick: the folder's line was said,
    /// its note opened and an intent was taken.</summary>
    [Fact]
    public void AFolderLoadUnderTheReaderSelectsTheFolderSilently() => RunSta(() =>
    {
        using var host = new Host();
        var opened = new List<string>();
        (FileTreeNodeViewModel docs, FileTreeNodeViewModel loading) = ReaderOnALoadingRow(host, opened);
        long intent = host.Sidebar.NewestIntent;

        host.ReleaseTreeWork();
        SettleLoads(host);

        Assert.True(docs.HasLoadedChildren, "premise: docs never listed its rows");
        Assert.DoesNotContain(loading, EveryRow(host.Sidebar.RootNodes));
        AssertTheFolderSeatedSilently(host, docs, "the folder's load");
        Assert.True(ContainerOf(host, docs).IsKeyboardFocused, $"the keys are on {Keyboard.FocusedElement}, not on docs' row");
        AssertNothingOpenedOrSaid(host, opened, "the folder's load");
        Assert.Equal(intent, host.Sidebar.NewestIntent);
    });

    /// <summary>#2220: as above with the dual pane on, and the keys outside
    /// Files when the load lists (the reader moved on while the folder
    /// loaded). The folder takes the selection silently, the keys stay where
    /// the reader put them, and the dual pane is not listed again. Before, the
    /// folder's line was said, its note opened and the dual pane listed the
    /// folder again.</summary>
    [Fact]
    public void AFolderLoadUnderTheSelectionWithTheKeysOutsideFilesMovesNoKeys() => RunSta(() =>
    {
        using var host = new Host();
        var opened = new List<string>();
        (FileTreeNodeViewModel docs, _) = ReaderOnALoadingRow(host, opened, dualPane: true);
        Assert.True(host.Above.Focus(), "premise: the keys did not leave the tree");
        PumpedDispatcher.Drain();
        ResetLog(host, opened);
        int listings = 0;
        host.Sidebar.DualPaneFiles.CollectionChanged += (_, _) => listings++;
        long intent = host.Sidebar.NewestIntent;

        host.ReleaseTreeWork();
        SettleLoads(host);

        Assert.True(docs.HasLoadedChildren, "premise: docs never listed its rows");
        AssertTheFolderSeatedSilently(host, docs, "the folder's load");
        Assert.Same(host.Above, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the keys moved: {string.Join(" -> ", host.FocusChanges)}");
        AssertNothingOpenedOrSaid(host, opened, "the folder's load");
        Assert.True(listings == 0, $"the dual pane was listed again ({listings} changes)");
        Assert.Equal(intent, host.Sidebar.NewestIntent);
    });

    /// <summary>#2220: the reader's "Loading…" row is the tree's own selected
    /// row, and a dual-pane row holds the sidebar's selection and the keys
    /// (WB-6 S1 leaves the tree's row selected). When the load lists, the
    /// tree's row lets go and the tree selects nothing: a list's selection
    /// never moves onto the tree (CB-40 D2). The list's row keeps the
    /// selection and the keys, and nothing opens or is said. Before, WPF
    /// selected the folder and the window made it the sidebar's selection over
    /// the list's row, and opened its note.</summary>
    [Fact]
    public void AFolderLoadUnderTheTreesOwnRowLeavesAListsSelection() => RunSta(() =>
    {
        using var host = new Host();
        var opened = new List<string>();
        (FileTreeNodeViewModel docs, FileTreeNodeViewModel loading) = ReaderOnALoadingRow(host, opened, dualPane: true);
        FileTreeNodeViewModel listRow = PickInList(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "docs/n.md");
        ListBox list = host.ElementWithId<ListBox>("SidebarDualPane");
        ListBoxItem listContainer = Assert.IsAssignableFrom<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(listRow));
        Assert.True(listContainer.Focus(), "premise: the list's row did not take the keys");
        PumpedDispatcher.Drain();
        Assert.True(loading.IsSelected, "premise: the tree's own row let go of its selection when the list's row took it");
        Assert.Same(listRow, host.Sidebar.SelectedNode);
        ResetLog(host, opened);

        host.ReleaseTreeWork();
        SettleLoads(host);

        Assert.True(docs.HasLoadedChildren, "premise: docs never listed its rows");
        Assert.True(
            ReferenceEquals(listRow, host.Sidebar.SelectedNode),
            $"the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not the list's row");
        Assert.Same(listRow, list.SelectedItem);
        Assert.Null(host.Tree.SelectedItem);
        Assert.DoesNotContain(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
        Assert.Same(listContainer, Keyboard.FocusedElement);
        AssertNothingOpenedOrSaid(host, opened, "the folder's load");
    });

    /// <summary>#2220: the folder's load is cancelled (a refused close cancels
    /// every folder load), and the cancel row replaces the reader's
    /// "Loading…" row. The same replacement, so the same answer: the folder
    /// takes the selection and the keys silently. Before, the cancel row's
    /// replacement opened the folder as its load did.</summary>
    [Fact]
    public void ACancelledFolderLoadUnderTheReaderSelectsTheFolderSilently() => RunSta(() =>
    {
        using var host = new Host();
        var opened = new List<string>();
        (FileTreeNodeViewModel docs, FileTreeNodeViewModel loading) = ReaderOnALoadingRow(host, opened);
        long intent = host.Sidebar.NewestIntent;

        host.Sidebar.CancelChildExpansions();
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();
        Assert.True(
            docs.Children is [{ IsPlaceholder: true } cancelRow] && !ReferenceEquals(cancelRow, loading),
            "premise: no cancel row replaced docs' Loading… row");
        host.ReleaseTreeWork();
        SettleLoads(host);

        AssertTheFolderSeatedSilently(host, docs, "the cancel");
        Assert.True(ContainerOf(host, docs).IsKeyboardFocused, $"the keys are on {Keyboard.FocusedElement}, not on docs' row");
        AssertNothingOpenedOrSaid(host, opened, "the cancel");
        Assert.Equal(intent, host.Sidebar.NewestIntent);
    });

    /// <summary>#2220, the tree's own half: docs is far down a long root, the
    /// reader's keys took its "Loading…" row and left the tree, and the tree
    /// scrolled back to its top, so its recycling panel let go of docs' row
    /// and shows the first row. docs' load replaces the row with no container
    /// showing docs, and then a root note is deleted outside Slate (a Remove at
    /// the root). The folder holds the selection, the first row is not
    /// selected, and nothing opens or is said. Before, the tree's selected
    /// container had left with docs' row, so WPF selected the tree's first row
    /// at the Remove, and the window opened it and said it.</summary>
    [Fact]
    public void AFolderLoadWithItsRowScrolledOffOpensNoRowWhenATopRowLeaves() => RunSta(() =>
    {
        using var host = new Host();
        (string, DateTime)[] notes = [.. Enumerable.Range(0, 150).Select(index => ($"a{index:D3}.md", DateTime.Now)), ("docs/docs.md", DateTime.Now), ("docs/n.md", DateTime.Now)];
        SeedNotes(host, notes);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel first = host.Sidebar.RootNodes[0];
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        Assert.True(host.Sidebar.RootNodes.IndexOf(docs) >= 150, "premise: docs is not far down the root");
        ScrollViewer scroll = ShownShell.Descendants(host.Tree).OfType<ScrollViewer>().First();
        host.HoldTreeWork();
        docs.IsExpanded = true;
        scroll.ScrollToBottom();
        Assert.True(PumpedDispatcher.PumpUntil(DocsRowShown), "premise: the scroll never showed docs' row");
        FileTreeNodeViewModel loading = Assert.Single(docs.Children);
        Assert.True(loading is { IsPlaceholder: true, Name: "Loading…" }, $"premise: docs shows {loading.Name}, not its Loading… row");

        // The reader's arrow or click: the row takes the keys and selects itself.
        Assert.True(ContainerOf(host, loading).Focus(), "premise: the Loading… row did not take the keys");
        PumpedDispatcher.Drain();
        Assert.True(ReferenceEquals(loading, host.Sidebar.SelectedNode), "premise: the Loading… row's focus did not select it in the sidebar");

        // The keys leave the tree (a row with the keys is never recycled), and
        // the tree scrolls back to its top, far above docs.
        Assert.True(host.Beside.Focus(), "premise: the keys did not leave the tree");
        scroll.ScrollToTop();
        Assert.True(PumpedDispatcher.PumpUntil(DocsRowRecycledAndTheFirstShown), "premise: the scroll left docs' row its container, or showed no first row");
        ResetLog(host, opened);

        host.ReleaseTreeWork();
        Assert.True(PumpedDispatcher.PumpUntil(() => docs.HasLoadedChildren), "premise: docs never listed its rows");
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.ChildExpansionCompletion);
        File.Delete(Path.Combine(host.Root, "a075.md"));
        RescanAndRefresh(host);

        Assert.DoesNotContain(host.Sidebar.RootNodes, node => node.Path == "a075.md");
        Assert.True(
            ReferenceEquals(docs, host.Sidebar.SelectedNode),
            $"the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not docs");
        Assert.Same(docs, Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected));
        Assert.False(ReferenceEquals(first, host.Tree.SelectedItem), "the tree selected its first row");
        Assert.False(ContainerOf(host, first).IsSelected, "the tree's first row's container is selected");
        AssertNothingOpenedOrSaid(host, opened, "the folder's load and the removal");
        Assert.Same(host.Beside, Keyboard.FocusedElement);

        bool DocsRowShown()
        {
            host.Pane.UpdateLayout();
            return host.Tree.ItemContainerGenerator.ContainerFromItem(docs) is TreeViewItem row
                && row.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem;
        }

        bool DocsRowRecycledAndTheFirstShown()
        {
            host.Pane.UpdateLayout();
            return host.Tree.ItemContainerGenerator.ContainerFromItem(docs) is null
                && host.Tree.ItemContainerGenerator.ContainerFromIndex(0) is TreeViewItem;
        }
    });

    /// <summary>#2220, the guard: from the folder the load selected silently,
    /// the reader's own Down still acts: the folder's first row is selected,
    /// opened once and said once.</summary>
    [Fact]
    public void AnArrowFromTheSilentlySelectedFolderStillOpensItsNote() => RunSta(() =>
    {
        using var host = new Host();
        var opened = new List<string>();
        (FileTreeNodeViewModel docs, _) = ReaderOnALoadingRow(host, opened);
        host.ReleaseTreeWork();
        SettleLoads(host);
        Assert.True(host.Shell.LandOnFilesTree());
        PumpedDispatcher.Drain();
        Assert.Same(docs, FocusedNode());
        Assert.Same(docs, host.Sidebar.SelectedNode);
        ResetLog(host, opened);
        FileTreeNodeViewModel child = docs.Children[0];

        host.Press(Key.Down);

        Assert.Same(child, host.Sidebar.SelectedNode);
        Assert.True(child.IsSelected, $"{child.Path}'s node does not hold the selection");
        Assert.Same(child, FocusedNode());
        Assert.Equal([child.Path], opened);
        Assert.Equal([$"Selected: {Path.GetFileName(child.Path)}"], SelectionLines(host));
    });

    /// <summary>Plan 47 CB-46 (found on the way in 46-18c): the reader renames
    /// a folder with the dual pane on, and the keys go to one of the pane's
    /// rows, unselected, before the rename's publication lands. The
    /// publication seats the renamed folder, and the dual pane lists its
    /// files at their new paths. The keys stay in the dual pane, on a row of
    /// the new listing, still unselected; they never reach the window, and
    /// nothing opens or says a selection. Before, the pane kept the old
    /// paths, and the keys stayed on a row whose note was gone.</summary>
    [Fact]
    public void ARenamedFoldersDualPaneReloadKeepsTheKeysInThePane() => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        SelectAndLand(host, docs);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.DualPaneFiles.Any(row => row.Path == "docs/b.md")),
            "premise: the dual pane never listed the folder");
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();
        ListBox pane = host.ElementWithId<ListBox>("SidebarDualPane");
        host.HoldTreeWork();
        host.Sidebar.MutationName = "papers";
        Assert.True(host.Sidebar.TryRenameSelected());
        Assert.True(
            SelectorFocus.FocusItem(pane, host.Sidebar.DualPaneFiles.Single(row => row.Path == "docs/b.md")),
            "premise: the dual pane's row did not take the keys");
        PumpedDispatcher.Drain();
        Assert.Null(pane.SelectedItem);
        ResetLog(host, opened);

        host.ReleaseTreeWork();
        Settle(host);

        Assert.Equal(["papers/a.md", "papers/b.md"], host.Sidebar.DualPaneFiles.Select(row => row.Path).Order(StringComparer.Ordinal));
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem { DataContext: FileTreeNodeViewModel keys } item
                && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(item), pane)
                && host.Sidebar.DualPaneFiles.Contains(keys),
            $"the keys are on {Keyboard.FocusedElement}, not on a row of the dual pane's new listing");
        Assert.Null(pane.SelectedItem);
        Assert.Equal("papers", host.Sidebar.SelectedNode?.Path);
        AssertNothingOpenedOrSaid(host, opened, "the rename's publication");
        host.AssertKeysNeverOnAWindow();
    });

    /// <summary>Plan 47 CB-46 (46-18c): the dual pane follows
    /// the folder it lists to where every mutation before the publication left
    /// it, whatever the reader picked meanwhile. Each row holds the tree's
    /// work, renames docs to papers, does its step, and releases the
    /// publication. file-picked: the reader picks z.md, which ends the
    /// rename's seat; the pane kept docs' paths, which are gone, and lists
    /// papers' files now. later-rename: m.md is renamed to n.md, a rename that
    /// moved no folder and cleared the first one's record; the pane lists
    /// papers' files, and n.md holds the selection. undo-back: the rename is
    /// undone and z.md picked; the two moves come to none, so the pane relists
    /// docs' files, as new rows: a row Slate's own change left at an old path
    /// takes no File action, so it is never kept. folder-picked: the reader
    /// picks the folder box, which lists its own files at once, and the pane
    /// keeps them (a guard). ancestor: the pane lists docs/sub when docs is
    /// renamed, and the reader picks z.md; only the folder itself counted, so
    /// the pane kept docs/sub's paths, and it lists papers/sub's files now.
    /// The batch rows check docs and box and move them to archive in one
    /// Move To, in place of the rename. batch: z.md is picked; the batch
    /// carried nothing, so the pane kept
    /// docs' paths, and it lists archive/docs' files now. batch-undo: the
    /// move is undone and z.md picked; its changes come to none, so the pane
    /// relists docs' files the same way. batch-redo: the move is undone and
    /// redone, and z.md picked; the pane lists archive/docs' files.
    /// pane-off-on: the pane is turned off and on, which lists the
    /// selection's old folder, and nothing is picked. The pane no longer
    /// lists docs, so the follow lists nothing, and the seat of papers, where
    /// the pane's folder moved, lists papers' files (a guard).
    /// off-undo-on: the pane is turned off, which empties it and drops the
    /// record of where its folder moved, the rename is undone and the pane
    /// turned on, which lists docs' files afresh, so the publication keeps
    /// those rows (a guard).
    /// The publication opens nothing and says no selection line, and no read
    /// of the pane fails.</summary>
    [Theory]
    [InlineData("file-picked")]
    [InlineData("later-rename")]
    [InlineData("undo-back")]
    [InlineData("folder-picked")]
    [InlineData("ancestor")]
    [InlineData("batch")]
    [InlineData("batch-undo")]
    [InlineData("batch-redo")]
    [InlineData("pane-off-on")]
    [InlineData("off-undo-on")]
    public void TheDualPaneFollowsItsFolderWhateverHappensBeforeThePublication(string row) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(
            host,
            ("docs/a.md", DateTime.Now),
            ("docs/b.md", DateTime.Now),
            ("docs/sub/x.md", DateTime.Now),
            ("box/c.md", DateTime.Now),
            ("archive/k.md", DateTime.Now),
            ("m.md", DateTime.Now),
            ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        string listedFile = "docs/b.md";
        if (row == "ancestor")
        {
            docs.IsExpanded = true;
            Assert.True(
                PumpedDispatcher.PumpUntil(() => docs.Children.Any(child => child.Path == "docs/sub")),
                "premise: docs never listed its rows");
            host.Sidebar.SelectedNode = docs.Children.Single(child => child.Path == "docs/sub");
            listedFile = "docs/sub/x.md";
        }
        else
        {
            host.Sidebar.SelectedNode = docs;
        }

        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.DualPaneFiles.Any(file => file.Path == listedFile)),
            "premise: the dual pane never listed the folder");
        Settle(host);
        host.HoldTreeWork();
        if (row.StartsWith("batch", StringComparison.Ordinal))
        {
            docs.IsBatchSelected = true;
            host.Sidebar.RootNodes.Single(node => node.Path == "box").IsBatchSelected = true;
            host.Sidebar.MoveDestination = "archive";
            host.Sidebar.BatchMoveCommand.Execute(null);
            Assert.True(Directory.Exists(Path.Combine(host.Root, "archive", "docs")), "premise: docs was not moved to archive");
        }
        else
        {
            host.Sidebar.MutationName = "papers";
            Assert.True(host.Sidebar.TryRenameRow(docs), "premise: docs was not renamed");
        }

        FileTreeNodeViewModel[] kept = [];
        FileTreeNodeViewModel[] replaced = [];
        switch (row)
        {
            case "later-rename":
                host.Sidebar.SelectedNode = host.Sidebar.RootNodes.Single(node => node.Path == "m.md");
                PumpedDispatcher.Drain();
                host.Sidebar.MutationName = "n.md";
                Assert.True(host.Sidebar.TryRenameSelected(), "premise: m.md was not renamed");
                break;
            case "undo-back":
            case "batch-undo":
                host.Sidebar.UndoStructural();
                Assert.True(Directory.Exists(Path.Combine(host.Root, "docs")), "premise: the undo did not put docs back");
                replaced = [.. host.Sidebar.DualPaneFiles];
                host.Sidebar.SelectedNode = host.Sidebar.RootNodes.Single(node => node.Path == "z.md");
                break;
            case "batch-redo":
                host.Sidebar.UndoStructural();
                Assert.True(Directory.Exists(Path.Combine(host.Root, "docs")), "premise: the undo did not put docs back");
                host.Sidebar.RedoStructural();
                Assert.True(Directory.Exists(Path.Combine(host.Root, "archive", "docs")), "premise: the redo did not move docs again");
                host.Sidebar.SelectedNode = host.Sidebar.RootNodes.Single(node => node.Path == "z.md");
                break;
            case "pane-off-on":
                host.Sidebar.IsDualPaneEnabled = false;
                host.Sidebar.IsDualPaneEnabled = true;
                Assert.False(
                    host.Sidebar.DualPaneFiles.Any(file => file.Path.StartsWith("docs/", StringComparison.Ordinal)),
                    "premise: the pane turned on again still lists docs' files");
                break;
            case "off-undo-on":
                host.Sidebar.IsDualPaneEnabled = false;
                host.Sidebar.UndoStructural();
                Assert.True(Directory.Exists(Path.Combine(host.Root, "docs")), "premise: the undo did not put docs back");
                host.Sidebar.IsDualPaneEnabled = true;
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => host.Sidebar.DualPaneFiles.Any(file => file.Path == "docs/b.md")),
                    "premise: the pane turned on again did not list docs' files");
                kept = [.. host.Sidebar.DualPaneFiles];
                break;
            case "folder-picked":
                host.Sidebar.SelectedNode = host.Sidebar.RootNodes.Single(node => node.Path == "box");
                Assert.True(
                    PumpedDispatcher.PumpUntil(() => host.Sidebar.DualPaneFiles.Any(file => file.Path == "box/c.md")),
                    "premise: the pick of box never listed its files");
                kept = [.. host.Sidebar.DualPaneFiles];
                break;
            default:
                host.Sidebar.SelectedNode = host.Sidebar.RootNodes.Single(node => node.Path == "z.md");
                break;
        }

        PumpedDispatcher.Drain();
        ResetLog(host, opened);

        host.ReleaseTreeWork();
        Settle(host);

        string[] expected = row switch
        {
            "undo-back" or "batch-undo" or "off-undo-on" => new[] { "docs/a.md", "docs/b.md" },
            "folder-picked" => new[] { "box/c.md" },
            "ancestor" => new[] { "papers/sub/x.md" },
            "batch" or "batch-redo" => new[] { "archive/docs/a.md", "archive/docs/b.md" },
            _ => new[] { "papers/a.md", "papers/b.md" },
        };
        Assert.Equal(expected, host.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
        Assert.Equal(
            row switch { "later-rename" => "n.md", "folder-picked" => "box", "pane-off-on" => "papers", "off-undo-on" => "docs", _ => "z.md" },
            host.Sidebar.SelectedNode?.Path);
        if (kept.Length > 0)
        {
            Assert.True(
                kept.SequenceEqual(host.Sidebar.DualPaneFiles, ReferenceEqualityComparer.Instance),
                "the publication listed the pane afresh");
        }

        Assert.DoesNotContain(host.Sidebar.DualPaneFiles, file => replaced.Contains(file, ReferenceEqualityComparer.Instance));

        Assert.DoesNotContain(
            host.Announced,
            item => item is A11yEvent.HostComposed composed
                && composed.Text.StartsWith("Could not load folder files", StringComparison.Ordinal));
        AssertNothingOpenedOrSaid(host, opened, "the publication");
    });

    /// <summary>Plan 47 CB-46 (46-18c with 46-21b, #2094): a seat held for an
    /// open's answer keeps the dual pane's record, and the answer follows the
    /// pane's folder whatever it is. The pane lists docs; with the tree's work
    /// held, docs is renamed to papers and z.md to y.md, so the publication's
    /// seat is y.md, a file, and an open from elsewhere is asked before the
    /// publication lands. The publication holds the seat for the open's
    /// answer, and the pane still lists docs' rows. A refused open runs the
    /// held seat, and y.md is the selection. An open that opened drops the
    /// seat, and it stays dropped: y.md is not the selection, and the next
    /// publication does not seat it. Either way the pane lists papers' files
    /// when the answer comes, nothing opens and no selection line is said.
    /// Without the hold's copy of the record, a refused open's seat ran
    /// without it; an open that opened ran no follow at all. Either way the
    /// pane kept docs' paths, which are gone.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDualPaneFollowsItsFolderWhenTheOpenHoldingItsSeatIsAnswered(bool openSucceeds) => RunSta(() =>
    {
        using var host = new Host();
        SeedNotes(host, ("docs/a.md", DateTime.Now), ("docs/b.md", DateTime.Now), ("m.md", DateTime.Now), ("z.md", DateTime.Now));
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.IsDualPaneEnabled = true;
        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        host.Sidebar.SelectedNode = docs;
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.DualPaneFiles.Any(file => file.Path == "docs/b.md")),
            "premise: the dual pane never listed docs");
        Settle(host);
        host.HoldTreeWork();
        host.Sidebar.MutationName = "papers";
        Assert.True(host.Sidebar.TryRenameRow(docs), "premise: docs was not renamed");
        host.Sidebar.MutationName = "y.md";
        Assert.True(
            host.Sidebar.TryRenameRow(host.Sidebar.RootNodes.Single(node => node.Path == "z.md")),
            "premise: z.md was not renamed");
        host.Sidebar.OpenAskedInTheWorkspace("q.md");
        PumpedDispatcher.Drain();

        host.ReleaseTreeWork();
        Settle(host);

        Assert.Equal(new[] { "docs/a.md", "docs/b.md" }, host.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
        Assert.NotEqual("y.md", host.Sidebar.SelectedNode?.Path);
        ResetLog(host, opened);

        host.Sidebar.OpenAnsweredInTheWorkspace("q.md", opened: openSucceeds);
        Settle(host);

        if (openSucceeds)
        {
            Assert.NotEqual("y.md", host.Sidebar.SelectedNode?.Path);
        }
        else
        {
            Assert.Equal("y.md", host.Sidebar.SelectedNode?.Path);
        }

        Assert.Equal(new[] { "papers/a.md", "papers/b.md" }, host.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(
            host.Announced,
            item => item is A11yEvent.HostComposed composed
                && composed.Text.StartsWith("Could not load folder files", StringComparison.Ordinal));
        AssertNothingOpenedOrSaid(host, opened, "the open's answer");
        if (openSucceeds)
        {
            host.Sidebar.Refresh();
            Settle(host);

            Assert.NotEqual("y.md", host.Sidebar.SelectedNode?.Path);
            Assert.Equal(new[] { "papers/a.md", "papers/b.md" }, host.Sidebar.DualPaneFiles.Select(file => file.Path).Order(StringComparer.Ordinal));
            AssertNothingOpenedOrSaid(host, opened, "the publication after the answer");
        }
    });

    // ---- helpers --------------------------------------------------------

    /// <summary>#2220: a.md, b.md and the folder docs, holding its folder note
    /// docs/docs.md and docs/n.md (with the dual pane on when
    /// <paramref name="dualPane"/>). The reader lands on docs, Right opens it
    /// while its load is held, and Down puts the keys on its "Loading…" row,
    /// which selects itself as a row does when it takes the keys. The opens
    /// from here go to <paramref name="opened"/>; the focus log and the
    /// announcements are forgotten.</summary>
    private static (FileTreeNodeViewModel Docs, FileTreeNodeViewModel Loading) ReaderOnALoadingRow(Host host, List<string> opened, bool dualPane = false)
    {
        SeedNotes(host, ("a.md", DateTime.Now), ("b.md", DateTime.Now), ("docs/docs.md", DateTime.Now), ("docs/n.md", DateTime.Now));
        host.Initialize();
        if (dualPane)
        {
            host.Sidebar.IsDualPaneEnabled = true;
            Settle(host);
        }

        FileTreeNodeViewModel docs = host.Sidebar.RootNodes.Single(node => node.Path == "docs");
        Assert.True(docs.HasFolderNote, "premise: docs/docs.md is not docs' folder note");
        _ = LandOnRow(host, docs, opened);
        host.HoldTreeWork();
        host.Press(Key.Right);
        Assert.True(docs.IsExpanded, "premise: Right did not open docs");
        host.Pane.UpdateLayout();
        PumpedDispatcher.Drain();
        FileTreeNodeViewModel loading = Assert.Single(docs.Children);
        Assert.True(loading is { IsPlaceholder: true, Name: "Loading…" }, $"premise: docs shows {loading.Name}, not its Loading… row");

        host.Press(Key.Down);

        Assert.True(
            ReferenceEquals(loading, host.Sidebar.SelectedNode),
            $"premise: the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not docs' Loading… row");
        Assert.True(ReferenceEquals(loading, host.Tree.SelectedItem), "premise: the tree's selection is not docs' Loading… row");
        Assert.Same(loading, FocusedNode());
        ResetLog(host, opened);
        return (docs, loading);
    }

    /// <summary><paramref name="folder"/> holds the selection on both halves:
    /// the sidebar's, the only selected node, the tree's selected item and its
    /// container.</summary>
    private static void AssertTheFolderSeatedSilently(Host host, FileTreeNodeViewModel folder, string step)
    {
        Assert.True(
            ReferenceEquals(folder, host.Sidebar.SelectedNode),
            $"{step}: the selection is {host.Sidebar.SelectedNode?.Path ?? "nothing"}, not {folder.Path}");
        Assert.Same(folder, Assert.Single(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected));
        Assert.Same(folder, host.Tree.SelectedItem);
        Assert.True(ContainerOf(host, folder).IsSelected, $"{step}: {folder.Path}'s container is not selected");
    }

    /// <summary>Replaces the fixture's notes with <paramref name="notes"/>,
    /// each modified at its time (a note's date group reads it).</summary>
    internal static void SeedNotes(Host host, params (string Path, DateTime Modified)[] notes)
    {
        foreach (string note in Directory.EnumerateFiles(host.Root, "note*.md"))
        {
            File.Delete(note);
        }

        foreach ((string path, DateTime modified) in notes)
        {
            string full = Path.Combine(host.Root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, $"# {Path.GetFileNameWithoutExtension(path)}\n");
            File.SetLastWriteTime(full, modified);
        }
    }

    internal static IEnumerable<FileTreeNodeViewModel> EveryRow(IEnumerable<FileTreeNodeViewModel> level) =>
        level.SelectMany(node => EveryRow(node.Children).Prepend(node));

    /// <summary>A list's row holds the selection, as when the reader selects
    /// a dual-pane row: a row of the dual pane's own listing, at
    /// <paramref name="path"/>, set as the sidebar's selection the way the
    /// list's selection handler sets it. The tree keeps its own selected row
    /// and the keys.</summary>
    internal static void HoldAListSelection(Host host, string path)
    {
        var listRow = new FileTreeNodeViewModel(host.Sidebar, path, Path.GetFileName(path), isDirectory: false, level: 0, hasChildren: false);
        host.Sidebar.DualPaneFiles.Add(listRow);
        host.Sidebar.SelectedNode = listRow;
        Settle(host);
    }

    /// <summary>Every row of <paramref name="keys"/> still has the container
    /// it had: not merely the same node and peer, which outlive a
    /// container WPF recycles or regenerates.</summary>
    private static void AssertTheSameContainers(Host host, Dictionary<string, TreeViewItem> held, IEnumerable<string> keys)
    {
        Dictionary<string, TreeViewItem> now = ShownRowContainers(host);
        foreach (string key in keys)
        {
            Assert.True(now.TryGetValue(key, out TreeViewItem? container), $"{key}'s row has no container now");
            Assert.True(ReferenceEquals(held[key], container), $"{key}'s row has a new container");
        }
    }

    /// <summary>One more note, modified at <paramref name="modified"/>.</summary>
    private static void SeedNote(Host host, string path, DateTime modified)
    {
        string full = Path.Combine(host.Root, path);
        File.WriteAllText(full, $"# {Path.GetFileNameWithoutExtension(path)}\n");
        File.SetLastWriteTime(full, modified);
    }

    /// <summary>A note rewritten outside Slate, its modified time set to
    /// <paramref name="modified"/>.</summary>
    private static void RewriteOutsideSlate(Host host, string path, DateTime modified)
    {
        string full = Path.Combine(host.Root, path);
        File.WriteAllText(full, $"# {Path.GetFileNameWithoutExtension(path)}\n\nRewritten outside Slate.\n");
        File.SetLastWriteTime(full, modified);
    }

    private static DateTime DaysBack(int days) => DateTime.Now.AddDays(-days);

    /// <summary>Group by date on (it sets a newest-first sort in place of a
    /// name sort), published and laid out; its sort sentence forgotten.</summary>
    internal static void UseDateGroups(Host host)
    {
        host.Sidebar.GroupByDate = true;
        Settle(host);
        Assert.Contains(host.Sidebar.RootNodes, node => node.IsGroupHeader);
        host.Announced.Clear();
    }

    /// <summary>The sidebar's latest publication, and the layout and
    /// landings it schedules.</summary>
    internal static void Settle(Host host)
    {
        PumpedDispatcher.PumpUntilDrained(host.Sidebar.TreeRefreshCompletion);
        for (int round = 0; round < 2; round++)
        {
            host.Pane.UpdateLayout();
            PumpedDispatcher.Drain();
        }
    }

    internal static FileTreeNodeViewModel GroupHeader(Host host, string label) =>
        host.Sidebar.RootNodes.Single(node => node.IsGroupHeader && node.Name == label);

    private static FileTreeNodeViewModel RowIn(FileTreeNodeViewModel parent, string path) =>
        parent.Children.Single(node => node.Path == path);

    private static AutomationPeer TreePeer(Host host) =>
        Assert.IsAssignableFrom<AutomationPeer>(UIElementAutomationPeer.CreatePeerForElement(host.Tree));

    /// <summary>The realized container of <paramref name="node"/>, reached
    /// through each ancestor's own container.</summary>
    internal static TreeViewItem ContainerOf(Host host, FileTreeNodeViewModel node)
    {
        var path = new List<FileTreeNodeViewModel>();
        Assert.True(PathTo(host.Sidebar.RootNodes, node, path), $"{node} is not in the tree");
        ItemsControl owner = host.Tree;
        TreeViewItem? container = null;
        foreach (FileTreeNodeViewModel step in path)
        {
            container = owner.ItemContainerGenerator.ContainerFromItem(step) as TreeViewItem;
            Assert.True(container is not null, $"{step} has no container");
            owner = container;
        }

        return container!;

        static bool PathTo(IEnumerable<FileTreeNodeViewModel> level, FileTreeNodeViewModel target, List<FileTreeNodeViewModel> path)
        {
            foreach (FileTreeNodeViewModel row in level)
            {
                path.Add(row);
                if (ReferenceEquals(row, target) || PathTo(row.Children, target, path))
                {
                    return true;
                }

                path.RemoveAt(path.Count - 1);
            }

            return false;
        }
    }

    /// <summary>The keys are on <paramref name="row"/>'s container, which is
    /// not selected.</summary>
    internal static void AssertKeysOnUnselected(FileTreeNodeViewModel row)
    {
        Assert.True(
            Keyboard.FocusedElement is TreeViewItem { DataContext: FileTreeNodeViewModel focused } && ReferenceEquals(focused, row),
            $"the keys are on {Keyboard.FocusedElement} ({(Keyboard.FocusedElement as FrameworkElement)?.DataContext}), not on {row}'s row");
        Assert.False(((TreeViewItem)Keyboard.FocusedElement).IsSelected, $"the landing selected {row}'s row");
    }

    /// <summary>Nothing is selected, on either half: the tree has no
    /// selected item, no container in it is selected, no node says it is,
    /// and the sidebar has no selected node.</summary>
    private static void AssertNothingSelected(Host host)
    {
        Assert.Null(host.Tree.SelectedItem);
        Assert.Null(host.Sidebar.SelectedNode);
        Assert.DoesNotContain(ShownRowContainers(host), pair => pair.Value.IsSelected);
        Assert.DoesNotContain(EveryRow(host.Sidebar.RootNodes), node => node.IsSelected);
    }
}
