// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SlateWindows;

/// <summary>The window's half of F6 cycling (W7-6, #1240): which region
/// holds focus, and how each region takes it. The ring and the speech
/// are the view model's (<see cref="WorkspaceViewModel.ShellRegionHost"/>).</summary>
public partial class MainWindow : IShellRegionHost
{
    bool IShellRegionHost.ModalSurfaceOpen => RingIsModal(CurrentModalSurfaceState);

    /// <summary>Whether an F6 press is a no-op (W7-6 §4): a shell modal
    /// surface is open, the editor popover the keys are in included.</summary>
    /// <remarks>WB-5 (#1281): the editor's Ctrl+E popover is a dialog over
    /// the note, so a press from inside it is a no-op like one over a shell
    /// sheet. Only the keys inside it count, not the popover merely being
    /// open: a hovered citation's popover never takes focus, and the keys can
    /// leave an open Ctrl+E popover (a pointer press, Ctrl+Alt+Left, the
    /// reading toggle), and F6 from there keeps working. Plan 47 CB-38b
    /// (#1665, the owner's CD27: rule A) made it a <see cref="ModalSurface"/>
    /// on that same rule, so the ring's answer is the state's.</remarks>
    private static bool RingIsModal(ModalSurfaceState state) =>
        ModalSurfaces.TopmostOpen(state) is not null;

    /// <summary>Plan 47 CB-38b (#1665, the owner's CD27: rule A; red team F13):
    /// whether the keys are inside an open editor popover of this window, by the
    /// one walk the popover hosts read too
    /// (<see cref="EditorInteractionPopoverHost.PopoverHolding"/>). With the keys
    /// on nothing, or on this window while it is not active (the window away, a
    /// box over it, WPF's restore not run yet at Activated), or in another window
    /// of the app (on a
    /// return from it they are still there at this window's Activated: the
    /// merge judge's minor 1), the window's own memory of where they were
    /// decides, as CB-39's late seat reads it: the reader is still in the
    /// popover, so a return is not a rescan. A context menu on a popover field
    /// counts as the field it was opened on, and a popover in another window
    /// locks nothing here.</summary>
    private bool KeysAreInAnOpenEditorPopover() =>
        EditorInteractionPopoverHost.KeysAreInAnOpenPopover(Keyboard.FocusedElement as DependencyObject, this);

    string IShellRegionHost.StatusText => _viewModel.StatusText ?? string.Empty;

    bool IShellRegionHost.RightPaneHasContentStop =>
        _viewModel.Workspace is WorkspaceViewModel workspace
        && (workspace.ConnectionsLeafIsActive()
            || (workspace.IsGraphInspectorShown && GraphInspectorSurface.IsVisible)
            || VisibleLeafBody() is { } body && FirstFocusable(body) is not null);

    ShellRegionKind? IShellRegionHost.FocusedRegion()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused
            || !ReferenceEquals(Window.GetWindow(focused), this))
        {
            return null;
        }

        if (IsWithin(focused, MainMenu))
        {
            return ShellRegionKind.MenuBar;
        }

        if (IsWithin(focused, FilesPaneBorder))
        {
            return ShellRegionKind.Files;
        }

        if (IsWithin(focused, ContentPaneBorder))
        {
            // The border itself is the EMPTY pane's stop, and only then
            // (final review, #1240): with tabs open it is just the content
            // pane's own chrome, and calling that EmptyEditor made the ring
            // believe the tabless shape while a note was open.
            // DS-19: the launcher's actions are the empty pane too, so F6 from one
            // moves on rather than re-landing on the pane.
            if ((ReferenceEquals(focused, ContentPaneBorder) || IsInEmptyPaneLauncher(focused))
                && _viewModel.Workspace is WorkspaceViewModel { } w
                && w.ActiveGroup.Tabs.Count == 0)
            {
                return ShellRegionKind.EmptyEditor;
            }

            return HasAncestor<TabItem>(focused) || HasAncestor<TabPanel>(focused)
                ? ShellRegionKind.TabBar
                : ShellRegionKind.Editor;
        }

        if (IsWithin(focused, RightPaneBorder))
        {
            return IsWithin(focused, RightPaneRailStrip)
                ? ShellRegionKind.RightPaneRail
                : ShellRegionKind.RightPaneContent;
        }

        if (IsWithin(focused, ShellStatusBar))
        {
            return ShellRegionKind.StatusBar;
        }

        return null;
    }

    /// <summary>A landing succeeds when focus ENDS UP in the region, not
    /// when a container's <c>Focus()</c> call reports true (W7-6 fix
    /// round 1, #1240): WPF redirects keyboard focus to a
    /// <c>TreeViewItem</c>'s or <c>ListBoxItem</c>'s selected container, so
    /// <c>Focus()</c> on the <c>TreeView</c>/<c>ListBox</c> itself can
    /// report false even though the press landed inside it — the ring then
    /// treated the landing as refused and skipped the region entirely. Each
    /// case still performs the same landing call(s); only the guard clauses
    /// (no workspace, hidden right pane, no tab) return false before any of
    /// them run. <see cref="ShellRegionKind.Editor"/> answers early only
    /// for canvas and graph tabs, whose <c>FocusEditorPane</c> landing is
    /// asynchronous; a text tab's end state is checked like every other
    /// region's (final review, #1240). W7-7 PR 8 (R-10): every editor arm is
    /// verified by focus in its stop; one whose content is still arriving (a
    /// reading projection, a canvas load, a graph surface not yet shown)
    /// answers <see cref="ShellRegionLanding.Pending"/> and later either
    /// speaks through <paramref name="announceWhenLanded"/> when focus
    /// arrives or calls <paramref name="fallThroughWhenRefused"/> when the
    /// landing cannot be completed.</summary>
    ShellRegionLanding IShellRegionHost.TryLand(
        ShellRegionKind region, Action announceWhenLanded, Action fallThroughWhenRefused)
    {
        if (_viewModel.Workspace is not WorkspaceViewModel workspace)
        {
            return ShellRegionLanding.Refused;
        }

        switch (region)
        {
            case ShellRegionKind.MenuBar:
                if (MainMenu.Items.Count == 0
                    || MainMenu.ItemContainerGenerator.ContainerFromIndex(0) is not MenuItem first)
                {
                    return ShellRegionLanding.Refused;
                }

                first.Focus();
                break;
            case ShellRegionKind.Files:
                if (!workspace.IsFilesSidebarVisible)
                {
                    return ShellRegionLanding.Refused;
                }

                // R-5 (#1247): the filter's results land on a result row,
                // or on the list itself when it is empty (AR-6); a row that
                // cannot be landed yet leaves the keys to the tree's own
                // landing, a row or the filter field.
                // Plan 47 CB-46 (#1955): the ring's landing is the reader's own,
                // so a row it lands on takes the Delete key; the Files pane's
                // guard lands the region as Slate's own
                // (LandTheFilesRegionForTheGuard).
                _ = SelectorFocus.ForTheReader(LandOnTheFilesRegion);
                break;
            case ShellRegionKind.TabBar:
                {
                    WorkspaceGroupViewModel group = workspace.ActiveGroup;
                    if (group.ActiveTab is not { } activeTab)
                    {
                        return ShellRegionLanding.Refused;
                    }

                    TabControl? tabs = FindVisualDescendants<TabControl>(ContentPaneBorder)
                        .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, group));
                    tabs?.UpdateLayout();
                    if (tabs?.ItemContainerGenerator.ContainerFromItem(activeTab) is TabItem item)
                    {
                        item.Focus();
                    }

                    break;
                }
            case ShellRegionKind.Editor:
                // R-10: the ring's editor landing goes through the one entry
                // point every route shares, and its answer is the landing's own
                // — Landed (spoken now), Pending (held: spoken when it seats,
                // resumed from here when it is refused) or Refused (nothing
                // held, nothing moved: the press goes on).
                _ = _editorLandings.Withdraw();
                return FocusEditorPane(
                    workspace.ActiveGroup, announceWhenLanded, fallThroughWhenRefused, forTheRing: true);
            case ShellRegionKind.EmptyEditor:
                if (workspace.ActiveGroup.ActiveTab is not null)
                {
                    return ShellRegionLanding.Refused;
                }

                ContentPaneBorder.Focus();
                break;
            case ShellRegionKind.RightPaneContent:
                if (!workspace.IsRightPaneVisible)
                {
                    return ShellRegionLanding.Refused;
                }

                if (workspace.ConnectionsLeafIsActive())
                {
                    ConnectionsLeafSurface.FocusAnchor();
                }
                else if (workspace.IsGraphInspectorShown && GraphInspectorSurface.IsVisible)
                {
                    GraphInspectorSurface.FocusFirstStop();
                }
                else if (VisibleLeafBody() is { } body && FirstFocusable(body) is { } stop)
                {
                    // A stop that cannot be landed leaves the region
                    // unfocused, so the ring moves on to the rail.
                    _ = SelectorFocus.LandOnStop(stop);
                }

                break;
            case ShellRegionKind.RightPaneRail:
                if (!workspace.IsRightPaneVisible)
                {
                    return ShellRegionLanding.Refused;
                }

                // R-5 (#1247): the shown leaf's row (the first row if the
                // rail names none), never the bare list, from which Down
                // walked into the menu bar.
                _ = LandOnRail();
                break;
            case ShellRegionKind.StatusBar:
                ShellStatusBar.Focus();
                break;
            default:
                return ShellRegionLanding.Refused;
        }

        return ((IShellRegionHost)this).FocusedRegion() == region
            ? ShellRegionLanding.Landed
            : ShellRegionLanding.Refused;
    }

    /// <summary>W7-7 PR 8 (R-10, OD-12; W7-6 §4's modal rule): a modal surface
    /// OPENING withdraws the editor landing the window holds, whoever asked for
    /// it — the ring, a route, a surface-less route's request — synchronously:
    /// the modal owns the keys, so nothing may seat beneath it or speak through
    /// it. The edge, not the level: a modal's own changes while it stays open
    /// (the palette clearing its query as a command's route runs) leave what
    /// its commit raised to the landing that route queued, and a route landing
    /// is never created while a modal is open (<see cref="LandEditorForRoute"/>).
    /// Every view model whose flag feeds <see cref="OpenModalSurface"/> reports
    /// its changes here. Plan 47 CB-38b: the edge is a sheet's or an overlay's.
    /// The editor popover counts only while the keys are in it, so it never
    /// opens over a landing that waits for them, and the keys coming back into it
    /// are the reader's own move, which the departure observer already reads.</summary>
    private void ModalSource_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs eventArgs)
    {
        // The state is read once: it walks where the keys are.
        ModalSurface? topmost = OpenModalSurface;
        bool open = IsASheetOrAnOverlay(topmost);
        bool opened = open && !_modalSurfaceWasOpen;
        _modalSurfaceWasOpen = open;
        if (opened)
        {
            _editorLandings.ModalOpened();
        }

        ApplyModalPresentation(topmost);

        // #1666, plan 47 CB-17b (red team F3): a surface that opened beneath another
        // takes the keys once it is the topmost.
        LandAnOpeningThatWaited();
    }

    /// <summary>Plan 47 CB-38b (#1665, the owner's CD27: rule A): the presentation
    /// half of <see cref="ModalSource_PropertyChanged"/>, which also runs when the
    /// keys move (the editor landing slot's <see cref="EditorLandingSlot.KeysMoved"/>)
    /// and when an editor popover appears or goes. The popover's place in the state
    /// follows both, and neither raises a property change. Nothing is withdrawn,
    /// landed or opened here; ShellSealAdmissionCensus pins what it reaches.</summary>
    private void RecomputeModalPresentation() => ApplyModalPresentation(OpenModalSurface);

    /// <summary>The presentation for <paramref name="topmost"/>, the state's topmost
    /// surface as just read.</summary>
    private void ApplyModalPresentation(ModalSurface? topmost)
    {
        IsModalSurfaceOpen = IsASheetOrAnOverlay(topmost);
        IsEditorPopoverModal = topmost == ModalSurface.EditorPopover;

        // The canvas's overlay probe reads any surface, the popover included (W6-1
        // contract C8): a graph or canvas tooltip in another group hides under it.
        // A surface opening tells the popups at once. A surface closing tells them
        // at Background priority, once the keys have settled: a sheet or an overlay
        // over the popover gives the keys back to it in a restore it queues as it
        // closes, and until then the popover does not count, so the popups were
        // told every surface had gone and reopened for a render (#1955, CB-38b's
        // merge judge, nit 2). The probe reads the surfaces as they are, so a popup
        // asked while a close waits opens; a surface that opens in that wait ends
        // it and is told at once, and the popup closes under it (#1790).
        bool anything = topmost is not null;
        if (anything)
        {
            bool closeOvertaken = _anythingModalClose?.Abort() == true;
            _anythingModalClose = null;
            if (!_anythingModalWasOpen || closeOvertaken)
            {
                _anythingModalWasOpen = true;
                Canvas.CanvasSurfaceView.RaiseShellOverlayChanged();
            }
        }
        else if (_anythingModalWasOpen && _anythingModalClose is null)
        {
            _anythingModalClose = Dispatcher.InvokeAsync(
                () =>
                {
                    _anythingModalClose = null;
                    if (_anythingModalWasOpen && OpenModalSurface is null)
                    {
                        _anythingModalWasOpen = false;
                        Canvas.CanvasSurfaceView.RaiseShellOverlayChanged();
                    }
                },
                DispatcherPriority.Background);
        }
    }

    /// <summary>A sheet or an overlay: any surface but the editor popover, which
    /// paints beneath them all.</summary>
    private static bool IsASheetOrAnOverlay(ModalSurface? topmost) =>
        topmost is { } surface && surface != ModalSurface.EditorPopover;

    /// <summary>Plan 47 CB-38b: wires the presentation's sources that are no view
    /// model: every keyboard focus change on this window's thread, through the
    /// editor landing slot that already observes them; and every editor popover
    /// host appearing, going or changing its session (a reload replaces a tab's
    /// session under the keys with no change of the old one's open state). The
    /// host's event is static, so the window hears it from when it has a source
    /// until it closes. The slot needs no unsubscription: Window_Closed, wired
    /// before this, disposes it, and a disposed slot hears no transition.</summary>
    private void ObserveEditorPopoverModality()
    {
        _editorLandings.KeysMoved += RecomputeModalPresentation;
        SourceInitialized += (_, _) => EditorInteractionPopoverHost.PresenceChanged += EditorPopoverPresence_Changed;
        Closed += (_, _) => EditorInteractionPopoverHost.PresenceChanged -= EditorPopoverPresence_Changed;
    }

    /// <summary>A host raises its presence on its own thread: one on another
    /// thread is another thread's window's, and a closed window presents
    /// nothing.</summary>
    private void EditorPopoverPresence_Changed(object? sender, EventArgs eventArgs)
    {
        // The guard stays for the one stretch the unsubscription above leaves
        // open: Window_Closed is wired before it and tears the workspace and the
        // slot down first, so a presence a host raises during that teardown
        // reaches a window already closed, which presents nothing.
        if (_windowClosed || !Dispatcher.CheckAccess())
        {
            return;
        }

        RecomputeModalPresentation();
    }

    public static readonly DependencyProperty IsModalSurfaceOpenProperty = DependencyProperty.Register(
        nameof(IsModalSurfaceOpen), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    /// <summary>DS-6: what the scrim over the menu and status rows follows. The sheets'
    /// own layers are in the Grid between those rows, and a flat 30% black blends across
    /// the three, so it reads as one scrim. Plan 47 CB-38b: a sheet or an overlay only,
    /// never the editor popover, so a reader moving into or out of the popover flashes
    /// no scrim and turns no title bar or status bar button off.</summary>
    public bool IsModalSurfaceOpen
    {
        get => (bool)GetValue(IsModalSurfaceOpenProperty);
        private set => SetValue(IsModalSurfaceOpenProperty, value);
    }

    public static readonly DependencyProperty IsEditorPopoverModalProperty = DependencyProperty.Register(
        nameof(IsEditorPopoverModal), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    /// <summary>Plan 47 CB-38b (the lead's call 3): whether the editor popover the
    /// keys are in is the modal surface. Only the menu follows it (its trigger in
    /// <c>MainWindow.xaml</c>); the menu and F10 and Alt with it are off while the
    /// reader is in the popover, as under every sheet. While a surface over the
    /// popover closes, the menu can read on until the keys come back: the palette's
    /// restore runs before an Input item queued at the edge where it turns on
    /// (ModalPopoverTests).</summary>
    public bool IsEditorPopoverModal
    {
        get => (bool)GetValue(IsEditorPopoverModalProperty);
        private set => SetValue(IsEditorPopoverModalProperty, value);
    }

    /// <summary>Whether a sheet or an overlay was open at the last report (the
    /// modal hook's edge).</summary>
    private bool _modalSurfaceWasOpen;

    /// <summary>Plan 47 CB-38b: whether any surface, the editor popover included, was
    /// open at the last edge the canvas overlay probe was told of.</summary>
    private bool _anythingModalWasOpen;

    /// <summary>#1955: the close of every surface, waiting at Background priority to be
    /// told to the canvas overlay probe; null while none waits.</summary>
    private DispatcherOperation? _anythingModalClose;

    /// <summary>#1275's monitor reporting a modal loop over the shell — a
    /// message box the shell owns (the History alert, the Bases questions, the
    /// unsaved-changes prompt), a common dialog, a WPF <c>ShowDialog</c> —
    /// beginning (<see langword="true"/>) or the last one ending. It seals the
    /// palette for the loop (contract 28 T13/T14), and the loop BEGINNING is a
    /// modal opening for the editor landing (W7-7 PR 8, R-10, OD-12): the slot
    /// withdraws what it holds — the window's deactivation does not cover a
    /// box raised while the shell is not the active window, which an owned box
    /// still disables — and the one entry creates nothing while the loop runs
    /// (<see cref="FocusEditorPane"/>). The edge again: its end restores
    /// nothing.</summary>
    private void ModalLoopChanged(bool modalLoop)
    {
        _viewModel.Palette.SetModalLoop(modalLoop);
        if (modalLoop)
        {
            _editorLandings.ModalOpened();
        }
        else
        {
            // WB-9 (#1296): a handoff parked behind the loop runs now.
            RunParkedExternalActivation();
            // #1866 (CD11): the window's activation can be delivered while the loop
            // still counts as running (a picker's own loop pumps it), and the step
            // that lands keys left on nothing stands down then. The loop's end asks
            // again.
            RestoreFocusAfterActivation();
        }
    }

    /// <summary>R-10 (OD-12): the ONE editor landing this window holds, whoever
    /// asked for it, and everything that cancels it.</summary>
    private readonly EditorLandingSlot _editorLandings;

    /// <summary>The window's landing slot, for the facts that hold a landing
    /// of their own in it.</summary>
    internal EditorLandingSlot EditorLandings => _editorLandings;

    bool IShellRegionHost.HoldsLanding => _editorLandings.Held is not null;

    ShellRegionKind? IShellRegionHost.HeldRingRegion => _editorLandings.Held?.RingRegion;

    bool IShellRegionHost.WithdrawHeldLanding() => _editorLandings.Withdraw();

    /// <summary>What a held landing asked for group <paramref name="group"/>
    /// is scoped to: the workspace (its active group) and the group (its active
    /// tab).</summary>
    private IReadOnlyList<System.ComponentModel.INotifyPropertyChanged> LandingScope(WorkspaceGroupViewModel group) =>
        _viewModel.Workspace is WorkspaceViewModel workspace ? [workspace, group] : [group];

    /// <summary>Whether <paramref name="group"/> is still the active group and
    /// <paramref name="tab"/> its active tab — where a held landing was asked
    /// for.</summary>
    private bool IsStillWhereAsked(WorkspaceGroupViewModel group, WorkspaceTabViewModel? tab) =>
        _viewModel.Workspace is WorkspaceViewModel workspace
        && ReferenceEquals(workspace.ActiveGroup, group)
        && ReferenceEquals(group.ActiveTab, tab);

    /// <summary>R-10's canvas and graph arms — the document half of the one
    /// landing entry (OD-12). The window's slot holds the landing BEFORE the
    /// document's request exists: its departure observer, modal hook and
    /// scope own the request from the instant it is raised, so no surface can
    /// seat or refuse it unowned. Then the tab's document is asked for its
    /// landing (addressed to the tab; <paramref name="canvasNode"/> names a
    /// canvas card, a jump's), which the document's surface seats — usually
    /// inside that request, completing it. Ended inside the request, the
    /// document's own account decides: seated is Landed (the caller speaks);
    /// released, or never raised (a retired document), is Refused (the caller
    /// goes on). A request the document still holds for the tab is Pending,
    /// EVEN with focus already in the surface: a graph whose load is in flight
    /// seats a shell request PROVISIONALLY (its state host, or the grid it
    /// still shows) and keeps the request live for the terminal delivery to
    /// re-seat. Its line is spoken when the document completes it seated, it
    /// falls through when the document lets go of it unseated, and the slot
    /// cancels it (released, so the terminal delivery reclaims nothing). Where
    /// focus sits is never read: a provisional seat puts it in the surface
    /// without the landing.</summary>
    private ShellRegionLanding LandDocument(
        WorkspaceGroupViewModel group,
        WorkspaceTabViewModel tab,
        Action? onLanded,
        Action onRefused,
        bool forTheRing,
        string? canvasNode = null)
    {
        if (DocumentSurfaceOf(tab) is null && forTheRing)
        {
            // Finding 3 (codex round 5): the ring answers NOW — a press moves on
            // to the next region — so with no surface realized it creates NO
            // request: one left behind would seat focus behind the region the
            // press moved on to. A route's request is the document's durable
            // one (contract A14), held by the window's slot until the surface's
            // realization delivers it.
            return ShellRegionLanding.Refused;
        }

        HeldDocumentLanding? held = tab switch
        {
            { IsCanvas: true, Canvas: { } canvas } => new HeldDocumentLanding(
                Dispatcher,
                () => DocumentSurfaceOf(tab),
                ContentPaneBorder,
                tab,
                canvas,
                nameof(canvas.FocusRequest),
                () => canvas.FocusRequest,
                request => ((Canvas.CanvasFocusRequest)request).Owner,
                () => canvas.LastFocusLandingEnd,
                request => canvas.ReleaseFocusLanding((Canvas.CanvasFocusRequest)request),
                onLanded,
                onRefused),
            { IsGraph: true, Graph: { } graph } => new HeldDocumentLanding(
                Dispatcher,
                () => DocumentSurfaceOf(tab),
                ContentPaneBorder,
                tab,
                graph,
                nameof(graph.FocusRequest),
                () => graph.FocusRequest,
                request => ((Graph.GraphFocusRequest)request).Owner,
                () => graph.LastFocusEnd,
                request => graph.ReleaseFocus((Graph.GraphFocusRequest)request),
                onLanded,
                onRefused),
            _ => null,
        };
        if (held is null)
        {
            return ShellRegionLanding.Refused;
        }

        // OD-12: owned first, raised second.
        _editorLandings.Hold(new HeldEditorLanding(
            target: held.Surface,
            isLive: () => held.IsHeld,
            withdraw: held.Withdraw,
            stillWhereAsked: () => IsStillWhereAsked(group, tab),
            scope: LandingScope(group),
            ringRegion: forTheRing ? ShellRegionKind.Editor : null));
        held.BeginRaising();
        try
        {
            if (tab is { IsCanvas: true, Canvas: { } canvasToAsk })
            {
                canvasToAsk.RequestFocusLanding(tab, canvasNode);
            }
            else if (tab is { IsGraph: true, Graph: { } graphToAsk })
            {
                graphToAsk.RequestFocusLanding(tab);
            }
        }
        finally
        {
            held.EndRaising();
        }

        return held.Outcome;
    }

    /// <summary>The canvas or graph surface realized for <paramref name="tab"/>
    /// in the content pane, or null.</summary>
    private FrameworkElement? DocumentSurfaceOf(WorkspaceTabViewModel tab) => tab.IsCanvas
        ? FindVisualDescendants<Canvas.CanvasSurfaceView>(ContentPaneBorder)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, tab))
        : FindVisualDescendants<Graph.GraphSurfaceView>(ContentPaneBorder)
            .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, tab));

    /// <summary>A canvas or graph document's request an editor landing waits
    /// on (R-10), held from BEFORE it is raised (OD-12). The document ending
    /// the request is its one signal, and the document's own account of HOW
    /// decides (<see cref="DocumentLandingEnd"/>) — never where focus sits,
    /// because a graph seats a shell request provisionally while its load is
    /// in flight and keeps it pending: the line when the document records it
    /// ended SEATED (a declared terminal seat took focus, then completed it),
    /// the fall-through when it let go of it any other way (a rows-only
    /// failure or a rejection after a provisional seat, a load that failed,
    /// the document torn down while its surface still shows the tab); ended
    /// while it is being raised, neither — the entry answers Landed or Refused
    /// and its caller speaks or goes on. It is CANCELLED instead — silently,
    /// the request released so the document seats nobody later — by the
    /// window's slot (OD-12: a newer landing, the reader's departure, a modal
    /// opening, the window deactivating, the active tab changing), by a newer
    /// request in its place, and by the tab's surface leaving the tab (the
    /// shared cell rebinds on a tab switch or close) or the tree (an unload: a
    /// closed pane) — the surface the landing was held with, or one realized
    /// for the tab afterwards: while the landing has none it watches each
    /// layout pass for one, and takes that surface's lifecycle when it
    /// appears. Cancelled and Refused are exclusive: a refusal is decided after
    /// the move it may travel with, and stands only if nothing cancelled the
    /// landing first.</summary>
    private sealed class HeldDocumentLanding
    {
        private readonly System.Windows.Threading.Dispatcher _dispatcher;
        private readonly Func<FrameworkElement?> _findSurface;
        private readonly UIElement _layoutRoot;
        private readonly WorkspaceTabViewModel _tab;
        private readonly System.ComponentModel.INotifyPropertyChanged _document;
        private readonly string _requestProperty;
        private readonly Func<object?> _currentRequest;
        private readonly Func<object, object> _ownerOf;
        private readonly Func<DocumentLandingEnded?> _lastEnd;
        private readonly Action<object> _release;
        private readonly Action? _announce;
        private readonly Action _fallThrough;
        private object? _request;
        private FrameworkElement? _surface;
        private bool _watchingLayout;
        private bool _raising;
        private DocumentLandingEnded? _endedBeforeRaising;
        private DocumentLandingEnd? _endedWhileRaising;
        private bool _done;

        /// <param name="findSurface">The surface realized for the tab now, or
        /// null.</param>
        /// <param name="layoutRoot">Whose layout passes the landing watches
        /// while no surface is realized for the tab.</param>
        public HeldDocumentLanding(
            System.Windows.Threading.Dispatcher dispatcher,
            Func<FrameworkElement?> findSurface,
            UIElement layoutRoot,
            WorkspaceTabViewModel tab,
            System.ComponentModel.INotifyPropertyChanged document,
            string requestProperty,
            Func<object?> currentRequest,
            Func<object, object> ownerOf,
            Func<DocumentLandingEnded?> lastEnd,
            Action<object> release,
            Action? announce,
            Action fallThrough)
        {
            _dispatcher = dispatcher;
            _findSurface = findSurface;
            _layoutRoot = layoutRoot;
            _tab = tab;
            _document = document;
            _requestProperty = requestProperty;
            _currentRequest = currentRequest;
            _ownerOf = ownerOf;
            _lastEnd = lastEnd;
            _release = release;
            _announce = announce;
            _fallThrough = fallThrough;
            _document.PropertyChanged += RequestChanged;
            Track();
        }

        /// <summary>Whether the landing is still held: not seated, refused or
        /// withdrawn.</summary>
        public bool IsHeld => !_done;

        /// <summary>How the raise ended: Landed when the document seated it
        /// inside the raise, Pending while it holds it, Refused otherwise
        /// (released, replaced, or never raised).</summary>
        public ShellRegionLanding Outcome =>
            _endedWhileRaising == DocumentLandingEnd.Seated ? ShellRegionLanding.Landed
            : !_done && _request is not null ? ShellRegionLanding.Pending
            : ShellRegionLanding.Refused;

        /// <summary>The surface realized for the tab — the one the landing
        /// tracks, found again when it has none — or null.</summary>
        public DependencyObject? Surface()
        {
            if (!_done && _surface is null)
            {
                Track();
            }

            return _surface;
        }

        /// <summary>The document is about to raise the request: its end inside
        /// the raise is the entry's answer, not a continuation.</summary>
        public void BeginRaising()
        {
            _endedBeforeRaising = _lastEnd();
            _raising = true;
        }

        /// <summary>The raise returned. A request the document still holds for
        /// the tab is this landing's, pending. One a surface delivered INSIDE
        /// the raise's own change notification — ahead of this landing's
        /// handler, so it never saw the request — is read from the document's
        /// record of how it ended; no request and no new record: nothing was
        /// raised (a retired document refuses one).</summary>
        public void EndRaising()
        {
            _raising = false;
            if (_done || _request is not null)
            {
                return;
            }

            if (_currentRequest() is { } pending && ReferenceEquals(_ownerOf(pending), _tab))
            {
                _request = pending;
                return;
            }

            if (_lastEnd() is { } ended
                && !ReferenceEquals(ended, _endedBeforeRaising)
                && ReferenceEquals(ended.Owner, _tab))
            {
                _endedWhileRaising = ended.End;
            }

            _ = Stop();
        }

        /// <summary>Withdraw the landing; answers whether it was still held.
        /// (One its document let go of still counts until the refusal is
        /// decided: a press that cancels it goes on past the editor, where
        /// the refusal would have resumed.)</summary>
        public bool Withdraw()
        {
            if (!Stop())
            {
                return false;
            }

            if (_request is { } request)
            {
                _release(request);
            }

            return true;
        }

        private bool Stop()
        {
            if (_done)
            {
                return false;
            }

            _done = true;
            Follow(null);
            WatchLayout(false);
            _document.PropertyChanged -= RequestChanged;
            return true;
        }

        /// <summary>Take the lifecycle of the surface realized for the tab:
        /// its rebind or unload cancels the landing. With none realized, each
        /// layout pass looks again.</summary>
        private void Track()
        {
            FrameworkElement? found = _findSurface();
            Follow(found);
            WatchLayout(found is null);
        }

        private void Follow(FrameworkElement? surface)
        {
            if (ReferenceEquals(_surface, surface))
            {
                return;
            }

            if (_surface is { } previous)
            {
                previous.DataContextChanged -= SurfaceRebound;
                previous.Unloaded -= SurfaceUnloaded;
            }

            _surface = surface;
            if (surface is not null)
            {
                surface.DataContextChanged += SurfaceRebound;
                surface.Unloaded += SurfaceUnloaded;
            }
        }

        private void WatchLayout(bool watch)
        {
            if (_watchingLayout == watch)
            {
                return;
            }

            _watchingLayout = watch;
            if (watch)
            {
                _layoutRoot.LayoutUpdated += LayoutUpdated;
            }
            else
            {
                _layoutRoot.LayoutUpdated -= LayoutUpdated;
            }
        }

        private void LayoutUpdated(object? sender, EventArgs e)
        {
            if (!_done && _surface is null)
            {
                Track();
            }
        }

        private void SurfaceRebound(object sender, DependencyPropertyChangedEventArgs e) => _ = Withdraw();

        private void SurfaceUnloaded(object sender, RoutedEventArgs e) => _ = Withdraw();

        private void RequestChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != _requestProperty)
            {
                return;
            }

            object? current = _currentRequest();
            if (_request is null)
            {
                // The entry's own raise: the first request addressed to the tab
                // is this landing's.
                if (_raising && current is not null && ReferenceEquals(_ownerOf(current), _tab))
                {
                    _request = current;
                }

                return;
            }

            if (ReferenceEquals(current, _request))
            {
                return;
            }

            // Replaced by a newer request — another route asked — it is a
            // withdrawal, silent, wherever focus is: the ring's line belongs
            // to its own landing.
            if (current is not null)
            {
                _ = Stop();
                return;
            }

            // Ended SEATED, by the document's own account — a declared
            // terminal seat took focus, then completed the request — it is the
            // landing: the line (or, inside the raise, the entry's Landed).
            // Never read from where focus sits: a graph's provisional seat
            // leaves focus in the surface when a rows-only failure or a
            // rejection then releases the request unseated.
            if (_lastEnd() is { End: DocumentLandingEnd.Seated } ended && ReferenceEquals(ended.Request, _request))
            {
                _ = Stop();
                if (_raising)
                {
                    _endedWhileRaising = DocumentLandingEnd.Seated;
                    return;
                }

                _announce?.Invoke();
                return;
            }

            // Let go of unseated inside the raise: the entry's Refused.
            if (_raising)
            {
                _ = Stop();
                _endedWhileRaising = DocumentLandingEnd.Released;
                return;
            }

            // Let go of unseated later — a failure, or the document torn down.
            // A teardown travels with its tab's close or rebind, which CANCELS
            // the landing, so the refusal is decided once that move has run:
            // it stands (the press resumes past the editor) only if nothing
            // ended the landing first; otherwise it is stale. One terminal
            // transition per landing, in either order.
            _ = _dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Background,
                () =>
                {
                    if (Stop())
                    {
                        _fallThrough();
                    }
                });
        }
    }

    /// <summary>W7-7 PR 4b (#1247, AR-38): the row the sidebars and the
    /// editor share tells the workspace how much room a sidebar resize
    /// step has.</summary>
    private void WorkspaceRow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_viewModel.Workspace is WorkspaceViewModel workspace)
        {
            workspace.WorkspaceRowWidth = e.NewSize.Width;
        }
    }

    /// <summary>WPF's menu mode routes keys to the menu; F6 is handed to
    /// the ring so a press from the menu-bar region moves on (spec §4).</summary>
    private void MainMenu_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Only the two ring chords: Ctrl+F6, Alt+F6 and the rest are not
        // ours to swallow (final review, #1240).
        if (e.Key != Key.F6
            || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)
            || _viewModel.Workspace is not WorkspaceViewModel workspace)
        {
            return;
        }

        bool back = Keyboard.Modifiers == ModifierKeys.Shift;
        (back ? workspace.FocusPreviousPaneCommand : workspace.FocusNextPaneCommand).Execute(null);
        e.Handled = true;
    }

    /// <summary>The leaf body currently shown in the right pane's content
    /// column: the visible child of <c>RightPaneLeafHost</c> in column 0.
    /// Plan 47 CB-23 (#1800): that includes <c>RightPaneDockedPlaceholder</c>,
    /// the body of a panel Windows has no body for yet, whose line is its
    /// stop; until then it was excluded by reference (#1240), as a body with
    /// nothing to land on.</summary>
    private FrameworkElement? VisibleLeafBody() =>
        RightPaneLeafHost.Children.OfType<FrameworkElement>()
            .FirstOrDefault(child => Grid.GetColumn(child) == 0 && child.IsVisible);

    /// <summary>
    /// A leaf's first stop, in visual order. Layout is no stop: a border
    /// never is (the Connections leaf's anchor aside: the leaf's own stop,
    /// whose own peer names its state; #1955, CB-17b's find), and every
    /// scroll viewer the code builds is unfocusable
    /// (W7-7 PR 4b, the sweep's G19 — the Sync leaf's first stop was an
    /// unnamed scroll viewer; <c>ScrollViewerStopCensus</c>). An EMPTY list
    /// gives way to a populated list that follows it (the owner's S5, the
    /// sweep's G14: a note whose tasks are all done landed on the empty
    /// "Open tasks" list, its rows one list below); with nothing populated
    /// after it, the empty list is the stop (AR-6). A control that is about
    /// to go off, and everything inside one, is passed over (#1866:
    /// <see cref="RegionFocusGuard.IsLeaving"/>).
    /// </summary>
    private static UIElement? FirstFocusable(DependencyObject root)
    {
        UIElement? emptyList = null;
        foreach (DependencyObject candidate in FindVisualDescendants<DependencyObject>(root))
        {
            if (candidate is not UIElement { Focusable: true, IsEnabled: true, IsVisible: true } element
                || candidate is Border and not Graph.ConnectionsAnchor
                || RegionFocusGuard.IsLeaving(element))
            {
                continue;
            }

            bool list = element is Selector selector && SelectorFocus.IsListLanding(selector);
            if (list && !((Selector)element).HasItems)
            {
                emptyList ??= element;
                continue;
            }

            if (emptyList is not null && emptyList.IsAncestorOf(element))
            {
                continue;
            }

            return emptyList is null || list ? element : emptyList;
        }

        return emptyList;
    }

    /// <summary>
    /// W7-7 PR 4b (#1247, R-5; the owner's S3): every region root owns its
    /// landing, which <see cref="RegionFocusGuard"/> takes when the element
    /// holding the keys in it goes away — disabled, collapsed, rebuilt —
    /// instead of WPF's hand-up to the tab control, a scroll viewer or the
    /// window. The Files pane, the editor, each right-pane leaf, the rail,
    /// the status bar, the welcome view and every sheet
    /// (<c>RegionGuardCensus</c>). The menu bar is not one: its items are
    /// in their own popups, and it takes no arrows.
    /// </summary>
    private void GuardRegions()
    {
        // The welcome view and the workspace (codex PR 4b r1 F8's widened
        // census): opening or closing the vault swaps them under the keys,
        // and every scope inside the one that goes goes with it. The keys land
        // in the one that replaced it. (No landing sits above both: the
        // sheets share their parent, and a sheet's close is its own
        // restore's.)
        RegionFocusGuard.SetGoneLanding(
            WorkspaceRoot, () => FirstFocusable(WelcomeRoot) is { } welcome && SelectorFocus.LandOnStop(welcome));
        RegionFocusGuard.SetGoneLanding(WelcomeRoot, EditorRegionLanding);
        // The three workspace columns (codex PR 4b r1 F1): when a
        // whole region goes — the right pane hidden under the keys (Ctrl+Alt+I,
        // the View menu, the palette) — every scope inside it is gone, and
        // WPF's re-evaluation found no focusable ancestor short of the window.
        // The keys land in the editor region, as the pane's own Left boundary
        // does. A modal overlay (it disables the workspace) and the welcome
        // view (it collapses it) leave this scope dead, and it takes nothing.
        // Plan 47 CB-39 (#1955): a narrow window that steps the right pane
        // aside for a Reveal hands the gesture's keys on here, and the Reveal
        // records where they went: where this landing put them, and where a
        // seat it holds for the tab puts them later, unless the reader enters
        // that seat's surface first (Codex round 1 on 46-18a). The recording
        // ends here when the landing holds no seat of its own for the tab, and
        // otherwise with that seat (Codex round 2 on 46-18a).
        RegionFocusGuard.SetLanding(WorkspaceColumns, () =>
        {
            if (RevealHandOnRecorder() is not { } recording)
            {
                return EditorRegionLanding();
            }

            HeldEditorLanding? before = _editorLandings.Held;
            bool landed = EditorRegionLanding(onSeated: recording.Seated, onRefused: recording.End);
            if (landed)
            {
                recording.Record();
            }

            if (_editorLandings.Held is { } seat
                && !ReferenceEquals(seat, before)
                && _viewModel.Workspace is WorkspaceViewModel workspace)
            {
                recording.Watch(seat, LandingScope(workspace.ActiveGroup));
            }
            else
            {
                recording.End();
            }

            return landed;
        });
        RegionFocusGuard.SetLanding(FilesPaneBorder, LandTheFilesRegionForTheGuard);
        RegionFocusGuard.SetLanding(ContentPaneBorder, EditorRegionLanding);
        RegionFocusGuard.SetLanding(RightPaneLeavesList, LandOnRail);
        RegionFocusGuard.SetLanding(RightPaneMorePanelsButton, LandOnRail);
        // The leaves' host: a leaf switched under the keys (a command, a
        // reveal, the model) collapses the leaf they were in; they land in
        // the leaf now shown — its first stop, else the rail's row — not out
        // of the right pane.
        RegionFocusGuard.SetLanding(RightPaneLeafHost, () => VisibleLeafBody() is { } shown && LandInLeaf(shown));
        foreach (FrameworkElement body in RightPaneLeafHost.Children.OfType<FrameworkElement>()
            .Where(child => Grid.GetColumn(child) == 0))
        {
            RegionFocusGuard.SetLanding(body, () => LandInLeaf(body));
        }

        RegionFocusGuard.SetLanding(
            (UIElement)LogicalTreeHelper.GetParent(ShellStatusBar), () => LandRegion(ShellRegionKind.StatusBar));
        RegionFocusGuard.SetLanding(WelcomeRoot, () => FirstFocusable(WelcomeRoot) is { } stop && SelectorFocus.LandOnStop(stop));
        foreach (UIElement sheet in FocusScopeOverlays(this))
        {
            RegionFocusGuard.SetLanding(sheet, () => FirstFocusable(sheet) is { } stop && SelectorFocus.LandOnStop(stop));
        }

        // The query builder's conditions, a finer scope inside its sheet (codex
        // PR 4b r1 F5; R-5 (h), "a removed row's keys come back to the rows
        // they were in"): a condition removed from its own Remove button lands
        // the keys in a remaining condition, not on the sheet's first stop —
        // its footer. The last removal collapses the conditions, and the
        // sheet's landing takes them.
        ItemsControl conditions = FindWithAutomationId<ItemsControl>(BaseQueryBuilderOverlay, "BuilderConditions")
            ?? throw new InvalidOperationException("BuilderConditions is not in the shell's XAML.");
        RegionFocusGuard.SetLanding(conditions, () => SelectorFocus.LandOnStop(conditions));

        // The review's "Load more" collapses under the keys when the last
        // page arrives (the sweep's G4): they go to the first row it
        // appended — where the reading continues — else the list's last
        // row, else the leaf's landing.
        RegionFocusGuard.SetStrandedLanding(PanelReviewLoadMore, LandAfterLoadMore);

        // Plan 47 CB-17b (#1866): the trash's Cancel goes off in its own press, and the
        // keys, moved first, go back to the element they came to it from
        // (LandWhereTrashCancelCameFrom), as its restore put them after the off.
        RegionFocusGuard.SetStrandedLanding(
            ElementWithAutomationId<Button>(ShellStatusBar, "CancelTrash"), LandWhereTrashCancelCameFrom);

        // Plan 47 CB-16 (#1830; the owner's answer of 2026-11-24): the import's Cancel on the
        // status bar goes off in its own press, as the trash's does, and when the import ends
        // with the keys on it; the keys go back where they came to it from first.
        RegionFocusGuard.SetStrandedLanding(
            ElementWithAutomationId<Button>(ShellStatusBar, "CancelImport"), LandWhereImportCancelCameFrom);
    }

    /// <summary>A region whose landing is synchronous — never held, so its
    /// callbacks never run — landed the ring's way, silently: whether the
    /// keys are in it now.</summary>
    private bool LandRegion(ShellRegionKind region) =>
        ((IShellRegionHost)this).TryLand(region, static () => { }, static () => { }) == ShellRegionLanding.Landed;

    /// <summary>Plan 47 CB-46 (#1955): the Files region's landing for keys the
    /// focus guard re-lands, as the ring lands it, but as a landing of
    /// Slate's own: the Files row it puts the keys on holds the Delete key
    /// back (<see cref="LandHoldingTheDeleteKey"/>). Whether the keys are in
    /// the region now.</summary>
    private bool LandTheFilesRegionForTheGuard()
    {
        if (_viewModel.Workspace is not WorkspaceViewModel { IsFilesSidebarVisible: true })
        {
            return false;
        }

        _ = LandHoldingTheDeleteKey(LandOnTheFilesRegion);
        return ((IShellRegionHost)this).FocusedRegion() == ShellRegionKind.Files;
    }

    /// <summary>The Files region's landing: a filter result while the results
    /// show, else the tree's (<see cref="LandOnFilesTree"/>).</summary>
    private bool LandOnTheFilesRegion() =>
        FilterResultsList.IsVisible
            ? SelectorFocus.FocusFirstOrSelectedItem(FilterResultsList) || LandOnFilesTree()
            : LandOnFilesTree();

    /// <summary>
    /// The editor region's landing for keys the focus guard re-lands (R-5
    /// (h)): the EMPTY pane's own stop; else the active tab's stop, through
    /// the one landing entry (<see cref="FocusEditorPane"/>), silently — a
    /// route's landing that speaks nothing, never the ring's (a held press's
    /// ring position is an F6 press's alone). W7-7 PR 4b on PR 8 (R-10,
    /// OD-12): a landing that is PENDING with the keys already on a live stop
    /// — a loading or refreshing graph's provisional seat (its state host, or
    /// the grid it still shows), the reading park on the tab item — is done:
    /// the keys stay there and the landing stays held for its content (#1318's
    /// merge check: moving them on was the reader leaving, and withdrew it).
    /// An editor landing the window already holds for the active tab is LEFT
    /// to seat — its line and its fallback stay its route's or its press's,
    /// and the launch landing's among them. Only when the keys are on nothing
    /// valid — a landing that holds but seats nothing yet (a loading canvas),
    /// a held landing, a refused one — does the guard PARK them where a
    /// refused route's would wait (the tab's own item, else the tab strip,
    /// else the Files region), never back on the element that went away,
    /// whose own <c>Focus()</c> answers true while it still holds them; the
    /// park is a recovery, which withdraws nothing
    /// (<see cref="EditorLandingSlot.Park"/>). Nothing lands under a modal.
    /// Answers whether the keys are on a stop now. <paramref name="onSeated"/>
    /// runs when a seat the landing holds for the tab lands the keys later
    /// (plan 47 CB-39, #1955: a Reveal records its hand-on there), and
    /// <paramref name="onRefused"/> when that seat is refused later (Codex
    /// round 2 on 46-18a: the recording ends there).
    /// </summary>
    private bool EditorRegionLanding(Action? onSeated, Action? onRefused)
    {
        if (_viewModel.Workspace is not WorkspaceViewModel workspace
            || OpenModalSurface is not null
            || _modalLoops.IsModalLoopActive)
        {
            return false;
        }

        WorkspaceGroupViewModel group = workspace.ActiveGroup;
        if (group.ActiveTab is not { } tab)
        {
            return LandRegion(ShellRegionKind.EmptyEditor);
        }

        if (_editorLandings.Held is not { } held || !held.StillWhereAsked())
        {
            _ = _editorLandings.Withdraw();
            ShellRegionLanding landing = FocusEditorPane(
                group, onLanded: onSeated, onRefused: onRefused ?? (static () => { }), forTheRing: false);
            if (landing == ShellRegionLanding.Landed
                || (landing == ShellRegionLanding.Pending && RegionFocusGuard.HolderLanded))
            {
                return true;
            }
        }

        return EditorLandingSlot.Park(() =>
            (FallBackFromEditor(group, tab) != EditorFallback.None && RegionFocusGuard.HolderLanded)
            || (LandOnFilesTree() && RegionFocusGuard.HolderLanded));
    }

    /// <summary>The editor region's landing, with nothing to run when a held
    /// seat lands or is refused later.</summary>
    private bool EditorRegionLanding() => EditorRegionLanding(onSeated: null, onRefused: null);

    /// <summary>An arrow in the rail is choosing the leaf, for the length of
    /// its key press.</summary>
    private bool _railArrow;

    /// <summary>
    /// W7-7 PR 4b (#1247; the completeness sweep's G21, AR-59): an arrow on
    /// the rail CHOOSES the leaf — its selection switches the shown leaf — and
    /// the row taking the keys says so ("Outline, 3 of 12"); the authored
    /// "Outline panel." on top repeated it, one arrow, two utterances. The
    /// line stays silent on the arrow route only (OD-11(d)'s rule for a radio
    /// group's arrow); a reveal, a command, a click and the ring still speak
    /// it. The flag lasts the key press: the list handles the arrow — its
    /// selection, the leaf switch — inside the same input dispatch, and the
    /// flag is cleared at Input priority, after it (never by a listener past
    /// handled: #1275's seal, ShellSealAdmissionCensus).
    /// </summary>
    /// <remarks>
    /// WB-16 (#1305): the press is also handed to the workspace's
    /// <see cref="RailSettle"/> before the list handles it, so the leaf it
    /// chooses is armed with the arrow held; the release, and the keys leaving
    /// the rail, settle it. All three are ordinary handlers on the list, never
    /// past handled (#1275's seal takes a release first, and the settle's
    /// tick then finds the arrow up).
    /// </remarks>
    private void WatchRailArrows()
    {
        RightPaneLeavesList.PreviewKeyDown += (_, e) =>
        {
            _railArrow = e.KeyboardDevice.Modifiers == ModifierKeys.None
                && IsRailArrow(e.Key)
                && e.OriginalSource is ListBoxItem;
            if (_railArrow)
            {
                _viewModel.Workspace?.RailSettle.Pressed(e.Key);
                _ = Dispatcher.BeginInvoke(() => _railArrow = false, DispatcherPriority.Input);
            }
        };
        // Modifiers ignored: releasing a held arrow ends the hold even if a
        // modifier went down meanwhile.
        RightPaneLeavesList.PreviewKeyUp += (_, e) =>
        {
            if (IsRailArrow(e.Key))
            {
                _viewModel.Workspace?.RailSettle.Released(e.Key);
            }
        };
        // Posted, not run inside the focus change (WB-16 red team): the
        // settle can reload History while the keys are landing in it.
        RightPaneLeavesList.IsKeyboardFocusWithinChanged += (_, e) =>
        {
            if (e.NewValue is false && _viewModel.Workspace is { } workspace)
            {
                _ = Dispatcher.BeginInvoke(workspace.RailSettle.FocusLeft, DispatcherPriority.Input);
            }
        };
    }

    private static bool IsRailArrow(Key key) =>
        key is Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown;

    /// <summary>
    /// #2016: two stops whose own arrows WPF judges in the window's directional
    /// group. The empty pane's stop is the content pane's border itself, and WPF
    /// judges a stop's arrows in its parent's group (the status bar has a
    /// Contained border around it for the same reason). The menu bar's logo is
    /// the bar's one header: it opens its menu on Up and Down and takes neither
    /// Left nor Right, and the bar's None mode refuses an arrow coming in but
    /// lets one go out. Until #2016, the welcome view's hidden Open Vault button
    /// ended WPF's search through the window, so no arrow found a target; once
    /// it did not, Left on the border reached the Files pane and Right the right
    /// pane, and Left on the logo reached the rail. An arrow nothing else took
    /// stays on the stop while the stop itself holds the keys, whatever its
    /// modifiers, since WPF's navigation takes those too. An arrow chord one of
    /// the window's key bindings takes is left to the binding: the pane chords
    /// (Ctrl+Alt+arrows) and Move Tab (Ctrl+Alt+Shift+Left and Right) (Codex
    /// round 2), while a workspace gives them their commands. An arrow from
    /// inside the pane or from the logo's menu is theirs to move.
    /// </summary>
    private void KeepTheLoneStopsArrows()
    {
        ContentPaneBorder.KeyDown += (_, e) => KeepTheArrow(e, ContentPaneBorder);
        MainMenu.KeyDown += (_, e) => KeepTheArrow(e, AppMenuItem);
    }

    private void KeepTheArrow(KeyEventArgs e, UIElement stop)
    {
        if (ReferenceEquals(e.OriginalSource, stop)
            && e.Key is Key.Left or Key.Right or Key.Up or Key.Down
            && !AWindowKeyBindingTakes(e))
        {
            e.Handled = true;
        }
    }

    /// <summary>Whether one of the window's key bindings takes the press when it
    /// reaches the window, as WPF's CommandManager decides: a binding counts only
    /// with a command (InputBindingCollection.FindMatch skips one without, as
    /// every arrow binding is with no vault open, Workspace being null) that is
    /// not NotACommand, and its gesture matches. A matched press is handled
    /// whether or not the command can run (CommandManager.TranslateInput), so
    /// CanExecute is not asked (merge judge 1).</summary>
    private bool AWindowKeyBindingTakes(KeyEventArgs e) =>
        InputBindings.OfType<KeyBinding>().Any(binding =>
            binding.Command is not null
            && binding.Command != ApplicationCommands.NotACommand
            && binding.Gesture?.Matches(this, e) == true);

    private bool LandAfterLoadMore()
    {
        if (!PanelReviewList.IsVisible || !PanelReviewList.HasItems || _viewModel.Workspace is not { } workspace)
        {
            return false;
        }

        int index = workspace.TasksReview.LastAppendStart is int start && start < PanelReviewList.Items.Count
            ? start
            : PanelReviewList.Items.Count - 1;
        return SelectorFocus.FocusItem(PanelReviewList, PanelReviewList.Items[index]);
    }

    /// <summary>The window's sheets: every focus scope in its logical tree
    /// but a menu.</summary>
    private static IEnumerable<UIElement> FocusScopeOverlays(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject element)
            {
                continue;
            }

            if (element is UIElement scope and not MenuBase && FocusManager.GetIsFocusScope(scope))
            {
                yield return scope;
            }

            foreach (UIElement nested in FocusScopeOverlays(element))
            {
                yield return nested;
            }
        }
    }

    /// <summary>
    /// W7-7 PR 4 (#1247, R-5 as the owner amended it; spec review round 23):
    /// every landing in the Files tree — the ring's, the Files boundary's, a
    /// rename's, a mutation's restore, Move To's, the empty editor's last
    /// resort (the launch landing with no tab restored, W7-5), a restore
    /// whose token is the tree or one of its rows, the tree's own hand-on
    /// from Tab or a click — goes through here: the selected file's ROW,
    /// realized; else the tree's first row, UNSELECTED.
    /// </summary>
    /// <remarks>
    /// <para>
    /// They were <c>FilesTree.Focus()</c>, which reaches a row only when the
    /// tree holds a selection it has realized. The sidebar's selected node
    /// is the source of truth — a recycled container drops the tree's own —
    /// so its path is handed to the tree landing, which focuses that row.
    /// </para>
    /// <para>
    /// With no selected row to land on — nothing selected, the selection
    /// hidden under a collapsed folder — the landing is the first row,
    /// focused without selecting it (the owner's focus-without-select,
    /// which replaced codex round 5's filter-field fallback): selecting a
    /// file OPENS it (OD-2), and a landing opens nothing, says nothing and
    /// leaves the selection where it was. It is never the bare tree, a
    /// populated container. An EMPTY tree is its own stop (AR-6); a tree
    /// the filter has replaced cannot take the keys, and the region's
    /// stable stop, the filter field, does.
    /// </para>
    /// <para>
    /// Plan 47 CB-46 (#1955): a landing of Slate's own, so a Files row it puts
    /// the keys on holds the Delete key back unless it is the selection or the
    /// row the keys were on (<see cref="LandHoldingTheDeleteKey"/>). A landing
    /// the reader made marks itself (<see cref="SelectorFocus.ForTheReader{T}"/>).
    /// </para>
    /// </remarks>
    /// <returns>Whether the keys landed in the Files region.</returns>
    internal bool LandOnFilesTree() => LandHoldingTheDeleteKey(() => LandOnSidebarTree(FilesTree, SelectedFilesPath()));

    /// <summary>A Files-region tree's landing: its selected row, else its
    /// first row unselected; an empty tree on show is its own stop (AR-6);
    /// else — a tree the filter replaced, rows not realized — the region's
    /// stable stop, the filter field.</summary>
    private bool LandOnSidebarTree(TreeView tree, IReadOnlyList<object>? selectedPath) =>
        SelectorFocus.FocusSelectedOrFirstRow(tree, selectedPath) || SidebarFilterTextBox.Focus();

    /// <summary>The sidebar's selected node and its ancestors, root first;
    /// null when nothing is selected or the node is no longer in the
    /// tree.</summary>
    private IReadOnlyList<object>? SelectedFilesPath() =>
        _viewModel.FileSidebar is { SelectedNode: { } selected } ? FilesRowPath(selected) : null;

    /// <summary><paramref name="target"/> and its ancestors in the sidebar's
    /// tree, root first; null when it is not in the tree.</summary>
    private IReadOnlyList<object>? FilesRowPath(FileTreeNodeViewModel target)
    {
        if (_viewModel.FileSidebar is not { } sidebar)
        {
            return null;
        }

        var path = new List<object>();
        return PathTo(sidebar.RootNodes, target, path) ? path : null;

        static bool PathTo(IEnumerable<FileTreeNodeViewModel> level, FileTreeNodeViewModel target, List<object> path)
        {
            foreach (FileTreeNodeViewModel node in level)
            {
                path.Add(node);
                if (ReferenceEquals(node, target) || PathTo(node.Children, target, path))
                {
                    return true;
                }

                path.RemoveAt(path.Count - 1);
            }

            return false;
        }
    }

    /// <summary>
    /// W7-7 PR 7 (#1252, R-9 over R-5), codex's merge-delta check (finding
    /// 1): where the keys go when a publication removed the selected row
    /// they were on — the nearest row that survived, focused WITHOUT
    /// selecting it (a selection would open the note), else the tree's own
    /// landing: its first row unselected, or the empty tree, the region's
    /// stop (AR-6).
    /// </summary>
    private bool LandNearVanishedSelection(FileTreeNodeViewModel? survivor) =>
        (survivor is not null
            && FilesRowPath(survivor) is { } path
            && SelectorFocus.FocusRowUnselected(FilesTree, path))
        || LandOnFilesTree();

    /// <summary>The keys are on a Files-tree row a publication just removed:
    /// WPF still counts them within the tree, on a row no window shows. Its
    /// own re-evaluation would move them to the window next.</summary>
    private bool KeysOnARemovedFilesRow() =>
        FilesTree.IsKeyboardFocusWithin
        && Keyboard.FocusedElement is Visual row
        && PresentationSource.FromVisual(row) is null;

    /// <summary>Whether the keys are stranded from the Files region, so the
    /// tree's restore is to land them: on nothing, on the window that holds
    /// the tree, on the bare tree, or on a tree row a publication removed.
    /// Keys on a live row of the tree — the one a publication's selected row
    /// took them to — or held anywhere else are never taken.</summary>
    private bool KeysStrandedFromFilesTree()
    {
        IInputElement? focused = Keyboard.FocusedElement;
        return focused is null
            || ReferenceEquals(focused, Window.GetWindow(FilesTree))
            || (FilesTree.IsKeyboardFocusWithin
                && (ReferenceEquals(focused, FilesTree) || KeysOnARemovedFilesRow()));
    }

    /// <summary>W7-7 PR 4 (#1247, R-5): where a leaf REVEAL puts the keys —
    /// Ctrl+R's review, Show History — when the shown leaf has no landing
    /// of its own: the leaf's first stop, the same landing as the ring's
    /// right-pane content stop, so Ctrl+R puts the reader on the review's
    /// "All, N tasks" filter; the rail's selected row when the leaf has no
    /// stop, or its stop took nothing. It was the bare rail, from which Down
    /// walked into the menu bar. Ctrl+Alt+Right's edge is not a reveal and keeps the rail
    /// (<see cref="WorkspaceFocusBoundary.RightPaneEdge"/>).</summary>
    internal void LandInRightPane()
    {
        // The leaf was shown a moment ago, through a trigger, and it has no stop to find
        // until a layout pass has settled that, as with the Files boundary. Without the pass
        // Show History left the keys on the rail (#2239 took away the one the palette's
        // emptied list used to bring).
        WorkspaceColumns.UpdateLayout();
        if (VisibleLeafBody() is { } body && FirstFocusable(body) is { } stop && SelectorFocus.LandOnStop(stop))
        {
            return;
        }

        // The leaf has no stop, or its stop took nothing (a list whose row
        // cannot be landed yet among them): the pane's stable stop, the
        // rail's row.
        _ = LandOnRail();
    }

    /// <summary>A leaf's own landing — the reveal's and the ring's: its
    /// first stop, else the pane's stable stop, the rail's row. Asked for a
    /// leaf gone from view (its notice's keeper hears it go, ahead of WPF's
    /// re-evaluation), it is the landing of the leaf now shown, as the
    /// leaves' host's is (#2054).</summary>
    private bool LandInLeaf(FrameworkElement body)
    {
        FrameworkElement shown = body.IsVisible ? body : VisibleLeafBody() ?? body;
        return (shown.IsVisible && FirstFocusable(shown) is { } stop && SelectorFocus.LandOnStop(stop))
            || LandOnRail();
    }

    /// <summary>
    /// W7-7 PR 4 (#1247, R-5, spec §5.2.2; codex round 5): the leaves'
    /// publications under the keys keep them on a stop
    /// (<see cref="SelectorFocus.KeepKeysThroughPublications"/>). The four
    /// list leaves and the Tasks leaf: rows that fill an empty list holding
    /// the keys while it loaded — or a list WPF handed a removed row's keys
    /// to — land them on a row; a list left empty lands them on its notice;
    /// a notice whose sentence turns to "Loading…" hands them to its list
    /// first. The Embeds leaf's cards are its stops, its host none. The
    /// Citations leaf restores its own publications
    /// (<see cref="RestoreCitationFocus"/>), so only its notices' hand-off
    /// is kept; the Files filter's results, and Quick Open's (W7-7 PR 7),
    /// re-land like a leaf's list.
    /// </summary>
    private void KeepLeafKeysThroughPublications()
    {
        (ItemsControl[] Rows, string Notice)[] leaves =
        [
            ([PanelBacklinksList], "PanelBacklinksNotice"),
            ([PanelOutgoingLinksList], "PanelOutgoingLinksNotice"),
            ([PanelOutlineList], "PanelOutlineNotice"),
            ([ElementWithAutomationId<ItemsControl>(RightPaneLeafHost, "PanelEmbedsList")], "PanelEmbedsNotice"),
            ([PanelTasksOpenList, PanelTasksDoneList], "PanelTasksNotice"),
        ];
        foreach ((ItemsControl[] rows, string noticeId) in leaves)
        {
            FrameworkElement body = LeafBodyOf(rows[0]);
            SelectorFocus.KeepKeysThroughPublications(
                body, rows, [ElementWithAutomationId<UIElement>(body, noticeId)], () => LandInLeaf(body));
        }

        // The review's page one re-queries after a toggle, a filter or a
        // refresh and republishes under the reader (codex PR 4 round 6
        // high 2): a removed row's keys land on a row, and an emptied
        // page's on the leaf's landing — its checked filter.
        FrameworkElement review = LeafBodyOf(PanelReviewList);
        SelectorFocus.KeepKeysThroughPublications(review, [PanelReviewList], [], () => LandInLeaf(review));
        // #2004: a toggle's own page one names the row to keep (the toggled
        // task's, else a neighbour's). Selecting it makes it the row the
        // keeper lands those keys on; the selection moves no keys.
        review.DataContextChanged += (_, e) =>
        {
            if (e.OldValue is WorkspaceViewModel old)
            {
                old.TasksReview.FirstPagePublished -= SelectTheReviewRowToKeep;
            }

            if (e.NewValue is WorkspaceViewModel shown)
            {
                shown.TasksReview.FirstPagePublished += SelectTheReviewRowToKeep;
            }
        };
        if (review.DataContext is WorkspaceViewModel current)
        {
            current.TasksReview.FirstPagePublished += SelectTheReviewRowToKeep;
        }
        // The Queries leaf's three registry lists are rebuilt on every
        // refresh (G5): a removed row's keys land on the fresh row of the
        // same item, which the window re-selects by identity.
        FrameworkElement queries = LeafBodyOf(QueriesSavedList);
        SelectorFocus.KeepKeysThroughPublications(
            queries, [QueriesSavedList, QueriesBaseFilesList, QueriesDashboardsList], [], () => LandInLeaf(queries));
        FrameworkElement citations = LeafBodyOf(PanelCitationsList);
        SelectorFocus.KeepKeysThroughPublications(
            citations, [PanelCitationsList], CitationNotices, () => LandInLeaf(citations), reLandPublications: false);
        // Plan 47 CB-46 (#1955): every landing the results' keeper makes, on a
        // result first, holds the Delete key on the Files row it puts the
        // keys on (LandHoldingTheDeleteKey).
        SelectorFocus.KeepKeysThroughPublications(
            FilterResultsList,
            [FilterResultsList],
            [],
            () => SelectorFocus.FocusFirstOrSelectedItem(FilterResultsList) || LandOnFilesTree(),
            landThrough: LandHoldingTheDeleteKey);
        // W7-7 PR 7 (#1252, R-9 over R-5), codex's merge-delta check (finding
        // 3): every rank rebuilds Quick Open's results — the rescan's silent
        // re-rank among them, under a reader on a result row. The removed
        // row's keys land on the fresh row the switcher kept selected (the
        // same path), else the first, else the search field.
        SelectorFocus.KeepKeysThroughPublications(
            QuickSwitcherResultsList,
            [QuickSwitcherResultsList],
            [],
            () => SelectorFocus.FocusFirstOrSelectedItem(QuickSwitcherResultsList) || QuickSwitcherSearchTextBox.Focus());
    }

    private void SelectTheReviewRowToKeep(object? sender, EventArgs e)
    {
        if (sender is Panels.TasksReviewViewModel { RowToKeep: { } row })
        {
            PanelReviewList.SelectedItem = row;
        }
    }

    /// <summary>The leaf body — a direct child of the leaf host — that
    /// holds <paramref name="element"/>.</summary>
    private FrameworkElement LeafBodyOf(DependencyObject element)
    {
        DependencyObject current = element;
        while (LogicalTreeHelper.GetParent(current) is { } parent && !ReferenceEquals(parent, RightPaneLeafHost))
        {
            current = parent;
        }

        return (FrameworkElement)current;
    }

    private static T ElementWithAutomationId<T>(DependencyObject root, string automationId)
        where T : DependencyObject =>
        FindWithAutomationId<T>(root, automationId)
            ?? throw new InvalidOperationException($"{automationId} is not in the shell's XAML.");

    private static T? FindWithAutomationId<T>(DependencyObject root, string automationId)
        where T : DependencyObject
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject element)
            {
                continue;
            }

            if (element is T match && AutomationProperties.GetAutomationId(element) == automationId)
            {
                return match;
            }

            if (FindWithAutomationId<T>(element, automationId) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }

    private static bool IsWithin(DependencyObject element, DependencyObject scope)
    {
        for (DependencyObject? current = element; current is not null; current = ParentOf(current))
        {
            if (ReferenceEquals(current, scope))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>DS-19: whether <paramref name="element"/> is the empty pane's launcher or
    /// inside it (WorkspaceTemplates.xaml, <c>EmptyPaneLauncher</c>).</summary>
    private static bool IsInEmptyPaneLauncher(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = ParentOf(current))
        {
            if (current is FrameworkElement { Name: "EmptyPaneLauncher" })
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAncestor<T>(DependencyObject element) where T : DependencyObject
    {
        for (DependencyObject? current = element; current is not null; current = ParentOf(current))
        {
            if (current is T)
            {
                return true;
            }
        }

        return false;
    }

    // Named apart from FrameworkElement.Parent, which a same-named
    // method would hide (CS0108).
    private static DependencyObject? ParentOf(DependencyObject current) =>
        current is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
            : LogicalTreeHelper.GetParent(current);
}
