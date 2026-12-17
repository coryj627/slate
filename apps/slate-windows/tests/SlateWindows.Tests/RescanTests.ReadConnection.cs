// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Collections.Specialized;
using System.Diagnostics;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-45c (#1718; the spec red team's M1): a folder expanded during a
/// rescan lists its rows from the index as it stood before the scan, so the
/// reader can reach the row of a note the scan removes. Reaching it opens the
/// note as any row does; the rescan's re-sync then marks the note's tab
/// missing from disk and says nothing beyond the rescan's one sentence.
/// </summary>
public sealed partial class RescanTests
{
    private static readonly TimeSpan HeldReadDeadline = TimeSpan.FromMilliseconds(2_500);

    /// <summary>W9, under the owner's answer (a). Files: Refresh runs the
    /// lifecycle's own rescan; its scan call first starts a scan of the same
    /// session held inside its first <c>FileIndexed</c> callback, so the
    /// lifecycle's scan waits behind it with the rescan under way, as the
    /// reader's Refresh does on a vault that takes a while. During the hold
    /// the reader expands <c>dir</c> and selects <c>dir/b.md</c>, which the
    /// scan removes: "Selected: b.md" is said, no error sentence, and the
    /// current tab is the note's, named "b". After the release the held scan
    /// commits, the lifecycle's scan finds nothing more, and its change feed
    /// carries the held scan's records to the re-sync: the rescan's sentence
    /// is the only line, the tab reads "b, missing from disk", and the row and
    /// the selection are gone. Where the keys land is W7's second
    /// case.
    ///
    /// The note answers when its tab joins its group. The fact reads the
    /// clock and the hold at that moment, then lets the scan go: this
    /// harness builds the workspace under its own context, not the WPF
    /// dispatcher, so the right-hand leaves that follow the new tab load
    /// inline on this thread and wait for the scan (in the app they load on
    /// the thread pool). The lifecycle's own scan parks after its call, so
    /// the rescan's sentence waits for the fact's release.</summary>
    [Fact]
    public void AFileRowOfANoteTheScanRemovedSaysWhatOpeningItDid() => RunSta(() =>
    {
        using var h = new Harness(
            "cb45c-removed-row",
            ("dir/a.md", "# A\n"),
            ("dir/b.md", "# B\n"),
            ("dir/c.md", "# C\n"),
            ("top.md", "# Top\n"));
        FileTreeNodeViewModel dir = h.Sidebar.RootNodes.Single(node => node.Path == "dir");
        h.Delete("dir/b.md");
        h.Write("0-outside.md", "# Outside\n");
        VaultSession session = h.Lifecycle.SessionForTests!;
        FilesSidebarReadConnectionTests.HeldScan? held = null;
        using var holding = new ManualResetEventSlim();
        h.BeforeCoreCall = operation =>
        {
            if (operation == "scan" && !holding.IsSet)
            {
                held = new FilesSidebarReadConnectionTests.HeldScan(session);
                holding.Set();
            }
        };
        h.ParkAfterCall = h.ScanCalls + 1;

        try
        {
            h.Sidebar.RefreshCommand.Execute(null);
            h.PumpUntil(() => holding.IsSet, "the held scan");
            FilesSidebarReadConnectionTests.HeldScan scan = held!;

            var clock = Stopwatch.StartNew();
            dir.IsExpanded = true;
            _ = PumpWithin(h, () => dir.ChildLoadState == FileTreeChildLoadState.Loaded, HeldReadDeadline);
            scan.AssertAnsweredWhileHeld(clock.Elapsed, "the folder's rows");
            FileTreeNodeViewModel removed = dir.Children.Single(node => node.Path == "dir/b.md");

            int heardBefore = h.Events.Count;
            WorkspaceGroupViewModel opening = h.Workspace.ActiveGroup;
            (TimeSpan At, bool Held)? joined = null;
            void OnTabs(object? sender, NotifyCollectionChangedEventArgs change)
            {
                if (joined is null
                    && change.NewItems?.OfType<WorkspaceTabViewModel>().Any(tab => tab.Path == "dir/b.md") == true)
                {
                    joined = (clock.Elapsed, scan.IsHeld);
                    scan.LetGo();
                }
            }

            opening.Tabs.CollectionChanged += OnTabs;
            try
            {
                h.Sidebar.SelectedNode = removed;
            }
            finally
            {
                opening.Tabs.CollectionChanged -= OnTabs;
            }

            Assert.True(joined is not null, "no tab for the row's note joined the active group");
            Assert.True(
                PumpWithin(h, () => h.AllTabs.Any(tab => tab.Path == "dir/b.md"), HeldReadDeadline),
                "selecting the row opened no tab for its note");
            string[] heardOnSelect = [.. h.Spoken.Skip(heardBefore)];
            Assert.Contains("Selected: b.md", heardOnSelect);
            Assert.DoesNotContain(heardOnSelect, line => line.StartsWith("Could not", StringComparison.Ordinal));
            WorkspaceTabViewModel tab = h.AllTabs.Single(candidate => candidate.Path == "dir/b.md");
            var group = h.Workspace.ActiveGroup;
            Assert.Same(tab, group.ActiveTab);
            Assert.Equal("b", group.SpokenNameOf(tab));
            scan.AssertAnsweredWhileHeld(joined.Value.At, "the row's note", joined.Value.Held);

            heardBefore = h.Events.Count;
            scan.Release();
            h.Release.Set();
            h.Context.Await(h.Lifecycle.RescanCompletion);
            h.Settle();

            A11yEvent[] after = [.. h.Events.Skip(heardBefore)];
            Assert.True(
                after is [A11yEvent.VaultRescanFinished or A11yEvent.VaultRescanFinishedUncounted],
                "heard after the release: " + string.Join(" | ", h.Spoken.Skip(heardBefore)));
            Assert.True(tab.IsMissingFromDisk, "the removed note's tab is not marked missing");
            Assert.Equal("b, missing from disk", group.SpokenNameOf(tab));
            Assert.DoesNotContain(dir.Children, node => node.Path == "dir/b.md");
            Assert.Null(h.Sidebar.SelectedNode);
        }
        finally
        {
            h.BeforeCoreCall = null;
            held?.Dispose();
            h.Release.Set();
        }
    });

    /// <summary>Drain the lifecycle's queue and the WPF dispatcher until the
    /// condition holds or <paramref name="bound"/> passes.</summary>
    private static bool PumpWithin(Harness h, Func<bool> condition, TimeSpan bound)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            if (clock.Elapsed > bound)
            {
                return false;
            }

            h.Context.Drain();
            PumpedDispatcher.Drain();
            Thread.Sleep(1);
        }

        h.Context.Drain();
        PumpedDispatcher.Drain();
        return true;
    }
}
