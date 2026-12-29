// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SlateWindows.Canvas;
using SlateWindows.Graph;
using SlateWindows.Panels;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W7-7 PR 4b round 2 (codex r1 F1; R-5 (h), "never … the window"): hiding the
/// right pane — Ctrl+Alt+I, the View menu, the palette — with the keys in it
/// collapses every scope they were in, and WPF's re-evaluation found no
/// focusable ancestor short of the window: the keys went to the MainWindow.
/// The three workspace columns now land them in the editor region, inside
/// that re-evaluation — one focus change. The shipped window, shown, over a
/// real workspace with a markdown note open.
/// </summary>
public sealed class RightPaneHideLandingTests
{
    [Theory]
    [InlineData("RightPaneRail")]
    [InlineData("RightPaneContent")]
    public void HidingTheRightPaneUnderTheKeysLandsThemInTheEditorOnce(string origin) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "outline");
        host.Settle();
        var shell = (IShellRegionHost)host.Shell;
        Assert.True(host.Land(Enum.Parse<ShellRegionKind>(origin)), $"premise: {origin} took no keys");
        Assert.True(host.Shell.RightPaneBorder.IsKeyboardFocusWithin, "premise: the keys are not in the right pane");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Workspace.ToggleRightPaneCommand.Execute(null);
        PumpedDispatcher.Drain();

        Assert.False(host.Workspace.IsRightPaneVisible);
        Assert.False(host.Shell.RightPaneBorder.IsVisible);
        Assert.IsNotType<MainWindow>(Keyboard.FocusedElement);
        Assert.Equal(ShellRegionKind.Editor, shell.FocusedRegion());
        Assert.Single(changes);
    });

    /// <summary>#1790: the splitter goes with the pane, and a drag leaves the keys on
    /// it, so they land in the editor rather than going to the window.</summary>
    [Fact]
    public void HidingTheRightPaneUnderItsSplitterLandsTheKeysInTheEditorOnce() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        GridSplitter splitter = ShownShell.Descendants(host.Shell.WorkspaceColumns).OfType<GridSplitter>().Single(item => Grid.GetColumn(item) == 3);
        Assert.True(splitter.Focus(), "premise: the splitter took no keys");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Workspace.ToggleRightPaneCommand.Execute(null);
        PumpedDispatcher.Drain();

        Assert.False(splitter.IsVisible);
        Assert.IsNotType<MainWindow>(Keyboard.FocusedElement);
        Assert.Equal(ShellRegionKind.Editor, ((IShellRegionHost)host.Shell).FocusedRegion());
        Assert.Single(changes);
    });

    /// <summary>The review's "Load more" owns a landing of its own — the row
    /// its page appended — which the hidden pane cannot take; the keys still
    /// land in the editor, once.</summary>
    [Fact]
    public void HidingTheRightPaneUnderLoadMoreLandsTheKeysInTheEditorOnce() => RunSta(() =>
    {
        string tasks = string.Concat(Enumerable.Range(0, (int)TasksReviewViewModel.PageSize + 5).Select(index => $"- [ ] task {index:D3}\n"));
        using var host = new ShownShell(("a.md", "Just a line of text.\n"), ("todo.md", tasks));
        host.Workspace.OpenPath("a.md");
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(leaf => leaf.Id == "tasksReview");
        TasksReviewViewModel review = host.Workspace.TasksReview;
        review.EnsureLoaded();
        Assert.True(
            PumpedDispatcher.PumpUntil(() => review.HasMore && !review.IsLoading, TimeSpan.FromSeconds(30)),
            "premise: the review never published a page with more to load.");
        host.Settle();
        Button loadMore = host.Shell.PanelReviewLoadMore;
        Assert.True(loadMore.IsVisible && loadMore.Focus(), "premise: Load more refused the keys.");
        List<IInputElement> changes = host.RecordFocusChanges();

        host.Workspace.ToggleRightPaneCommand.Execute(null);
        PumpedDispatcher.Drain();

        Assert.False(host.Shell.RightPaneBorder.IsVisible);
        Assert.IsNotType<MainWindow>(Keyboard.FocusedElement);
        Assert.Equal(ShellRegionKind.Editor, ((IShellRegionHost)host.Shell).FocusedRegion());
        Assert.Single(changes);
    });

    /// <summary>
    /// Codex PR 4b r1 F8's widened census: a leaf switched under the keys — by
    /// a command, a reveal, the model — collapses the leaf body they were in,
    /// and with it every scope they had. The leaves' host lands them in the
    /// leaf now shown (its first stop, else the rail's row): never the
    /// window, never out of the right pane.
    /// </summary>
    [Theory]
    [InlineData("outline", "OutlineLeafBody")]
    [InlineData("backlinks", "BacklinksLeafBody")]
    [InlineData("outgoingLinks", "OutgoingLinksLeafBody")]
    [InlineData("embeds", "EmbedsLeafBody")]
    [InlineData("tasks", "TasksLeafBody")]
    [InlineData("tasksReview", "TasksReviewLeafBody")]
    [InlineData("citations", "CitationsLeafBody")]
    [InlineData("bibliography", "BibliographyLeafBody")]
    [InlineData("queries", "QueriesLeafBody")]
    [InlineData("connections", "ConnectionsLeafBody")]
    [InlineData("history", "HistoryLeafBody")]
    [InlineData("syncDiagnostics", "SyncDiagnosticsLeafBody")]
    // Plan 47 CB-23 (#1800): a panel with no body holds its line as its stop.
    [InlineData("math", "RightPaneDockedPlaceholder")]
    public void ALeafSwitchedUnderTheKeysLandsThemInTheShownLeaf(string leaf, string body) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == leaf);
        host.Settle();
        FrameworkElement leafBody = host.Body(body);
        Assert.True(host.Land(ShellRegionKind.RightPaneContent), $"premise: {leaf} took no keys");
        Assert.True(leafBody.IsKeyboardFocusWithin, $"premise: the keys are not in {body}, but on {Keyboard.FocusedElement}");

        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == (leaf == "outline" ? "backlinks" : "outline"));
        PumpedDispatcher.Drain();

        Assert.False(leafBody.IsVisible);
        Assert.IsNotType<MainWindow>(Keyboard.FocusedElement);
        Assert.True(host.Shell.RightPaneBorder.IsKeyboardFocusWithin, $"the keys left the right pane, for {Keyboard.FocusedElement}");
    });

    /// <summary>Plan 47 CB-23 (the merge judge's minor 1): a leaf switched under the
    /// keys to a panel with no body lands them on its line, the placeholder's stop,
    /// and not on the rail: the leaves' host's landing finds the placeholder as the
    /// leaf now shown. The keys start on a row of Outline; on its notice, Outline's
    /// own notice keeper lands them first, in the leaf now shown too (#2054's fact
    /// below).</summary>
    [Theory]
    [InlineData("math")]
    [InlineData("code")]
    [InlineData("diagrams")]
    public void ALeafSwitchedUnderTheKeysToAPanelWithNoBodyLandsThemOnItsLine(string leaf) => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "# A heading\n\nText.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == "outline");
        host.Settle();
        FrameworkElement outline = host.Body("OutlineLeafBody");
        // Outline reads its headings on the pool: until they are listed, its list is a stop with no row.
        Assert.True(
            PumpedDispatcher.PumpUntil(() => host.Workspace.Panels.Outline.Count == 1 && !host.Workspace.Panels.IsLoadingOutline, TimeSpan.FromSeconds(30)),
            "premise: Outline never listed the heading");
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.RightPaneContent), "premise: Outline took no keys");
        Assert.True(
            Keyboard.FocusedElement is ListBoxItem && outline.IsKeyboardFocusWithin,
            $"premise: the keys are not on a row of Outline, but on {Keyboard.FocusedElement}");

        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == leaf);
        PumpedDispatcher.Drain();

        TextBlock line = ShownShell.Descendants(host.Shell.RightPaneDockedPlaceholder).OfType<TextBlock>()
            .Single(block => AutomationProperties.GetAutomationId(block) == "PanelPlaceholderNotice");
        Assert.False(outline.IsVisible);
        Assert.True(line.IsVisible, $"premise: {leaf} shows no line");
        Assert.Same(line, Keyboard.FocusedElement);
    });

    /// <summary>#2054: a leaf switched under the keys while they rest on a leaf's notice,
    /// the stop of a leaf with nothing to list, lands them in the leaf now shown: on Math's
    /// line, on Backlinks' notice, on Outline's notice. The notice's keeper hears its leaf
    /// go and lands first, ahead of WPF's re-evaluation and the leaves' host's landing. It
    /// landed in its own leaf, gone from view, and so on the rail.</summary>
    [Theory]
    [InlineData("outline", "math")]
    [InlineData("outline", "backlinks")]
    [InlineData("backlinks", "outline")]
    public void ALeafSwitchedUnderTheKeysOnANoticeLandsThemInTheShownLeaf(string from, string to) => RunSta(() =>
    {
        // A note with no headings, which nothing links to: Outline and Backlinks have
        // nothing to list, and each one's notice is its stop.
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.Workspace.OpenPath("a.md");
        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == from);
        host.Settle();
        FrameworkElement leafBody = host.Body(BodyOf(from));
        TextBlock notice = NoticeOf(host, from);
        Assert.True(
            PumpedDispatcher.PumpUntil(() => notice.IsVisible && notice.Focusable, TimeSpan.FromSeconds(30)),
            $"premise: {from}'s notice is no stop");
        Assert.True(host.Land(ShellRegionKind.RightPaneContent), $"premise: {from} took no keys");
        Assert.True(ReferenceEquals(notice, Keyboard.FocusedElement), $"premise: the keys are not on {from}'s notice, but on {Keyboard.FocusedElement}");

        host.Workspace.ActiveLeaf = WorkspaceViewModel.Leaves.First(option => option.Id == to);
        PumpedDispatcher.Drain();

        TextBlock stop = to == "math"
            ? ShownShell.Descendants(host.Shell.RightPaneDockedPlaceholder).OfType<TextBlock>()
                .Single(block => AutomationProperties.GetAutomationId(block) == "PanelPlaceholderNotice")
            : NoticeOf(host, to);
        _ = PumpedDispatcher.PumpUntil(() => ReferenceEquals(stop, Keyboard.FocusedElement), TimeSpan.FromSeconds(30));
        Assert.False(leafBody.IsVisible);
        Assert.True(stop.IsVisible && stop.Focusable, $"premise: {to}'s stop is not shown as a stop");
        Assert.True(
            ReferenceEquals(stop, Keyboard.FocusedElement),
            $"after {from} was switched to {to} under the keys on its notice, they are on {Keyboard.FocusedElement}, not on {to}'s stop");
    });

    private static string BodyOf(string leaf) => leaf switch
    {
        "outline" => "OutlineLeafBody",
        "backlinks" => "BacklinksLeafBody",
        _ => throw new ArgumentOutOfRangeException(nameof(leaf), leaf, null),
    };

    private static TextBlock NoticeOf(ShownShell host, string leaf)
    {
        string id = leaf switch
        {
            "outline" => "PanelOutlineNotice",
            "backlinks" => "PanelBacklinksNotice",
            _ => throw new ArgumentOutOfRangeException(nameof(leaf), leaf, null),
        };
        return ShownShell.Descendants(host.Body(BodyOf(leaf))).OfType<TextBlock>()
            .Single(block => AutomationProperties.GetAutomationId(block) == id);
    }

    /// <summary>Codex PR 4b r1 F8's widened census: closing the vault with
    /// the keys in the workspace collapses WorkspaceRoot, and every scope in
    /// it; the keys land on the welcome view, never the window.</summary>
    [Fact]
    public void ClosingTheVaultUnderTheKeysLandsThemOnTheWelcomeView() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        Assert.True(host.Land(ShellRegionKind.Editor), "premise: the editor took no keys");

        host.SetVaultOpen(false);

        Assert.False(host.Shell.WorkspaceRoot.IsVisible);
        Assert.IsNotType<MainWindow>(Keyboard.FocusedElement);
        Assert.True(host.Shell.WelcomeRoot.IsKeyboardFocusWithin, $"the keys are not on the welcome view, but on {Keyboard.FocusedElement}");
    });

    /// <summary>Opening the vault from the welcome view collapses WelcomeRoot
    /// under the keys; they land in the workspace, never the window.</summary>
    [Fact]
    public void OpeningTheVaultUnderTheKeysLandsThemInTheWorkspace() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.SetVaultOpen(false);
        Assert.True(host.Shell.WelcomeRoot.IsKeyboardFocusWithin || host.Shell.OpenVaultButton.Focus(), "premise: the welcome view took no keys");

        host.SetVaultOpen(true);

        Assert.False(host.Shell.WelcomeRoot.IsVisible);
        Assert.IsNotType<MainWindow>(Keyboard.FocusedElement);
        Assert.True(host.Shell.WorkspaceRoot.IsKeyboardFocusWithin, $"the keys are not in the workspace, but on {Keyboard.FocusedElement}");
    });

    /// <summary>
    /// W7-7 PR 4b on PR 8 (OD-12): the welcome view gone under the keys lands
    /// them in the workspace WITHOUT withdrawing the editor landing the window
    /// holds — the launch landing, held while a canvas or graph loads, seats and
    /// speaks its own line afterwards. The keys wait on the active tab's item
    /// meanwhile. (A landing of the fact's own stands in for the launch
    /// landing: the fixture raises no WorkspaceReady.)
    /// </summary>
    [Fact]
    public void OpeningTheVaultUnderTheKeysLeavesAHeldEditorLandingToSeat() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.Workspace.OpenPath("a.md");
        host.Settle();
        host.SetVaultOpen(false);
        Assert.True(host.Shell.OpenVaultButton.Focus(), "premise: the welcome view took no keys");
        int withdrawals = 0;
        var launch = new HeldEditorLanding(
            target: () => null,
            isLive: () => true,
            withdraw: () => ++withdrawals > 0,
            stillWhereAsked: () => true,
            scope: [],
            ringRegion: null);
        host.Shell.EditorLandings.Hold(launch);
        try
        {
            host.SetVaultOpen(true);

            Assert.False(host.Shell.WelcomeRoot.IsVisible);
            Assert.Equal(0, withdrawals);
            Assert.Same(launch, host.Shell.EditorLandings.Held);
            Assert.IsType<TabItem>(Keyboard.FocusedElement);
            Assert.True(host.Shell.WorkspaceRoot.IsKeyboardFocusWithin, $"the keys are not in the workspace, but on {Keyboard.FocusedElement}");
        }
        finally
        {
            _ = host.Shell.EditorLandings.Withdraw();
        }
    });

    /// <summary>
    /// #1318's merge check (R-5 (h) on R-10): hiding the right pane under the
    /// keys while the graph's load or refresh is in flight lands them through
    /// the one entry, and the graph seats that landing PROVISIONALLY — its
    /// state host over a load with nothing held, the grid it still shows over
    /// a load or a refresh of its rows. That seat is the guard's landing: the
    /// keys stay on it, in one focus change, and the request stays held — the
    /// guard never moves them on to the tab's item, which read as the reader
    /// leaving and withdrew it. The terminal publication then seats the grid,
    /// and nothing is spoken for it.
    /// </summary>
    [Theory]
    [InlineData("a load with nothing held")]
    [InlineData("a load over its rows")]
    [InlineData("a refresh of its rows")]
    public void HidingTheRightPaneOverAGraphInFlightKeepsItsProvisionalSeat(string flight) => RunSta(() =>
    {
        CancellationToken fact = StaThread.Current;
        using var host = new ShownShell(("a.md", "Links to [[b]].\n"), ("b.md", "Links to [[a]].\n"));
        host.Workspace.OpenGraph();
        GraphDocumentViewModel graph = host.Workspace.GraphDocument!;
        PumpedDispatcher.PumpUntilDrained(graph.WhenAllWorkDrained());
        host.Settle();
        GraphSurfaceView view = ShownShell.Descendants(host.Shell).OfType<GraphSurfaceView>().Single(candidate => candidate.IsVisible);
        Assert.True(host.Land(ShellRegionKind.RightPaneContent), "premise: the right pane took no keys");
        Assert.True(host.Shell.RightPaneBorder.IsKeyboardFocusWithin, "premise: the keys are not in the right pane");
        using var gate = new ManualResetEventSlim(false);
        using var reached = new ManualResetEventSlim(false);
        try
        {
            if (flight == "a load with nothing held")
            {
                // A failed pair leaves ERROR with nothing held, and the next
                // request loads from scratch: LOADING, whose provisional seat
                // is the state host.
                graph.FetchGateForTests = () => throw new InvalidOperationException("The fixture's pair fails.");
                Assert.True(graph.Request(new GraphRequest.Preset(GraphPreset.Orphans)));
                PumpedDispatcher.PumpUntilDrained(graph.WhenAllWorkDrained());
                PumpedDispatcher.Drain();
                Assert.Equal(GraphLoadState.Error, graph.Publication.State);
                graph.FetchGateForTests = null;
            }

            if (flight == "a refresh of its rows")
            {
                graph.FetchGateForTests = () =>
                {
                    reached.Set();
                    _ = Parks.Hold(gate, fact);
                };
                Assert.True(graph.Request(new GraphRequest.Sort(new GraphTableSort(GraphTableColumn.Note, true))));
                Assert.True(reached.Wait(TimeSpan.FromSeconds(30)), "premise: the refresh never started");
            }
            else
            {
                graph.BeforeComputeForTests = () => Parks.Hold(gate, fact);
                Assert.True(graph.Request(new GraphRequest.Needle()));
            }

            Assert.True(graph.IsRequestInFlight, $"premise: nothing is in flight ({flight})");
            Assert.Equal(flight != "a load with nothing held", graph.Publication.HoldsSnapshot);
            Assert.True(host.Shell.RightPaneBorder.IsKeyboardFocusWithin, "premise: the request moved the keys");
            List<IInputElement> changes = host.RecordFocusChanges();
            host.Announced.Clear();

            host.Workspace.ToggleRightPaneCommand.Execute(null);
            PumpedDispatcher.Drain();

            Assert.False(host.Shell.RightPaneBorder.IsVisible);
            IInputElement provisional = Assert.Single(changes);
            Assert.Same(provisional, Keyboard.FocusedElement);
            if (flight == "a load with nothing held")
            {
                Assert.Same(view.StateHostForTests, provisional);
            }
            else
            {
                Assert.True(view.TableForTests.IsKeyboardFocusWithin, $"the provisional seat is not the grid it still shows, but {provisional} ({flight})");
            }

            Assert.NotNull(graph.FocusRequest);
            Assert.True(((IShellRegionHost)host.Shell).HoldsLanding, $"the guard withdrew its own landing ({flight})");
            Assert.Null(((IShellRegionHost)host.Shell).HeldRingRegion);
        }
        finally
        {
            gate.Set();
        }

        PumpedDispatcher.PumpUntilDrained(graph.WhenAllWorkDrained());
        PumpedDispatcher.Drain();
        graph.BeforeComputeForTests = null;
        graph.FetchGateForTests = null;

        Assert.False(graph.IsRequestInFlight);
        Assert.Null(graph.FocusRequest);
        Assert.False(((IShellRegionHost)host.Shell).HoldsLanding);
        Assert.True(view.TableForTests.IsKeyboardFocusWithin, $"the terminal publication seated nothing; the keys are on {Keyboard.FocusedElement} ({flight})");
        Assert.DoesNotContain(host.Announced, line => line is A11yEvent.EditorPaneFocused);
    });

    /// <summary>
    /// #1318's merge check (R-1's launch landing; R-5 (h)): an open that
    /// completes in ONE dispatcher turn — the welcome view collapsing under
    /// the keys, the workspace attached and the real <c>WorkspaceReady</c>
    /// raised, in the lifecycle's own order — moves the keys ONCE. The launch
    /// landing runs at Loaded, ahead of WPF's re-evaluation of the collapsed
    /// welcome view at Input, so the guard's gone landing never lands them
    /// first: with nothing open the launch landing is the Files region, the
    /// empty pane's line spoken once, and no editor or tab landing comes
    /// between.
    /// </summary>
    [Fact]
    public void AnOpenInOneTurnMovesTheKeysOnceToTheLaunchLanding() => RunSta(() =>
    {
        using var host = new ShownShell(("a.md", "Just a line of text.\n"));
        host.ShowWelcomeWithoutAWorkspace();
        Assert.True(host.Shell.OpenVaultButton.Focus(), "premise: the welcome view took no keys");
        PumpedDispatcher.Drain();
        Assert.Same(host.Shell.OpenVaultButton, Keyboard.FocusedElement);
        List<IInputElement> changes = host.RecordFocusChanges();
        host.Announced.Clear();

        host.OpenVaultInOneTurn();
        PumpedDispatcher.Drain();

        Assert.False(host.Shell.WelcomeRoot.IsVisible);
        Assert.True(
            changes.Count == 1,
            $"the open moved the keys {changes.Count} time(s): {string.Join(" -> ", changes)}");
        Assert.Same(changes[0], Keyboard.FocusedElement);
        Assert.True(host.Shell.FilesPaneBorder.IsKeyboardFocusWithin, $"the launch landed on {Keyboard.FocusedElement}");
        Assert.Equal([new A11yEvent.EditorPaneFocused(1, 1, "Empty pane", string.Empty)], host.Announced);
    });

    private static void RunSta(Action body)
    {
        Func<bool> priorOverlayProbe = CanvasSurfaceView.ShellOverlayIsOpen;
        try
        {
            StaThread.RunPumped(body, TimeSpan.FromSeconds(90), "STA test body timed out.");
        }
        finally
        {
            CanvasSurfaceView.ShellOverlayIsOpen = priorOverlayProbe;
        }
    }
}
