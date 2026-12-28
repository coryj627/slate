// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-46 (46-50a, #2110): the dual pane relists its folder at every
/// publication of the Files tree, so a note deleted, added or renamed outside
/// Slate leaves or joins it without another pick of the folder. Its other rows
/// keep their containers, the list's mark and the keys, and when the row the
/// keys are on leaves, they land on the nearest row that stayed.
/// </summary>
public sealed partial class FilesRegionLandingTests
{
    /// <summary>The dual pane lists folder d (a.md, b.md, c.md) with the keys
    /// on the tree's d row; then a note changes outside Slate
    /// (<paramref name="change"/>): d/b.md deleted, d/0.md added above every
    /// row, or d/b.md renamed to d/e.md. The rescan's publication relists d:
    /// the pane lists d's files as they are now, every row it kept is the same
    /// row with the same container, the keys stay on d's row, and nothing
    /// opens or is said. Before the pane relisted at each publication, it
    /// listed d's files as they were at the pick.</summary>
    [Theory]
    [InlineData("deleted")]
    [InlineData("added")]
    [InlineData("renamed")]
    public void ANoteChangedOutsideSlateLeavesOrJoinsTheDualPaneAtThePublication(string change) => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel d = ShowThePaneOf(host, "d");
        Assert.Equal(["d/a.md", "d/b.md", "d/c.md"], PanePathsNow(host));
        string[] stays = change == "added" ? ["d/a.md", "d/b.md", "d/c.md"] : ["d/a.md", "d/c.md"];
        Dictionary<string, (FileTreeNodeViewModel Row, ListBoxItem Container)> held =
            stays.ToDictionary(path => path, path => (PaneRowAt(host, path), PaneItem(host, PaneRowAt(host, path))));
        ResetLog(host, opened);

        string[] expected;
        switch (change)
        {
            case "deleted":
                File.Delete(Path.Combine(host.Root, "d", "b.md"));
                expected = ["d/a.md", "d/c.md"];
                break;
            case "added":
                SeedNote(host, Path.Combine("d", "0.md"), DateTime.Now);
                expected = ["d/0.md", "d/a.md", "d/b.md", "d/c.md"];
                break;
            default:
                File.Move(Path.Combine(host.Root, "d", "b.md"), Path.Combine(host.Root, "d", "e.md"));
                expected = ["d/a.md", "d/c.md", "d/e.md"];
                break;
        }

        RescanAndRefresh(host);

        Assert.Equal(expected, PanePathsNow(host));
        foreach ((string path, (FileTreeNodeViewModel row, ListBoxItem container)) in held)
        {
            Assert.Same(row, PaneRowAt(host, path));
            Assert.True(ReferenceEquals(container, PaneItem(host, row)), $"{path}'s pane row has a new container");
        }

        Assert.Same(d, FocusedNode());
        Assert.Empty(host.FocusChanges);
        AssertNothingOpenedOrSaid(host, opened, change);
    });

    /// <summary>The dual pane lists d (a.md, b.md, c.md) and the reader picked
    /// <paramref name="gone"/> there by the keys; the note is deleted outside
    /// Slate. The publication takes its row out of the pane, the selection lets
    /// go of it silently, and the keys land on the nearest row that stayed,
    /// <paramref name="survivor"/>, the next row, or the row before when the
    /// gone row was the last: on its own container, unselected, in one focus
    /// change, never on a window, with nothing opened or said. Before the pane
    /// relisted at each publication, the gone note's row stayed with the keys
    /// on it.</summary>
    [Theory]
    [InlineData("d/b.md", "d/c.md")]
    [InlineData("d/c.md", "d/b.md")]
    public void TheKeysOnADualPaneRowWhoseNoteGoesLandOnItsNearestSurvivor(string gone, string survivor) => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "d");
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, gone);
        FileTreeNodeViewModel stays = PaneRowAt(host, survivor);
        ListBoxItem landing = PaneItem(host, stays);
        ResetLog(host, opened);

        File.Delete(Path.Combine(host.Root, gone.Replace('/', Path.DirectorySeparatorChar)));
        RescanAndRefresh(host);

        Assert.DoesNotContain(host.Sidebar.DualPaneFiles, row => ReferenceEquals(row, picked));
        Assert.Same(stays, PaneRowAt(host, survivor));
        Assert.Same(landing, Keyboard.FocusedElement);
        Assert.Same(landing, Assert.Single(host.FocusChanges));
        Assert.False(landing.IsSelected, $"the landing selected {survivor}'s pane row");
        Assert.Null(PaneList(host).SelectedItem);
        Assert.Null(host.Sidebar.SelectedNode);
        host.AssertKeysNeverOnAWindow();
        AssertNothingOpenedOrSaid(host, opened, "the deletion");
    });

    /// <summary>The dual pane lists d (a.md, b.md, c.md) with the keys on the
    /// d/b.md row the reader picked; every note in d is deleted outside Slate.
    /// The publication empties the pane, and the keys stay in the Files pane,
    /// never on a window. Before the pane relisted at each publication, it kept
    /// all three rows.</summary>
    [Fact]
    public void ADualPaneWhoseEveryNoteGoesLandsTheKeysInTheFilesPane() => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "d");
        _ = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "d/b.md");
        ResetLog(host, opened);

        foreach (string note in new[] { "a.md", "b.md", "c.md" })
        {
            File.Delete(Path.Combine(host.Root, "d", note));
        }

        RescanAndRefresh(host);

        Assert.Empty(host.Sidebar.DualPaneFiles);
        Assert.True(
            Keyboard.FocusedElement is DependencyObject keys && host.Pane.IsAncestorOf(keys),
            $"the keys left the Files pane for {Keyboard.FocusedElement}");
        host.AssertKeysNeverOnAWindow();
        AssertNothingOpenedOrSaid(host, opened, "the deletions");
    });

    /// <summary>The dual pane lists folder e, which holds no note, and Slate
    /// renames e to e2; then a note is written in e2 outside Slate. The pane
    /// lists e2 after the rename, and the rescan's publication relists it, so
    /// e2/n.md joins the pane. Before the pane relisted at each publication, the
    /// pane stayed empty.</summary>
    [Fact]
    public void AnEmptyPaneFolderRenamedBySlateTakesANoteWrittenThereLater() => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        _ = ShowThePaneOf(host, "e");
        Assert.Empty(host.Sidebar.DualPaneFiles);
        host.Sidebar.MutationName = "e2";
        Assert.True(host.Sidebar.TryRenameSelected(), "premise: e was not renamed");
        Settle(host);
        Assert.True(Directory.Exists(Path.Combine(host.Root, "e2")), "premise: the rename did not land on e2");

        SeedNote(host, Path.Combine("e2", "n.md"), DateTime.Now);
        RescanAndRefresh(host);

        Assert.Equal(["e2/n.md"], PanePathsNow(host));
    });

    /// <summary>The republish gate: the dual pane lists d and the reader picked
    /// d/b.md there by the keys; then two publications, each for a note in d
    /// rewritten outside Slate. Every pane row is the same row with the same
    /// container, the list's mark and the sidebar's selection stay on d/b.md,
    /// and the keys stay on its container, with no focus change and nothing
    /// opened or said. Green before the pane relisted at each publication,
    /// which left its rows alone; it fails a relist that replaces rows or lets
    /// the mark or the keys go.</summary>
    [Fact]
    public void TwoPublicationsKeepEveryDualPaneRowItsContainerTheListsMarkAndTheKeys() => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "d");
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "d/b.md");
        FileTreeNodeViewModel[] rows = [.. host.Sidebar.DualPaneFiles];
        ListBoxItem[] containers = [.. rows.Select(row => PaneItem(host, row))];
        ListBoxItem keys = PaneItem(host, picked);
        Assert.Same(keys, Keyboard.FocusedElement);
        ResetLog(host, opened);

        int publication = 0;
        foreach (string note in new[] { "c.md", "a.md" })
        {
            publication++;
            RewriteOutsideSlate(host, Path.Combine("d", note), DateTime.Now);
            RescanAndRefresh(host);

            Assert.Equal(rows, host.Sidebar.DualPaneFiles);
            for (int index = 0; index < rows.Length; index++)
            {
                Assert.True(ReferenceEquals(containers[index], PaneItem(host, rows[index])), $"publication {publication}: {rows[index].Path}'s pane row has a new container");
            }

            Assert.Same(picked, PaneList(host).SelectedItem);
            Assert.Same(picked, host.Sidebar.SelectedNode);
            Assert.Same(keys, Keyboard.FocusedElement);
            Assert.Empty(host.FocusChanges);
            AssertNothingOpenedOrSaid(host, opened, $"publication {publication}");
        }
    });

    /// <summary>A refresh asked while the dual pane lists d, with the tree's work
    /// held; then the reader picks folder g, which lists g's files; then the
    /// refresh publishes. The pane keeps g's files: the publication relists
    /// only the folder the pane lists when it lands, and only when no listing
    /// came after the refresh was asked for. Green before the pane relisted at
    /// each publication; it fails a relist that reads its folder at the refresh
    /// and shows it at the publication whatever came between.</summary>
    [Fact]
    public void ARefreshAskedBeforeAnotherFolderPickKeepsThatFoldersFiles() => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        _ = ShowThePaneOf(host, "d");
        host.HoldTreeWork();
        host.Sidebar.Refresh();
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "g"));
        Assert.Equal(["g/w.md"], PanePathsNow(host));

        host.ReleaseTreeWork();
        Settle(host);

        Assert.Equal(["g/w.md"], PanePathsNow(host));
    });

    /// <summary>The dual pane lists d (a.md, b.md, c.md) with the keys on the
    /// tree's d row. With the tree's work held, Slate renames d/a.md to d/n.md,
    /// which leaves d where it is, and an open from elsewhere is asked before
    /// the publication lands, so the publication holds its seat for the open's
    /// answer. Then the open is answered: refused, which runs the held seat, or
    /// opened, which drops it. Either way the pane lists d/b.md, d/c.md and
    /// d/n.md, not d/a.md, and nothing opens and no selection is said. Before
    /// the publication relisted a folder that a held seat's record left where
    /// it was, the pane kept d/a.md and left d/n.md out until another
    /// publication or a pick of the folder.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheDualPaneRelistsAFileRenamedInItsFolderWhileAnOpenHoldsTheSeat(bool openSucceeds) => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "d");
        host.HoldTreeWork();
        host.Sidebar.MutationName = "n.md";
        Assert.True(host.Sidebar.TryRenameRow(PaneRowAt(host, "d/a.md")), "premise: d/a.md was not renamed");
        host.Sidebar.OpenAskedInTheWorkspace("q.md");
        PumpedDispatcher.Drain();

        host.ReleaseTreeWork();
        Settle(host);
        ResetLog(host, opened);

        host.Sidebar.OpenAnsweredInTheWorkspace("q.md", opened: openSucceeds);
        Settle(host);

        Assert.Equal(["d/b.md", "d/c.md", "d/n.md"], PanePathsNow(host));
        AssertNothingOpenedOrSaid(host, opened, "the open's answer");
    });

    /// <summary>A listing read before Slate renames a file in the dual pane's
    /// folder never puts the file's old name back. The pane lists d (a.md,
    /// b.md, c.md); a refresh's worker reads d, and then Slate renames d/a.md
    /// to d/n.md before <paramref name="before"/> lands: "publication", that
    /// refresh's own publication; "answer", the answer of an open that the
    /// publication after Slate renamed d/b.md to d/e.md held its seat for. No
    /// d/a.md row joins the pane from the rename on, and once the rename's own
    /// publication lands the pane lists d's files as they are. Green before
    /// the publication relisted a folder that a held seat's record left where
    /// it was; it fails a publication or an answer that shows a listing read
    /// before the rename.</summary>
    [Theory]
    [InlineData("publication")]
    [InlineData("answer")]
    public void AListingReadBeforeAFileRenameNeverPutsTheOldNameBackInTheDualPane(string before) => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        _ = ShowThePaneOf(host, "d");
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            string[] expected;
            if (before == "publication")
            {
                var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                host.RunNextTreeWorkThrough(async (work, _) =>
                {
                    await Task.Run(work, CancellationToken.None).ConfigureAwait(false);
                    read.TrySetResult();
                    await held.Task.WaitAsync(Parks.Bound).ConfigureAwait(false);
                });
                host.Sidebar.Refresh();
                Assert.True(PumpedDispatcher.PumpUntil(() => read.Task.IsCompleted), "premise: the refresh's worker never read d");
                expected = ["d/b.md", "d/c.md", "d/n.md"];
            }
            else
            {
                host.HoldTreeWork();
                host.Sidebar.MutationName = "e.md";
                Assert.True(host.Sidebar.TryRenameRow(PaneRowAt(host, "d/b.md")), "premise: d/b.md was not renamed");
                host.Sidebar.OpenAskedInTheWorkspace("q.md");
                PumpedDispatcher.Drain();
                host.ReleaseTreeWork();
                Settle(host);
                host.HoldTreeWork();
                expected = ["d/c.md", "d/e.md", "d/n.md"];
            }

            List<string> added = TrackPaneAdds(host);
            host.Sidebar.MutationName = "n.md";
            Assert.True(host.Sidebar.TryRenameRow(PaneRowAt(host, "d/a.md")), "premise: d/a.md was not renamed");
            if (before == "answer")
            {
                host.Sidebar.OpenAnsweredInTheWorkspace("q.md", opened: false);
                PumpedDispatcher.Drain();
                Assert.DoesNotContain("d/a.md", added);
                host.ReleaseTreeWork();
            }

            held.TrySetResult();
            Settle(host);

            Assert.DoesNotContain("d/a.md", added);
            Assert.Equal(expected, PanePathsNow(host));
        }
        finally
        {
            held.TrySetResult();
        }
    });

    /// <summary>Plan 47 CB-46 (46-50b, #2110): o/b.md is pinned from the tree
    /// and the sidebar sorts by <paramref name="sort"/>, grouped by date or
    /// not; then the reader picks folder o and turns the dual pane on. The
    /// pane lists o's files in the order the tree lists them: the pins first,
    /// tied rows (a.md and f.md, modified at the same moment) by name, and
    /// with grouping on the date groups Today first, the pin first in its
    /// group, with no group rows. The pane's paths are the tree's own note
    /// rows for o, in their order. Before the pane took the tree's order, it
    /// listed o's files in the index's order (a.md, b.md, c.md, e.md, f.md)
    /// whatever the sort, the grouping and the pins.</summary>
    [Theory]
    [InlineData("NameAscending", false, new[] { "o/b.md", "o/a.md", "o/c.md", "o/e.md", "o/f.md" })]
    [InlineData("NameDescending", false, new[] { "o/b.md", "o/f.md", "o/e.md", "o/c.md", "o/a.md" })]
    [InlineData("ModifiedNewest", false, new[] { "o/b.md", "o/a.md", "o/f.md", "o/c.md", "o/e.md" })]
    [InlineData("ModifiedOldest", false, new[] { "o/b.md", "o/e.md", "o/c.md", "o/a.md", "o/f.md" })]
    [InlineData("ModifiedNewest", true, new[] { "o/a.md", "o/f.md", "o/c.md", "o/b.md", "o/e.md" })]
    [InlineData("ModifiedOldest", true, new[] { "o/a.md", "o/f.md", "o/c.md", "o/b.md", "o/e.md" })]
    public void TheDualPaneListsItsFolderInTheTreesOrderWithItsPinsFirst(string sort, bool grouped, string[] expected) => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        if (grouped)
        {
            UseDateGroups(host);
        }

        host.Sidebar.SortMode = Enum.Parse<SidebarSortMode>(sort);
        Settle(host);
        Assert.Equal(grouped, host.Sidebar.GroupByDate);
        PinInTheTree(host, "o/b.md");

        _ = ShowThePaneOf(host, "o");

        Assert.Equal(expected, PaneOrderNow(host));
        Assert.Equal(TreeFileOrderOf(host, "o"), PaneOrderNow(host));
        Assert.DoesNotContain(host.Sidebar.DualPaneFiles, row => row.IsGroupHeader);
    });

    /// <summary>The dual pane lists o (sorted by name) with o/b.md pinned, and
    /// the reader picked o/c.md there by the keys. Group by date on lists o
    /// in its date groups, the pin first in its group (a.md, f.md, c.md, b.md,
    /// e.md); off lists it by the date sort grouping left, the pin first
    /// (b.md, a.md, f.md, c.md, e.md). Each time the pane's rows are the same
    /// rows, c.md's row keeps its container and its UI Automation element, the
    /// list's mark, the selection and the keys, with no focus change, and
    /// nothing opens and no selection is said. Before the pane took the tree's
    /// order, grouping left the pane in the index's order.</summary>
    [Fact]
    public void GroupByDateOnAndOffReordersTheDualPaneAndKeepsTheKeysOnTheirRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        PinInTheTree(host, "o/b.md");
        _ = ShowThePaneOf(host, "o");
        Assert.Equal(["o/b.md", "o/a.md", "o/c.md", "o/e.md", "o/f.md"], PaneOrderNow(host));
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/c.md");
        Dictionary<string, FileTreeNodeViewModel> rows = host.Sidebar.DualPaneFiles.ToDictionary(row => row.Path);
        ListBoxItem keys = PaneItem(host, picked);
        AutomationPeer element = PaneElement(host, picked);
        Assert.Same(keys, Keyboard.FocusedElement);

        foreach ((string step, bool grouped, string[] expected) in new[]
        {
            ("grouping on", true, new[] { "o/a.md", "o/f.md", "o/c.md", "o/b.md", "o/e.md" }),
            ("grouping off", false, new[] { "o/b.md", "o/a.md", "o/f.md", "o/c.md", "o/e.md" }),
        })
        {
            ResetLog(host, opened);

            host.Sidebar.GroupByDate = grouped;
            Settle(host);

            Assert.Equal(expected, PaneOrderNow(host));
            foreach (FileTreeNodeViewModel row in host.Sidebar.DualPaneFiles)
            {
                Assert.True(ReferenceEquals(rows[row.Path], row), $"{step}: {row.Path}'s pane row is a new row");
            }

            Assert.True(ReferenceEquals(keys, PaneItem(host, picked)), $"{step}: c.md's pane row has a new container");
            Assert.True(ReferenceEquals(element, PaneElement(host, picked)), $"{step}: c.md's pane row has a new element");
            Assert.Same(picked, PaneList(host).SelectedItem);
            Assert.Same(picked, host.Sidebar.SelectedNode);
            Assert.Same(keys, Keyboard.FocusedElement);
            Assert.True(host.FocusChanges.Count == 0, $"{step} moved the keys: {string.Join(" -> ", host.FocusChanges)}");
            AssertNothingOpenedOrSaid(host, opened, step);
            Assert.Equal(TreeFileOrderOf(host, "o"), PaneOrderNow(host));
        }
    });

    /// <summary>The dual pane lists o (a.md, b.md, c.md, e.md, f.md, sorted by
    /// name) and the reader picked o/c.md there by the keys. Pin moves its row
    /// to the top of the pane, where the tree lists a pin, and Unpin puts it
    /// back after b.md. Each time the pane's rows are the same rows, c.md's
    /// row keeps its container and its UI Automation element, the list's
    /// mark, the selection and the keys, with no focus change, and nothing
    /// opens and no selection is said. Before the pane took the tree's order,
    /// the pin left c.md third.</summary>
    [Fact]
    public void APinAndAnUnpinInTheDualPaneMoveTheRowWhereTheTreeListsItAndKeepTheKeysOnIt() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "o");
        Assert.Equal(["o/a.md", "o/b.md", "o/c.md", "o/e.md", "o/f.md"], PaneOrderNow(host));
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/c.md");
        Dictionary<string, FileTreeNodeViewModel> rows = host.Sidebar.DualPaneFiles.ToDictionary(row => row.Path);
        ListBoxItem keys = PaneItem(host, picked);
        AutomationPeer element = PaneElement(host, picked);
        Assert.Same(keys, Keyboard.FocusedElement);

        foreach ((string step, ICommand command, string[] expected) in new[]
        {
            ("the pin", host.Sidebar.PinCommand, new[] { "o/c.md", "o/a.md", "o/b.md", "o/e.md", "o/f.md" }),
            ("the unpin", host.Sidebar.UnpinCommand, new[] { "o/a.md", "o/b.md", "o/c.md", "o/e.md", "o/f.md" }),
        })
        {
            ResetLog(host, opened);

            command.Execute(null);
            Settle(host);

            Assert.Equal(expected, PaneOrderNow(host));
            foreach (FileTreeNodeViewModel row in host.Sidebar.DualPaneFiles)
            {
                Assert.True(ReferenceEquals(rows[row.Path], row), $"{step}: {row.Path}'s pane row is a new row");
            }

            Assert.True(ReferenceEquals(keys, PaneItem(host, picked)), $"{step}: c.md's pane row has a new container");
            Assert.True(ReferenceEquals(element, PaneElement(host, picked)), $"{step}: c.md's pane row has a new element");
            Assert.Same(picked, PaneList(host).SelectedItem);
            Assert.Same(picked, host.Sidebar.SelectedNode);
            Assert.Same(keys, Keyboard.FocusedElement);
            Assert.True(host.FocusChanges.Count == 0, $"{step} moved the keys: {string.Join(" -> ", host.FocusChanges)}");
            AssertNothingOpenedOrSaid(host, opened, step);
        }
    });

    /// <summary>The dual pane lists o, sorted by name; the reader picked o/b.md
    /// there by the keys, so the list marks it, then moved the keys to
    /// o/c.md's row without selecting it, and pins it. The pin takes c.md, the
    /// row the keys are on, and moves it to the top, past the marked b.md. The
    /// keys stay on c.md's container with no focus change, so the reader hears
    /// "Pinned c.md." and no row read again; the selection is c.md, and the
    /// mark, which cannot keep its place, is let go silently. Nothing opens and
    /// no selection is said. Before the pane took the tree's order, the pin
    /// left c.md third.</summary>
    [Fact]
    public void APinOfTheKeysRowPastTheListsMarkKeepsTheKeysOnTheirContainer() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "o");
        FileTreeNodeViewModel marked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/b.md");
        FileTreeNodeViewModel keysRow = PaneRowAt(host, "o/c.md");
        ListBoxItem keys = KeysOnUnselected(host, keysRow);
        Assert.Same(marked, PaneList(host).SelectedItem);
        ResetLog(host, opened);

        host.Sidebar.PinCommand.Execute(null);
        Settle(host);

        Assert.Equal(["o/c.md", "o/a.md", "o/b.md", "o/e.md", "o/f.md"], PaneOrderNow(host));
        Assert.True(ReferenceEquals(keys, PaneItem(host, keysRow)), "the pin: c.md's pane row has a new container");
        Assert.Same(keys, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the pin moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        Assert.Same(keysRow, host.Sidebar.SelectedNode);
        Assert.Contains("Pinned c.md.", host.Announced.Select(item => SlateUniffiMethods.A11yRender(item).Text));
        AssertNothingOpenedOrSaid(host, opened, "the pin");
    });

    /// <summary>The dual pane lists o, sorted by name; the reader picked o/a.md
    /// there by the keys, so the list marks it, then moved the keys to
    /// o/f.md's row without selecting it, and a File action seated f.md as the
    /// selection. The sort becomes name descending, which puts f.md first and
    /// the marked a.md last. f.md's row keeps its container and the keys, with
    /// no focus change, and stays the selection; the mark, which cannot keep
    /// its place, is let go silently. Nothing opens and no selection is said.
    /// Before the pane took the tree's order, the sort left the pane in the
    /// index's order.</summary>
    [Fact]
    public void ASortThatTakesTheSeatedKeysRowPastTheListsMarkKeepsTheKeysOnTheirContainer() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "o");
        FileTreeNodeViewModel marked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/a.md");
        FileTreeNodeViewModel keysRow = PaneRowAt(host, "o/f.md");
        ListBoxItem keys = KeysOnUnselected(host, keysRow);
        Assert.True(host.Sidebar.SeatTheKeysRow(), "premise: f.md's pane row was not seated");
        PumpedDispatcher.Drain();
        Assert.Same(keysRow, host.Sidebar.SelectedNode);
        Assert.Same(marked, PaneList(host).SelectedItem);
        Assert.Same(keys, Keyboard.FocusedElement);
        ResetLog(host, opened);

        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        Settle(host);

        Assert.Equal(["o/f.md", "o/e.md", "o/c.md", "o/b.md", "o/a.md"], PaneOrderNow(host));
        Assert.True(ReferenceEquals(keys, PaneItem(host, keysRow)), "the sort: f.md's pane row has a new container");
        Assert.Same(keys, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the sort moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        Assert.Same(keysRow, host.Sidebar.SelectedNode);
        AssertNothingOpenedOrSaid(host, opened, "the sort");
    });

    /// <summary>The dual pane lists o, sorted by name, and the reader picked
    /// o/b.md there by the keys; then the sort becomes name descending. The
    /// sort's publication lists o's files in the tree's new order, and o/b.md's
    /// row keeps its container and its UI Automation element, the list's mark,
    /// the selection and the keys, with no focus change and nothing opened or
    /// said; every other row is the same row. Before the pane took the tree's
    /// order, the sort left the pane in the index's order.</summary>
    [Fact]
    public void ASortChangeListsTheDualPaneInTheTreesNewOrderAndKeepsTheKeysOnTheirRow() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "o");
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/b.md");
        Dictionary<string, FileTreeNodeViewModel> rows = host.Sidebar.DualPaneFiles.ToDictionary(row => row.Path);
        ListBoxItem keys = PaneItem(host, picked);
        AutomationPeer element = PaneElement(host, picked);
        ResetLog(host, opened);

        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        Settle(host);

        Assert.Equal(["o/f.md", "o/e.md", "o/c.md", "o/b.md", "o/a.md"], PaneOrderNow(host));
        foreach (FileTreeNodeViewModel row in host.Sidebar.DualPaneFiles)
        {
            Assert.True(ReferenceEquals(rows[row.Path], row), $"the sort: {row.Path}'s pane row is a new row");
        }

        Assert.True(ReferenceEquals(keys, PaneItem(host, picked)), "the sort: b.md's pane row has a new container");
        Assert.True(ReferenceEquals(element, PaneElement(host, picked)), "the sort: b.md's pane row has a new element");
        Assert.Same(picked, PaneList(host).SelectedItem);
        Assert.Same(picked, host.Sidebar.SelectedNode);
        Assert.Same(keys, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the sort moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        AssertNothingOpenedOrSaid(host, opened, "the sort");
    });

    /// <summary>The dual pane lists o, sorted by name, and the reader picked
    /// o/b.md there by the keys; then the pane's read fails and the sort
    /// becomes name descending. The publication cannot read o, so the pane
    /// keeps its rows, and they take the tree's new order in place: b.md's
    /// row keeps its container, the list's mark, the selection and the keys,
    /// with no focus change, and nothing opens and no selection or failure is
    /// said. Before the pane took the tree's order, the pane kept the index's
    /// order while the tree showed the new one.</summary>
    [Fact]
    public void ASortWhoseDualPaneReadFailsStillPutsThePaneInTheTreesNewOrder() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "o");
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/b.md");
        ListBoxItem keys = PaneItem(host, picked);
        host.Sidebar.DualPaneFilesPageForTests = (_, _, _) => throw new VaultException.Io("listing refused");
        ResetLog(host, opened);

        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        Settle(host);

        Assert.Equal(["o/f.md", "o/e.md", "o/c.md", "o/b.md", "o/a.md"], PaneOrderNow(host));
        Assert.True(ReferenceEquals(keys, PaneItem(host, picked)), "the sort: b.md's pane row has a new container");
        Assert.Same(picked, PaneList(host).SelectedItem);
        Assert.Same(picked, host.Sidebar.SelectedNode);
        Assert.Same(keys, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the sort moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        Assert.DoesNotContain(
            host.Announced.Select(item => SlateUniffiMethods.A11yRender(item).Text),
            text => text.StartsWith("Could not load folder files", StringComparison.Ordinal));
        AssertNothingOpenedOrSaid(host, opened, "the sort");
    });

    /// <summary>The dual pane lists o, sorted by name; the reader picked a note
    /// there by the keys, then moved the keys to the row beside it, below or
    /// above, without selecting it. The sort becomes name descending, which
    /// takes the keys' row past the picked one, so it cannot keep its place:
    /// it comes back in a new container, and the keys land on it once,
    /// unselected, never on a window. The picked row keeps its container, the
    /// list's mark and the selection, and nothing opens and no selection is
    /// said. Before the pane took the tree's order, the sort left the pane in
    /// the index's order.</summary>
    [Theory]
    [InlineData("o/a.md", "o/b.md")]
    [InlineData("o/b.md", "o/a.md")]
    public void TheKeysOnAnUnselectedDualPaneRowASortMovesLandBackOnItOnce(string pickedPath, string keysPath) => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        _ = ShowThePaneOf(host, "o");
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, pickedPath);
        ListBoxItem pickedItem = PaneItem(host, picked);
        FileTreeNodeViewModel keysRow = PaneRowAt(host, keysPath);
        _ = KeysOnUnselected(host, keysRow);
        Assert.Same(picked, host.Sidebar.SelectedNode);
        ResetLog(host, opened);

        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        Settle(host);

        Assert.Equal(["o/f.md", "o/e.md", "o/c.md", "o/b.md", "o/a.md"], PaneOrderNow(host));
        Assert.Same(keysRow, PaneRowAt(host, keysPath));
        Assert.True(ReferenceEquals(pickedItem, PaneItem(host, picked)), $"the sort: {pickedPath}'s pane row has a new container");
        ListBoxItem landing = PaneItem(host, keysRow);
        Assert.Same(landing, Keyboard.FocusedElement);
        Assert.Same(landing, Assert.Single(host.FocusChanges));
        Assert.False(landing.IsSelected, $"the landing selected {keysPath}'s pane row");
        Assert.Same(picked, PaneList(host).SelectedItem);
        Assert.Same(picked, host.Sidebar.SelectedNode);
        host.AssertKeysNeverOnAWindow();
        AssertNothingOpenedOrSaid(host, opened, "the sort");
    });

    /// <summary>The dual pane lists o, newest first (a.md, f.md, c.md, e.md,
    /// b.md); the reader picked o/a.md there by the keys, then moved the keys
    /// to o/c.md's row without selecting it. Outside Slate, c.md is deleted
    /// and e.md rewritten, so one publication takes c.md's row away and moves
    /// e.md to the top (e.md, a.md, f.md, b.md). The keys land where c.md
    /// would sit in the new order, on its next row, b.md: once, unselected,
    /// never on a window, with nothing opened or said. Before the landing read
    /// the new order, it took c.md's next row in the old order, e.md, now at
    /// the far end of the list.</summary>
    [Fact]
    public void TheKeysOnAGoneDualPaneRowLandBesideItsPlaceInTheNewOrder() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        _ = ShowThePaneOf(host, "o");
        Assert.Equal(["o/a.md", "o/f.md", "o/c.md", "o/e.md", "o/b.md"], PaneOrderNow(host));
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/a.md");
        _ = KeysOnUnselected(host, PaneRowAt(host, "o/c.md"));
        FileTreeNodeViewModel survivor = PaneRowAt(host, "o/b.md");
        ResetLog(host, opened);

        File.Delete(Path.Combine(host.Root, "o", "c.md"));
        RewriteOutsideSlate(host, Path.Combine("o", "e.md"), DateTime.Now.AddMinutes(1));
        RescanAndRefresh(host);

        Assert.Equal(["o/e.md", "o/a.md", "o/f.md", "o/b.md"], PaneOrderNow(host));
        Assert.Same(survivor, PaneRowAt(host, "o/b.md"));
        ListBoxItem landing = PaneItem(host, survivor);
        Assert.Same(landing, Keyboard.FocusedElement);
        Assert.Same(landing, Assert.Single(host.FocusChanges));
        Assert.False(landing.IsSelected, "the landing selected b.md's pane row");
        Assert.Same(picked, host.Sidebar.SelectedNode);
        host.AssertKeysNeverOnAWindow();
        AssertNothingOpenedOrSaid(host, opened, "the publication");
    });

    /// <summary>The republish gate in the tree's order: o/c.md is pinned, the
    /// sort is name descending, the dual pane lists o (c.md, f.md, e.md, b.md,
    /// a.md) and the reader picked o/b.md there by the keys. Two publications
    /// follow: o/a.md rewritten outside Slate, then o/d.md written there. The
    /// pane keeps the tree's order, the pin first, with o/d.md in its place;
    /// every row it had is the same row with the same container and UI
    /// Automation element, the list's mark and the selection stay on o/b.md,
    /// and the keys stay on its container, with no focus change and nothing
    /// opened or said. Before the pane took the tree's order, it listed o in
    /// the index's order.</summary>
    [Fact]
    public void TwoPublicationsKeepThePinnedDualPaneInTheTreesOrderWithEveryRowTheMarkAndTheKeys() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        Settle(host);
        PinInTheTree(host, "o/c.md");
        _ = ShowThePaneOf(host, "o");
        Assert.Equal(["o/c.md", "o/f.md", "o/e.md", "o/b.md", "o/a.md"], PaneOrderNow(host));
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/b.md");
        FileTreeNodeViewModel[] rows = [.. host.Sidebar.DualPaneFiles];
        ListBoxItem[] containers = [.. rows.Select(row => PaneItem(host, row))];
        AutomationPeer[] elements = [.. rows.Select(row => PaneElement(host, row))];
        ListBoxItem keys = PaneItem(host, picked);
        Assert.Same(keys, Keyboard.FocusedElement);
        ResetLog(host, opened);

        foreach ((string step, string[] expected) in new[]
        {
            ("the rewrite", new[] { "o/c.md", "o/f.md", "o/e.md", "o/b.md", "o/a.md" }),
            ("the new note", new[] { "o/c.md", "o/f.md", "o/e.md", "o/d.md", "o/b.md", "o/a.md" }),
        })
        {
            if (step == "the rewrite")
            {
                RewriteOutsideSlate(host, Path.Combine("o", "a.md"), DateTime.Now);
            }
            else
            {
                SeedNote(host, Path.Combine("o", "d.md"), DateTime.Now);
            }

            RescanAndRefresh(host);

            Assert.Equal(expected, PaneOrderNow(host));
            for (int index = 0; index < rows.Length; index++)
            {
                Assert.True(ReferenceEquals(rows[index], PaneRowAt(host, rows[index].Path)), $"{step}: {rows[index].Path}'s pane row is a new row");
                Assert.True(ReferenceEquals(containers[index], PaneItem(host, rows[index])), $"{step}: {rows[index].Path}'s pane row has a new container");
                Assert.True(ReferenceEquals(elements[index], PaneElement(host, rows[index])), $"{step}: {rows[index].Path}'s pane row has a new element");
            }

            Assert.Same(picked, PaneList(host).SelectedItem);
            Assert.Same(picked, host.Sidebar.SelectedNode);
            Assert.Same(keys, Keyboard.FocusedElement);
            Assert.True(host.FocusChanges.Count == 0, $"{step} moved the keys: {string.Join(" -> ", host.FocusChanges)}");
            AssertNothingOpenedOrSaid(host, opened, step);
        }
    });

    /// <summary>The tree listed o in its date groups (sorted by the latest
    /// change, o/b.md pinned: a.md, f.md, c.md, b.md, e.md); then midnight
    /// passes, which moves c.md from Yesterday to b.md's and e.md's group, and
    /// the dual pane is turned on. It lists o in the groups the tree still
    /// shows. The next publication regroups the tree, and the pane with it:
    /// b.md, the pin, now before c.md. Before the pane read its order from the
    /// tree's rows, it grouped them on the new day while the tree showed the
    /// old one.</summary>
    [Fact]
    public void ADualPaneListedAfterMidnightKeepsTheTreesDateGroupsUntilThePublicationRegroupsBoth() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        UseDateGroups(host);
        PinInTheTree(host, "o/b.md");
        string[] before = ["o/a.md", "o/f.md", "o/c.md", "o/b.md", "o/e.md"];
        Assert.Equal(before, TreeFileOrderOf(host, "o"));
        host.Sidebar.TodayForTests = DateTime.Today.AddDays(1);

        _ = ShowThePaneOf(host, "o");

        Assert.Equal(before, TreeFileOrderOf(host, "o"));
        Assert.Equal(before, PaneOrderNow(host));

        host.Sidebar.Refresh();
        Settle(host);

        string[] after = ["o/a.md", "o/f.md", "o/b.md", "o/c.md", "o/e.md"];
        Assert.Equal(after, TreeFileOrderOf(host, "o"));
        Assert.Equal(after, PaneOrderNow(host));
    });

    /// <summary>The dual pane lists o in its date groups with o/b.md pinned
    /// there by the keys, and the tree has not listed o. Midnight passes, and
    /// the folder is opened in the tree, which lists it in the new day's
    /// groups: the pane takes the tree's order in memory, b.md's row keeps its
    /// container, the list's mark and the selection, and nothing opens and no
    /// selection is said. Before a folder's load reordered the pane, it kept
    /// the old day's groups beside the tree's new ones.</summary>
    [Fact]
    public void AFolderTheTreeListsAfterTheDualPaneGivesThePaneItsOrder() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        UseDateGroups(host);
        _ = ShowThePaneOf(host, "o");
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/b.md");
        host.Sidebar.PinCommand.Execute(null);
        Settle(host);
        Assert.Equal(["o/a.md", "o/f.md", "o/c.md", "o/b.md", "o/e.md"], PaneOrderNow(host));
        ListBoxItem item = PaneItem(host, picked);
        ResetLog(host, opened);
        host.Sidebar.TodayForTests = DateTime.Today.AddDays(1);

        string[] tree = TreeFileOrderOf(host, "o");

        Assert.Equal(["o/a.md", "o/f.md", "o/b.md", "o/c.md", "o/e.md"], tree);
        Assert.Equal(tree, PaneOrderNow(host));
        Assert.True(ReferenceEquals(item, PaneItem(host, picked)), "the folder's load: b.md's pane row has a new container");
        Assert.Same(picked, PaneList(host).SelectedItem);
        Assert.Same(picked, host.Sidebar.SelectedNode);
        AssertNothingOpenedOrSaid(host, opened, "the folder's load");
    });

    /// <summary>The tree and the dual pane list o by the latest change (a.md,
    /// f.md, c.md, e.md, b.md), and the reader picked o/c.md in the pane by the
    /// keys. o/e.md is rewritten outside Slate, and the publication reads the
    /// tree but not the pane's files. The pane keeps its rows and takes the
    /// order the tree now shows, e.md first, though its own row of e.md still
    /// has the old time; c.md's row keeps its container, the list's mark, the
    /// selection and the keys, with no focus change. Before the pane read its
    /// order from the tree's rows, it sorted its rows by their old
    /// times.</summary>
    [Fact]
    public void APublicationWhoseDualPaneReadFailsPutsThePaneInTheOrderTheTreeNowShows() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        host.Sidebar.SortMode = SidebarSortMode.ModifiedNewest;
        Settle(host);
        Assert.Equal(["o/a.md", "o/f.md", "o/c.md", "o/e.md", "o/b.md"], TreeFileOrderOf(host, "o"));
        _ = ShowThePaneOf(host, "o");
        FileTreeNodeViewModel picked = PickByKeys(host, "SidebarDualPane", host.Sidebar.DualPaneFiles, "o/c.md");
        ListBoxItem keys = PaneItem(host, picked);
        host.Sidebar.DualPaneFilesPageForTests = (_, _, _) => throw new VaultException.Io("listing refused");
        ResetLog(host, opened);

        RewriteOutsideSlate(host, Path.Combine("o", "e.md"), DateTime.Now.AddMinutes(1));
        RescanAndRefresh(host);

        string[] now = ["o/e.md", "o/a.md", "o/f.md", "o/c.md", "o/b.md"];
        Assert.Equal(now, PaneOrderNow(host));
        Assert.True(ReferenceEquals(keys, PaneItem(host, picked)), "the publication: c.md's pane row has a new container");
        Assert.Same(picked, PaneList(host).SelectedItem);
        Assert.Same(picked, host.Sidebar.SelectedNode);
        Assert.Same(keys, Keyboard.FocusedElement);
        Assert.True(host.FocusChanges.Count == 0, $"the publication moved the keys: {string.Join(" -> ", host.FocusChanges)}");
        AssertNothingOpenedOrSaid(host, opened, "the publication");
        Assert.Equal(now, TreeFileOrderOf(host, "o"));
    });

    /// <summary>The tree lists o by name; the sort becomes name descending
    /// with the tree's work held, and the dual pane is turned on before the
    /// publication. The pane lists o as the tree still shows it, and when the
    /// publication lands, which does not relist a pane listed since it was
    /// asked, the pane takes the new order with the tree.</summary>
    [Fact]
    public void ADualPaneListedWhileASortIsHeldTakesTheNewOrderWithTheTree() => RunSta(() =>
    {
        using var host = new Host();
        SeedOrderVault(host);
        host.Initialize();
        string[] byName = ["o/a.md", "o/b.md", "o/c.md", "o/e.md", "o/f.md"];
        Assert.Equal(byName, TreeFileOrderOf(host, "o"));
        SelectAndLand(host, host.Sidebar.RootNodes.Single(node => node.Path == "o"));
        host.HoldTreeWork();
        host.Sidebar.SortMode = SidebarSortMode.NameDescending;
        PumpedDispatcher.Drain();

        host.Sidebar.IsDualPaneEnabled = true;
        PumpedDispatcher.Drain();

        Assert.Equal(byName, PaneOrderNow(host));
        host.ReleaseTreeWork();
        Settle(host);

        Assert.Equal(["o/f.md", "o/e.md", "o/c.md", "o/b.md", "o/a.md"], PaneOrderNow(host));
        Assert.Equal(TreeFileOrderOf(host, "o"), PaneOrderNow(host));
    });

    // ---- the dual pane's helpers --------------------------------------------

    /// <summary>The dual pane lists d, and Slate renames d to m while an open
    /// from elsewhere is asked, so the publication holds the pane's follow, and
    /// its listing of m, for the open's answer. Then, with the tree's work held
    /// again, Slate renames m/a.md to m/n.md in the tree, and the open is
    /// answered before that rename's publication lands. The pane lists m's
    /// files as they are, at the answer and after the publication: m/n.md, and
    /// never m/a.md. Before the answer read the folder again when a refresh was
    /// asked since the listing was kept, the pane listed m/a.md, and the
    /// rename's publication left it there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFileRenamedInAFolderWhoseFollowAnOpenHoldsNeverShowsItsOldNameInTheDualPane(bool openSucceeds) => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        List<string> opened = TrackOpens(host);
        FileTreeNodeViewModel d = ShowThePaneOf(host, "d");
        host.HoldTreeWork();
        host.Sidebar.MutationName = "m";
        Assert.True(host.Sidebar.TryRenameRow(d), "premise: d was not renamed");
        host.Sidebar.OpenAskedInTheWorkspace("q.md");
        PumpedDispatcher.Drain();
        host.ReleaseTreeWork();
        Settle(host);
        Assert.Equal(["d/a.md", "d/b.md", "d/c.md"], PanePathsNow(host));
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m");
        ExpandAndList(host, m);

        host.HoldTreeWork();
        host.Sidebar.MutationName = "n.md";
        Assert.True(
            host.Sidebar.TryRenameRow(m.Children.Single(child => child.Path == "m/a.md")),
            "premise: m/a.md was not renamed");
        ResetLog(host, opened);
        host.Sidebar.OpenAnsweredInTheWorkspace("q.md", opened: openSucceeds);
        PumpedDispatcher.Drain();
        Assert.Equal(["m/b.md", "m/c.md", "m/n.md"], PanePathsNow(host));

        host.ReleaseTreeWork();
        Settle(host);

        Assert.Equal(["m/b.md", "m/c.md", "m/n.md"], PanePathsNow(host));
        AssertNothingOpenedOrSaid(host, opened, "the open's answer and the rename's publication");
    });

    /// <summary>A name used again in the dual pane's folder names the file that
    /// holds it now. While an open from elsewhere is asked, Slate renames
    /// d/b.md to d/z.md and then d/a.md to d/b.md, and the pane relists d after
    /// each. The reader picks the pane's d/b.md, and Slate moves the checked d
    /// into g. The selection follows its file to g/d/b.md, there and after the
    /// open's answer. Before a relist dropped the record of where the rows it
    /// replaced went, the selection went to g/d/z.md, the file that had the
    /// name before.</summary>
    [Fact]
    public void APickedDualPaneRowWhoseNameAnotherFileHadFollowsItsOwnFile() => RunSta(() =>
    {
        using var host = new Host();
        SeedPaneVault(host);
        host.Initialize();
        _ = ShowThePaneOf(host, "d");
        host.Sidebar.OpenAskedInTheWorkspace("q.md");
        foreach ((string from, string to) in new[] { ("d/b.md", "z.md"), ("d/a.md", "b.md") })
        {
            host.Sidebar.MutationName = to;
            Assert.True(host.Sidebar.TryRenameRow(PaneRowAt(host, from)), $"premise: {from} was not renamed");
            Settle(host);
        }

        Assert.Equal(["d/b.md", "d/c.md", "d/z.md"], PanePathsNow(host));
        host.Sidebar.SelectedNode = PaneRowAt(host, "d/b.md");
        Settle(host);
        Assert.Equal("d/b.md", host.Sidebar.SelectedNode?.Path);

        host.Sidebar.RootNodes.Single(node => node.Path == "d").IsBatchSelected = true;
        host.Sidebar.MoveDestination = "g";
        host.Sidebar.BatchMoveCommand.Execute(null);
        Settle(host);

        Assert.True(File.Exists(Path.Combine(host.Root, "g", "d", "b.md")), "premise: d was not moved into g");
        Assert.Equal(["g/d/b.md", "g/d/c.md", "g/d/z.md"], PanePathsNow(host));
        Assert.Equal("g/d/b.md", host.Sidebar.SelectedNode?.Path);

        host.Sidebar.OpenAnsweredInTheWorkspace("q.md", opened: false);
        Settle(host);

        Assert.Equal("g/d/b.md", host.Sidebar.SelectedNode?.Path);
    });

    /// <summary>Folder d with a.md, b.md and c.md; folder e with no note;
    /// folder g with w.md; r.md and s.md at the top. d and e each keep a
    /// <c>.keep</c> file, so either stays a folder with no note in it.</summary>
    private static void SeedPaneVault(Host host)
    {
        SeedNotes(
            host,
            ("d/a.md", DateTime.Now),
            ("d/b.md", DateTime.Now),
            ("d/c.md", DateTime.Now),
            ("g/w.md", DateTime.Now),
            ("r.md", DateTime.Now),
            ("s.md", DateTime.Now));
        foreach (string folder in new[] { "d", "e" })
        {
            Directory.CreateDirectory(Path.Combine(host.Root, folder));
            File.WriteAllText(Path.Combine(host.Root, folder, ".keep"), string.Empty);
        }
    }

    /// <summary>The reader selects <paramref name="folder"/>, the keys land on
    /// its tree row, and the dual pane is turned on, listing its files.</summary>
    private static FileTreeNodeViewModel ShowThePaneOf(Host host, string folder)
    {
        FileTreeNodeViewModel row = host.Sidebar.RootNodes.Single(node => node.Path == folder);
        SelectAndLand(host, row);
        host.Sidebar.IsDualPaneEnabled = true;
        Settle(host);
        Assert.Same(row, FocusedNode());
        return row;
    }

    private static ListBox PaneList(Host host) => host.ElementWithId<ListBox>("SidebarDualPane");

    /// <summary>The realized container of the dual pane's row
    /// <paramref name="row"/>.</summary>
    private static ListBoxItem PaneItem(Host host, FileTreeNodeViewModel row)
    {
        ListBox list = PaneList(host);
        list.ScrollIntoView(row);
        host.Pane.UpdateLayout();
        return (ListBoxItem)(list.ItemContainerGenerator.ContainerFromItem(row)
            ?? throw new InvalidOperationException($"{row.Path} has no shown pane row"));
    }

    private static FileTreeNodeViewModel PaneRowAt(Host host, string path) =>
        host.Sidebar.DualPaneFiles.Single(row => row.Path == path);

    /// <summary>The paths of the dual pane's rows, in ordinal order.</summary>
    private static IEnumerable<string> PanePathsNow(Host host) =>
        host.Sidebar.DualPaneFiles.Select(row => row.Path).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The paths of the rows added to the dual pane from here on, in
    /// the order they joined it.</summary>
    private static List<string> TrackPaneAdds(Host host)
    {
        var added = new List<string>();
        host.Sidebar.DualPaneFiles.CollectionChanged += (_, change) =>
        {
            if (change.Action is NotifyCollectionChangedAction.Add or NotifyCollectionChangedAction.Replace
                && change.NewItems is { } rows)
            {
                added.AddRange(rows.OfType<FileTreeNodeViewModel>().Select(row => row.Path));
            }
        };
        return added;
    }

    /// <summary>Folder o with a.md and f.md (modified at the same moment,
    /// now), b.md (three days back), c.md (a day back) and e.md (two days
    /// back), and r.md and s.md at the top. The index lists o's files by name; every
    /// sort but name ascending, and a pin, list them otherwise.</summary>
    private static void SeedOrderVault(Host host)
    {
        DateTime now = DateTime.Now;
        SeedNotes(
            host,
            ("o/a.md", now),
            ("o/b.md", DaysBack(3)),
            ("o/c.md", DaysBack(1)),
            ("o/e.md", DaysBack(2)),
            ("o/f.md", now),
            ("r.md", now),
            ("s.md", now));
    }

    /// <summary>The note at <paramref name="path"/> is pinned from its tree
    /// row: its folder at the top opened, the row selected with the keys on
    /// it, and Pin run.</summary>
    private static void PinInTheTree(Host host, string path)
    {
        FileTreeNodeViewModel folder = host.Sidebar.RootNodes.Single(node => node.Path == path[..path.IndexOf('/')]);
        ExpandAndList(host, folder);
        SelectAndLand(host, EveryRow(folder.Children).Single(node => !node.IsGroupHeader && node.Path == path));
        host.Sidebar.PinCommand.Execute(null);
        Settle(host);
        Assert.True(host.Sidebar.PinnedForTests.Contains(path), $"premise: {path} was not pinned");
    }

    /// <summary>The paths of the dual pane's rows, in the order it lists
    /// them.</summary>
    private static string[] PaneOrderNow(Host host) =>
        [.. host.Sidebar.DualPaneFiles.Select(row => row.Path)];

    /// <summary>The paths of the note rows the tree lists in the folder at the
    /// top <paramref name="folder"/>, opened, in the order it lists them,
    /// through its date groups when it has them.</summary>
    private static string[] TreeFileOrderOf(Host host, string folder)
    {
        FileTreeNodeViewModel row = host.Sidebar.RootNodes.Single(node => node.Path == folder);
        ExpandAndList(host, row);
        return [.. EveryRow(row.Children)
            .Where(node => node is { IsDirectory: false, IsPlaceholder: false, IsGroupHeader: false })
            .Select(node => node.Path)];
    }

    /// <summary>The UI Automation element the dual pane's list gives for its
    /// row <paramref name="row"/>, as a client walking the list reaches
    /// it.</summary>
    private static AutomationPeer PaneElement(Host host, FileTreeNodeViewModel row)
    {
        _ = PaneItem(host, row);
        AutomationPeer list = UIElementAutomationPeer.CreatePeerForElement(PaneList(host));
        return list.GetChildren().Single(peer => peer is ItemAutomationPeer item && ReferenceEquals(item.Item, row));
    }

    /// <summary>The keys move to the dual pane's row <paramref name="row"/>
    /// by its own focus, which selects nothing, as Ctrl+Down moves them;
    /// answers its container.</summary>
    private static ListBoxItem KeysOnUnselected(Host host, FileTreeNodeViewModel row)
    {
        ListBoxItem container = PaneItem(host, row);
        Assert.True(container.Focus(), $"keyboard premise: {row.Path}'s pane row could not take the keys");
        PumpedDispatcher.Drain();
        Assert.Same(container, Keyboard.FocusedElement);
        Assert.False(container.IsSelected, $"premise: the keys selected {row.Path}'s pane row");
        return container;
    }
}
