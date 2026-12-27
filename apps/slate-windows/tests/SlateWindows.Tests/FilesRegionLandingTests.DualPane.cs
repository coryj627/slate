// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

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
                    await held.Task.ConfigureAwait(false);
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
        d.IsExpanded = true;
        Settle(host);
        host.HoldTreeWork();
        host.Sidebar.MutationName = "m";
        Assert.True(host.Sidebar.TryRenameRow(d), "premise: d was not renamed");
        host.Sidebar.OpenAskedInTheWorkspace("q.md");
        PumpedDispatcher.Drain();
        host.ReleaseTreeWork();
        Settle(host);
        Assert.Equal(["d/a.md", "d/b.md", "d/c.md"], PanePathsNow(host));
        FileTreeNodeViewModel m = host.Sidebar.RootNodes.Single(node => node.Path == "m");
        Assert.True(
            PumpedDispatcher.PumpUntil(() => m.Children.Any(child => child.Path == "m/a.md")),
            "premise: the tree does not show m/a.md");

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
}
