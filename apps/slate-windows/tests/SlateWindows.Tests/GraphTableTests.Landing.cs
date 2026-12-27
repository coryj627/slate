// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using SlateWindows.Graph;
using SlateWindows.Grids;
using uniffi.slate_uniffi;

namespace SlateWindows.Tests;

/// <summary>
/// W6-2 PR C (#746), contract C-17 — rule F Terms F2–F6: the landing over
/// the surface in a hidden window — the arms (the grid's row, the state
/// host), the provisional seats under a token in flight, a request raised
/// with no load delivered at once, the withdrawal on a rows-only failure
/// and a rejection, the departure (a pane change withdraws a restoration)
/// and the hold (an overlay keeps it; the return delivers), the effective
/// rule (a graph visible in another pane never takes the keys), the
/// shell's routes, silence, the retired document.
/// </summary>
public sealed partial class GraphTableTests
{
    /// <summary>The parked fetch (the request-lineage tests' Park).</summary>
    private sealed class ParkedFetch : IDisposable
    {
        private readonly CancellationToken _fact = StaThread.Current;
        private readonly ManualResetEventSlim _release = new(false);
        private readonly ManualResetEventSlim _reached = new(false);
        private int _fetches;

        public ParkedFetch(GraphDocumentViewModel document, int which)
        {
            document.FetchGateForTests = () =>
            {
                if (Interlocked.Increment(ref _fetches) == which)
                {
                    _reached.Set();
                    _ = Parks.Hold(_release, _fact);
                }
            };
        }

        public void WaitReached() =>
            Assert.True(_reached.Wait(TimeSpan.FromSeconds(10)), "the parked fetch never reached the gate");

        public void Release() => _release.Set();

        /// <summary>Releases the park; the events are left to the
        /// collector (#1673). The hook stays on the document's seam, and a
        /// fetch still waking on the release, or reaching the park after
        /// this, must not meet a disposed event.</summary>
        public void Dispose() => _release.Set();
    }

    private static WorkspaceTabViewModel GraphTabOf(Host host) =>
        host.Workspace.Groups.SelectMany(g => g.Tabs).First(t => t.IsGraph);

    /// <summary>The surface as the shell hosts it: its DataContext the graph
    /// tab — the owner key the shell's routes address.</summary>
    private static GraphSurfaceView SurfaceFor(Host host, GraphDocumentViewModel document) =>
        new() { Model = document, DataContext = GraphTabOf(host) };

    /// <summary>WPF raises Loaded and Unloaded through a dispatcher
    /// operation at Loaded priority, so a layout pass alone does not deliver
    /// them: flush that queue before reading what they did.</summary>
    private static void PumpLoadedState() =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            () => { }, System.Windows.Threading.DispatcherPriority.Loaded);

    private static bool GridHasTheKeys(GraphSurfaceView view) => view.TableForTests.GridForTests.Grid.IsKeyboardFocusWithin;

    /// <summary>#1673's sibling: the park's hook stays on the document's
    /// seam after the park is disposed, so a fetch can still reach it. Such
    /// a fetch passes through: the park released its gate and left it to the
    /// collector, so there is no disposed event for the fetch to wait on.
    /// The call here is the park's first fetch, the one it holds.</summary>
    [Fact]
    public void AFetchThatReachesTheParkAfterItsDisposalPassesThrough()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-park-after-disposal");
            GraphDocumentViewModel document = host.Open();
            var park = new ParkedFetch(document, 1);
            park.Dispose();

            document.FetchGateForTests!();

            // The call went through the park, not round it: it was the fetch
            // the park counts as its own.
            park.WaitReached();
        });
    }

    // --- The arms (Term F4) and the at-once delivery (Term F2) -------------------

    /// <summary>Codex r6 finding 4 (attempted reproduction — it does NOT
    /// reproduce here). Term F4 seats the grid's CURRENT row — the shared
    /// key's — and falls to the first row only when the key names no row. With
    /// the keyed row the last of four hundred, far below the viewport and the
    /// grid scrolled back to row one, the landing lands on the keyed row: the
    /// seat's own ScrollIntoView and layout realize it first. The claim —
    /// SeatRow's NotYet covers both "no such row" and "row not realized", so a
    /// keyed row that CANNOT be realized synchronously would hand the landing
    /// to row one — needs a state this fixture could not reach (the grid
    /// loaded and shown, the keyed row unrealizable, row one realized).</summary>
    [Fact]
    public void R6_ALandingSeatsTheKeyedRowFarBelowTheViewport()
    {
        RunSta(() =>
        {
            using var host = new Host(400, "graph-landing-keyed-row");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            DataGrid grid = view.TableForTests.GridForTests.Grid;
            grid.UpdateLayout();
            GraphTableRow[] rows = [.. grid.Items.Cast<GraphTableRow>()];
            GraphTableRow keyed = rows[^1];
            document.ViewState.SelectedKey = keyed.StableKey;
            host.Settle(document);
            grid.ScrollIntoView(rows[0]);
            grid.UpdateLayout();
            PumpedDispatcher.Drain();
            grid.UpdateLayout();
            Assert.NotNull(grid.ItemContainerGenerator.ContainerFromItem(rows[0]));

            document.RequestFocusLanding(GraphTabOf(host));
            PumpedDispatcher.Drain();

            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            Assert.Same(keyed, grid.CurrentCell.Item);
            Assert.Equal(keyed.StableKey, document.ViewState.SelectedKey);
        });
    }

    /// <summary>OD-12 (codex r6 finding 4): Term F4 falls to the first row only
    /// when the shared key names NO row. A keyed row that cannot take focus
    /// yet — the grid is not shown — leaves the landing NOT YET without
    /// touching the first row: the grid's currency stays on the keyed row (no
    /// scroll to the top, no current cell on row one), and the grid being shown
    /// seats the keyed row.</summary>
    [Fact]
    public void AKeyedRowNotYetSeatableLeavesTheFirstRowUntouched()
    {
        RunSta(() =>
        {
            using var host = new Host(40, "graph-landing-keyed-not-yet");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            DataGrid grid = view.TableForTests.GridForTests.Grid;
            grid.UpdateLayout();
            GraphTableRow[] rows = [.. grid.Items.Cast<GraphTableRow>()];
            GraphTableRow keyed = rows[^1];
            document.ViewState.SelectedKey = keyed.StableKey;
            host.Settle(document);
            grid.Visibility = Visibility.Collapsed;
            grid.UpdateLayout();
            PumpedDispatcher.Drain();

            document.RequestFocusLanding(GraphTabOf(host));
            PumpedDispatcher.Drain();

            Assert.NotNull(document.FocusRequest);
            Assert.NotSame(rows[0], grid.CurrentCell.Item);
            Assert.Equal(keyed.StableKey, document.ViewState.SelectedKey);

            grid.Visibility = Visibility.Visible;
            grid.UpdateLayout();
            PumpedDispatcher.Drain();

            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            Assert.Same(keyed, grid.CurrentCell.Item);
        });
    }

    /// <summary>
    /// OD-12 under Term F3 (codex on #1300's merge with PR 8): the PROVISIONAL
    /// seat a shell request takes while a refresh is in flight follows Term
    /// F4 like the terminal one — the keyed row, and the first row only when
    /// the key names no row. A keyed row that cannot take the keys yet (the
    /// held grid not shown) leaves the first row untouched: no current cell,
    /// no selection, no focus, nothing said. The keyed row takes the
    /// provisional seat when the grid is shown, the request still pending for
    /// the refresh's terminal delivery.
    /// </summary>
    [Fact]
    public void AProvisionalSeatNeverTakesTheFirstRowOverAKeyedRowNotYetSeatable()
    {
        RunSta(() =>
        {
            using var host = new Host(40, "graph-provisional-keyed-not-yet");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            DataGrid grid = view.TableForTests.GridForTests.Grid;
            grid.UpdateLayout();
            GraphTableRow[] rows = [.. grid.Items.Cast<GraphTableRow>()];
            GraphTableRow keyed = rows[^1];
            document.ViewState.SelectedKey = keyed.StableKey;
            host.Settle(document);
            using var park = new ParkedFetch(document, 1);
            Assert.True(document.Request(new GraphRequest.Sort(new GraphTableSort(GraphTableColumn.Note, false))));
            park.WaitReached();
            Assert.True(document.IsRequestInFlight);
            Assert.True(document.Publication.HoldsSnapshot);
            grid.Visibility = Visibility.Collapsed;
            grid.UpdateLayout();
            PumpedDispatcher.Drain();
            host.GraphLines.Clear();
            host.ShellEvents.Clear();

            document.RequestFocusLanding(GraphTabOf(host));
            PumpedDispatcher.Drain();

            Assert.NotNull(document.FocusRequest);
            Assert.NotSame(rows[0], grid.CurrentCell.Item);
            Assert.DoesNotContain(grid.SelectedCells, cell => ReferenceEquals(cell.Item, rows[0]));
            Assert.False(grid.IsKeyboardFocusWithin);
            Assert.Empty(host.GraphLines);
            Assert.Empty(host.ShellEvents);

            grid.Visibility = Visibility.Visible;
            grid.UpdateLayout();
            PumpedDispatcher.Drain();

            Assert.True(GridHasTheKeys(view), $"the keyed row took no provisional seat; the keys are on {Keyboard.FocusedElement}");
            Assert.Same(keyed, grid.CurrentCell.Item);
            Assert.NotNull(document.FocusRequest);
            Assert.Empty(host.GraphLines);
            Assert.Empty(host.ShellEvents);
            park.Release();
            host.Settle(document);
        });
    }

    /// <summary>
    /// W7-7 PR 3 x PR 4 (codex on #1302's merge with PR 4): Term F4's arm is
    /// the grid's CURRENT row, else the first — and with no shared key the
    /// current row is the reader's own seat, which a republish restores by its
    /// stable key (R-4, OD-9). The shell's landing (the palette or a menu
    /// closed, F6) took the FIRST row whenever the key was absent: after a
    /// relabel moved the seated ghost to the second row, the terminal
    /// delivery and the provisional seat under a held publication both moved
    /// the reader onto another node. Both land on the node now, silently, and
    /// nothing writes the key.
    /// </summary>
    [Fact]
    public void AShellLandingKeepsASeatTheKeyDoesNotHoldOnItsNodeThroughARepublish()
    {
        RunSta(() =>
        {
            FixtureVault vault = FixtureVault.Create(0, "graph-landing-seat-republish");
            File.WriteAllText(Path.Combine(vault.Root, "a.md"), "[[/foo-bar]]\n");
            File.WriteAllText(Path.Combine(vault.Root, "b.md"), "[[foo-bar]]\n");
            File.WriteAllText(Path.Combine(vault.Root, "c.md"), "[[foo bar]]\n");
            File.WriteAllText(Path.Combine(vault.Root, "d.md"), "[[foo bar]]\n");
            using var host = new Host(vault);
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            // A menu's own focus scope above the surface: the keys go INTO it
            // and the window's logical focus stays on the reader's cell, as the
            // palette or an opened menu leaves it.
            var elsewhere = new TextBox { Width = 80 };
            var menu = new StackPanel();
            FocusManager.SetIsFocusScope(menu, true);
            menu.Children.Add(elsewhere);
            var dock = new DockPanel();
            DockPanel.SetDock(menu, Dock.Top);
            dock.Children.Add(menu);
            dock.Children.Add(view);
            using HostedWindow window = HostInWindow(dock);
            PumpLoadedState();
            host.Workspace.GraphNavigator.SetNameQuery("foo");
            Assert.True(document.Request(new GraphRequest.Sort(new GraphTableSort(GraphTableColumn.Note, true))));
            host.Settle(document);
            window.UpdateLayout();
            PumpedDispatcher.Drain();
            DataGrid grid = view.TableForTests.GridForTests.Grid;
            string CurrentKey() => Assert.IsType<GraphTableRow>(grid.CurrentCell.Item).StableKey;
            string LandedKey() =>
                Assert.IsType<GraphTableRow>(Assert.IsType<DataGridCell>(Keyboard.FocusedElement).DataContext).StableKey;

            // The premise: the reader seated on "/foo-bar", the first row,
            // silently — no shared key — and a relabel that moves the node to
            // the second row, the seat restored onto it by its stable key.
            Assert.Equal(["/foo-bar", "foo bar"], document.Publication.Rows.Select(row => row.Label));
            Assert.True(view.TableForTests.FocusProjection());
            PumpedDispatcher.Drain();
            string seated = CurrentKey();
            _ = host.Session.SaveText("a.md", "no link\n", null);
            _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
            host.Settle(document);
            window.UpdateLayout();
            PumpedDispatcher.Drain();
            Assert.Equal(["foo bar", "foo-bar"], document.Publication.Rows.Select(row => row.Label));
            Assert.Equal(seated, CurrentKey());
            Assert.Null(document.ViewState.SelectedKey);

            // The TERMINAL delivery: the keys in the menu, the shell's request
            // raised with nothing in flight.
            Assert.True(elsewhere.Focus());
            PumpedDispatcher.Drain();
            Assert.False(GridHasTheKeys(view));
            Assert.Equal(seated, CurrentKey());
            host.GraphLines.Clear();
            host.ShellEvents.Clear();
            document.RequestFocusLanding(GraphTabOf(host));
            PumpedDispatcher.Drain();
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            Assert.Equal(seated, LandedKey());
            Assert.Equal(seated, CurrentKey());
            Assert.Null(document.ViewState.SelectedKey);
            Assert.Empty(host.GraphLines);
            Assert.Empty(host.ShellEvents);

            // The PROVISIONAL seat: the keys in the menu again, a pair in
            // flight over the held publication, the shell's request — then the
            // pair's terminal re-seat.
            Assert.True(elsewhere.Focus());
            PumpedDispatcher.Drain();
            using var park = new ParkedFetch(document, 1);
            _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
            park.WaitReached();
            Assert.True(document.IsRequestInFlight);
            Assert.True(document.Publication.HoldsSnapshot);
            Assert.Equal(seated, CurrentKey());
            document.RequestFocusLanding(GraphTabOf(host));
            PumpedDispatcher.Drain();
            Assert.NotNull(document.FocusRequest);
            Assert.True(GridHasTheKeys(view), $"no provisional seat; the keys are on {Keyboard.FocusedElement}");
            Assert.Equal(seated, LandedKey());
            Assert.Null(document.ViewState.SelectedKey);
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            PumpedDispatcher.Drain();
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            Assert.Equal(seated, LandedKey());
            Assert.Equal(seated, CurrentKey());
            Assert.Null(document.ViewState.SelectedKey);
            Assert.Empty(host.GraphLines);
            Assert.Empty(host.ShellEvents);
        });
    }

    /// <summary>Term F4's row arm by arm — the one rule the surface's seats and
    /// the grid's own landing resolve (codex on #1302's merge with PR 4).</summary>
    [Fact]
    public void TheLandingRowIsTheKeysElseTheCurrentElseTheFirst()
    {
        GraphTableRow first = Row("g:a");
        GraphTableRow second = Row("g:b");
        GraphTableRow third = Row("g:c");
        GraphTableRow[] rows = [first, second, third];
        // The shared key's row, over the current one.
        Assert.Same(third, GraphTableView.LandingRow("g:c", rows, second));
        // A key that names no row: the first, not the current (OD-12).
        Assert.Same(first, GraphTableView.LandingRow("g:gone", rows, second));
        // No key: the current row...
        Assert.Same(second, GraphTableView.LandingRow(null, rows, second));
        Assert.Same(third, GraphTableView.LandingRow(null, rows, third));
        // ...only while it IS one of the rows — a row a republish replaced is
        // not, however equal...
        GraphTableRow replaced = Row("g:b");
        Assert.Equal(second, replaced);
        Assert.Same(first, GraphTableView.LandingRow(null, rows, replaced));
        // ...else the first.
        Assert.Same(first, GraphTableView.LandingRow(null, rows, null));
        // No row: none.
        Assert.Null(GraphTableView.LandingRow(null, [], second));
        Assert.Null(GraphTableView.LandingRow("g:a", [], null));

        static GraphTableRow Row(string key) =>
            new(key, 0, key, null, GraphNodeKind.Ghost, [], 0, 0, 0, 0, 0, null);
    }

    [Fact]
    public void AFreshOpenLandsFocusOnTheGridsRow()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-fresh");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            int lines = host.GraphLines.Count;
            // The CURRENT row, not the first: the shared key names the second.
            GraphTableRow second = document.Publication.Rows[1];
            Assert.True(document.SelectRow(second.StableKey));
            // The shell's route after the open: the workspace addresses the
            // graph tab's document (Term F6) — delivered onto the grid's row.
            host.Workspace.RequestActiveEditorFocus();
            window.UpdateLayout();
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            Assert.Same(second, view.TableForTests.GridForTests.Grid.CurrentItem);
            Assert.Equal(lines, host.GraphLines.Count);
        });
    }

    [Fact]
    public void ARePublicationUnderNoSharedKeyKeepsTheLandedRowCurrentAndEnterOpensIt()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-republish");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            host.Workspace.RequestActiveEditorFocus();
            window.UpdateLayout();
            Assert.True(GridHasTheKeys(view));
            // The landing seated the first row silently: no shared key.
            Assert.Null(document.ViewState.SelectedKey);
            AccessibleDataGrid grid = view.TableForTests.GridForTests;
            GraphTableRow landed = Assert.IsType<GraphTableRow>(grid.Grid.CurrentCell.Item);
            // The journey's sort: a rows-only re-publication under the same
            // null key. The wrapper restores the reader's row by identity and
            // the re-seat leaves it — the row stays CURRENT, so Enter opens it
            // (A-9) instead of acting on nothing.
            Assert.True(document.Request(new GraphRequest.Sort(new GraphTableSort(GraphTableColumn.Note, true))));
            host.Settle(document);
            window.UpdateLayout();
            Assert.Null(document.ViewState.SelectedKey);
            GraphTableRow current = Assert.IsType<GraphTableRow>(grid.Grid.CurrentCell.Item);
            Assert.Equal(landed.StableKey, current.StableKey);
            Assert.Contains(document.Publication.Rows, row => ReferenceEquals(row, current));
            Assert.True(grid.ActivateCurrentRow(modified: false));
            Assert.Equal(current.Path, host.Workspace.ActiveGroup.ActiveTab!.Path);
        });
    }

    [Fact]
    public void ARequestRaisedWithNoLoadIsDeliveredAtOnce()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-at-once");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            Assert.False(document.IsRequestInFlight);
            document.RequestFocusLanding(GraphTabOf(host));
            // No load followed: the request's own change delivered it.
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
        });
    }

    [Fact]
    public void DeliverySaysNothing()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-silent");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            GraphViewState state = host.Workspace.GraphViewStateForTests;
            string? key = state.SelectedKey;
            host.GraphLines.Clear();
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.True(GridHasTheKeys(view));
            Assert.Empty(host.GraphLines);
            Assert.Equal(key, state.SelectedKey);
        });
    }

    /// <summary>W7-7 PR 4 (#1247, R-5; codex round 5): a landing on the BARE
    /// grid — a restore token, a publication under the keys — is the
    /// projection's own (rule F), not the substrate's: with the shared key's
    /// row hidden by a needle (the grid's currency cleared, A-7) the keys
    /// land on a row and the key is NEVER written; nothing is said. The
    /// substrate's own landing would have made its first row the shared
    /// selection.</summary>
    [Fact]
    public void ALandingOnTheBareGridKeepsAHiddenSharedKey()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-bare-token");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            GraphTableRow second = document.Publication.Rows[1];
            Assert.True(document.SelectRow(second.StableKey));
            host.Workspace.GraphNavigator.SetNameQuery("note0");
            host.Settle(document);
            window.UpdateLayout();
            DataGrid grid = view.TableForTests.GridForTests.Grid;
            Assert.True(PumpedDispatcher.PumpUntil(() => grid.Items.Count == 1), "premise: the needle never narrowed the rows.");
            Assert.Equal(second.StableKey, document.ViewState.SelectedKey);
            Assert.True(grid.Focus());
            IInputElement token = Keyboard.FocusedElement;
            Assert.Same(grid, token);
            Assert.True(view.FilterFieldForTests.Focus());
            host.GraphLines.Clear();

            Assert.True(SelectorFocus.LandOnStop((UIElement)token));

            Assert.IsType<DataGridCell>(Keyboard.FocusedElement);
            Assert.True(GridHasTheKeys(view));
            Assert.Equal(second.StableKey, document.ViewState.SelectedKey);
            Assert.Empty(host.GraphLines);
        });
    }

    [Fact]
    public void TheStateHostHasAGroupPeerNamedByTheState()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-host");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            // EMPTY: a needle nothing matches.
            host.Workspace.GraphNavigator.SetNameQuery("zzz-nothing-matches");
            host.Settle(document);
            Assert.Equal(GraphLoadState.Empty, document.Publication.State);
            GraphStateHost stateHost = view.StateHostForTests;
            Assert.Equal(Visibility.Visible, stateHost.Visibility);
            Assert.True(stateHost.Focusable);
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(stateHost)!;
            Assert.Equal(AutomationControlType.Group, peer.GetAutomationControlType());
            Assert.Equal(GraphSurfaceView.EmptyText, peer.GetName());
            Assert.Equal("GraphStateHost", peer.GetAutomationId());
            Assert.True(peer.IsKeyboardFocusable());
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.Null(document.FocusRequest);
            Assert.True(stateHost.IsKeyboardFocused);
            // ERROR: a pair that fails names the host by the error's accessible name.
            document.FetchGateForTests = () => throw new InvalidOperationException("injected pair failure");
            Assert.True(document.Request(new GraphRequest.Preset(GraphPreset.Orphans)));
            host.Settle(document);
            Assert.Equal(GraphLoadState.Error, document.Publication.State);
            Assert.StartsWith(GraphSurfaceView.ErrorAccessiblePrefix, peer.GetName(), StringComparison.Ordinal);
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.Null(document.FocusRequest);
            Assert.True(stateHost.IsKeyboardFocused);
        });
    }

    // --- Term F3: currency, the provisional seats, the terminal deliveries ------

    [Fact]
    public void AnOpenUnderLoadingSeatsTheStateHostProvisionallyThenTheRowWhenCurrent()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-loading");
            // A bare document whose FIRST pair is parked: LOADING with nothing held.
            var document = new GraphDocumentViewModel(
                host.Session,
                new GraphAnnouncer(line => host.GraphLines.Add(line.Text)),
                new GraphViewState(),
                isEffectiveActive: () => true,
                verbosity: () => GraphVerbosity.Standard);
            using var park = new ParkedFetch(document, 1);
            var owner = new object();
            var view = new GraphSurfaceView { Model = document, DataContext = owner };
            using HostedWindow window = HostInWindow(view);
            _ = document.Load(GraphLoadKind.Pair, GraphAnnouncePolicy.Silent);
            park.WaitReached();
            Assert.Equal(GraphLoadState.Loading, document.Publication.State);
            Assert.False(document.Publication.HoldsSnapshot);
            // A SHELL request under LOADING: the state host provisionally, the
            // request still pending.
            document.RequestFocusLanding(owner);
            Assert.True(view.StateHostForTests.IsKeyboardFocused);
            Assert.NotNull(document.FocusRequest);
            park.Release();
            PumpedDispatcher.PumpUntilDrained(document.WhenAllWorkDrained());
            PumpedDispatcher.Drain();
            window.UpdateLayout();
            Assert.Equal(GraphLoadState.Ready, document.Publication.State);
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            document.Retire();
        });
    }

    [Fact]
    public void AnOldReadyPublicationUnderAChangedQueryIsNotALanding()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-old-ready");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            using var park = new ParkedFetch(document, 1);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            park.WaitReached();
            Assert.True(document.IsRequestInFlight);
            Assert.Equal(GraphLoadState.Ready, document.Publication.State);
            // The shell's request: seated on the HELD grid provisionally, and NOT
            // completed by the old publication.
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.NotNull(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            Assert.Equal("note", document.Publication.Query.NameQuery);
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            // The row the reader is ON must belong to the publication that
            // INSTALLED, not to the one the grid held when the request was
            // raised: delivering on the publication's property change seated
            // the reader in the previous grid and completed the request there,
            // and the re-bind then dropped that row (IPG-19/IPG-22).
            Assert.Contains(
                document.Publication.Rows,
                row => ReferenceEquals(row, view.TableForTests.GridForTests.Grid.CurrentCell.Item));
        });
    }

    [Fact]
    public void AnOldEmptyPublicationUnderAChangedQueryIsNotALanding()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-old-empty");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            host.Workspace.GraphNavigator.SetNameQuery("zzz-nothing-matches");
            host.Settle(document);
            Assert.Equal(GraphLoadState.Empty, document.Publication.State);
            using var park = new ParkedFetch(document, 1);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            park.WaitReached();
            // The shell's request under the HELD EMPTY host: the host
            // provisionally, the request pending; the rows land it on the grid.
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.NotNull(document.FocusRequest);
            Assert.True(view.StateHostForTests.IsKeyboardFocused);
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            Assert.Equal(GraphLoadState.Ready, document.Publication.State);
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
        });
    }

    [Fact]
    public void TheEscapeSeatWaitsForTheClearedRows() => TheClearRungSeatsAfterTheClearedRowsLandAndNotOnTheOldEmptyHost();

    [Fact]
    public void ARejectionWithdrawsThePendingRequest()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-rejection");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            Assert.True(view.FilterFieldForTests.Focus());
            using var park = new ParkedFetch(document, 1);
            Assert.True(document.Request(new GraphRequest.Sort(new GraphTableSort(GraphTableColumn.Note, true))));
            park.WaitReached();
            GraphLoadToken token = document.CurrentForTests!;
            // A presenter's restoration, waiting on the sort's token.
            view.RequestProjectionFocus();
            Assert.NotNull(document.FocusRequest);
            Assert.True(view.FilterFieldForTests.IsKeyboardFocused);
            // The envelope for the CURRENT token whose query is not the request's: a REJECTION.
            GraphVisibilityQuery foreign = token.Request.Query with { NameQuery = "not-the-request" };
            GraphTableRows rows = host.Session.GraphTableRows(foreign, token.Request.Sort);
            document.ReceiveForTests(new GraphLoadEnvelope(token, foreign.Filter, foreign, token.Request.Sort, null, rows, null));
            Assert.False(document.IsRequestInFlight);
            // Withdrawn: the reader stays where the keys are.
            Assert.Null(document.FocusRequest);
            Assert.Null(view.DeferredRestorationForTests);
            Assert.True(view.FilterFieldForTests.IsKeyboardFocused);
            park.Release();
            host.Settle(document);
            Assert.True(view.FilterFieldForTests.IsKeyboardFocused);
        });
    }

    [Fact]
    public void ARowsOnlyFailureWithdrawsAndAPairFailureLandsOnTheErrorHost()
    {
        RunSta(() =>
        {
            CancellationToken fact = StaThread.Current;
            using var host = new Host(4, "graph-landing-failures");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            Assert.True(view.FilterFieldForTests.Focus());
            // (i) A rows-only token that FAILS: the pending request is withdrawn,
            // the old publication stands, the reader stays in the field.
            using var reached = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            document.FetchGateForTests = () =>
            {
                reached.Set();
                _ = Parks.Hold(release, fact);
                throw new InvalidOperationException("injected rows failure");
            };
            try
            {
                Assert.True(document.Request(new GraphRequest.Sort(new GraphTableSort(GraphTableColumn.Note, true))));
                Assert.True(reached.Wait(TimeSpan.FromSeconds(10)));
                // The presenter's restoration (a shell request would take a provisional seat).
                view.RequestProjectionFocus();
                Assert.NotNull(document.FocusRequest);
                Assert.Same(document.FocusRequest, view.DeferredRestorationForTests);
            }
            finally
            {
                release.Set();
            }
            host.Settle(document);
            Assert.Equal(GraphLoadState.Ready, document.Publication.State);
            Assert.Null(document.FocusRequest);
            Assert.True(view.FilterFieldForTests.IsKeyboardFocused);
            // (ii) A PAIR that fails: ERROR, and the request lands on the state host.
            document.FetchGateForTests = () => throw new InvalidOperationException("injected pair failure");
            Assert.True(document.Request(new GraphRequest.Preset(GraphPreset.Orphans)));
            document.RequestFocusLanding(GraphTabOf(host));
            host.Settle(document);
            window.UpdateLayout();
            Assert.Equal(GraphLoadState.Error, document.Publication.State);
            Assert.Null(document.FocusRequest);
            Assert.True(view.StateHostForTests.IsKeyboardFocused);
        });
    }

    [Fact]
    public void ALaterRequestSupersedesAnEarlier()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-supersede");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            using var park = new ParkedFetch(document, 1);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            park.WaitReached();
            var elsewhere = new object();
            document.RequestFocusLanding(GraphTabOf(host));
            GraphFocusRequest first = document.FocusRequest!;
            // The same owner raised again is a NEW request by reference — the
            // record's value equality must not swallow it (Term F1).
            int raised = 0;
            document.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(GraphDocumentViewModel.FocusRequest) ? 1 : 0;
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.NotSame(first, document.FocusRequest);
            Assert.Equal(first, document.FocusRequest);
            Assert.Equal(1, raised);
            first = document.FocusRequest!;
            document.RequestFocusLanding(elsewhere);
            Assert.NotSame(first, document.FocusRequest);
            Assert.Same(elsewhere, document.FocusRequest!.Owner);
            // The superseded request completes nothing: a completion of the
            // earlier record is a no-op, and this pane never delivers the later.
            document.CompleteFocus(first);
            Assert.NotNull(document.FocusRequest);
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            Assert.NotNull(document.FocusRequest);
            Assert.Same(elsewhere, document.FocusRequest.Owner);
        });
    }

    [Fact]
    public void ARetiredDocumentsRequestReadsAbsent()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-retired");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            WorkspaceTabViewModel tab = GraphTabOf(host);
            // A request PENDING at retirement reads absent afterwards.
            using var park = new ParkedFetch(document, 1);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            park.WaitReached();
            document.RequestFocusLanding(tab);
            Assert.NotNull(document.FocusRequest);
            host.Workspace.CloseActiveTabCommand.Execute(null);
            park.Release();
            host.Settle(document);
            Assert.True(document.IsRetired);
            Assert.Null(document.FocusRequest);
            document.RequestFocusLanding(tab);
            Assert.Null(document.FocusRequest);
            view.RequestProjectionFocus();
            Assert.Null(document.FocusRequest);
            Assert.Null(view.DeferredRestorationForTests);
        });
    }

    // --- Term F2: the departure, the hold, the effective rule --------------------

    [Fact]
    public void APaneChangeWithdrawsThePresentersRestoration()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-depart");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            var elsewhere = new TextBox();
            var stack = new StackPanel();
            stack.Children.Add(view);
            stack.Children.Add(elsewhere);
            using HostedWindow window = HostInWindow(stack);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            host.Settle(document);
            Assert.True(view.FilterFieldForTests.Focus());
            using var park = new ParkedFetch(document, 1);
            // Rung 1: the clear's token in flight, the restoration pending.
            PressPreview(view.FilterFieldForTests, Key.Escape);
            park.WaitReached();
            Assert.NotNull(document.FocusRequest);
            Assert.Same(document.FocusRequest, view.DeferredRestorationForTests);
            // The reader LEAVES for another pane: withdrawn.
            Assert.True(elsewhere.Focus());
            Assert.Null(document.FocusRequest);
            Assert.Null(view.DeferredRestorationForTests);
            Assert.Null(view.AwayBecauseForTests);
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            // The load that finished afterwards seated nobody.
            Assert.True(elsewhere.IsKeyboardFocused);
            Assert.False(GridHasTheKeys(view));
        });
    }

    /// <summary>Rule F, Term F4 (IPG-7): a MENU is a hold, not a departure.
    /// The landing facts covered the overlay alone, so the menu arm of
    /// <c>ClassifyFocusLoss</c> and of <c>RestorationMustWait</c> was
    /// asserted nowhere. The menu is a child of THIS window — that is what a
    /// WPF menu is; hosting one in a second window makes the OS deactivate
    /// this one and the arrangement would be about the window arm instead
    /// (the canvas's note, `CanvasNavigatorTests.cs:1112-1120`).</summary>
    [Fact]
    public void AMenuHoldsTheRestorationAndTheReturnDelivers()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-menu");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            var row = new MenuItem { Header = new TextBox { Text = "Graph", Width = 80 } };
            var menu = new Menu();
            System.Windows.Input.FocusManager.SetIsFocusScope(menu, false);
            menu.Items.Add(row);
            var stack = new StackPanel();
            stack.Children.Add(view);
            stack.Children.Add(menu);
            using HostedWindow window = HostInWindow(stack);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            host.Settle(document);
            Assert.True(view.FilterFieldForTests.Focus());
            using var park = new ParkedFetch(document, 1);
            // Rung 1: the clear's token in flight, the restoration deferred.
            PressPreview(view.FilterFieldForTests, Key.Escape);
            park.WaitReached();
            GraphFocusRequest pending = document.FocusRequest!;
            Assert.Same(pending, view.DeferredRestorationForTests);

            // The keys go into the menu — production's own walk decides
            // whether they did, so the fact cannot disagree with the code
            // it tests.
            var target = (TextBox)row.Header;
            bool took = target.Focus();
            window.UpdateLayout();
            bool inAMenu = Canvas.CanvasSurfaceView.FocusIsInAMenu(Keyboard.FocusedElement);
            if (!took || !inAMenu)
            {
                // The desktop refused to open a menu. Assert the refusal
                // rather than waving it through: if the keys DID land on the
                // row this fact built, production must agree it is in a menu.
                Assert.False(
                    ReferenceEquals(target, Keyboard.FocusedElement) && !inAMenu,
                    "the keys landed on the menu row this fact built and production says it is not a menu");
                return;
            }

            // HELD, not withdrawn: the request stands and the reason is the menu.
            Assert.Same(pending, document.FocusRequest);
            Assert.Equal(GraphFocusDeparture.MenuOpen, view.AwayBecauseForTests);
            // The load finishes behind the menu: still held, nobody seated.
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            Assert.Same(pending, document.FocusRequest);
            Assert.False(GridHasTheKeys(view));
            // The menu closes and the keys return to the surface: delivered.
            _ = view.FilterFieldForTests.Focus();
            window.UpdateLayout();
            Assert.Null(document.FocusRequest);
            Assert.Null(view.AwayBecauseForTests);
            Assert.True(GridHasTheKeys(view));
        });
    }

    /// <summary>Rule F, Term F2 (IPG-11): a hold ends the OTHER way too —
    /// the reader closes the menu by choosing another pane. The graph's own
    /// focus was already false and the window never deactivated, so without
    /// the window's GotKeyboardFocus edge nothing observed it: the
    /// restoration stood, and a later activation seated the graph, taking
    /// the keys from the pane the reader had chosen.</summary>
    [Fact]
    public void AMenuThatEndsInAnotherPaneWithdrawsTheRestoration()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-menu-elsewhere");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            var row = new MenuItem { Header = new TextBox { Text = "Graph", Width = 80 } };
            var menu = new Menu();
            System.Windows.Input.FocusManager.SetIsFocusScope(menu, false);
            menu.Items.Add(row);
            var elsewhere = new TextBox { Width = 80 };
            var stack = new StackPanel();
            stack.Children.Add(view);
            stack.Children.Add(menu);
            stack.Children.Add(elsewhere);
            using HostedWindow window = HostInWindow(stack);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            host.Settle(document);
            Assert.True(view.FilterFieldForTests.Focus());
            using var park = new ParkedFetch(document, 1);
            PressPreview(view.FilterFieldForTests, Key.Escape);
            park.WaitReached();
            GraphFocusRequest pending = document.FocusRequest!;

            var target = (TextBox)row.Header;
            bool took = target.Focus();
            window.UpdateLayout();
            bool inAMenu = Canvas.CanvasSurfaceView.FocusIsInAMenu(Keyboard.FocusedElement);
            if (!took || !inAMenu)
            {
                Assert.False(
                    ReferenceEquals(target, Keyboard.FocusedElement) && !inAMenu,
                    "the keys landed on the menu row this fact built and production says it is not a menu");
                return;
            }
            Assert.Same(pending, document.FocusRequest);
            Assert.Equal(GraphFocusDeparture.MenuOpen, view.AwayBecauseForTests);
            // The load finishes behind the menu, and the menu then ends by
            // the reader moving to ANOTHER PANE.
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            Assert.True(elsewhere.Focus());
            window.UpdateLayout();
            Assert.Null(document.FocusRequest);
            Assert.Null(view.DeferredRestorationForTests);
            Assert.False(GridHasTheKeys(view));
            Assert.True(elsewhere.IsKeyboardFocused);
        });
    }

    /// <summary>IPG-12: the document and the WORKSPACE-scoped view state
    /// outlive a surface. A view left subscribed after it leaves the tree is
    /// reachable for the workspace's life and renders every later
    /// publication, and a split collapse that re-realises the template adds
    /// one more of them each time.</summary>
    [Fact]
    public void AnUnloadedSurfaceObservesNothingAndAReloadObservesAgain()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-unload-observers");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            var stack = new StackPanel();
            stack.Children.Add(view);
            using HostedWindow window = HostInWindow(stack);
            Assert.True(view.ObservingForTests);
            Assert.True(view.TableForTests.ObservingForTests);

            // Out of the tree, with the MODEL UNCHANGED — the route a split
            // collapse takes, which the model-changed handler never sees.
            stack.Children.Remove(view);
            window.UpdateLayout();
            PumpLoadedState();
            Assert.False(view.ObservingForTests);
            Assert.False(view.TableForTests.ObservingForTests);
            int rowsWhileOut = view.TableForTests.GridForTests.Grid.Items.Count;
            Assert.True(document.Request(new GraphRequest.Needle()));
            host.Settle(document);
            window.UpdateLayout();
            Assert.Equal(rowsWhileOut, view.TableForTests.GridForTests.Grid.Items.Count);

            // A model REPLACEMENT while out of the tree subscribes to
            // nothing (IPG-16): the route an off-tree template or
            // data-context swap takes, which Unloaded cannot see coming.
            // A DIRECT A → B swap, no intervening null: the grid must drop
            // A's rows and its bound record, or the retired document stays
            // reachable through every closure the binding captured — cells,
            // names, actions, activation (IPG-34).
            using var other = new Host(4, "graph-unload-other");
            GraphDocumentViewModel b = other.Open();
            Assert.NotSame(document, b);
            Assert.NotEmpty(view.TableForTests.GridForTests.Grid.Items);
            view.Model = b;
            Assert.False(view.ObservingForTests, "an off-tree replacement re-subscribed the surface");
            Assert.False(view.TableForTests.ObservingForTests, "an off-tree replacement re-subscribed the table");
            Assert.Empty(view.TableForTests.GridForTests.Grid.Items);
            Assert.Null(view.TableForTests.BoundPublication);

            view.Model = null;
            view.TableForTests.Model = null;
            Assert.False(view.ObservingForTests);
            Assert.False(view.TableForTests.ObservingForTests);
            view.Model = document;
            Assert.False(view.ObservingForTests, "an off-tree replacement re-subscribed the surface");
            Assert.False(view.TableForTests.ObservingForTests, "an off-tree replacement re-subscribed the table");
            // The navigator is the THIRD subscription the replacement could
            // re-take, and it is the one that retains the surface as a
            // presenter (IPG-21).
            Assert.False(view.ObservingNavigatorForTests, "an off-tree replacement re-subscribed the navigator");
            Assert.True(document.Request(new GraphRequest.Needle()));
            host.Settle(document);
            Assert.False(view.ObservingForTests);

            // Back in the tree: observing again — ONCE — and re-bound from
            // the record as it is NOW rather than as it was when it left.
            stack.Children.Add(view);
            window.UpdateLayout();
            PumpLoadedState();
            Assert.True(view.ObservingForTests);
            Assert.True(view.TableForTests.ObservingForTests);
            Assert.True(view.ObservingNavigatorForTests, "the reload did not re-observe the navigator");
            Assert.Equal(document.Publication.Rows.Count, view.TableForTests.GridForTests.Grid.Items.Count);
        });
    }

    /// <summary>Rule F, Terms F2/F4 (IPG-19): the landing waits for the
    /// INSTALLED rows. The document raises the publication's property change
    /// BEFORE it raises the install, and the table binds the new rows on the
    /// install — so delivering on the property change seated the reader in
    /// the grid as it was BEFORE this publication and completed the request
    /// there; the re-bind then dropped that row whenever the new result
    /// excludes it, leaving nobody on a current row.</summary>
    [Fact]
    public void ALandingWaitsForTheInstalledRowsRatherThanThePreviousGrid()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-installed");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            // Seated on the one row a DISJOINT needle will exclude.
            host.Workspace.GraphNavigator.SetNameQuery("note1");
            host.Settle(document);
            window.UpdateLayout();
            host.Workspace.RequestActiveEditorFocus();
            window.UpdateLayout();
            Assert.True(GridHasTheKeys(view));
            GraphTableRow seated = Assert.IsType<GraphTableRow>(
                view.TableForTests.GridForTests.Grid.CurrentCell.Item);
            Assert.Contains("note1", seated.Label, StringComparison.Ordinal);

            // A needle whose result shares no row with the one on screen, its
            // fetch parked, and the shell's landing raised while it is in
            // flight.
            using var park = new ParkedFetch(document, 1);
            host.Workspace.GraphNavigator.SetNameQuery("note2");
            park.WaitReached();
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.NotNull(document.FocusRequest);
            park.Release();
            host.Settle(document);
            window.UpdateLayout();

            Assert.Null(document.FocusRequest);
            Assert.DoesNotContain(document.Publication.Rows, row => ReferenceEquals(row, seated));
            Assert.Contains(document.Publication.Rows, row => row.Label.Contains("note2", StringComparison.Ordinal));
            GraphTableRow landed = Assert.IsType<GraphTableRow>(
                view.TableForTests.GridForTests.Grid.CurrentCell.Item);
            Assert.Contains(document.Publication.Rows, row => ReferenceEquals(row, landed));
            Assert.True(GridHasTheKeys(view));
        });
    }

    /// <summary>Rule F, Terms F2/F4 (IPG-28): IPG-19's landing must not
    /// depend on the two views' subscription ORDER. The initial bind gives
    /// the table the document first, but after an unload WPF raises the
    /// PARENT's Loaded first, so the surface re-subscribes ahead of the
    /// table and the install reaches it while the grid still holds the old
    /// rows. The landing reads the table's own bound record instead.</summary>
    [Fact]
    public void ALandingAfterAReloadStillWaitsForTheInstalledRows()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-reload");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            var stack = new StackPanel();
            stack.Children.Add(view);
            using HostedWindow window = HostInWindow(stack);
            host.Workspace.GraphNavigator.SetNameQuery("note1");
            host.Settle(document);
            window.UpdateLayout();

            // OUT and back IN: the surface now subscribes before the table.
            stack.Children.Remove(view);
            window.UpdateLayout();
            PumpLoadedState();
            stack.Children.Add(view);
            window.UpdateLayout();
            PumpLoadedState();

            host.Workspace.RequestActiveEditorFocus();
            window.UpdateLayout();
            Assert.True(GridHasTheKeys(view));
            GraphTableRow seated = Assert.IsType<GraphTableRow>(
                view.TableForTests.GridForTests.Grid.CurrentCell.Item);
            Assert.Contains("note1", seated.Label, StringComparison.Ordinal);

            using var park = new ParkedFetch(document, 1);
            host.Workspace.GraphNavigator.SetNameQuery("note2");
            park.WaitReached();
            document.RequestFocusLanding(GraphTabOf(host));
            park.Release();
            host.Settle(document);
            window.UpdateLayout();

            Assert.Null(document.FocusRequest);
            Assert.DoesNotContain(document.Publication.Rows, row => ReferenceEquals(row, seated));
            GraphTableRow landed = Assert.IsType<GraphTableRow>(
                view.TableForTests.GridForTests.Grid.CurrentCell.Item);
            Assert.Contains(document.Publication.Rows, row => ReferenceEquals(row, landed));
            Assert.True(GridHasTheKeys(view));
        });
    }

    [Fact]
    public void AnOverlayHoldsTheRestorationAndTheReturnDelivers()
    {
        RunSta(() =>
        {
            Func<bool> overlayWas = Canvas.CanvasSurfaceView.ShellOverlayIsOpen;
            try
            {
                using var host = new Host(4, "graph-landing-hold");
                GraphDocumentViewModel document = host.Open();
                GraphSurfaceView view = SurfaceFor(host, document);
                var overlayField = new TextBox();
                var stack = new StackPanel();
                stack.Children.Add(view);
                stack.Children.Add(overlayField);
                using HostedWindow window = HostInWindow(stack);
                host.Workspace.GraphNavigator.SetNameQuery("note");
                host.Settle(document);
                Assert.True(view.FilterFieldForTests.Focus());
                using var park = new ParkedFetch(document, 1);
                PressPreview(view.FilterFieldForTests, Key.Escape);
                park.WaitReached();
                GraphFocusRequest pending = document.FocusRequest!;
                // A shell overlay opens and takes the keys: the restoration is KEPT and held.
                Canvas.CanvasSurfaceView.ShellOverlayIsOpen = () => true;
                Assert.True(overlayField.Focus());
                Assert.Same(pending, document.FocusRequest);
                Assert.Equal(GraphFocusDeparture.ModalOverlay, view.AwayBecauseForTests);
                // The load finishes behind the overlay: still held, nobody seated.
                park.Release();
                host.Settle(document);
                window.UpdateLayout();
                Assert.Same(pending, document.FocusRequest);
                Assert.True(overlayField.IsKeyboardFocused);
                // The overlay closes and the keys return to the surface: delivered.
                Canvas.CanvasSurfaceView.ShellOverlayIsOpen = () => false;
                // The keys return to the surface — and the delivery moves them on
                // to the grid inside the same focus change, so Focus() reports false.
                _ = view.FilterFieldForTests.Focus();
                window.UpdateLayout();
                Assert.Null(document.FocusRequest);
                Assert.True(GridHasTheKeys(view));
            }
            finally
            {
                Canvas.CanvasSurfaceView.ShellOverlayIsOpen = overlayWas;
            }
        });
    }

    [Fact]
    public void AGraphVisibleInAnotherPaneNeverTakesTheKeys()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-other-pane");
            GraphDocumentViewModel document = host.Open();
            // Two panes: the graph in one, a note tab active in the OTHER.
            string note = document.Publication.Rows.First(r => r.Kind == GraphNodeKind.Note).Path!;
            host.Workspace.OpenPath(note, WorkspaceOpenTarget.NewTab);
            host.Workspace.SplitRightCommand.Execute(null);
            WorkspaceGroupViewModel other = host.Workspace.ActiveGroup;
            host.Workspace.OpenGraph();
            host.Settle(document);
            WorkspaceGroupViewModel graphGroup = host.Workspace.ActiveGroup;
            Assert.NotSame(other, graphGroup);
            host.Workspace.SelectGroupFromKeyboardFocus(other);
            Assert.False(host.Workspace.GraphTabIsEffective());
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            // Visible, its owner addressed — but not effective: no delivery.
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.NotNull(document.FocusRequest);
            Assert.False(GridHasTheKeys(view));
            // The graph's group made active: the shell's route lands it.
            host.Workspace.SelectGroupFromKeyboardFocus(graphGroup);
            Assert.True(host.Workspace.GraphTabIsEffective());
            host.Workspace.RequestActiveEditorFocus();
            window.UpdateLayout();
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
        });
    }

    [Fact]
    public void APresetFromTheEffectiveGraphLandsTheProjection()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-preset");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            Assert.True(view.FilterFieldForTests.Focus());
            using var park = new ParkedFetch(document, 1);
            // Route (b): the palette's preset over the effective graph, then the
            // palette's closing route — the reader must land somewhere.
            host.Workspace.GraphNavigator.RunPreset(GraphPreset.Orphans);
            park.WaitReached();
            host.Workspace.RequestActiveEditorFocus();
            Assert.NotNull(document.FocusRequest);
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            Assert.True(document.Publication.Query.Filter.OrphansOnly);
            Assert.Null(document.FocusRequest);
            // The fixture has no orphans: EMPTY, the host; the projection either way.
            Assert.True(view.ProjectionHasFocus);
            Assert.Equal(document.Publication.State == GraphLoadState.Ready, GridHasTheKeys(view));
        });
    }

    /// <summary>A SHELL landing is an instruction, not a restoration: a
    /// departure leaves it standing, and the load that ends afterwards
    /// delivers it — the reader is put into the tab the shell addressed.</summary>
    [Fact]
    public void AShellLandingSurvivesADepartureAndLandsWhenTheLoadEnds()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-shell-survives");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            var elsewhere = new TextBox();
            var stack = new StackPanel();
            stack.Children.Add(view);
            stack.Children.Add(elsewhere);
            using HostedWindow window = HostInWindow(stack);
            using var park = new ParkedFetch(document, 1);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            park.WaitReached();
            // The shell's request under the held grid: provisionally seated, pending.
            document.RequestFocusLanding(GraphTabOf(host));
            Assert.NotNull(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
            // The reader leaves for another pane: the shell's landing STANDS.
            Assert.True(elsewhere.Focus());
            Assert.NotNull(document.FocusRequest);
            Assert.Null(view.DeferredRestorationForTests);
            park.Release();
            host.Settle(document);
            window.UpdateLayout();
            Assert.Null(document.FocusRequest);
            Assert.True(GridHasTheKeys(view));
        });
    }

    /// <summary>The tab body hidden (a tab switch, the close) is a departure
    /// the reader LEAVES by: a restoration is withdrawn, not held.</summary>
    [Fact]
    public void ATabSwitchWithdrawsTheRestoration()
    {
        RunSta(() =>
        {
            using var host = new Host(4, "graph-landing-tab-switch");
            GraphDocumentViewModel document = host.Open();
            GraphSurfaceView view = SurfaceFor(host, document);
            using HostedWindow window = HostInWindow(view);
            host.Workspace.GraphNavigator.SetNameQuery("note");
            host.Settle(document);
            Assert.True(view.FilterFieldForTests.Focus());
            using var park = new ParkedFetch(document, 1);
            PressPreview(view.FilterFieldForTests, Key.Escape);
            park.WaitReached();
            Assert.Same(document.FocusRequest, view.DeferredRestorationForTests);
            view.Visibility = Visibility.Collapsed;
            window.UpdateLayout();
            Assert.Null(document.FocusRequest);
            Assert.Null(view.DeferredRestorationForTests);
            Assert.Null(view.AwayBecauseForTests);
            park.Release();
            host.Settle(document);
            Assert.Null(document.FocusRequest);
        });
    }

}
