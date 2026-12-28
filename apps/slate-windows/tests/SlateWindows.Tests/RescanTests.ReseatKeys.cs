// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using SlateWindows.Bases;
using SlateWindows.Canvas;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 7 (#1252, R-9) over PR 4 (#1247, R-5): the rescan's re-seat of a
/// board or base renamed outside Slate (case only) replaces the tab's
/// document under the reader, through the workspace's replace. Each surface
/// is bound to its tab as the shell's template binds it, in a shown window,
/// so focus really moves: the keys come back to the reader's own row of the
/// document at the stored spelling — never stranded, never the first row.
/// </summary>
public sealed partial class RescanTests
{
    /// <summary>The keys on the board's SECOND card in the outline: the
    /// re-seated board starts from the retired board's selection (a rename's
    /// seed, CD-32), so the outline's landing puts them back on that card's
    /// row, and the run speaks only its sentence.</summary>
    [Fact]
    public void ACaseOnlyReseatKeepsTheKeysOnTheReadersCard() => RunSta(() =>
    {
        using var h = new Harness("reseat-canvas-keys", ("board.canvas", TwoNodeCanvas));
        if (!h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("board.canvas");
        h.PumpUntil(() => tab.Canvas?.RowFor("added") is not null, "the board's first load");
        CanvasDocumentViewModel retired = Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        var surface = new CanvasSurfaceView { DataContext = tab };
        _ = surface.SetBinding(CanvasSurfaceView.ModelProperty, new Binding(nameof(WorkspaceTabViewModel.Canvas)));
        Window window = ShowHosted(surface);
        try
        {
            Assert.Equal(CanvasSurfaceKind.Outline, surface.Projection);
            Assert.True(surface.FocusRow("added"));
            PumpedDispatcher.Drain();
            Assert.Equal("added", FocusedOutlineNode());
            h.Events.Clear();

            File.Move(Path.Combine(h.Root, "board.canvas"), Path.Combine(h.Root, "Board.canvas"));
            h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
            h.PumpUntil(
                () => tab.Canvas is { Path: "Board.canvas" } board && board.RowFor("added") is not null,
                "the re-seated board's load");
            Settle(window);

            CanvasDocumentViewModel reseated = Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
            Assert.NotSame(retired, reseated);
            AssertKeysInside(surface);
            Assert.IsAssignableFrom<TreeViewItem>(Keyboard.FocusedElement);
            Assert.Equal("added", FocusedOutlineNode());
            Assert.Equal("added", reseated.Selection.Selected);
            Assert.Equal(CanvasSurfaceKind.Outline, surface.Projection);
            Assert.Equal(["Files refreshed. 1 new or changed, 1 removed."], h.Spoken);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>#1318's final merge (W7-7 PR 4b over PR 7): the same re-seat
    /// with the surface inside a scope the focus guard lands, as the shell's
    /// editor pane is. The outline's rebuild removes the card's row under the
    /// keys, and the re-seat seed's landing puts them back on the card: one
    /// focus change. The guard leaves the outline tree to its own hand-over
    /// and never runs the scope's landing.</summary>
    [Fact]
    public void ACaseOnlyReseatInsideAGuardedScopeMovesTheKeysOnce() => RunSta(() =>
    {
        using var h = new Harness("reseat-canvas-guard", ("board.canvas", TwoNodeCanvas));
        if (!h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("board.canvas");
        h.PumpUntil(() => tab.Canvas?.RowFor("added") is not null, "the board's first load");
        var surface = new CanvasSurfaceView { DataContext = tab };
        _ = surface.SetBinding(CanvasSurfaceView.ModelProperty, new Binding(nameof(WorkspaceTabViewModel.Canvas)));
        var scope = new Border { Child = surface };
        int scopeLandings = 0;
        RegionFocusGuard.SetLanding(scope, () =>
        {
            scopeLandings++;
            return surface.Focus();
        });
        Window window = ShowHosted(scope);
        List<IInputElement> changes = RecordFocusChanges(window);
        try
        {
            Assert.True(surface.FocusRow("added"));
            PumpedDispatcher.Drain();
            Assert.Equal("added", FocusedOutlineNode());
            h.Events.Clear();
            changes.Clear();

            File.Move(Path.Combine(h.Root, "board.canvas"), Path.Combine(h.Root, "Board.canvas"));
            h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
            h.PumpUntil(
                () => tab.Canvas is { Path: "Board.canvas" } board && board.RowFor("added") is not null,
                "the re-seated board's load");
            Settle(window);

            AssertKeysInside(surface);
            Assert.IsType<CanvasOutlineItem>(Keyboard.FocusedElement);
            Assert.Equal("added", FocusedOutlineNode());
            AssertOneFocusChangeNeverTheWindow(changes);
            Assert.Equal(0, scopeLandings);
            Assert.Equal(["Files refreshed. 1 new or changed, 1 removed."], h.Spoken);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>Plan 47 CB-46 PR 46-21b, part 2 (#2164, contract 32 I6): the
    /// event path's twin of the facts above. A Slate-owned Created or Renamed
    /// event re-seats each missing tab whose file is back
    /// (<c>ReseatMissingTabs</c>). A Slate-owned delete takes the board's
    /// file to the trash and its Deleted event marks the tab missing; then a
    /// Slate-owned create brings the file back with a third card, under the
    /// same spelling or, on a volume that aliases spellings, as Board.canvas.
    /// The tab then has a board at the stored spelling, the surface shows it,
    /// it holds the file as it came back (the third card), and the reader's
    /// card and the keys are kept, the keys moved once and never through the
    /// window, as in the rescan's re-seat. With the same spelling the board
    /// is the one the workspace still held, which reads the file again; with
    /// another it is a new board, seeded with the old board's
    /// selection.</summary>
    [Theory]
    [InlineData("the same spelling")]
    [InlineData("another spelling")]
    public void AMissingBoardWhoseFileComesBackThroughSlateGetsItsBoard(string spelling) => RunSta(() =>
    {
        bool respelled = spelling == "another spelling";
        using var h = new Harness("reseat-event-canvas", ("board.canvas", TwoNodeCanvas));
        if (respelled && !h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("board.canvas");
        h.PumpUntil(() => tab.Canvas?.RowFor("added") is not null, "the board's first load");
        CanvasDocumentViewModel before = Assert.IsType<CanvasDocumentViewModel>(tab.Canvas);
        var surface = new CanvasSurfaceView { DataContext = tab };
        _ = surface.SetBinding(CanvasSurfaceView.ModelProperty, new Binding(nameof(WorkspaceTabViewModel.Canvas)));
        Window window = ShowHosted(surface);
        List<IInputElement> changes = RecordFocusChanges(window);
        try
        {
            Assert.True(surface.FocusRow("added"));
            PumpedDispatcher.Drain();
            Assert.Equal("added", FocusedOutlineNode());
            string stored = respelled ? "Board.canvas" : "board.canvas";

            h.DeleteInCore("board.canvas");
            h.Context.Drain();
            Assert.True(
                tab.IsMissingFromDisk && !File.Exists(Path.Combine(h.Root, "board.canvas")),
                $"premise: {spelling}, the Slate-owned delete did not leave the board's tab missing with its file gone: missing {tab.IsMissingFromDisk}");
            changes.Clear();

            h.CreateThroughSlate(stored, ThreeNodeCanvas);
            Assert.True(
                tab.Path == stored && !tab.IsMissingFromDisk,
                $"premise: {spelling}, the Created event did not re-seat the tab: it is at {tab.Path}, missing {tab.IsMissingFromDisk}");
            DateTime deadline = DateTime.UtcNow.AddSeconds(10);
            while (tab.Canvas?.RowFor("returned") is null && DateTime.UtcNow < deadline)
            {
                h.Context.Drain();
                PumpedDispatcher.Drain();
                Thread.Sleep(5);
            }

            Settle(window);

            Assert.True(tab.Canvas is not null, $"{spelling}: the re-seated tab has no board (Canvas is null)");
            CanvasDocumentViewModel board = tab.Canvas!;
            Assert.Equal(stored, board.Path);
            Assert.Same(board, surface.Model);
            Assert.True(board.RowFor("returned") is not null, $"{spelling}: the board does not hold the file as it came back (no third card)");
            if (respelled)
            {
                Assert.NotSame(before, board);
            }
            else
            {
                Assert.Same(before, board);
            }

            Assert.Equal("added", board.Selection.Selected);
            AssertKeysInside(surface);
            Assert.Equal("added", FocusedOutlineNode());
            AssertOneFocusChangeNeverTheWindow(changes);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>Plan 47 CB-46 PR 46-21b, part 2 (#2164): the two cards of
    /// <see cref="TwoNodeCanvas"/> and a third, so a board that holds the
    /// third holds the file as it came back.</summary>
    private const string ThreeNodeCanvas =
        """{"nodes":[{"id":"first","type":"text","text":"First","x":0,"y":0,"width":200,"height":60},{"id":"added","type":"text","text":"Added outside Slate","x":0,"y":100,"width":200,"height":60},{"id":"returned","type":"text","text":"Back through Slate","x":0,"y":200,"width":200,"height":60}],"edges":[]}""";

    /// <summary>Plan 47 CB-46 (#1989): the rescan's twin of the re-seat's
    /// panels fact. A case-only rename outside Slate re-seats the tab on the
    /// spelling the filesystem stores, and the side leaves follow it: the
    /// right pane's, the citations leaf, the Connections leaf's root and the
    /// history list. The run's sentence stays the only line: the follow says
    /// no outline count for a note whose count its open said.</summary>
    [Fact]
    public void ACaseOnlyRenameMovesTheSidePanelsWithItsTab() => RunSta(() =>
    {
        using var h = new Harness("case-panels", ("ghost.md", "# Ghost\n\n## Two\n\nboo\n"));
        if (!h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("ghost.md");
        h.Context.Await(h.Workspace.Panels.DrainForTests());
        h.Settle();
        Assert.Equal("ghost.md", h.Workspace.Panels.NotePath);
        h.Events.Clear();

        File.Move(Path.Combine(h.Root, "ghost.md"), Path.Combine(h.Root, "Ghost.md"));
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Context.Await(h.Workspace.Panels.DrainForTests());
        h.Settle();

        Assert.Equal("Ghost.md", tab.Path);
        Assert.Equal("Ghost.md", h.Workspace.Panels.NotePath);
        Assert.Equal("Ghost.md", h.Workspace.Citations.Path);
        Assert.Equal("Ghost.md", h.Workspace.Connections.Root);
        Assert.Equal("Ghost.md", h.Workspace.History.Path);
        Assert.Equal(["Files refreshed. 1 new or changed, 1 removed."], h.Spoken);
    });

    /// <summary>Plan 47 CB-46 (#1989): the rescan's re-seat of a note deleted
    /// and created again under its own spelling with other content. Another
    /// program deletes the note on screen, and a Refresh marks its tab
    /// missing and keeps its side lists. The note comes back with other
    /// headings, tasks, citations and links, and the next Refresh re-seats
    /// the tab on the bytes the index vouches for. The tab's baseline is the
    /// index's hash, so the run reads the note no further, and the side
    /// leaves follow the re-seat. The harness runs the leaves' work inline,
    /// so the outline read's hook records what the leaf shows as its read
    /// starts: the leaf is loading, with the reader's row. Once the run is
    /// over, the outline, the tasks, the citations and the links show the
    /// note as it came back, and no count is said.</summary>
    [Fact]
    public void ARescanThatFindsANoteBackWithOtherContentReadsItsSideLeavesAgain() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-same-spelling",
            ("reborn.md", "# First life\n\n## Old part\n\n- [ ] Old task\n\nSee [[old-link]] and [@oldkey].\n"),
            ("old-link.md", "# Old link\n"),
            ("fresh-link.md", "# Fresh link\n"));
        WorkspaceTabViewModel tab = h.Open("reborn.md");
        var panels = h.Workspace.Panels;
        var citations = h.Workspace.Citations;
        h.PumpUntil(
            () => panels.Outline.Count == 2
                && panels.OpenTasks.Count == 1
                && panels.OutgoingLinks.Count == 1
                && citations.Rows.Count == 1
                && !panels.IsLoadingOutline
                && !panels.IsLoadingLinks
                && !citations.IsLoading,
            "the note's outline, tasks, links and citations");
        var reader = panels.Outline[1];

        h.Delete("reborn.md");
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Settle();
        Assert.True(tab.IsMissingFromDisk);
        Assert.Same(reader, panels.Outline[1]);

        h.Write("reborn.md", "# Second life\n\n- [ ] Fresh task\n- [ ] Second fresh task\n\nSee [[fresh-link]] and [@freshkey].\n");
        h.Now += TimeSpan.FromMinutes(1);
        h.Events.Clear();
        int outlineReads = 0;
        bool loadingAtTheRead = false;
        bool readerAtTheRead = false;
        panels.OutlineReadHookForTests = () =>
        {
            if (outlineReads++ == 0)
            {
                loadingAtTheRead = panels.IsLoadingOutline;
                readerAtTheRead = panels.Outline.Count == 2 && ReferenceEquals(reader, panels.Outline[1]);
            }
        };

        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Context.Await(panels.DrainForTests(), "the right pane's loads");
        h.Context.Await(citations.DrainForTests(), "the citations load");
        h.Settle();

        Assert.True(outlineReads > 0, "the re-seat started no outline read");
        Assert.True(loadingAtTheRead);
        Assert.True(readerAtTheRead);
        Assert.False(tab.IsMissingFromDisk);
        Assert.Equal("Second life", Assert.Single(panels.Outline).Text);
        Assert.Equal(2, panels.OpenTasks.Count);
        Assert.StartsWith("Fresh task", panels.OpenTasks[0].Task.Text, StringComparison.Ordinal);
        Assert.Equal("fresh-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
        Assert.Single(citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "freshkey"));
        Assert.Single(citations.Rows);
        Assert.Empty(h.Events.OfType<A11yEvent.OutlineCount>());
        Assert.Empty(h.Events.OfType<A11yEvent.CitationsCount>());
    });

    /// <summary>Plan 47 CB-46 (#1989): a note deleted outside Slate and
    /// written again there with other content, then re-seated by a
    /// Slate-owned Created event before a Refresh indexes it. The tab takes
    /// the bytes on disk, which the index does not hold, and the outline,
    /// the tasks, the links and the citations read the index, so the side
    /// leaves keep their rows and the reader's outline row: no list is
    /// published empty. The next Refresh indexes the note at the tab's
    /// baseline and runs the follow the leaves were owed: the outline, the
    /// tasks, the citations and the links show the note as it came back, and
    /// no count is said.</summary>
    [Fact]
    public void AReseatBeforeTheIndexHoldsTheNoteKeepsTheSideListsUntilARefreshIndexesIt() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-before-index",
            ("reborn.md", "# First life\n\n## Old part\n\n- [ ] Old task\n\nSee [[old-link]] and [@oldkey].\n"),
            ("old-link.md", "# Old link\n"),
            ("fresh-link.md", "# Fresh link\n"));
        WorkspaceTabViewModel tab = h.Open("reborn.md");
        var panels = h.Workspace.Panels;
        var citations = h.Workspace.Citations;
        h.PumpUntil(
            () => panels.Outline.Count == 2
                && panels.OpenTasks.Count == 1
                && panels.OutgoingLinks.Count == 1
                && citations.Rows.Count == 1
                && !panels.IsLoadingOutline
                && !panels.IsLoadingLinks
                && !citations.IsLoading,
            "the note's outline, tasks, links and citations");
        var reader = panels.Outline[1];
        h.Delete("reborn.md");
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Settle();
        Assert.True(tab.IsMissingFromDisk);

        h.Write("reborn.md", "# Second life\n\n- [ ] Fresh task\n- [ ] Second fresh task\n\nSee [[fresh-link]] and [@freshkey].\n");
        h.Events.Clear();
        h.CreateThroughSlate("other.md", "# Other\n");
        h.Settle();

        Assert.False(tab.IsMissingFromDisk);
        Assert.Equal(2, panels.Outline.Count);
        Assert.Same(reader, panels.Outline[1]);
        Assert.Single(panels.OpenTasks);
        Assert.Equal("old-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
        Assert.Single(citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "oldkey"));

        h.Now += TimeSpan.FromMinutes(1);
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Context.Await(panels.DrainForTests(), "the right pane's loads");
        h.Context.Await(citations.DrainForTests(), "the citations load");
        h.Settle();

        Assert.Equal("Second life", Assert.Single(panels.Outline).Text);
        Assert.Equal(2, panels.OpenTasks.Count);
        Assert.StartsWith("Fresh task", panels.OpenTasks[0].Task.Text, StringComparison.Ordinal);
        Assert.Equal("fresh-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
        Assert.Single(citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "freshkey"));
        Assert.Single(citations.Rows);
        Assert.Empty(h.Events.OfType<A11yEvent.OutlineCount>());
        Assert.Empty(h.Events.OfType<A11yEvent.CitationsCount>());
    });

    /// <summary>Plan 47 CB-46 (#1989): the note on screen is deleted and
    /// written again outside Slate with other content, and a Slate-owned
    /// Created event re-seats its tab before a Refresh indexes it. The reader
    /// goes to another tab and back before that Refresh, so the side leaves
    /// read the note from an index with no row for it. The Refresh indexes
    /// the note at the tab's baseline and runs the follow the tab is owed:
    /// the outline, the tasks, the citations and the links show the note as
    /// it came back, and no count is said.</summary>
    [Fact]
    public void AReseatBeforeTheIndexHoldsTheNoteReadsItsSideLeavesAfterTheReaderGoesAwayAndBack() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-away-and-back",
            ("reborn.md", "# First life\n\n## Old part\n\n- [ ] Old task\n\nSee [[old-link]] and [@oldkey].\n"),
            ("old-link.md", "# Old link\n"),
            ("fresh-link.md", "# Fresh link\n"));
        WorkspaceTabViewModel tab = h.Open("reborn.md");
        var panels = h.Workspace.Panels;
        var citations = h.Workspace.Citations;
        h.PumpUntil(() => panels.Outline.Count == 2 && !panels.IsLoadingOutline, "the note's outline");
        h.Delete("reborn.md");
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Settle();
        Assert.True(tab.IsMissingFromDisk);

        h.Write("reborn.md", "# Second life\n\n- [ ] Fresh task\n- [ ] Second fresh task\n\nSee [[fresh-link]] and [@freshkey].\n");
        h.CreateThroughSlate("other.md", "# Other\n");
        h.Settle();
        Assert.False(tab.IsMissingFromDisk);
        WorkspaceTabViewModel away = h.Open("old-link.md");
        Assert.Same(away, h.Workspace.ActiveGroup.ActiveTab);
        Assert.Same(tab, h.Open("reborn.md"));
        Assert.Same(tab, h.Workspace.ActiveGroup.ActiveTab);
        h.Settle();

        h.Now += TimeSpan.FromMinutes(1);
        h.Events.Clear();
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Context.Await(panels.DrainForTests(), "the right pane's loads");
        h.Context.Await(citations.DrainForTests(), "the citations load");
        h.Settle();

        Assert.Equal("Second life", Assert.Single(panels.Outline).Text);
        Assert.Equal(2, panels.OpenTasks.Count);
        Assert.Equal("fresh-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
        Assert.Single(citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "freshkey"));
        Assert.Single(citations.Rows);
        Assert.Empty(h.Events.OfType<A11yEvent.OutlineCount>());
        Assert.Empty(h.Events.OfType<A11yEvent.CitationsCount>());
    });

    /// <summary>Plan 47 CB-46 (#1989): a note deleted outside Slate and
    /// written again there under another case, then re-seated by a Slate-owned
    /// Created event before a Refresh indexes it. The side leaves take the new
    /// spelling at once and read an index with no row for it. The Refresh
    /// indexes the note at the tab's baseline and runs the follow the tab is
    /// owed: the outline, the tasks, the citations and the links show the note
    /// as it came back, and no count is said.</summary>
    [Fact]
    public void AReseatUnderAnotherCaseBeforeTheIndexHoldsTheNoteReadsItsSideLeavesAtTheRefresh() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-other-case",
            ("reborn.md", "# First life\n\n## Old part\n\n- [ ] Old task\n\nSee [[old-link]] and [@oldkey].\n"),
            ("old-link.md", "# Old link\n"),
            ("fresh-link.md", "# Fresh link\n"));
        if (!h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("reborn.md");
        var panels = h.Workspace.Panels;
        var citations = h.Workspace.Citations;
        h.PumpUntil(() => panels.Outline.Count == 2 && !panels.IsLoadingOutline, "the note's outline");
        h.Delete("reborn.md");
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Settle();
        Assert.True(tab.IsMissingFromDisk);

        h.Write("Reborn.md", "# Second life\n\n- [ ] Fresh task\n- [ ] Second fresh task\n\nSee [[fresh-link]] and [@freshkey].\n");
        h.CreateThroughSlate("other.md", "# Other\n");
        h.Settle();
        Assert.False(tab.IsMissingFromDisk);
        Assert.Equal("Reborn.md", tab.Path);

        h.Now += TimeSpan.FromMinutes(1);
        h.Events.Clear();
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Context.Await(panels.DrainForTests(), "the right pane's loads");
        h.Context.Await(citations.DrainForTests(), "the citations load");
        h.Settle();

        Assert.Equal("Second life", Assert.Single(panels.Outline).Text);
        Assert.Equal(2, panels.OpenTasks.Count);
        Assert.Equal("fresh-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
        Assert.Single(citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "freshkey"));
        Assert.Single(citations.Rows);
        Assert.Empty(h.Events.OfType<A11yEvent.OutlineCount>());
        Assert.Empty(h.Events.OfType<A11yEvent.CitationsCount>());
    });

    /// <summary>Plan 47 CB-46 (#1989): a note open in a tab behind another is
    /// deleted outside Slate, and a Refresh marks its tab missing. The note
    /// is written again there with other content, and a Slate-owned Created
    /// event re-seats the tab behind before a Refresh indexes it. The reader
    /// shows the tab before that Refresh, so the side leaves read the note
    /// from an index with no row for it. The Refresh indexes the note at the
    /// tab's baseline and runs the follow the tab is owed: the outline, the
    /// tasks, the citations and the links show the note as it came back, and
    /// no count is said.</summary>
    [Fact]
    public void ABackgroundTabReseatedBeforeTheIndexHoldsItsNoteReadsItsSideLeavesAtTheRefreshOnceShown() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-background",
            ("reborn.md", "# First life\n\n## Old part\n\n- [ ] Old task\n\nSee [[old-link]] and [@oldkey].\n"),
            ("old-link.md", "# Old link\n"),
            ("fresh-link.md", "# Fresh link\n"));
        WorkspaceTabViewModel tab = h.Open("reborn.md");
        WorkspaceTabViewModel front = h.Open("old-link.md");
        Assert.Same(front, h.Workspace.ActiveGroup.ActiveTab);
        var panels = h.Workspace.Panels;
        var citations = h.Workspace.Citations;
        h.Delete("reborn.md");
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Settle();
        Assert.True(tab.IsMissingFromDisk);

        h.Write("reborn.md", "# Second life\n\n- [ ] Fresh task\n- [ ] Second fresh task\n\nSee [[fresh-link]] and [@freshkey].\n");
        h.CreateThroughSlate("other.md", "# Other\n");
        h.Settle();
        Assert.False(tab.IsMissingFromDisk);
        Assert.Same(front, h.Workspace.ActiveGroup.ActiveTab);
        Assert.Same(tab, h.Open("reborn.md"));
        Assert.Same(tab, h.Workspace.ActiveGroup.ActiveTab);
        h.Settle();

        h.Now += TimeSpan.FromMinutes(1);
        h.Events.Clear();
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Context.Await(panels.DrainForTests(), "the right pane's loads");
        h.Context.Await(citations.DrainForTests(), "the citations load");
        h.Settle();

        Assert.Equal("Second life", Assert.Single(panels.Outline).Text);
        Assert.Equal(2, panels.OpenTasks.Count);
        Assert.Equal("fresh-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
        Assert.Single(citations.Rows, row => row.Reference.Citations.Any(citation => citation.Key == "freshkey"));
        Assert.Single(citations.Rows);
        Assert.Empty(h.Events.OfType<A11yEvent.OutlineCount>());
        Assert.Empty(h.Events.OfType<A11yEvent.CitationsCount>());
    });

    /// <summary>Plan 47 CB-46 (#1989): the note on screen is deleted and
    /// written again outside Slate with other content, and a Slate-owned
    /// Created event re-seats its tab before a Refresh indexes it. The note
    /// is written there once more, with another heading and another link,
    /// before the next Refresh, which reloads the tab and runs the note's
    /// save funnel. A save reloads neither the links nor the embeds, so the
    /// funnel runs the follow the tab is owed: the outline and the links show
    /// the note as it is on disk, and no outline count is said.</summary>
    [Fact]
    public void AReseatBeforeTheIndexHoldsTheNoteReadsItsLinksWhenARefreshReloadsOtherContent() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-then-reload",
            ("reborn.md", "# First life\n\n## Old part\n\n- [ ] Old task\n\nSee [[old-link]] and [@oldkey].\n"),
            ("old-link.md", "# Old link\n"),
            ("fresh-link.md", "# Fresh link\n"),
            ("third-link.md", "# Third link\n"));
        WorkspaceTabViewModel tab = h.Open("reborn.md");
        var panels = h.Workspace.Panels;
        h.PumpUntil(
            () => panels.OutgoingLinks.Count == 1 && !panels.IsLoadingLinks && !panels.IsLoadingOutline,
            "the note's links and outline");
        h.Delete("reborn.md");
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Settle();
        Assert.True(tab.IsMissingFromDisk);

        h.Write("reborn.md", "# Second life\n\n- [ ] Fresh task\n- [ ] Second fresh task\n\nSee [[fresh-link]] and [@freshkey].\n");
        h.CreateThroughSlate("other.md", "# Other\n");
        h.Settle();
        Assert.False(tab.IsMissingFromDisk);
        Assert.Equal("old-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);

        h.Write("reborn.md", "# Third life\n\nSee [[third-link]].\n");
        h.Now += TimeSpan.FromMinutes(1);
        h.Events.Clear();
        h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
        h.Context.Await(panels.DrainForTests(), "the right pane's loads");
        h.Settle();

        Assert.False(tab.IsMissingFromDisk);
        Assert.Equal("Third life", Assert.Single(panels.Outline).Text);
        Assert.Equal("third-link", Assert.Single(panels.OutgoingLinks).Link.TargetRaw);
        Assert.Empty(h.Events.OfType<A11yEvent.OutlineCount>());
    });

    /// <summary>The keys on a base's MIDDLE row: the re-seated base's first
    /// publication binds its grid through the grid's key restore, which reads
    /// the reader's row key off the retired document's rows, so the keys stay
    /// on that note's row. Plan 47 CB-35b (#2070), the lead's ruling (i): the
    /// base shows three columns and the reader is on that row's cell in the
    /// second; the re-seated base starts from the retired one's column as from
    /// its row, so the keys and the grid's current cell stay in the second
    /// column too.</summary>
    [Fact]
    public void ACaseOnlyReseatKeepsTheKeysOnTheReadersBaseRow() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-base-keys",
            ("notes.base", ThreeColumnsBase),
            ("b.md", "# B\n"),
            ("d.md", "# D\n"),
            ("f.md", "# F\n"));
        if (!h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("notes.base");
        h.PumpUntil(() => tab.Base?.State == BaseLoadState.Ready, "the base's first load");
        BaseDocumentViewModel retired = Assert.IsType<BaseDocumentViewModel>(tab.Base);
        var surface = new BaseSurfaceView { DataContext = tab };
        _ = surface.SetBinding(BaseSurfaceView.TabProperty, new Binding());
        _ = surface.SetBinding(BaseSurfaceView.ModelProperty, new Binding(nameof(WorkspaceTabViewModel.Base)));
        Window window = ShowHosted(surface);
        List<IInputElement> changes = RecordFocusChanges(window);
        try
        {
            AccessibleDataGrid grid = surface.GridForTests;
            Assert.Equal(3, grid.Grid.Columns.Count);
            Assert.True(grid.SelectRow(row => ((BaseGridRowViewModel)row).RowKey == "d.md", moveFocus: true));
            PumpedDispatcher.Drain();
            Assert.Equal("d.md", RowKeyOfFocusedCell());
            object reader = grid.Grid.Items.Cast<object>().Single(row => ((BaseGridRowViewModel)row).RowKey == "d.md");
            Assert.True(
                grid.Grid.Columns[1].GetCellContent(reader)?.Parent is DataGridCell second && second.Focus(),
                "premise: d.md's cell in the second column refused the keys");
            PumpedDispatcher.Drain();
            Assert.True(
                Keyboard.FocusedElement is DataGridCell { Column: var seated } && grid.Grid.Columns.IndexOf(seated) == 1,
                "premise: the keys are not on d.md's cell in the second column");
            Assert.Same(grid.Grid.Columns[1], grid.Grid.CurrentCell.Column);
            h.Events.Clear();
            changes.Clear();
            OpenALoadingGap(h);

            File.Move(Path.Combine(h.Root, "notes.base"), Path.Combine(h.Root, "Notes.base"));
            h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
            h.PumpUntil(
                () => tab.Base is { Path: "Notes.base", State: BaseLoadState.Ready },
                "the re-seated base's load");
            Settle(window);

            Assert.NotSame(retired, tab.Base);
            AssertKeysInside(surface);
            Assert.Equal("d.md", RowKeyOfFocusedCell());
            Assert.True(
                Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == 1,
                "the keys are on d.md's row but not in the reader's column, the second");
            Assert.True(
                grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == 1,
                "the grid's current cell is not in the reader's column, the second");
            AssertOneFocusChangeNeverTheWindow(changes);
            Assert.Equal(["Files refreshed. 1 new or changed, 1 removed."], h.Spoken);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>Plan 47 CB-35b (#2070), the red team's R4-1: the same re-seat
    /// with the keys in the base's quick filter, where WPF's grid has dropped
    /// its current cell, its column included (#2158). The re-seated base is
    /// still loading when the surface shows it, so the surface first lands the
    /// keys out of the quick filter on the rows it still shows, and that
    /// landing reads the new document's record of the reader's column. The new
    /// document starts from the retired one's column, set with its row before
    /// the attach, so the landing and the first publication both put the keys
    /// and the grid's current cell on d.md's cell in the second column. Set
    /// once the attach had returned, the column came after the landing, which
    /// found no record and wrote the first column into it.</summary>
    [Fact]
    public void ACaseOnlyReseatFromTheQuickFilterKeepsTheReadersColumn() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-base-filter",
            ("notes.base", ThreeColumnsBase),
            ("b.md", "# B\n"),
            ("d.md", "# D\n"),
            ("f.md", "# F\n"));
        if (!h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("notes.base");
        h.PumpUntil(() => tab.Base?.State == BaseLoadState.Ready, "the base's first load");
        BaseDocumentViewModel retired = Assert.IsType<BaseDocumentViewModel>(tab.Base);
        var surface = new BaseSurfaceView { DataContext = tab };
        _ = surface.SetBinding(BaseSurfaceView.TabProperty, new Binding());
        _ = surface.SetBinding(BaseSurfaceView.ModelProperty, new Binding(nameof(WorkspaceTabViewModel.Base)));
        Window window = ShowHosted(surface);
        List<IInputElement> changes = RecordFocusChanges(window);
        try
        {
            AccessibleDataGrid grid = surface.GridForTests;
            Assert.Equal(3, grid.Grid.Columns.Count);
            Assert.True(grid.SelectRow(row => ((BaseGridRowViewModel)row).RowKey == "d.md", moveFocus: true));
            PumpedDispatcher.Drain();
            object reader = grid.Grid.Items.Cast<object>().Single(row => ((BaseGridRowViewModel)row).RowKey == "d.md");
            Assert.True(
                grid.Grid.Columns[1].GetCellContent(reader)?.Parent is DataGridCell second && second.Focus(),
                "premise: d.md's cell in the second column refused the keys");
            PumpedDispatcher.Drain();
            Assert.True(
                Keyboard.FocusedElement is DataGridCell { Column: var seated } && grid.Grid.Columns.IndexOf(seated) == 1,
                "premise: the keys are not on d.md's cell in the second column");
            Assert.Same(grid.Grid.Columns[1], grid.Grid.CurrentCell.Column);

            Assert.True(surface.QuickFilterForTests.Focus(), "premise: the base's quick filter refused the keys");
            PumpedDispatcher.Drain();
            Assert.True(
                grid.Grid.CurrentCell.Column is null,
                "premise: with the keys in the quick filter the grid's current cell is still in a column. WPF's grid drops its current cell, "
                + "its column included, as the keys leave it (#2158), and this fact reads the re-seat after that drop");
            h.Events.Clear();
            changes.Clear();
            OpenALoadingGap(h);

            File.Move(Path.Combine(h.Root, "notes.base"), Path.Combine(h.Root, "Notes.base"));
            h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
            h.PumpUntil(
                () => tab.Base is { Path: "Notes.base", State: BaseLoadState.Ready },
                "the re-seated base's load");
            Settle(window);

            Assert.NotSame(retired, tab.Base);
            AssertKeysInside(surface);
            Assert.Equal("d.md", RowKeyOfFocusedCell());
            Assert.True(
                Keyboard.FocusedElement is DataGridCell { Column: var column } && grid.Grid.Columns.IndexOf(column) == 1,
                "the keys are on d.md's row but not in the reader's column, the second");
            Assert.True(
                grid.Grid.CurrentCell.Column is { } current && grid.Grid.Columns.IndexOf(current) == 1,
                "the grid's current cell is not in the reader's column, the second");
            Assert.True(
                !changes.Any(focus => focus is Window),
                "the keys went through the window: " + string.Join(" -> ", changes.Select(focus => focus.GetType().Name)));
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>Plan 47 CB-35b (#2070), the lead's ruling (i): a table of the
    /// notes with three columns, the file's name, folder and extension, so the
    /// reader can sit in a column other than the first.</summary>
    private const string ThreeColumnsBase =
        "filters: 'file.ext == \"md\"'\nviews:\n  - type: table\n    name: Main\n    order:\n      - file.name\n      - file.folder\n      - file.ext\n";

    private const string ListViewBase =
        "filters: 'file.ext == \"md\"'\nviews:\n  - type: list\n    name: Main\n";

    /// <summary>Codex's merge-delta check (finding 2): the keys on a
    /// list-view base's THIRD row. The re-seat swapped in a document with
    /// nothing published: the list collapsed under the keys, WPF stranded
    /// them on the window, and the new document knew no reader row. Now the
    /// list keeps its rows while they hold the keys, the new document starts
    /// from the retired one's reader row, and its first publication lands
    /// the keys on that row — one focus change, never the window.</summary>
    [Fact]
    public void ACaseOnlyReseatKeepsTheKeysOnTheReadersListRow() => RunSta(() =>
    {
        using var h = new Harness(
            "reseat-list-keys",
            ("notes.base", ListViewBase),
            ("b.md", "# B\n"),
            ("d.md", "# D\n"),
            ("f.md", "# F\n"),
            ("h.md", "# H\n"));
        if (!h.VolumeAliasesCase())
        {
            return;
        }

        WorkspaceTabViewModel tab = h.Open("notes.base");
        h.PumpUntil(() => tab.Base?.State == BaseLoadState.Ready, "the base's first load");
        BaseDocumentViewModel retired = Assert.IsType<BaseDocumentViewModel>(tab.Base);
        var surface = new BaseSurfaceView { DataContext = tab };
        _ = surface.SetBinding(BaseSurfaceView.TabProperty, new Binding());
        _ = surface.SetBinding(BaseSurfaceView.ModelProperty, new Binding(nameof(WorkspaceTabViewModel.Base)));
        Window window = ShowHosted(surface);
        List<IInputElement> changes = RecordFocusChanges(window);
        try
        {
            ListBox list = surface.ListForTests;
            Assert.True(list.IsVisible, "premise: the base renders as a list.");
            BaseListItemViewModel reader = list.Items.Cast<BaseListItemViewModel>()
                .Single(item => item.Row?.FilePath == "f.md");
            Assert.NotSame(reader, list.Items[0]);
            list.SelectedItem = reader;
            list.UpdateLayout();
            Assert.True(Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(reader)).Focus());
            PumpedDispatcher.Drain();
            Assert.Equal("f.md", ListRowWithKeys());
            h.Events.Clear();
            changes.Clear();
            OpenALoadingGap(h);

            File.Move(Path.Combine(h.Root, "notes.base"), Path.Combine(h.Root, "Notes.base"));
            h.Context.Await(h.Lifecycle.RescanAsync(RescanReason.Explicit));
            h.PumpUntil(
                () => tab.Base is { Path: "Notes.base", State: BaseLoadState.Ready },
                "the re-seated base's load");
            Settle(window);

            Assert.NotSame(retired, tab.Base);
            AssertKeysInside(surface);
            Assert.Equal("f.md", ListRowWithKeys());
            Assert.Equal("f.md", tab.Base!.SelectedRow?.FilePath);
            AssertOneFocusChangeNeverTheWindow(changes);
            Assert.Equal(["Files refreshed. 1 new or changed, 1 removed."], h.Spoken);
        }
        finally
        {
            window.Close();
        }
    });

    /// <summary>Production's gap: a re-seated base's document loads on a
    /// worker, so the shell draws it between the re-seat and its first
    /// publication. The harness loads inline; this parks the re-seat's load
    /// at the rescan's publication seam for a few dispatcher turns.</summary>
    private static void OpenALoadingGap(Harness h) =>
        h.Workspace.RescanPublicationForTests = async (reloading, _, reload) =>
        {
            if (reloading == "base")
            {
                await Task.Delay(150);
            }

            await reload();
        };

    private static string? ListRowWithKeys() =>
        Keyboard.FocusedElement is ListBoxItem { DataContext: BaseListItemViewModel { Row: { } row } } ? row.FilePath : null;

    /// <summary>Every keyboard focus change in <paramref name="window"/> from
    /// now on, handled or not.</summary>
    private static List<IInputElement> RecordFocusChanges(Window window)
    {
        var changes = new List<IInputElement>();
        window.AddHandler(
            Keyboard.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler((_, e) => changes.Add(e.NewFocus)),
            handledEventsToo: true);
        return changes;
    }

    /// <summary>The keys moved once — from the reader's row to its
    /// successor — and never through the window.</summary>
    private static void AssertOneFocusChangeNeverTheWindow(List<IInputElement> changes) =>
        Assert.True(
            changes.Count == 1 && changes[0] is not Window,
            "the keys moved " + string.Join(" → ", changes.Select(focus => focus.GetType().Name)));

    private static Window ShowHosted(FrameworkElement surface)
    {
        var window = new Window
        {
            Content = surface,
            Width = 700,
            Height = 500,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
        };
        window.Show();
        window.UpdateLayout();
        return window;
    }

    /// <summary>Two rounds of layout and a drain: the re-seat's model swap,
    /// then its load's publication and the landings each schedules.</summary>
    private static void Settle(Window window)
    {
        for (int round = 0; round < 2; round++)
        {
            window.UpdateLayout();
            PumpedDispatcher.Drain();
        }
    }

    /// <summary>The keys are on a live element of the surface — not on
    /// nothing, the window, or a row the re-seat detached.</summary>
    private static void AssertKeysInside(FrameworkElement surface)
    {
        IInputElement? focused = Keyboard.FocusedElement;
        Assert.True(
            focused is Visual visual
                && PresentationSource.FromVisual(visual) is not null
                && visual.IsDescendantOf(surface),
            $"the re-seat left the keys on {Describe(focused)}");
    }

    private static string? FocusedOutlineNode() =>
        Keyboard.FocusedElement is FrameworkElement { DataContext: CanvasOutlineRowViewModel row } ? row.Id : null;

    private static string Describe(IInputElement? focused) => focused switch
    {
        null => "nothing",
        FrameworkElement element =>
            $"{element.GetType().Name} (data {element.DataContext?.GetType().Name ?? "none"}, "
            + $"attached {PresentationSource.FromVisual(element) is not null}, visible {element.IsVisible})",
        _ => focused.GetType().Name,
    };
}
