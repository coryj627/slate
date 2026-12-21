// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-45c (#1718; AGENTS.md: a surface a watcher, feed or timer
/// republishes): rows the reader reaches during a rescan, from the index as
/// it stood before the scan, and then the rescan's own re-sync, on the
/// shipped Files pane. A row the scan keeps keeps the keys and its
/// selection; a row the scan removes hands the keys to its nearest survivor,
/// unselected, in one move (CB-40's rule); nothing is said. Plan 47 CB-45d:
/// an applied filter whose total the scan changed speaks its corrected count
/// once, from the filter's re-run after the re-sync.
/// </summary>
public sealed partial class FilesRegionLandingTests
{
    private static readonly TimeSpan HeldDeadline = TimeSpan.FromMilliseconds(2_500);

    /// <summary>W7: a folder expanded during a held rescan, the keys on one
    /// of its rows, then the release and the rescan's re-sync.</summary>
    [Theory]
    [InlineData("kept")]
    [InlineData("removed")]
    public void AFolderRowReachedDuringARescanKeepsTheKeysThroughItsResync(string arm) => RunSta(() =>
    {
        using var host = new Host();
        Directory.CreateDirectory(Path.Combine(host.Root, "dir"));
        foreach (string name in new[] { "a.md", "b.md", "c.md" })
        {
            File.WriteAllText(Path.Combine(host.Root, "dir", name), $"# {name}\n");
        }

        host.Initialize();
        FileTreeNodeViewModel dir = host.Sidebar.RootNodes.Single(node => node.Path == "dir");
        File.WriteAllText(Path.Combine(host.Root, "0-outside.md"), "# Outside\n");
        if (arm == "removed")
        {
            File.Delete(Path.Combine(host.Root, "dir", "b.md"));
        }

        var opened = new List<string>();
        FileTreeNodeViewModel reader;
        using (var held = new FilesSidebarReadConnectionTests.HeldScan(host.Session))
        {
            var clock = Stopwatch.StartNew();
            dir.IsExpanded = true;
            _ = PumpedDispatcher.PumpUntil(() => dir.ChildLoadState == FileTreeChildLoadState.Loaded, HeldDeadline);
            held.AssertAnsweredWhileHeld(clock.Elapsed, "the folder's rows");
            host.Pane.UpdateLayout();
            PumpedDispatcher.Drain();
            reader = LandOnRow(host, dir.Children.Single(node => node.Path == "dir/b.md"), opened);
            held.Release();
        }

        Resync(host);

        if (arm == "kept")
        {
            Assert.True(
                host.FocusChanges.Count == 0,
                $"the keys moved {host.FocusChanges.Count} times: "
                + string.Join(" → ", host.FocusChanges.Select(focus => focus.GetType().Name)));
            Assert.True(
                Keyboard.FocusedElement is TreeViewItem { IsSelected: true, DataContext: FileTreeNodeViewModel { Path: "dir/b.md" } },
                $"the keys are on {Keyboard.FocusedElement}, not on dir/b.md's selected row");
            Assert.Equal("dir/b.md", host.Sidebar.SelectedNode?.Path);
        }
        else
        {
            IInputElement landed = Assert.Single(host.FocusChanges);
            Assert.Same(landed, Keyboard.FocusedElement);
            Assert.True(
                landed is TreeViewItem { IsSelected: false, DataContext: FileTreeNodeViewModel { Path: "dir/c.md" } },
                $"the keys moved to {landed}, not to dir/c.md's row unselected");
            Assert.DoesNotContain(dir.Children, node => node.Path == reader.Path);
        }

        Assert.Empty(opened);
        Assert.Empty(host.Announced);
        host.AssertTreeNeverFocused();
        host.AssertKeysNeverOnAWindow();
    });

    /// <summary>W8, rewritten by plan 47 CB-45d (its W5): the tag tree turned
    /// on during a held rescan, the keys on a tag (which applies its filter),
    /// then the release and the rescan's tag reload. The tag's filter reads
    /// on the read connection, so its list and its count arrive while the
    /// scan is held, from the index as it stood before the scan (one note).
    /// After the re-sync the filter's automatic re-run speaks the tag's
    /// corrected count once, since the scan changed its total
    /// (<c>gonetag</c> 1 to 0, <c>keeptag</c> 1 to 2), the owner's answer to
    /// part 1 of CB-45d's question. A tag the scan removes leaves no tag
    /// selected and the keys on the first root, unselected; a tag the scan
    /// keeps is selected again with the keys on it. The applied filter is
    /// untouched.</summary>
    [Theory]
    [InlineData("gonetag")]
    [InlineData("keeptag")]
    public void ATagReachedDuringARescanKeepsTheFilterThroughTheTagReload(string tag) => RunSta(() =>
    {
        using var host = new Host();
        Directory.CreateDirectory(Path.Combine(host.Root, "gone"));
        File.WriteAllText(Path.Combine(host.Root, "gone", "g0.md"), "# Gone\n\n#gonetag\n");
        File.WriteAllText(Path.Combine(host.Root, "keep1.md"), "# Keep\n\n#keeptag\n");
        host.Initialize();
        Directory.Delete(Path.Combine(host.Root, "gone"), recursive: true);
        File.WriteAllText(Path.Combine(host.Root, "keep2.md"), "# Keep too\n\n#keeptag\n");
        (string[] before, string[] after, uint total) = tag == "gonetag"
            ? (new[] { "gone/g0.md" }, Array.Empty<string>(), 0u)
            : (new[] { "keep1.md" }, new[] { "keep1.md", "keep2.md" }, 2u);

        string filter;
        TreeView tags;
        using (var held = new FilesSidebarReadConnectionTests.HeldScan(host.Session))
        {
            var clock = Stopwatch.StartNew();
            host.Sidebar.ShowTags = true;
            held.AssertAnsweredWhileHeld(clock.Elapsed, "turning the tag tree on");
            host.Pane.UpdateLayout();
            tags = host.ElementWithId<TreeView>("SidebarTagTree");
            Assert.True(PumpedDispatcher.PumpUntil(() => tags.HasItems, HeldDeadline), "premise: the Tags tree listed no tag");
            Assert.True(held.IsHeld, "the Tags tree listed its tags only after the scan let go");
            host.Pane.UpdateLayout();
            SidebarTagViewModel chosen = host.Sidebar.Tags.Single(candidate => candidate.Full == tag);
            var row = Assert.IsAssignableFrom<TreeViewItem>(tags.ItemContainerGenerator.ContainerFromItem(chosen));
            clock.Restart();
            Assert.True(row.Focus());
            Assert.True(
                PumpedDispatcher.PumpUntil(() => host.Sidebar.IsFilterActive, HeldDeadline),
                "premise: choosing the tag applied no filter");

            // CB-45d: the tag's filter reads on the read connection, so its
            // list and its count land while the scan still holds the
            // session's connection.
            _ = PumpedDispatcher.PumpUntil(
                () => host.Sidebar.FilterCompletion.IsCompleted && FilterCounts(host).Length > 0,
                HeldDeadline);
            held.AssertAnsweredWhileHeld(clock.Elapsed, "the tag's list and its count");
            Assert.Equal(before, FilterPaths(host));
            Assert.Equal([new A11yEvent.FileListCount(1, null)], FilterCounts(host));
            filter = host.Sidebar.FilterText;
            held.Release();
        }

        PumpedDispatcher.Drain();
        host.ForgetFocusChanges();
        host.Announced.Clear();
        Resync(host);

        // Resync waits for the tree's publication, not for the filter's
        // re-run it schedules on a worker.
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Sidebar.FilterCompletion.IsCompleted),
            "the filter's re-run after the re-sync never settled");
        for (int round = 0; round < 2; round++)
        {
            host.Pane.UpdateLayout();
            PumpedDispatcher.Drain();
        }

        var landed = Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
        var on = Assert.IsType<SidebarTagViewModel>(landed.DataContext);
        if (tag == "gonetag")
        {
            Assert.DoesNotContain(host.Sidebar.Tags, candidate => candidate.Full == "gonetag");
            Assert.Empty(SelectedTags(host.Sidebar.Tags));
            Assert.Same(tags.ItemContainerGenerator.ContainerFromIndex(0), landed);
            Assert.False(landed.IsSelected, "the landing selected the first tag");
        }
        else
        {
            Assert.Equal("keeptag", on.Full);
            Assert.True(landed.IsSelected, "the kept tag's row lost its selection in the reload");
            Assert.Equal(["keeptag"], SelectedTags(host.Sidebar.Tags));
        }

        Assert.Equal(filter, host.Sidebar.FilterText);
        Assert.True(host.Sidebar.IsFilterActive);
        Assert.Equal(after, FilterPaths(host));
        Assert.Equal([new A11yEvent.FileListCount(total, null)], FilterCounts(host));
        Assert.Single(host.Announced);
        host.AssertNeverFocusedPopulated(tags);
    });

    /// <summary>Plan 47 CB-45d: the filter's spoken counts, in order.</summary>
    private static A11yEvent.FileListCount[] FilterCounts(Host host) =>
        [.. host.Announced.OfType<A11yEvent.FileListCount>()];

    /// <summary>Plan 47 CB-45d: the filter's rows, by path, sorted.</summary>
    private static string[] FilterPaths(Host host) =>
        [.. host.Sidebar.FilterResults.Select(row => row.Path).Order(StringComparer.Ordinal)];

    /// <summary>The rescan's own tree refresh (R-9's re-sync) after a held
    /// rescan finished, pumped to its publication and the landings it
    /// schedules.</summary>
    private static void Resync(Host host)
    {
        Task<ulong> refresh = host.Sidebar.RefreshForRescanAsync(reportCount: false, CancellationToken.None);
        Assert.True(PumpedDispatcher.PumpUntil(() => refresh.IsCompleted), "the rescan's tree refresh");
        Assert.Equal(0UL, refresh.Result);
        for (int round = 0; round < 2; round++)
        {
            host.Pane.UpdateLayout();
            PumpedDispatcher.Drain();
        }
    }
}
