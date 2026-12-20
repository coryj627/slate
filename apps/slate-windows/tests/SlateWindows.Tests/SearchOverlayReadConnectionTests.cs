// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using SlateWindows.Search;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// Plan 47 CB-45d (#1718): vault search reads on the session's read
/// connection, so a search run during a rescan answers from the index as it
/// stood before the scan instead of waiting for the scan's end. Each fact
/// opens a vault through the lifecycle (<see cref="RescanTests.Harness"/>),
/// whose own search overlay runs over the production
/// <see cref="VaultSearchSource"/> on the real session, and holds a real
/// rescan of that session inside its first <c>FileIndexed</c> callback
/// (<see cref="FilesSidebarReadConnectionTests.HeldScan"/>). The overlay is
/// asked to answer within <see cref="Deadline"/> with the scan still holding;
/// the hold lets go by itself after its limit, so on a build where search
/// waits for the scan the fact fails on its deadline instead of hanging.
/// Nothing runs an open search again after a rescan (the owner's answer of
/// 2026-12-19 to part 2 of CB-45d's question, "Accept, file re-run"), so its
/// rows and its count stay as they were before the scan until the reader
/// edits the query or reopens search.
/// </summary>
public sealed class SearchOverlayReadConnectionTests
{
    /// <summary>The held-scan deadline, as
    /// <see cref="FilesSidebarReadConnectionTests.HeldScan"/> judges it.</summary>
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(2_500);

    /// <summary>The word every search types.</summary>
    private const string Word = "quokka";

    /// <summary>The note the scan rewrites, as the index holds it before the
    /// scan: the query's word on line 3.</summary>
    private const string MovedBefore = "# Moved\n\nThe quokka sleeps under the old bridge.\n";

    /// <summary>The same note as the scan reads it: the word on line 7, and
    /// "sleeps" gone.</summary>
    private const string MovedAfter =
        "# Moved\n\nA first new line.\n\nA second new line.\n\nThe quokka wakes by the river.\n";

    /// <summary>Four notes hold the query's word before the scan: two in
    /// <c>gone</c>, which the scan removes, <c>keep.md</c> and
    /// <c>moved.md</c>.</summary>
    private static readonly (string Path, string Text)[] Notes =
    [
        ("keep.md", "# Keep\n\nA quokka keeps its place here.\n"),
        ("gone/g0.md", "# Gone zero\n\nA quokka the scan removes.\n"),
        ("gone/g1.md", "# Gone one\n\nAnother quokka the scan removes.\n"),
        ("moved.md", MovedBefore),
        ("other.md", "# Other\n\nNothing to find here.\n"),
    ];

    /// <summary>CB-45d W3 (<c>full_text_search</c>): a search run during a
    /// rescan publishes its rows and speaks its count before the scan ends,
    /// from the index as it stood before the scan: the notes of
    /// <c>gone</c> are listed and the notes the scan adds are not.</summary>
    [Fact]
    public void ASearchRunDuringARescanAnswersWhileTheScanHoldsTheWriter() => RunSta(() =>
    {
        using var h = new RescanTests.Harness("cb45d-search-held", Notes);
        SearchOverlayViewModel overlay = OpenSearch(h);
        ChangeOutside(h);
        h.Events.Clear();
        using var held = new FilesSidebarReadConnectionTests.HeldScan(h.Lifecycle.SessionForTests!);

        var clock = Stopwatch.StartNew();
        overlay.Query = Word;
        _ = PumpWithin(h, () => Summaries(h).Length > 0, Deadline);
        clock.Stop();

        held.AssertAnsweredWhileHeld(clock.Elapsed, "the search's rows and count");
        Assert.Equal([new A11yEvent.SearchResultsSummary(4)], Summaries(h));
        Assert.Equal(SearchOverlayState.Results, overlay.State);
        Assert.Equal(["gone/g0.md", "gone/g1.md", "keep.md", "moved.md"], RowPaths(overlay));
    });

    /// <summary>CB-45d W4 (the owner's answer to part 2): a search run during
    /// a rescan keeps its rows and its count after the scan and the
    /// lifecycle's re-sync, and says nothing more: no surface the re-sync
    /// reaches is search. Closing and reopening search runs the kept query
    /// again and speaks the scan's count.</summary>
    [Fact]
    public void ASearchRunDuringARescanKeepsItsRowsAndItsCountAfterTheScan() => RunSta(() =>
    {
        using var h = new RescanTests.Harness("cb45d-search-kept", Notes);
        SearchOverlayViewModel overlay = OpenSearch(h);
        // In the shell search is a modal surface: a watcher run's sentence is
        // dropped while it is open.
        h.ModalOpen = true;
        ChangeOutside(h);
        h.Events.Clear();
        string[] rowsBefore;
        string summaryBefore;
        using (var held = new FilesSidebarReadConnectionTests.HeldScan(h.Lifecycle.SessionForTests!))
        {
            var clock = Stopwatch.StartNew();
            overlay.Query = Word;
            _ = PumpWithin(h, () => Summaries(h).Length > 0, Deadline);
            clock.Stop();

            held.AssertAnsweredWhileHeld(clock.Elapsed, "the search's rows and count");
            Assert.Equal([new A11yEvent.SearchResultsSummary(4)], Summaries(h));
            rowsBefore = RowPaths(overlay);
            summaryBefore = overlay.Summary;
            held.Release();
        }

        int heard = h.Events.Count;
        // The re-sync: a watcher run, whose change feed carries the held
        // scan's commit to R-9's surfaces.
        int scans = h.ScanCalls;
        h.SignalExternalChange();
        h.Context.RunUntil(() => h.ScanCalls > scans && !h.Lifecycle.IsRescanActive, "the watcher's run");
        h.Context.Await(h.Lifecycle.RescanCompletion);
        h.Settle();
        Assert.True(
            h.Sidebar.RootNodes.Any(node => node.Path == "new"),
            "premise: the re-sync did not publish the scan's tree");

        Assert.True(overlay.IsOpen, "the re-sync closed search");
        Assert.Equal(SearchOverlayState.Results, overlay.State);
        Assert.Equal(rowsBefore, RowPaths(overlay));
        Assert.Equal(summaryBefore, overlay.Summary);
        Assert.True(
            h.Events.Count == heard,
            "announced after the scan: " + string.Join(", ", h.Events.Skip(heard).Select(e => e.GetType().Name)));

        h.ModalOpen = false;
        h.Events.Clear();
        overlay.Close();
        h.Settle();
        overlay.Open();
        Assert.True(overlay.IsOpen, "premise: search did not open again");
        Assert.True(
            PumpWithin(h, () => Summaries(h).Length > 0, TimeSpan.FromSeconds(20)),
            "reopening search never spoke its count");

        Assert.Equal([new A11yEvent.SearchResultsSummary(5)], Summaries(h));
        Assert.Equal(["keep.md", "moved.md", "new/x0.md", "new/x1.md", "new/x2.md"], RowPaths(overlay));
    });

    /// <summary>CB-45d W8 (the owner's answer to part 2): a result read
    /// during a rescan, for a note the scan rewrote, opened after the scan,
    /// speaks the snippet the index held before the scan, with the line the
    /// query's word has in the note's new text (line 7; the indexed text had
    /// it on line 3). That is the shell's <c>SearchResultOpened</c>, from the
    /// lifecycle's own handler of the overlay's open request.</summary>
    [Fact]
    public void ASearchResultReadBeforeAScanSpeaksTheIndexsSnippetWhenOpened() => RunSta(() =>
    {
        using var h = new RescanTests.Harness("cb45d-search-snippet", Notes);
        SearchOverlayViewModel overlay = OpenSearch(h);
        ChangeOutside(h);
        h.Events.Clear();
        SearchResultRowViewModel row;
        using (var held = new FilesSidebarReadConnectionTests.HeldScan(h.Lifecycle.SessionForTests!))
        {
            var clock = Stopwatch.StartNew();
            overlay.Query = Word;
            _ = PumpWithin(h, () => Summaries(h).Length > 0, Deadline);
            clock.Stop();

            held.AssertAnsweredWhileHeld(clock.Elapsed, "the search's rows and count");
            row = Assert.Single(overlay.Rows, candidate => candidate.Path == "moved.md");
            Assert.Contains("sleeps", row.StrippedSnippet, StringComparison.Ordinal);
            held.Release();
        }

        overlay.SelectedIndex = overlay.Rows.IndexOf(row);
        h.Events.Clear();
        overlay.ActivateSelected();
        h.Settle();

        Assert.False(overlay.IsOpen, "opening the result left search open");
        A11yEvent.SearchResultOpened opened = Assert.Single(h.Events.OfType<A11yEvent.SearchResultOpened>());
        Assert.Equal("moved.md", opened.Filename);
        Assert.Equal(row.StrippedSnippet, opened.Snippet);
        Assert.Equal(7u, opened.Line);
    });

    /// <summary>The lifecycle's own search overlay, opened before any scan
    /// is held, so the open's own reads never meet the hold.</summary>
    private static SearchOverlayViewModel OpenSearch(RescanTests.Harness h)
    {
        SearchOverlayViewModel overlay = h.Lifecycle.Search;
        overlay.Open();
        Assert.True(overlay.IsOpen, "premise: search did not open");
        h.Settle();
        return overlay;
    }

    /// <summary>What the held rescan picks up: <c>gone</c> removed, three
    /// notes holding the query's word added in <c>new</c>, and
    /// <c>moved.md</c> rewritten.</summary>
    private static void ChangeOutside(RescanTests.Harness h)
    {
        Directory.Delete(Path.Combine(h.Root, "gone"), recursive: true);
        for (int index = 0; index < 3; index++)
        {
            h.Write($"new/x{index}.md", $"# New {index}\n\nA quokka the scan adds.\n");
        }

        h.Write("moved.md", MovedAfter);
    }

    private static A11yEvent.SearchResultsSummary[] Summaries(RescanTests.Harness h) =>
        [.. h.Events.OfType<A11yEvent.SearchResultsSummary>()];

    private static string[] RowPaths(SearchOverlayViewModel overlay) =>
        [.. overlay.Rows.Select(row => row.Path).Order(StringComparer.Ordinal)];

    /// <summary>Drains the lifecycle's queue and the dispatcher until
    /// <paramref name="done"/> holds or <paramref name="bound"/> passes.</summary>
    private static bool PumpWithin(RescanTests.Harness h, Func<bool> done, TimeSpan bound)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < bound)
        {
            h.Context.Drain();
            PumpedDispatcher.Drain();
            if (done())
            {
                h.Context.Drain();
                return true;
            }

            Thread.Sleep(2);
        }

        return false;
    }

    private static void RunSta(Action body) =>
        StaThread.Run(body, TimeSpan.FromSeconds(120), "STA test body timed out.");
}
